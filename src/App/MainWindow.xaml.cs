using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Storage;
using DragonbornsLedger.Core.Vfs;
using DragonbornsLedger.Render;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Mutagen.Bethesda.Plugins;
using RenderMode = DragonbornsLedger.Render.RenderMode;

namespace DragonbornsLedger.App;

public partial class MainWindow : Window
{
    private static readonly Dictionary<string, string> EmbeddedResources = BuildEmbeddedResourceMap();

    private static Dictionary<string, string> BuildEmbeddedResourceMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in typeof(MainWindow).Assembly.GetManifestResourceNames())
        {
            var norm = name.Replace('\\', '/');
            map[norm] = name;
        }
        return map;
    }

    private static Stream? TryOpenEmbeddedAsset(string logicalPath)
    {
        var key = logicalPath.TrimStart('/', '\\').Replace('\\', '/');
        if (!EmbeddedResources.TryGetValue(key, out var actualName))
        {
            return null;
        }
        return typeof(MainWindow).Assembly.GetManifestResourceStream(actualName);
    }

    private static string EnsureDelevelConfigFile(string dataDir)
    {
        var target = Path.Combine(dataDir, "delevel-overhauls.json");
        if (!File.Exists(target))
        {
            using var res = TryOpenEmbeddedAsset("data/delevel-overhauls.json");
            if (res is not null)
            {
                Directory.CreateDirectory(dataDir);
                using var fs = File.Create(target);
                res.CopyTo(fs);
            }
        }
        return target;
    }

    private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "application/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".ttf" => "font/ttf",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream"
    };

    private const string AppVersion = "1.0.0";
    private const string WebHost = "llv-app.local";
    private const string CacheHost = "llv-cache.local";

    private sealed record SourceOption(
        string Id,
        string Label,
        SourceKind Kind,
        string FolderPath,
        string? ProfileName)
    {
        public override string ToString() => Label;
    }

    private readonly string? _testOutDir;
    private readonly string? _initialSourceId;
    private readonly string? _testMode;
    private readonly string[] _testArgs;
    private readonly AppLogger _logger = new();
    private AppDatabase _db;
    private BulkUserTextService _bulkText;
    private SessionImageStore _sessionStore;
    private bool _dataDirIsPortable;
    private string? _pendingDataFallbackNotice;
    private bool _fallbackNoticeShown;
    private readonly DdsTextureDecoder _textureDecoder = new(maxCachedTextures: 8);
    private readonly SoftwareArmorRenderer _renderer;
    private readonly List<SourceOption> _sources = new();
    private readonly IReadOnlyList<DelevelOverhaulEntry> _delevelOverhauls;
    private readonly UsageMonitor _usageMonitor = new();
    private readonly DispatcherTimer _usageTimer;
    private readonly JsonSerializerOptions _jsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private SkyrimRecordCatalog? _catalog;
    private SourceOption? _activeSource;
    private readonly List<(string SourceId, string Fingerprint, SkyrimRecordCatalog Catalog)> _sessionProfileCache = new();
    private SourceOption? _previousSource;
    private SkyrimRecordCatalog? _previousCatalog;
    private string? _previousListKey;
    private bool _loadCancelledByUser;
    private LoadTimingBreakdown? _lastLoadTimings;
    private Dictionary<string, UserListEdit> _userEdits = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);
    private bool _troubleshootingLogEnabled;
    private bool _usageWarningsEnabled = true;
    private bool _useBodySlideBuild;
    private bool _suppressSourceSelectionEvent;
    private string _currentAction = "Starting up";
    private string _gpuName = "Unknown GPU";
    private double _lastTreeCpuMs;
    private DateTimeOffset _lastCpuSampleAt = DateTimeOffset.UtcNow;

    private CancellationTokenSource? _sourceCts;
    private CancellationTokenSource? _activeListCts;
    private CancellationTokenSource? _activeItemsCts;
    private CancellationTokenSource? _idleCleanupCts;
    private CancellationTokenSource? _reportExportCts;
    private CsvImportPreview? _pendingCsvPreview;
    private Task? _activeListRenderTask;
    private string? _activeListKey;
    private readonly ConcurrentDictionary<string, ArmorCardModel> _activeCardsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _activeCacheKeyByCardId = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _sessionRenderCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _renderGate = new();

    private bool _webReady;
    private bool _isClosing;

    public MainWindow(
        string? testOutDir = null,
        string? initialSourceId = null,
        string? testMode = null,
        string[]? testArgs = null)
    {
        InitializeComponent();
        _testOutDir = testOutDir;
        _initialSourceId = initialSourceId;
        _testMode = testMode;
        _testArgs = testArgs ?? Array.Empty<string>();

        // Automated test runs always use an isolated data directory so they never touch the user's real DB.
        string dataDir;
        if (_testOutDir is not null)
        {
            dataDir = Path.Combine(_testOutDir, "_test-appdata");
            _dataDirIsPortable = false;
        }
        else
        {
            var resolved = DataDirectoryResolver.ResolveStartupDataDirectory();
            dataDir = resolved.Path;
            _dataDirIsPortable = resolved.IsPortable;
            _pendingDataFallbackNotice = resolved.FallbackReason;
            LegacyDataMigrator.MigrateToPortableIfNeeded(dataDir);
        }
        _db = new AppDatabase(dataDir);
        _bulkText = new BulkUserTextService(_db);
        _logger.AttachLogFile(_db.LogFilePath);
        _troubleshootingLogEnabled = string.Equals(_db.GetSetting("troubleshootingLogEnabled"), "true", StringComparison.OrdinalIgnoreCase);
        _logger.FileLoggingEnabled = _troubleshootingLogEnabled;
        var warnSetting = _db.GetSetting("usageWarningsEnabled");
        _usageWarningsEnabled = warnSetting is null || string.Equals(warnSetting, "true", StringComparison.OrdinalIgnoreCase);
        _usageMonitor.WarningsEnabled = _usageWarningsEnabled;
        _useBodySlideBuild = string.Equals(_db.GetSetting("useBodySlideBuild"), "true", StringComparison.OrdinalIgnoreCase);

        _delevelOverhauls = DelevelOverhaulConfig.LoadFromFile(EnsureDelevelConfigFile(dataDir));
        _gpuName = DetectGpuName();

        _sessionStore = new SessionImageStore(dataDir);
        _renderer = new SoftwareArmorRenderer(_textureDecoder);
        _userEdits = _db.LoadAllUserEdits();
        _favorites = _db.LoadAllFavorites();

        if (_sessionStore.CleanedDeadSessionsCount > 0)
        {
            _logger.Info($"Cleaned {_sessionStore.CleanedDeadSessionsCount} leftover session picture folder(s) at startup.");
        }

        _usageTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _usageTimer.Tick += OnUsageTimerTick;

        var firstStartDone = _testMode != "smokepartc" && _testOutDir is not null ||
            string.Equals(_db.GetSetting("firstStartCompleted"), "true", StringComparison.OrdinalIgnoreCase);

        DiscoverSources();
        PopulateSourceCombo(selectFirstIfUnspecified: firstStartDone);
        UpdateTopBarForSourceState(false);
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
    }

    private void PopulateSourceCombo(string? selectId = null, bool selectFirstIfUnspecified = true)
    {
        _suppressSourceSelectionEvent = true;
        try
        {
            SourceCombo.ItemsSource = null;
            SourceCombo.ItemsSource = _sources;
            if (!string.IsNullOrEmpty(selectId))
            {
                SourceCombo.SelectedValue = selectId;
            }
            else if (selectFirstIfUnspecified && _sources.Count > 0)
            {
                SourceCombo.SelectedIndex = 0;
            }
            else
            {
                SourceCombo.SelectedIndex = -1;
            }
        }
        finally
        {
            _suppressSourceSelectionEvent = false;
        }
    }

    private void UpdateTopBarForSourceState(bool hasLoadedSource)
    {
        SaveReportButton.IsEnabled = hasLoadedSource;
        SaveReportButton.ToolTip = hasLoadedSource
            ? "Save a CSV report for this list or all lists."
            : "Finish setup and load a game source first.";
        ReloadButton.IsEnabled = hasLoadedSource;
        ReloadButton.ToolTip = hasLoadedSource
            ? "Read the active game folder and plugins again."
            : "Finish setup and load a game source first.";
    }

    private async void OnSourceComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSourceSelectionEvent) return;
        if (SourceCombo.SelectedItem is SourceOption opt)
        {
            await LoadSourceAsync(opt);
        }
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e) => HandleBrowseSource();
    private async void OnReloadClick(object sender, RoutedEventArgs e)
    {
        if (_activeSource is not null) await LoadSourceAsync(_activeSource, preserveActiveList: true);
    }
    private void OnSaveReportClick(object sender, RoutedEventArgs e)
        => SendMessage(new { type = "openSaveReportModal", hasActiveList = _activeListKey is not null });
    private void OnSettingsClick(object sender, RoutedEventArgs e) => SendMessage(new { type = "openSettings", appInfo = BuildAppInfo() });
    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            OuterFrame.BorderThickness = new Thickness(0);
            MaxGlyph.Data = Geometry.Parse("M 0 3 L 7 3 L 7 10 L 0 10 Z M 2 3 L 2 0 L 10 0 L 10 8 L 7 8");
        }
        else
        {
            OuterFrame.BorderThickness = new Thickness(1);
            MaxGlyph.Data = Geometry.Parse("M 0 0 L 9 0 L 9 9 L 0 9 Z");
        }
    }

    private void OnBadgeGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ToolTip: ToolTip tt })
        {
            tt.IsOpen = true;
        }
        else if (sender is FrameworkElement fe && fe.ToolTip is string tipText && tipText.Length > 0)
        {
            var popup = new ToolTip { Content = tipText, PlacementTarget = fe, IsOpen = true };
            fe.LostKeyboardFocus += (_, _) => popup.IsOpen = false;
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmGetMinMaxInfo = 0x0024;
        const int WmNcHitTest = 0x0084;
        const int WmNcLButtonDown = 0x00A1;
        const int WmNcLButtonUp = 0x00A2;
        const int HtMaxButton = 9;

        if (msg == WmGetMinMaxInfo)
        {
            WmGetMinMaxInfoHandler(hwnd, lParam);
            handled = true;
        }
        else if (msg == WmNcHitTest && MaxButton.IsLoaded)
        {
            var raw = lParam.ToInt64();
            var x = (short)(raw & 0xFFFF);
            var y = (short)((raw >> 16) & 0xFFFF);
            try
            {
                var pt = MaxButton.PointFromScreen(new Point(x, y));
                if (pt.X >= 0 && pt.Y >= 0 && pt.X <= MaxButton.ActualWidth && pt.Y <= MaxButton.ActualHeight)
                {
                    handled = true;
                    return new IntPtr(HtMaxButton);
                }
            }
            catch { }
        }
        else if (msg == WmNcLButtonDown && wParam.ToInt32() == HtMaxButton)
        {
            handled = true;
        }
        else if (msg == WmNcLButtonUp && wParam.ToInt32() == HtMaxButton)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static void WmGetMinMaxInfoHandler(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var monitor = MonitorFromWindow(hwnd, 0x00000002 /* MONITOR_DEFAULTTONEAREST */);
        if (monitor != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref mi))
            {
                var rcWork = mi.rcWork;
                var rcMon = mi.rcMonitor;
                mmi.ptMaxPosition.x = Math.Abs(rcWork.left - rcMon.left);
                mmi.ptMaxPosition.y = Math.Abs(rcWork.top - rcMon.top);
                mmi.ptMaxSize.x = Math.Abs(rcWork.right - rcWork.left);
                mmi.ptMaxSize.y = Math.Abs(rcWork.bottom - rcWork.top);
            }
        }
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    private void OnUsageTimerTick(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var elapsedMs = Math.Max(1.0, (now - _lastCpuSampleAt).TotalMilliseconds);
            var treeCpuMs = GetTreeTotalCpuMs();
            var cpuPct = Math.Clamp((treeCpuMs - _lastTreeCpuMs) / (elapsedMs * Environment.ProcessorCount) * 100.0, 0.0, 100.0);
            _lastCpuSampleAt = now;
            _lastTreeCpuMs = treeCpuMs;

            var tree = MeasureProcessTree();
            var totalBytes = tree.TotalMb * 1024L * 1024L;
            var isDrawing = _activeListRenderTask is { IsCompleted: false };

            if (_troubleshootingLogEnabled)
            {
                _logger.Info($"Usage sample: action='{_currentAction}', mem={tree.TotalMb} MB (host={tree.HostMb} MB, web={tree.WebMb} MB), cpu={cpuPct:F1}%, drawing={isDrawing}");
            }

            var warnings = _usageMonitor.Evaluate(new UsageSample(totalBytes, cpuPct, isDrawing, now));
            foreach (var w in warnings)
            {
                SendMessage(new { type = "usageWarning", kind = w.Kind, message = w.Message });
            }
        }
        catch { }
    }

    private static string DetectGpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
            if (key?.GetValue("DriverDesc") is string desc && !string.IsNullOrWhiteSpace(desc))
            {
                return desc;
            }
        }
        catch { }
        return "Unknown GPU";
    }

    private const string AppCspPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' https://llv-cache.local; font-src 'self'; connect-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";

    public static bool IsAllowedWebOrigin(string? uriString, string allowedHost = WebHost)
        => Uri.TryCreate(uriString, UriKind.Absolute, out var uri) &&
           string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) &&
           string.Equals(uri.Host, allowedHost, StringComparison.OrdinalIgnoreCase);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var userDataDir = Path.Combine(_db.DataDirectory, "webview2");
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await WebView.EnsureCoreWebView2Async(env);

            WebView.AllowExternalDrop = false;
            var wv = WebView.CoreWebView2;
            wv.Settings.AreDefaultContextMenusEnabled = true;
            wv.Settings.IsStatusBarEnabled = false;
            wv.Settings.AreDevToolsEnabled = false;
            wv.Settings.IsReputationCheckingRequired = false;

            wv.NavigationStarting += (_, navArgs) =>
            {
                if (!IsAllowedWebOrigin(navArgs.Uri, WebHost))
                {
                    navArgs.Cancel = true;
                }
            };
            wv.FrameNavigationStarting += (_, frameArgs) => frameArgs.Cancel = true;
            wv.NewWindowRequested += (_, winArgs) => winArgs.Handled = true;

            // Serve embedded web assets from inside the single-file executable via WebResourceRequested
            // (do NOT also call SetVirtualHostNameToFolderMapping on WebHost, as that intercepts requests before this handler).
            wv.AddWebResourceRequestedFilter($"https://{WebHost}/*", CoreWebView2WebResourceContext.All);
            wv.WebResourceRequested += (_, args) =>
            {
                if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri)) return;
                if (!string.Equals(uri.Host, WebHost, StringComparison.OrdinalIgnoreCase)) return;

                var rel = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
                if (string.IsNullOrEmpty(rel)) rel = "index.html";

                var stream = TryOpenEmbeddedAsset($"web/{rel}");
                if (stream is not null)
                {
                    var mime = GetMimeType(rel);
                    var headers = mime.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
                        ? $"Content-Type: {mime}\r\nCache-Control: no-cache\r\nContent-Security-Policy: {AppCspPolicy}"
                        : $"Content-Type: {mime}\r\nCache-Control: no-cache";
                    args.Response = env.CreateWebResourceResponse(stream, 200, "OK", headers);
                }
                else
                {
                    args.Response = env.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain");
                }
            };
            wv.SetVirtualHostNameToFolderMapping(CacheHost, _sessionStore.SessionDirectory, CoreWebView2HostResourceAccessKind.Allow);

            wv.WebMessageReceived += OnWebMessageReceived;
            wv.Navigate($"https://{WebHost}/index.html");
            _lastTreeCpuMs = GetTreeTotalCpuMs();
            _lastCpuSampleAt = DateTimeOffset.UtcNow;
            _usageTimer.Start();
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to initialize WebView2 runtime.", ex);
            var openPage = IronMessageDialog.ShowConfirm(
                this,
                "WebView2 Runtime required",
                $"Dragonborn's Ledger needs Microsoft Edge WebView2 Runtime to display its interface.\n\n{ex.Message}\n\nOpen the official Microsoft download page?",
                "Open download page",
                "Close");
            if (openPage)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("https://developer.microsoft.com/en-us/microsoft-edge/webview2/")
                    {
                        UseShellExecute = true
                    });
                }
                catch { }
            }
            Close();
        }
    }

    private void DiscoverSources()
    {
        _sources.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddOption(SourceOption opt)
        {
            if (seen.Add(opt.Id))
            {
                _sources.Add(opt);
            }
        }

        // Dev-only .local/sources.json is read strictly during automated test runs, never on normal startup.
        var repoRoot = _testOutDir is not null ? TryFindRepoRoot() : null;
        if (repoRoot is not null)
        {
            var localCfg = Path.Combine(repoRoot, ".local", "sources.json");
            if (File.Exists(localCfg))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(localCfg));
                    var r = doc.RootElement;
                    if (r.TryGetProperty("plainSkyrim", out var ps) && ps.TryGetProperty("gameFolder", out var gf))
                    {
                        var dir = gf.GetString();
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar));
                            AddOption(new SourceOption($"plain:{dir.ToLowerInvariant()}", $"Plain Skyrim — {name}", SourceKind.PlainSkyrim, dir, null));
                        }
                    }

                    if (r.TryGetProperty("mo2", out var mo) && mo.TryGetProperty("instanceFolder", out var inst))
                    {
                        var dir = inst.GetString();
                        var prof = mo.TryGetProperty("profile", out var pr) ? pr.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "ModOrganizer.ini")))
                        {
                            AddMo2Profiles(dir, prof, AddOption);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warn($"Could not read local sources config: {ex.Message}");
                }
            }
        }

        foreach (var g in PlainSkyrimSource.DiscoverInstalls())
        {
            var label = Path.GetFileName(g.TrimEnd(Path.DirectorySeparatorChar));
            AddOption(new SourceOption($"plain:{g.ToLowerInvariant()}", $"Plain Skyrim — {label}", SourceKind.PlainSkyrim, g, null));
        }

        foreach (var inst in Mo2Source.DiscoverGlobalInstances())
        {
            AddMo2Profiles(inst, null, AddOption);
        }

        // Load user-added folders saved via Browse (persisted across restarts).
        foreach (var saved in SavedSourcesStore.LoadSavedSourceFolders(_db))
        {
            if (saved.Kind == SourceKind.Mo2 && File.Exists(Path.Combine(saved.FolderPath, "ModOrganizer.ini")))
            {
                AddMo2Profiles(saved.FolderPath, null, AddOption);
            }
            else if (saved.Kind == SourceKind.PlainSkyrim && File.Exists(Path.Combine(saved.FolderPath, "SkyrimSE.exe")))
            {
                var label = Path.GetFileName(saved.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                AddOption(new SourceOption($"plain:{saved.FolderPath.ToLowerInvariant()}", $"Plain Skyrim — {label}", SourceKind.PlainSkyrim, saved.FolderPath, null));
            }
        }
    }

    private static void AddMo2Profiles(string instanceFolder, string? preferredProfile, Action<SourceOption> add)
    {
        var name = Path.GetFileName(instanceFolder.TrimEnd(Path.DirectorySeparatorChar));
        var profDir = Path.Combine(instanceFolder, "profiles");
        var profiles = Directory.Exists(profDir)
            ? Directory.EnumerateDirectories(profDir)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .OrderBy(n => n.Equals(preferredProfile, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : Array.Empty<string>();

        if (profiles.Length == 0)
        {
            add(new SourceOption($"mo2:{instanceFolder.ToLowerInvariant()}:", $"MO2 — {name}", SourceKind.Mo2, instanceFolder, null));
            return;
        }

        foreach (var p in profiles)
        {
            add(new SourceOption($"mo2:{instanceFolder.ToLowerInvariant()}:{p.ToLowerInvariant()}", $"MO2 — {name} ({p})", SourceKind.Mo2, instanceFolder, p));
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsAllowedWebOrigin(e.Source, WebHost))
        {
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString() ?? string.Empty;

            switch (type)
            {
                case "ready":
                    _webReady = true;
                    SendInit();
                    if (!string.IsNullOrWhiteSpace(_pendingDataFallbackNotice) && !_fallbackNoticeShown)
                    {
                        _fallbackNoticeShown = true;
                        SendMessage(new { type = "status", text = _pendingDataFallbackNotice, autoHideMs = 9000 });
                    }
                    if (_testOutDir is not null)
                    {
                        _ = RunAutomatedModeAsync();
                    }
                    else if (string.Equals(_db.GetSetting("firstStartCompleted"), "true", StringComparison.OrdinalIgnoreCase) && _sources.Count > 0)
                    {
                        var lastSavedId = SavedSourcesStore.GetLastSourceId(_db);
                        var initial = _sources.FirstOrDefault(s =>
                                _initialSourceId is not null && s.Label.Contains(_initialSourceId, StringComparison.OrdinalIgnoreCase))
                            ?? (lastSavedId is not null ? _sources.FirstOrDefault(s => string.Equals(s.Id, lastSavedId, StringComparison.OrdinalIgnoreCase)) : null)
                            ?? _sources[0];
                        await LoadSourceAsync(initial);
                    }
                    // On first start, load and render NOTHING until the user confirms how they play and their folder.
                    break;

                case "saveSearchFields":
                    if (root.TryGetProperty("fields", out var sfEl) && sfEl.ValueKind == JsonValueKind.Array)
                    {
                        var joined = string.Join(",", sfEl.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0));
                        if (joined.Length > 0) _db.SetSetting("searchFields", joined);
                    }
                    break;

                case "exportReportCsv":
                    var scope = root.TryGetProperty("scope", out var scEl) ? scEl.GetString() ?? "current" : "current";
                    _ = HandleExportReportCsvAsync(scope);
                    break;

                case "cancelReportExport":
                    try { _reportExportCts?.Cancel(); } catch { }
                    break;

                case "openBulkJson":
                    HandleOpenBulkJson();
                    break;

                case "reloadBulkJson":
                    HandleReloadBulkJson();
                    break;

                case "exportBulkCsv":
                    HandleExportBulkCsv();
                    break;

                case "previewBulkCsvImport":
                    HandlePreviewBulkCsvImport();
                    break;

                case "applyBulkCsvImport":
                    HandleApplyBulkCsvImport();
                    break;

                case "cancelBulkCsvImport":
                    _pendingCsvPreview = null;
                    break;

                case "completeFirstStart":
                    _db.SetSetting("firstStartCompleted", "true");
                    if (root.TryGetProperty("sourceId", out var fsSidEl) && fsSidEl.GetString() is { Length: > 0 } fsSid)
                    {
                        var fsOpt = _sources.FirstOrDefault(s => s.Id == fsSid);
                        if (fsOpt is not null) await LoadSourceAsync(fsOpt);
                    }
                    else if (_activeSource is null && _sources.Count > 0)
                    {
                        await LoadSourceAsync(_sources[0]);
                    }
                    break;

                case "switchSource":
                    var sid = root.GetProperty("sourceId").GetString();
                    var opt = _sources.FirstOrDefault(s => s.Id == sid);
                    if (opt is not null) await LoadSourceAsync(opt);
                    break;

                case "reloadSource":
                    if (_activeSource is not null) await LoadSourceAsync(_activeSource, preserveActiveList: true);
                    break;

                case "cancelSourceLoad":
                    _loadCancelledByUser = true;
                    try { _sourceCts?.Cancel(); } catch { }
                    break;

                case "browseSource":
                    HandleBrowseSource();
                    break;

                case "selectList":
                    var fk = root.GetProperty("formKey").GetString();
                    int? requestedLevel = root.TryGetProperty("level", out var lvEl) && lvEl.ValueKind == JsonValueKind.Number && lvEl.TryGetInt32(out var pl)
                        ? Math.Clamp(pl, 1, 200)
                        : null;
                    string[]? priIds = null;
                    if (root.TryGetProperty("priorityCardIds", out var priEl) && priEl.ValueKind == JsonValueKind.Array)
                    {
                        priIds = priEl.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToArray();
                    }
                    if (!string.IsNullOrWhiteSpace(fk)) HandleSelectList(fk, requestedLevel, priIds);
                    break;

                case "setTroubleshootingLog":
                    var logOn = root.GetProperty("enabled").GetBoolean();
                    SetTroubleshootingLog(logOn);
                    SendMessage(new { type = "appInfo", appInfo = BuildAppInfo() });
                    break;

                case "setUsageWarnings":
                    var warnOn = root.GetProperty("enabled").GetBoolean();
                    _usageWarningsEnabled = warnOn;
                    _usageMonitor.WarningsEnabled = warnOn;
                    _db.SetSetting("usageWarningsEnabled", warnOn ? "true" : "false");
                    SendMessage(new { type = "appInfo", appInfo = BuildAppInfo() });
                    break;

                case "setUseBodySlideBuild":
                    var useBs = root.GetProperty("enabled").GetBoolean();
                    _useBodySlideBuild = useBs;
                    _db.SetSetting("useBodySlideBuild", useBs ? "true" : "false");
                    if (_catalog is not null)
                    {
                        _catalog.UseBodySlideBuild = useBs;
                        _textureDecoder.ClearCache();
                    }
                    SendMessage(new { type = "appInfo", appInfo = BuildAppInfo() });
                    if (_activeListKey is not null)
                    {
                        HandleSelectList(_activeListKey, null);
                    }
                    break;

                case "openLogFolder":
                    var logDir = Path.GetDirectoryName(_db.LogFilePath);
                    if (!string.IsNullOrEmpty(logDir))
                    {
                        Directory.CreateDirectory(logDir);
                        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{logDir}\"") { UseShellExecute = true }); } catch { }
                    }
                    break;

                case "openDataFolder":
                    if (!string.IsNullOrEmpty(_db.DataDirectory))
                    {
                        Directory.CreateDirectory(_db.DataDirectory);
                        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_db.DataDirectory}\"") { UseShellExecute = true }); } catch { }
                    }
                    break;

                case "requestViews":
                    var reqCardId = root.GetProperty("cardId").GetString();
                    var reqViews = root.TryGetProperty("views", out var vEl) && vEl.ValueKind == JsonValueKind.Array
                        ? vEl.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToArray()
                        : [RenderViewNames.Side, RenderViewNames.Back];
                    if (!string.IsNullOrWhiteSpace(reqCardId))
                    {
                        HandleRequestViews(reqCardId, reqViews);
                    }
                    break;

                case "retryCard":
                    var retryId = root.GetProperty("cardId").GetString();
                    var retryView = root.TryGetProperty("view", out var rvEl) && rvEl.ValueKind == JsonValueKind.String
                        ? rvEl.GetString()
                        : RenderViewNames.Front;
                    if (!string.IsNullOrWhiteSpace(retryId))
                    {
                        HandleRequestViews(retryId, [string.IsNullOrWhiteSpace(retryView) ? RenderViewNames.Front : retryView!], forceRetry: true);
                    }
                    break;

                case "toggleFavorite":
                    var favKey = root.GetProperty("listKey").GetString() ?? string.Empty;
                    var isFav = root.GetProperty("isFavorite").GetBoolean();
                    _db.SetFavorite(favKey, isFav);
                    if (isFav) _favorites.Add(favKey); else _favorites.Remove(favKey);
                    SendMessage(new { type = "favoriteUpdated", listKey = favKey, isFavorite = isFav });
                    break;

                case "saveEdit":
                    var lk = root.GetProperty("listKey").GetString() ?? string.Empty;
                    var cn = root.GetProperty("customName").GetString() ?? string.Empty;
                    var cd = root.GetProperty("customDescription").GetString() ?? string.Empty;
                    var saved = _db.SaveUserEdit(lk, cn, cd);
                    if (string.IsNullOrEmpty(saved.CustomName) && string.IsNullOrEmpty(saved.CustomDescription))
                        _userEdits.Remove(lk);
                    else
                        _userEdits[lk] = saved;
                    SendMessage(new
                    {
                        type = "editSaved",
                        listKey = lk,
                        customName = saved.CustomName,
                        customDescription = saved.CustomDescription
                    });
                    break;

                case "exportEdits":
                    HandleExportEdits();
                    break;

                case "importEdits":
                    HandleImportEdits();
                    break;

                case "clearTempData":
                    _db.ClearTemporaryData(_sessionStore, _logger);
                    _textureDecoder.ClearCache();
                    _renderer.ReleaseScratchBuffers();
                    SkeletonPoseLoader.ClearCache();
                    _catalog?.ClearVisualCache();
                    _activeCacheKeyByCardId.Clear();
                    _sessionRenderCounts.Clear();
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    SendMessage(new { type = "tempDataCleared", appInfo = BuildAppInfo() });
                    SendMessage(new { type = "status", text = "Cleared temporary pictures, list index, and log. Favorites and custom text were kept.", autoHideMs = 4000 });
                    break;

                case "saveReport":
                    HandleSaveReport();
                    break;

                case "requestAppInfo":
                    SendMessage(new { type = "appInfo", appInfo = BuildAppInfo() });
                    break;

                case "setVisibleCards":
                    var vcListKey = root.TryGetProperty("listKey", out var vlkEl) ? vlkEl.GetString() : null;
                    if (!string.IsNullOrEmpty(vcListKey) &&
                        string.Equals(vcListKey, _activeListKey, StringComparison.OrdinalIgnoreCase) &&
                        root.TryGetProperty("cardIds", out var vcEl) && vcEl.ValueKind == JsonValueKind.Array)
                    {
                        var visibleIds = vcEl.EnumerateArray()
                            .Select(x => x.GetString() ?? string.Empty)
                            .Where(x => x.Length > 0)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        HandleSetVisibleCards(vcListKey, visibleIds);
                    }
                    break;

                case "getItems":
                    SendSingleItemsCatalog();
                    break;

                case "selectSingleItem":
                    var selItemKey = root.TryGetProperty("formKey", out var sikEl) ? sikEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(selItemKey)) HandleSelectSingleItem(selItemKey);
                    break;

                case "setVisibleItems":
                    if (root.TryGetProperty("itemKeys", out var viEl) && viEl.ValueKind == JsonValueKind.Array)
                    {
                        var itemKeys = viEl.EnumerateArray()
                            .Select(x => x.GetString() ?? string.Empty)
                            .Where(x => x.Length > 0)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        HandleSetVisibleItems(itemKeys);
                    }
                    break;

                case "requestItemViews":
                    var riKey = root.TryGetProperty("itemKey", out var rikEl) ? rikEl.GetString() : null;
                    var riViews = root.TryGetProperty("views", out var rivEl) && rivEl.ValueKind == JsonValueKind.Array
                        ? rivEl.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToArray()
                        : [RenderViewNames.Front];
                    var riRetry = root.TryGetProperty("forceRetry", out var rirEl) && rirEl.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(riKey)) HandleRequestSingleItemViews(riKey, riViews, riRetry);
                    break;

                case "exportItemsCsv":
                    string[]? exportItemKeys = null;
                    if (root.TryGetProperty("itemKeys", out var eikEl) && eikEl.ValueKind == JsonValueKind.Array)
                    {
                        exportItemKeys = eikEl.EnumerateArray()
                            .Select(x => x.GetString() ?? string.Empty)
                            .Where(x => x.Length > 0)
                            .ToArray();
                    }
                    HandleExportItemsCsv(exportItemKeys);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Error handling UI action.", ex);
            SendMessage(new { type = "status", text = ex.Message, autoHideMs = 6000 });
        }
    }

    private void SetTroubleshootingLog(bool enabled)
    {
        _troubleshootingLogEnabled = enabled;
        _logger.FileLoggingEnabled = enabled;
        _db.SetSetting("troubleshootingLogEnabled", enabled ? "true" : "false");
        if (enabled)
        {
            _logger.Info($"Troubleshooting log enabled. App={AppVersion}, OS={RuntimeInformation.OSDescription}, GPU={_gpuName}, Source={_activeSource?.Kind.ToString() ?? "None"}, Plugins={_catalog?.Source.Plugins.Count ?? 0}, Action='{_currentAction}'");
        }
    }

    private void SendInit()
    {
        var firstStartDone = _testMode != "smokepartc" && _testOutDir is not null ||
            string.Equals(_db.GetSetting("firstStartCompleted"), "true", StringComparison.OrdinalIgnoreCase);
        var savedSearchFields = _db.GetSetting("searchFields");
        var searchFields = string.IsNullOrWhiteSpace(savedSearchFields)
            ? new[] { "editorId" }
            : savedSearchFields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        SendMessage(new
        {
            type = "init",
            sources = _sources.Select(s => new { id = s.Id, label = s.Label, kind = s.Kind.ToString() }).ToArray(),
            activeSourceId = _activeSource?.Id ?? _sources.FirstOrDefault()?.Id ?? string.Empty,
            firstStartCompleted = firstStartDone,
            searchFields,
            appInfo = BuildAppInfo()
        });
    }

    private void UpdateDelevelBadge(IGameSource? source)
    {
        if (source is null)
        {
            DelevelBadge.Visibility = Visibility.Collapsed;
            return;
        }
        var match = DelevelOverhaulConfig.FindMatch(_delevelOverhauls, source.Plugins.Select(p => p.FileName));
        if (match is not null)
        {
            DelevelBadgeText.Text = match.Label;
            DelevelBadge.ToolTip = match.Tooltip;
            DelevelBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DelevelBadge.Visibility = Visibility.Collapsed;
        }
    }

    private static string ComputeSourceFingerprint(SourceOption opt)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            void AddFile(string path)
            {
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    sb.Append(Path.GetFileName(path)).Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append('|');
                }
            }

            if (opt.Kind == SourceKind.Mo2)
            {
                AddFile(Path.Combine(opt.FolderPath, "ModOrganizer.ini"));
                if (!string.IsNullOrWhiteSpace(opt.ProfileName))
                {
                    var pDir = Path.Combine(opt.FolderPath, "profiles", opt.ProfileName);
                    AddFile(Path.Combine(pDir, "modlist.txt"));
                    AddFile(Path.Combine(pDir, "plugins.txt"));
                    AddFile(Path.Combine(pDir, "loadorder.txt"));
                }
            }
            else
            {
                AddFile(Path.Combine(opt.FolderPath, "SkyrimSE.exe"));
                var dataDir = Path.Combine(opt.FolderPath, "Data");
                if (Directory.Exists(dataDir))
                {
                    var di = new DirectoryInfo(dataDir);
                    sb.Append("data:").Append(di.LastWriteTimeUtc.Ticks).Append('|');
                }
                var appPlugins = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Skyrim Special Edition", "plugins.txt");
                AddFile(appPlugins);
            }
            return sb.ToString();
        }
        catch
        {
            return Guid.NewGuid().ToString("N");
        }
    }

    private void SaveToSessionProfileCache(SourceOption opt, string fingerprint, SkyrimRecordCatalog catalog)
    {
        _sessionProfileCache.RemoveAll(e => e.SourceId == opt.Id);
        _sessionProfileCache.Insert(0, (opt.Id, fingerprint, catalog));
        while (_sessionProfileCache.Count > 1)
        {
            _sessionProfileCache.RemoveAt(_sessionProfileCache.Count - 1);
        }
    }

    private void PublishLoadedCatalog(SourceOption opt, SkyrimRecordCatalog catalog, string? preferredListKey, LoadTimingBreakdown timings)
    {
        _catalog = catalog;
        _catalog.UseBodySlideBuild = _useBodySlideBuild;
        _activeSource = opt;
        SavedSourcesStore.SetLastSourceId(_db, opt.Id);
        _lastLoadTimings = timings;
        _currentAction = $"Ready ({opt.Label})";
        PopulateSourceCombo(opt.Id);
        UpdateDelevelBadge(catalog.Source);
        UpdateTopBarForSourceState(true);
        _userEdits = _db.LoadAllUserEdits();
        _favorites = _db.LoadAllFavorites();

        var listDtos = catalog.AllLists.Select(l =>
        {
            _userEdits.TryGetValue(l.FormKeyString, out var edit);
            var customName = edit?.CustomName ?? string.Empty;
            var customDesc = edit?.CustomDescription ?? string.Empty;
            var isFav = _favorites.Contains(l.FormKeyString);
            return new
            {
                formKeyString = l.FormKeyString,
                editorId = l.EditorId,
                originPlugin = l.OriginPlugin,
                winningPlugin = l.WinningPlugin,
                changedBy = l.ChangedBy,
                defaultName = l.DefaultName,
                defaultDescription = l.DefaultDescription,
                customName,
                customDescription = customDesc,
                displayName = customName.Length > 0 ? customName : l.DefaultName,
                displayDescription = customDesc.Length > 0 ? customDesc : l.DefaultDescription,
                isFullSetList = l.IsFullSetList,
                isUseAll = l.IsUseAll,
                hasArmor = l.HasArmor,
                hasWeapon = l.HasWeapon,
                hasAmmo = l.HasAmmo,
                weaponCategories = FormatWeaponCategoryNames(l.WeaponCategories),
                weaponCount = l.DirectAndNestedWeaponCount,
                ammoCount = l.DirectAndNestedAmmoCount,
                hasHeavy = l.HasHeavy,
                hasLight = l.HasLight,
                hasClothing = l.HasClothing,
                hasShield = l.HasShield,
                hasJewelry = l.HasJewelry,
                hasEnchanted = l.HasEnchanted,
                fullSetCount = l.FullSetCount,
                armorCount = l.DirectAndNestedArmorCount,
                linkedListCount = l.LinkedListCount,
                isFavorite = isFav,
                searchableArmorNames = l.SearchableArmorNames,
                searchableItemNames = l.SearchableArmorNames
            };
        }).ToArray();

        var initialKey = _testMode == "resourcebench"
            ? null
            : (preferredListKey is not null && catalog.AllLists.Any(l => string.Equals(l.FormKeyString, preferredListKey, StringComparison.OrdinalIgnoreCase))
                ? preferredListKey
                : (catalog.AllLists.FirstOrDefault(l => l.IsFullSetList)?.FormKeyString
                    ?? catalog.AllLists.FirstOrDefault()?.FormKeyString));

        SendMessage(new
        {
            type = "catalogLoaded",
            sourceId = opt.Id,
            lists = listDtos,
            initialListKey = initialKey,
            preservedSelection = preferredListKey is not null && string.Equals(initialKey, preferredListKey, StringComparison.OrdinalIgnoreCase),
            appInfo = BuildAppInfo()
        });

        var st = catalog.Stats;
        var cacheNote = timings.FromSessionCache ? " (cached)" : string.Empty;
        SendMessage(new
        {
            type = "status",
            text = $"Loaded {st.TotalLeveledLists} lists ({st.ArmorLeveledLists} armor, {st.WeaponLeveledLists} weapon/ammo, {st.TotalWeapons} weapons, {st.TotalArmors} armors) in {timings.TotalMs / 1000.0:F2}s{cacheNote}.",
            autoHideMs = 4500
        });

        // Return temporary Mutagen/load-time buffers to the OS once the catalog is published.
        _previousCatalog = null;
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private static string[] FormatWeaponCategoryNames(WeaponCategoryFlags flags)
    {
        if (flags == WeaponCategoryFlags.None) return Array.Empty<string>();
        var list = new List<string>(4);
        if ((flags & WeaponCategoryFlags.Sword) != 0) list.Add("sword");
        if ((flags & WeaponCategoryFlags.Axe) != 0) list.Add("axe");
        if ((flags & WeaponCategoryFlags.Mace) != 0) list.Add("mace");
        if ((flags & WeaponCategoryFlags.Dagger) != 0) list.Add("dagger");
        if ((flags & WeaponCategoryFlags.Greatsword) != 0) list.Add("greatsword");
        if ((flags & WeaponCategoryFlags.Battleaxe) != 0) list.Add("battleaxe");
        if ((flags & WeaponCategoryFlags.Warhammer) != 0) list.Add("warhammer");
        if ((flags & WeaponCategoryFlags.Bow) != 0) list.Add("bow");
        if ((flags & WeaponCategoryFlags.Crossbow) != 0) list.Add("crossbow");
        if ((flags & WeaponCategoryFlags.Staff) != 0) list.Add("staff");
        if ((flags & WeaponCategoryFlags.Ammo) != 0) list.Add("ammo");
        if ((flags & WeaponCategoryFlags.Other) != 0) list.Add("other");
        return list.ToArray();
    }

    private async Task LoadSourceAsync(SourceOption opt, bool preserveActiveList = false)
    {
        var preferredListKey = preserveActiveList ? _activeListKey : null;
        var hadPrevious = _activeSource is not null && _catalog is not null;
        _previousSource = _activeSource;
        _previousCatalog = _catalog;
        _previousListKey = _activeListKey;
        _loadCancelledByUser = false;

        CancelActiveListRender();
        if (_activeItemsCts is not null)
        {
            try { _activeItemsCts.Cancel(); } catch { }
            _activeItemsCts.Dispose();
            _activeItemsCts = null;
        }
        _sourceCts?.Cancel();
        _sourceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sourceCts = cts;

        _activeSource = opt;
        _currentAction = $"Loading {opt.Label}";
        PopulateSourceCombo(opt.Id);
        UpdateDelevelBadge(null);
        UpdateTopBarForSourceState(false);

        // Immediately clear stale lists/cards and show the loading overlay BEFORE any background work.
        SendMessage(new
        {
            type = "sourceLoadStart",
            label = opt.Label,
            step = "Checking profile…",
            percent = 5,
            canCancel = hadPrevious
        });

        var swTotal = Stopwatch.StartNew();
        var fingerprint = ComputeSourceFingerprint(opt);

        // Fast session cache hit when switching back to an already-loaded profile with no changes (bypassed on explicit Reload).
        if (!preserveActiveList)
        {
            var hit = _sessionProfileCache.FirstOrDefault(e => e.SourceId == opt.Id && e.Fingerprint == fingerprint);
            if (hit.Catalog is not null)
            {
                swTotal.Stop();
                var cachedTimings = new LoadTimingBreakdown(0, 0, 0, 0, 0, 0, swTotal.Elapsed.TotalMilliseconds, FromSessionCache: true);
                _logger.Info($"Session cache hit for '{opt.Label}' in {cachedTimings.TotalMs:F1} ms.");
                PublishLoadedCatalog(opt, hit.Catalog, preferredListKey, cachedTimings);
                return;
            }
        }

        IProgress<(string Step, int Percent)> progress = new Progress<(string Step, int Percent)>(p =>
        {
            if (!cts.IsCancellationRequested && !_isClosing)
            {
                SendMessage(new { type = "sourceLoadProgress", step = p.Step, percent = p.Percent });
            }
        });

        try
        {
            _textureDecoder.ClearCache();
            var (catalog, timings) = await Task.Run(() =>
            {
                progress.Report(("Reading load order & mod list…", 8));
                var swSrc = Stopwatch.StartNew();
                IGameSource src = opt.Kind == SourceKind.Mo2
                    ? new Mo2Source(opt.FolderPath, opt.ProfileName)
                    : new PlainSkyrimSource(opt.FolderPath);
                var srcMs = swSrc.Elapsed.TotalMilliseconds;

                cts.Token.ThrowIfCancellationRequested();
                if (_testOutDir is null &&
                    DragonbornsLedger.Core.IO.StoragePathGuard.IsInsideProtectedFolder(_db.DataDirectory, src.ProtectedFolders, out var matchedProtected))
                {
                    var fallbackDir = DataDirectoryResolver.GetFallbackAppDataDirectory();
                    SwitchToFallbackDataDirectory(fallbackDir,
                        $"Moved app data to your user AppData folder because the portable folder sits inside protected folder '{matchedProtected}'.");
                }
                _db.EnsureSafeForSource(src.ProtectedFolders);

                var swVfs = Stopwatch.StartNew();
                var vfs = new VirtualFileIndex(src, _logger, progress, cts.Token);
                var vfsMs = swVfs.Elapsed.TotalMilliseconds;

                cts.Token.ThrowIfCancellationRequested();
                var cat = new SkyrimRecordCatalog(vfs, _db.DataDirectory, _logger, progress, cts.Token)
                {
                    UseBodySlideBuild = _useBodySlideBuild
                };

                cts.Token.ThrowIfCancellationRequested();
                progress.Report(("Updating local index…", 95));
                var swDb = Stopwatch.StartNew();
                _db.SaveListIndex(src.SourceId, cat.AllLists);
                var dbMs = swDb.Elapsed.TotalMilliseconds;

                var fullTimings = cat.Timings with
                {
                    SourceInitMs = srcMs,
                    VfsIndexMs = vfsMs,
                    DbSaveMs = dbMs,
                    TotalMs = srcMs + vfsMs + cat.Timings.StringsStageMs + cat.Timings.PluginLoadMs + cat.Timings.ListAnalysisMs + dbMs
                };
                return (cat, fullTimings);
            }, cts.Token);

            if (cts.IsCancellationRequested || _isClosing) return;

            SaveToSessionProfileCache(opt, fingerprint, catalog);
            _logger.Info($"Loaded '{opt.Label}' in {timings.TotalMs:F0} ms (src={timings.SourceInitMs:F0}, vfs={timings.VfsIndexMs:F0}, strings={timings.StringsStageMs:F0}, plugins={timings.PluginLoadMs:F0}, analysis={timings.ListAnalysisMs:F0}, db={timings.DbSaveMs:F0}).");
            PublishLoadedCatalog(opt, catalog, preferredListKey, timings);
        }
        catch (OperationCanceledException)
        {
            if (_loadCancelledByUser && _previousSource is not null && _previousCatalog is not null && !_isClosing)
            {
                _loadCancelledByUser = false;
                var prevTimings = _lastLoadTimings ?? new LoadTimingBreakdown(0, 0, 0, 0, 0, 0, 0, FromSessionCache: true);
                PublishLoadedCatalog(_previousSource, _previousCatalog, _previousListKey, prevTimings);
                SendMessage(new { type = "status", text = $"Cancelled loading {opt.Label}. Returned to {_previousSource.Label}.", autoHideMs = 3500 });
            }
            else if (!_isClosing)
            {
                SendMessage(new { type = "sourceLoadCancelled" });
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Failed to load source '{opt.Label}'.", ex);
            if (_previousSource is not null && _previousCatalog is not null)
            {
                var prevTimings = _lastLoadTimings ?? new LoadTimingBreakdown(0, 0, 0, 0, 0, 0, 0, FromSessionCache: true);
                PublishLoadedCatalog(_previousSource, _previousCatalog, _previousListKey, prevTimings);
            }
            else
            {
                SendMessage(new { type = "sourceLoadCancelled" });
            }
            SendMessage(new { type = "status", text = $"Could not load {opt.Label}: {ex.Message}" });
        }
    }

    private void CancelActiveListRender()
    {
        if (_activeListCts is not null)
        {
            try { _activeListCts.Cancel(); } catch { }
            _activeListCts.Dispose();
            _activeListCts = null;
        }
        if (_activeItemsCts is not null)
        {
            try { _activeItemsCts.Cancel(); } catch { }
            _activeItemsCts.Dispose();
            _activeItemsCts = null;
        }
    }

    private void HandleSelectList(string formKey, int? requestedLevel, string[]? priorityCardIds = null)
    {
        if (_catalog is null) return;
        CancelActiveListRender();

        var detail = _catalog.BuildListDetail(formKey, requestedLevel);
        if (detail is null) return;
        _currentAction = $"Viewing {detail.Summary.EditorId} (level {detail.PlayerLevel})";

        var cts = new CancellationTokenSource();
        _activeListCts = cts;
        _activeListKey = formKey;
        _activeCardsById.Clear();
        _activeCacheKeyByCardId.Clear();

        _userEdits.TryGetValue(detail.Summary.FormKeyString, out var edit);
        var customName = edit?.CustomName ?? string.Empty;
        var customDesc = edit?.CustomDescription ?? string.Empty;
        var isFav = _favorites.Contains(detail.Summary.FormKeyString);

        // Include preview cards for any linked list (full-set previews, weapon/ammo previews, or mixed first-item previews).
        var previewCards = new List<ArmorCardModel>(detail.Cards);
        if (detail.LinkedPreviewCards is { Count: > 0 })
        {
            foreach (var lp in detail.LinkedPreviewCards)
            {
                if (!previewCards.Any(c => c.CardId == lp.CardId))
                {
                    previewCards.Add(lp);
                }
            }
        }
        foreach (var lk in detail.LinkedLists)
        {
            if (lk.SetCardId is not null && !previewCards.Any(c => c.CardId == lk.SetCardId))
            {
                var subDet = _catalog.BuildListDetail(lk.FormKeyString, detail.PlayerLevel);
                var subSet = subDet?.Cards.FirstOrDefault(c => c.CardId == lk.SetCardId);
                if (subSet is not null)
                {
                    previewCards.Add(subSet);
                }
                else
                {
                    var directSubSet = _catalog.BuildListDetail(lk.SetCardId[4..], detail.PlayerLevel)?.Cards.FirstOrDefault(c => c.CardId == lk.SetCardId);
                    if (directSubSet is not null) previewCards.Add(directSubSet);
                }
            }
        }

        // Send initial list metadata immediately so UI updates without waiting for rendering.
        var initialMedia = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in previewCards)
        {
            _activeCardsById[card.CardId] = card;
            initialMedia[card.CardId] = new { status = "waiting", views = new Dictionary<string, string>() };
        }

        SendMessage(new
        {
            type = "listDetail",
            detail = new
            {
                summary = new
                {
                    formKeyString = detail.Summary.FormKeyString,
                    editorId = detail.Summary.EditorId,
                    originPlugin = detail.Summary.OriginPlugin,
                    winningPlugin = detail.Summary.WinningPlugin,
                    changedBy = detail.Summary.ChangedBy,
                    defaultName = detail.Summary.DefaultName,
                    defaultDescription = detail.Summary.DefaultDescription,
                    customName,
                    displayName = customName.Length > 0 ? customName : detail.Summary.DefaultName,
                    displayDescription = customDesc.Length > 0 ? customDesc : detail.Summary.DefaultDescription,
                    isFullSetList = detail.Summary.IsFullSetList,
                    isUseAll = detail.Summary.IsUseAll,
                    isFavorite = isFav,
                    fullSetCount = detail.Summary.FullSetCount
                },
                playerLevel = detail.PlayerLevel,
                levelDifferenceMax = detail.LevelDifferenceMax,
                levelRanges = detail.LevelRanges,
                notAtThisLevel = detail.NotAtThisLevel,
                emptyAtThisLevelMessage = detail.EmptyAtThisLevelMessage,
                hiddenNonArmorNote = detail.HiddenNonArmorNote,
                hiddenNonArmorEntryCount = detail.HiddenNonArmorEntryCount,
                picksMultipleTimesNote = detail.PicksMultipleTimesNote,
                chanceNonePercent = detail.ChanceNonePercent,
                chanceNoneFromGlobal = detail.ChanceNoneFromGlobal,
                calculateFromAllLevels = detail.CalculateFromAllLevels,
                linkedLists = detail.LinkedLists,
                cards = detail.Cards
            },
            media = initialMedia
        });

        // Order missing front-view work: priorityCardIds first (on screen), then the rest.
        // For large lists (>24 cards), render only the first visible batch immediately; IntersectionObserver drives the rest.
        var ordered = OrderByPriority(previewCards, priorityCardIds);
        if (ordered.Count > 24)
        {
            ordered = ordered.Take(12).ToList();
        }
        var catalog = _catalog;
        CancelIdleMemoryRelease();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeListRenderTask = tcs.Task;
        var thread = new Thread(() =>
        {
            try
            {
                RenderListFrontViewsAsync(catalog, formKey, ordered, cts.Token);
            }
            finally
            {
                tcs.TrySetResult();
                ScheduleIdleMemoryRelease();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "LLV-RenderWorker"
        };
        thread.Start();
    }

    private void HandleSetVisibleCards(string listFormKey, string[] visibleCardIds)
    {
        if (_catalog is null || visibleCardIds.Length == 0) return;
        var cardsToDraw = new List<ArmorCardModel>(visibleCardIds.Length);
        foreach (var id in visibleCardIds)
        {
            if (_activeCardsById.TryGetValue(id, out var card))
            {
                cardsToDraw.Add(card);
            }
        }
        if (cardsToDraw.Count == 0) return;

        CancelActiveListRender();
        var cts = new CancellationTokenSource();
        _activeListCts = cts;
        var catalog = _catalog;
        CancelIdleMemoryRelease();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeListRenderTask = tcs.Task;
        var thread = new Thread(() =>
        {
            try
            {
                RenderListFrontViewsAsync(catalog, listFormKey, cardsToDraw, cts.Token);
            }
            finally
            {
                tcs.TrySetResult();
                ScheduleIdleMemoryRelease();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "LLV-VisibleCardsWorker"
        };
        thread.Start();
    }

    private static ArmorRenderRequest BuildRenderRequestForCard(
        SkyrimRecordCatalog catalog,
        ArmorCardModel card,
        RenderGender gender,
        string[] angles)
    {
        if (card.Kind is CardKind.Weapon or CardKind.Ammo)
        {
            var (parts, wCat, isAmmoFb) = catalog.ResolveWeaponCardGeometry(card);
            return new ArmorRenderRequest(
                card.Name,
                RenderMode.Weapon,
                parts,
                BareBodyFallbackParts: null,
                Width: 512,
                Height: 512,
                IsShield: false,
                RequestedViews: angles,
                IsFemale: false,
                WeaponCategory: wCat,
                IsAmmoFallback: isAmmoFb);
        }

        var (armorParts, bareBody, isShield) = catalog.ResolveCardGeometry(card, gender);
        return new ArmorRenderRequest(
            card.Name,
            card.Kind == CardKind.FullSet ? RenderMode.FullSet : RenderMode.SinglePiece,
            armorParts,
            bareBody,
            Width: card.IsJewelry ? 512 : 480,
            Height: card.IsJewelry ? 512 : 640,
            IsShield: isShield,
            RequestedViews: angles,
            IsFemale: gender == RenderGender.Female,
            IsJewelry: card.IsJewelry,
            IsRing: card.IsRing);
    }

    private void CancelIdleMemoryRelease()
    {
        var old = Interlocked.Exchange(ref _idleCleanupCts, null);
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    private void ScheduleIdleMemoryRelease()
    {
        CancelIdleMemoryRelease();
        var cts = new CancellationTokenSource();
        _idleCleanupCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cts.Token);
                if (cts.IsCancellationRequested || _isClosing) return;
                _textureDecoder.ClearCache();
                _renderer.ReleaseScratchBuffers();
                SkeletonPoseLoader.ClearCache();
                _catalog?.ClearVisualCache();
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                _logger.Info("Released temporary texture and mesh memory after 30 seconds idle.");
            }
            catch (OperationCanceledException) { }
        });
    }

    private static List<ArmorCardModel> OrderByPriority(List<ArmorCardModel> cards, string[]? priorityIds)
    {
        if (priorityIds is null || priorityIds.Length == 0) return cards;
        var priSet = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < priorityIds.Length; i++) priSet.TryAdd(priorityIds[i], i);
        return cards
            .OrderBy(c => priSet.TryGetValue(c.CardId, out var idx) ? idx : int.MaxValue)
            .ToList();
    }

    private void RenderListFrontViewsAsync(
        SkyrimRecordCatalog catalog,
        string listFormKey,
        List<ArmorCardModel> cards,
        CancellationToken ct)
    {
        var total = cards.Count;
        var done = 0;
        var protectedKeys = new List<string>(cards.Count);

        // A4: Process strictly CARD-BY-CARD (first visible card first) — NO upfront all-cards Phase 1 hashing loop!
        for (var i = 0; i < cards.Count; i++)
        {
            if (ct.IsCancellationRequested) return;
            var card = cards[i];
            var req = BuildRenderRequestForCard(catalog, card, RenderGender.Male, [RenderViewNames.Front]);

            var cacheKey = RenderCacheKeyBuilder.Compute(req, catalog.Vfs, _renderer.RendererVersion);
            _activeCacheKeyByCardId[card.CardId] = cacheKey;
            protectedKeys.Add(cacheKey);
            _sessionStore.SetProtectedKeys(protectedKeys);

            var cachedFiles = _sessionStore.GetCachedViewFileNames(cacheKey);
            if (cachedFiles.ContainsKey(RenderViewNames.Front))
            {
                done++;
                var urls = cachedFiles.ToDictionary(kv => kv.Key, kv => $"https://{CacheHost}/{kv.Value}");
                SendMessage(new { type = "cardRendered", cardId = card.CardId, status = "ready", fromCache = true, views = urls });
                continue;
            }

            if (!SessionImageStore.HasSufficientFreeDisk(_db.DataDirectory, out var freeGb))
            {
                var msg = $"Less than 1 GB free disk space ({freeGb:F2} GB). Cannot draw pictures.";
                SendMessage(new { type = "status", text = msg });
                SendMessage(new { type = "cardRendered", cardId = card.CardId, status = "failed", reason = msg });
                SendMessage(new { type = "listRenderProgress", active = false, rendered = done, total });
                return;
            }

            SendMessage(new { type = "listRenderProgress", active = true, rendered = done, total });
            SendMessage(new { type = "cardState", cardId = card.CardId, status = "drawing" });

            // A3: Drop decoded textures not needed by this card before decoding new ones!
            var keepTex = CollectTextureCacheKeys(req, catalog.Vfs);
            _textureDecoder.RetainOnly(keepTex);

            RenderViewsForCard(catalog, card, req, cacheKey, ct);
            done++;
            SendMessage(new { type = "listRenderProgress", active = done < total, rendered = done, total });

            // Keep drawing RAM bounded by releasing texture cache between cards; compact LOH only after 30s idle.
            if (GC.GetTotalMemory(false) > 120L * 1024 * 1024 || Process.GetCurrentProcess().WorkingSet64 > 550L * 1024 * 1024)
            {
                _textureDecoder.ClearCache();
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
            }
        }

        // Flush texture cache and large software-raster scratch buffers immediately once the list finishes.
        _textureDecoder.ClearCache();
        _renderer.ReleaseScratchBuffers();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
        SendMessage(new { type = "listRenderProgress", active = false, rendered = done, total });
    }

    private static HashSet<string> CollectTextureCacheKeys(ArmorRenderRequest req, VirtualFileIndex vfs)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddParts(IReadOnlyList<DragonbornsLedger.Core.Assets.ResolvedMeshPart>? parts)
        {
            if (parts is null) return;
            foreach (var p in parts)
            {
                foreach (var sh in p.Shapes)
                {
                    foreach (var asset in sh.ResolvedTextureSlots)
                    {
                        if (asset is not null)
                        {
                            keys.Add($"{vfs.Source.SourceId}:{asset.RelativePath}@{asset.ProviderName}");
                        }
                    }
                }
            }
        }
        AddParts(req.ArmorParts);
        AddParts(req.BareBodyFallbackParts);
        return keys;
    }

    private static (RenderGender Gender, string Angle) ParseViewKey(string viewKey)
    {
        if (viewKey.StartsWith("female_", StringComparison.OrdinalIgnoreCase))
        {
            return (RenderGender.Female, viewKey[7..].ToLowerInvariant());
        }
        return (RenderGender.Male, viewKey.ToLowerInvariant());
    }

    private static string FormatViewKey(RenderGender gender, string angle)
        => gender == RenderGender.Female ? $"female_{angle.ToLowerInvariant()}" : angle.ToLowerInvariant();

    private void HandleRequestViews(string cardId, string[] views, bool forceRetry = false)
    {
        if (_catalog is null || !_activeCardsById.TryGetValue(cardId, out var card)) return;
        var catalog = _catalog;
        var ct = _activeListCts?.Token ?? CancellationToken.None;

        var batches = views
            .Select(ParseViewKey)
            .GroupBy(x => x.Gender)
            .Select(g => (Gender: g.Key, Angles: g.Select(x => x.Angle).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
            .ToArray();

        CancelIdleMemoryRelease();
        var reqThread = new Thread(() =>
        {
            try
            {
                foreach (var (gender, angles) in batches)
                {
                    if (ct.IsCancellationRequested) return;
                    var isFemale = gender == RenderGender.Female && card.Kind is not (CardKind.Weapon or CardKind.Ammo);
                    var req = BuildRenderRequestForCard(catalog, card, isFemale ? RenderGender.Female : RenderGender.Male, angles);
                    if (isFemale && req.ArmorParts.Count == 0)
                    {
                        SendMessage(new
                        {
                            type = "cardRendered",
                            cardId = card.CardId,
                            status = "failed",
                            gender = "female",
                            failedViews = angles.Select(a => FormatViewKey(gender, a)).ToArray(),
                            reason = card.FemaleModelNote ?? "This armor has no female model."
                        });
                        continue;
                    }

                    var cacheKey = RenderCacheKeyBuilder.Compute(req, catalog.Vfs, _renderer.RendererVersion);
                    var existing = _sessionStore.GetCachedViewFileNames(cacheKey);
                    var missing = forceRetry
                        ? angles
                        : angles.Where(a => !existing.ContainsKey(a)).ToArray();

                    if (missing.Length == 0)
                    {
                        var urls = existing.ToDictionary(
                            kv => FormatViewKey(gender, kv.Key),
                            kv => $"https://{CacheHost}/{kv.Value}");
                        SendMessage(new { type = "cardRendered", cardId = card.CardId, status = "ready", fromCache = true, views = urls });
                        continue;
                    }

                    if (!SessionImageStore.HasSufficientFreeDisk(_db.DataDirectory, out var freeGb))
                    {
                        var msg = $"Less than 1 GB free disk space ({freeGb:F2} GB). Cannot draw pictures.";
                        SendMessage(new { type = "cardRendered", cardId = card.CardId, status = "failed", reason = msg });
                        continue;
                    }

                    var drawKeys = missing.Select(a => FormatViewKey(gender, a)).ToArray();
                    SendMessage(new { type = "cardViewState", cardId = card.CardId, views = drawKeys, status = "drawing" });
                    var reqMissing = req with { RequestedViews = missing };
                    RenderViewsForCard(catalog, card, reqMissing, cacheKey, ct, forceRetry);
                }
            }
            finally
            {
                ScheduleIdleMemoryRelease();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "LLV-ViewWorker"
        };
        reqThread.Start();
    }

    private void RenderViewsForCard(
        SkyrimRecordCatalog catalog,
        ArmorCardModel card,
        ArmorRenderRequest req,
        string cacheKey,
        CancellationToken ct,
        bool forceRetry = false)
    {
        var gender = req.IsFemale ? RenderGender.Female : RenderGender.Male;
        try
        {
            if (ct.IsCancellationRequested) return;

            lock (_renderGate)
            {
                if (ct.IsCancellationRequested) return;

                // Re-check right inside lock so no finished view is ever drawn twice in the same session.
                var existing = _sessionStore.GetCachedViewFileNames(cacheKey);
                var wanted = req.RequestedViews ?? [RenderViewNames.Front];
                var missing = forceRetry
                    ? wanted.ToArray()
                    : wanted.Where(v => !existing.ContainsKey(v)).ToArray();

                if (missing.Length == 0)
                {
                    var cachedUrls = existing.ToDictionary(
                        kv => FormatViewKey(gender, kv.Key),
                        kv => $"https://{CacheHost}/{kv.Value}");
                    SendMessage(new { type = "cardRendered", cardId = card.CardId, status = "ready", fromCache = true, views = cachedUrls });
                    return;
                }

                var actualReq = req with { RequestedViews = missing };
                var res = _renderer.Render(actualReq, catalog.Vfs, _logger);
                if (res.Success && res.ViewsJpeg.Count > 0)
                {
                    foreach (var v in res.ViewsJpeg.Keys)
                    {
                        _sessionRenderCounts.AddOrUpdate($"{cacheKey}|{v.ToLowerInvariant()}", 1, (_, n) => n + 1);
                    }
                    _sessionStore.StoreViews(cacheKey, res.ViewsJpeg);
                    var allViews = _sessionStore.GetCachedViewFileNames(cacheKey);
                    var urls = allViews.ToDictionary(
                        kv => FormatViewKey(gender, kv.Key),
                        kv => $"https://{CacheHost}/{kv.Value}");
                    SendMessage(new { type = "cardRendered", cardId = card.CardId, status = "ready", fromCache = false, views = urls });
                    return;
                }

                var reason = res.FailureReason ?? "No visible geometry could be drawn.";
                var isPlaceholder = string.Equals(reason, "No visible weapon model", StringComparison.OrdinalIgnoreCase);
                SendMessage(new
                {
                    type = "cardRendered",
                    cardId = card.CardId,
                    status = isPlaceholder ? "placeholder" : "failed",
                    failedViews = missing.Select(a => FormatViewKey(gender, a)).ToArray(),
                    reason
                });
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Render failed for '{card.Name}'.", ex);
            SendMessage(new
            {
                type = "cardRendered",
                cardId = card.CardId,
                status = "failed",
                failedViews = (req.RequestedViews ?? [RenderViewNames.Front]).Select(a => FormatViewKey(gender, a)).ToArray(),
                reason = ex.Message
            });
        }
    }

    private void HandleBrowseSource()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select a Skyrim Special Edition folder or Mod Organizer 2 instance folder"
        };
        if (dlg.ShowDialog(this) != true) return;
        var folder = dlg.FolderName;

        if (File.Exists(Path.Combine(folder, "ModOrganizer.ini")))
        {
            SavedSourcesStore.AddSavedSourceFolder(_db, SourceKind.Mo2, folder);
            AddMo2Profiles(folder, null, opt =>
            {
                if (_sources.All(x => x.Id != opt.Id)) _sources.Add(opt);
            });
            SendInit();
            var first = _sources.FirstOrDefault(s => s.FolderPath.Equals(folder, StringComparison.OrdinalIgnoreCase));
            if (first is not null) _ = LoadSourceAsync(first);
        }
        else if (File.Exists(Path.Combine(folder, "SkyrimSE.exe")))
        {
            SavedSourcesStore.AddSavedSourceFolder(_db, SourceKind.PlainSkyrim, folder);
            var opt = new SourceOption(
                $"plain:{folder.ToLowerInvariant()}",
                $"Plain Skyrim — {Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar))}",
                SourceKind.PlainSkyrim,
                folder,
                null);
            if (_sources.All(x => x.Id != opt.Id)) _sources.Add(opt);
            SendInit();
            _ = LoadSourceAsync(opt);
        }
        else
        {
            IronMessageDialog.Show(
                this,
                "Unrecognized folder",
                "The selected folder does not contain SkyrimSE.exe or ModOrganizer.ini.\nPlease pick your Skyrim Special Edition game folder or your Mod Organizer 2 instance folder.");
        }
    }

    private void HandleExportEdits()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            FileName = "leveled-list-user-text.json",
            InitialDirectory = ExportFolderHelper.GetExportInitialDirectory(_db)
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFolderHelper.RememberExportDirectory(_db, dlg.FileName);
        File.WriteAllText(dlg.FileName, _db.ExportUserEditsJson());
        SendMessage(new { type = "status", text = "Exported custom text and favorites.", autoHideMs = 3000 });
    }

    private void HandleImportEdits()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            InitialDirectory = ExportFolderHelper.GetExportInitialDirectory(_db)
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFolderHelper.RememberExportDirectory(_db, dlg.FileName);
        var count = _db.ImportUserEditsJson(File.ReadAllText(dlg.FileName));
        _userEdits = _db.LoadAllUserEdits();
        _favorites = _db.LoadAllFavorites();
        if (_activeSource is not null) _ = LoadSourceAsync(_activeSource);
        SendMessage(new { type = "status", text = $"Imported {count} saved entries.", autoHideMs = 4000 });
    }

    private async Task HandleExportReportCsvAsync(string scope)
    {
        if (_catalog is null)
        {
            SendMessage(new { type = "status", text = "Load a game source before saving a report.", autoHideMs = 3500 });
            return;
        }

        IReadOnlyList<LeveledListSummary> targetLists;
        if (string.Equals(scope, "current", StringComparison.OrdinalIgnoreCase))
        {
            var cur = _catalog.AllLists.FirstOrDefault(l => l.FormKeyString == _activeListKey);
            if (cur is null)
            {
                SendMessage(new { type = "status", text = "Open a leveled list first to export it.", autoHideMs = 3500 });
                return;
            }
            targetLists = [cur];
        }
        else
        {
            targetLists = _catalog.AllLists;
        }

        var defaultName = string.Equals(scope, "current", StringComparison.OrdinalIgnoreCase)
            ? $"leveled-list-{targetLists[0].EditorId}.csv"
            : $"all-leveled-lists-{DateTime.Now:yyyyMMdd-HHmm}.csv";

        var dlg = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = defaultName,
            InitialDirectory = ExportFolderHelper.GetExportInitialDirectory(_db)
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFolderHelper.RememberExportDirectory(_db, dlg.FileName);

        _reportExportCts?.Cancel();
        _reportExportCts?.Dispose();
        var cts = new CancellationTokenSource();
        _reportExportCts = cts;
        var outPath = dlg.FileName;
        var editsSnapshot = new Dictionary<string, UserListEdit>(_userEdits, StringComparer.OrdinalIgnoreCase);
        var catalog = _catalog;

        SendMessage(new { type = "reportProgress", active = true, done = 0, total = targetLists.Count });
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
                SendMessage(new { type = "reportProgress", active = true, done = p.Done, total = p.Total }));

            var rows = await Task.Run(() =>
                CsvReportExporter.ExportListsToCsv(outPath, catalog, targetLists, editsSnapshot, progress, cts.Token), cts.Token);

            SendMessage(new { type = "reportProgress", active = false, done = targetLists.Count, total = targetLists.Count });
            SendMessage(new { type = "status", text = $"Saved CSV report ({rows} item rows).", autoHideMs = 4500 });
        }
        catch (OperationCanceledException)
        {
            SendMessage(new { type = "reportProgress", active = false, done = 0, total = 0 });
            SendMessage(new { type = "status", text = "CSV report export cancelled.", autoHideMs = 3500 });
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to export CSV report.", ex);
            SendMessage(new { type = "reportProgress", active = false, done = 0, total = 0 });
            SendMessage(new { type = "status", text = $"Could not export CSV report: {ex.Message}", autoHideMs = 5000 });
        }
    }

    private void HandleOpenBulkJson()
    {
        var path = _bulkText.EnsureEditableJsonFile(_catalog?.AllLists, _catalog?.AllSingleItems);
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            SendMessage(new { type = "status", text = "Opened editable JSON file. Click Reload in Settings after saving edits.", autoHideMs = 4500 });
        }
        catch (Exception ex)
        {
            SendMessage(new { type = "status", text = $"Could not open JSON file: {ex.Message}", autoHideMs = 4500 });
        }
    }

    private void HandleReloadBulkJson()
    {
        if (_catalog is null) return;
        try
        {
            var res = _bulkText.ReloadEditableJson(_catalog.AllLists, _catalog.AllSingleItems);
            _userEdits = _db.LoadAllUserEdits();
            SendEditsReloaded();
            SendMessage(new { type = "status", text = $"Reloaded JSON ({res.ChangedCount} changed, backup saved).", autoHideMs = 4500 });
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to reload editable JSON.", ex);
            SendMessage(new { type = "status", text = $"Could not reload JSON: {ex.Message}", autoHideMs = 5000 });
        }
    }

    private void HandleExportBulkCsv()
    {
        if (_catalog is null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = "leveled-list-aliases-and-descriptions.csv",
            InitialDirectory = ExportFolderHelper.GetExportInitialDirectory(_db)
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFolderHelper.RememberExportDirectory(_db, dlg.FileName);
        _bulkText.ExportCsv(dlg.FileName, _catalog.AllLists, _catalog.AllSingleItems);
        SendMessage(new { type = "status", text = $"Exported {_catalog.AllLists.Count} lists and {_catalog.AllSingleItems.Count} items to UTF-8 CSV (Excel compatible).", autoHideMs = 4500 });
    }

    private void HandlePreviewBulkCsvImport()
    {
        if (_catalog is null) return;
        var dlg = new OpenFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            InitialDirectory = ExportFolderHelper.GetExportInitialDirectory(_db)
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFolderHelper.RememberExportDirectory(_db, dlg.FileName);
        var content = File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8);
        _pendingCsvPreview = _bulkText.PreviewCsvImport(content, _catalog.AllLists, _catalog.AllSingleItems);
        SendMessage(new
        {
            type = "csvImportPreview",
            preview = new
            {
                totalRows = _pendingCsvPreview.TotalRows,
                changedRows = _pendingCsvPreview.ChangedRows,
                unchangedRows = _pendingCsvPreview.UnchangedRows,
                unknownRows = _pendingCsvPreview.UnknownRows,
                brokenRows = _pendingCsvPreview.BrokenRows,
                sampleIssues = _pendingCsvPreview.SampleIssues
            }
        });
    }

    private void HandleApplyBulkCsvImport()
    {
        if (_pendingCsvPreview is null) return;
        var preview = _pendingCsvPreview;
        _pendingCsvPreview = null;
        _bulkText.ApplyCsvImport(preview);
        _userEdits = _db.LoadAllUserEdits();
        SendEditsReloaded();
        SendMessage(new { type = "status", text = $"Imported {preview.ChangedRows} updated rows (backup saved).", autoHideMs = 4500 });
    }

    private void SendEditsReloaded()
    {
        var dto = _userEdits.ToDictionary(
            kv => kv.Key,
            kv => new { customName = kv.Value.CustomName, customDescription = kv.Value.CustomDescription },
            StringComparer.OrdinalIgnoreCase);
        SendMessage(new { type = "editsReloaded", edits = dto });
    }

    private void HandleSaveReport()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Text report (*.txt)|*.txt",
            FileName = $"dragonborns-ledger-report-{DateTime.Now:yyyyMMdd-HHmm}.txt",
            InitialDirectory = ExportFolderHelper.GetExportInitialDirectory(_db)
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFolderHelper.RememberExportDirectory(_db, dlg.FileName);

        var settings = new Dictionary<string, string>
        {
            ["Renderer"] = _renderer.RendererName,
            ["Source"] = _activeSource?.Label ?? "None",
            ["DataDir"] = _db.DataDirectory
        };
        File.WriteAllText(dlg.FileName, _logger.BuildAnonymizedReport(AppVersion, settings));
        SendMessage(new { type = "status", text = "Saved anonymized diagnostic report.", autoHideMs = 3500 });
    }

    private void SendSingleItemsCatalog()
    {
        if (_catalog is null) return;
        // Send compact list-row fields only; full stats/enchantments are fetched on demand via selectSingleItem.
        var items = _catalog.AllSingleItems.Select(it =>
        {
            _userEdits.TryGetValue(it.FormKeyString, out var edit);
            var cn = edit?.CustomName ?? string.Empty;
            var cd = edit?.CustomDescription ?? string.Empty;
            return new
            {
                k = it.FormKeyString,
                e = it.EditorId,
                n = it.DefaultName,
                p = it.WinningPlugin,
                c = it.Category.ToString(),
                l = it.CategoryLabel,
                w = it.IsWeapon ? 1 : 0,
                a = it.IsAmmo ? 1 : 0,
                en = it.HasEnchantment ? 1 : 0,
                f = _favorites.Contains(it.FormKeyString) ? 1 : 0,
                lc = it.ContainingListCount,
                cn = cn.Length > 0 ? cn : null,
                cd = cd.Length > 0 ? cd : null
            };
        }).ToArray();

        var plugins = _catalog.AllSingleItems
            .Select(i => i.WinningPlugin)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        SendMessage(new { type = "singleItemsLoaded", items, plugins });
    }

    private void HandleSelectSingleItem(string formKeyString)
    {
        if (_catalog is null) return;
        var item = _catalog.GetSingleItem(formKeyString);
        if (item is null) return;
        var lists = _catalog.GetContainingLists(formKeyString);
        _userEdits.TryGetValue(item.FormKeyString, out var edit);
        SendMessage(new
        {
            type = "singleItemDetail",
            item = new
            {
                formKeyString = item.FormKeyString,
                editorId = item.EditorId,
                defaultName = item.DefaultName,
                customName = edit?.CustomName ?? string.Empty,
                customDescription = edit?.CustomDescription ?? string.Empty,
                displayName = !string.IsNullOrEmpty(edit?.CustomName) ? edit!.CustomName : item.DefaultName,
                displayDescription = edit?.CustomDescription ?? string.Empty,
                winningPlugin = item.WinningPlugin,
                category = item.Category.ToString(),
                categoryLabel = item.CategoryLabel,
                isWeapon = item.IsWeapon,
                isAmmo = item.IsAmmo,
                isJewelry = item.IsJewelry,
                isRing = item.IsRing,
                hasEnchantment = item.HasEnchantment,
                hasFemaleModel = item.HasFemaleModel,
                armorRating = item.ArmorRating,
                damage = item.Damage,
                speed = item.Speed,
                reach = item.Reach,
                stagger = item.Stagger,
                criticalDamage = item.CriticalDamage,
                weight = item.Weight,
                value = item.Value,
                handedness = item.Handedness,
                slotSummary = item.SlotSummary,
                enchantmentName = item.EnchantmentName,
                enchantmentCharge = item.EnchantmentCharge,
                enchantmentEffects = item.EnchantmentEffects,
                isFavorite = _favorites.Contains(item.FormKeyString)
            },
            containingLists = lists
        });
    }

    private void HandleSetVisibleItems(string[] itemKeys)
    {
        if (_catalog is null || itemKeys.Length == 0) return;
        if (_activeItemsCts is not null)
        {
            try { _activeItemsCts.Cancel(); } catch { }
            _activeItemsCts.Dispose();
        }
        var cts = new CancellationTokenSource();
        _activeItemsCts = cts;
        var catalog = _catalog;
        CancelIdleMemoryRelease();
        var thread = new Thread(() =>
        {
            try
            {
                var rendered = 0;
                foreach (var key in itemKeys)
                {
                    if (cts.IsCancellationRequested) return;
                    RenderSingleItemInternal(catalog, key, RenderGender.Male, [RenderViewNames.Front], forceRetry: false, cts.Token);
                    rendered++;
                    if (rendered % 4 == 0)
                    {
                        _textureDecoder.ClearCache();
                    }
                }
                _textureDecoder.ClearCache();
                _renderer.ReleaseScratchBuffers();
                if (GC.GetTotalMemory(false) > 160L * 1024 * 1024)
                {
                    GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
                }
            }
            finally
            {
                ScheduleIdleMemoryRelease();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "LLV-VisibleItemsWorker"
        };
        thread.Start();
    }

    private void HandleRequestSingleItemViews(string itemKey, string[] views, bool forceRetry)
    {
        if (_catalog is null) return;
        var catalog = _catalog;
        var ct = _activeItemsCts?.Token ?? CancellationToken.None;
        var batches = views.Select(ParseViewKey)
            .GroupBy(x => x.Gender)
            .Select(g => (Gender: g.Key, Angles: g.Select(x => x.Angle).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
            .ToArray();

        CancelIdleMemoryRelease();
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var (gender, angles) in batches)
                {
                    if (ct.IsCancellationRequested) return;
                    RenderSingleItemInternal(catalog, itemKey, gender, angles, forceRetry, ct);
                }
            }
            finally
            {
                ScheduleIdleMemoryRelease();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "LLV-ItemViewWorker"
        };
        thread.Start();
    }

    private void RenderSingleItemInternal(
        SkyrimRecordCatalog catalog,
        string itemKey,
        RenderGender gender,
        string[] angles,
        bool forceRetry,
        CancellationToken ct)
    {
        var item = catalog.GetSingleItem(itemKey);
        if (item is null) return;

        var effectiveGender = item.IsWeapon || item.IsAmmo || item.IsJewelry ? RenderGender.Male : gender;
        var (parts, isWeap, isShield, isJewelry, isRing, wCat, isAmmoFb, _) =
            catalog.ResolveSingleItemGeometry(itemKey, effectiveGender);

        var mode = isWeap ? RenderMode.Weapon : RenderMode.SinglePiece;
        var req = new ArmorRenderRequest(
            item.DefaultName,
            mode,
            parts,
            BareBodyFallbackParts: null,
            Width: 512,
            Height: 512,
            IsShield: isShield,
            RequestedViews: angles,
            IsFemale: effectiveGender == RenderGender.Female,
            WeaponCategory: wCat,
            IsAmmoFallback: isAmmoFb,
            IsJewelry: isJewelry,
            IsRing: isRing);

        var cacheKey = RenderCacheKeyBuilder.Compute(req, catalog.Vfs, _renderer.RendererVersion);
        var existing = _sessionStore.GetCachedViewFileNames(cacheKey);
        var missing = forceRetry ? angles : angles.Where(a => !existing.ContainsKey(a)).ToArray();
        if (missing.Length == 0)
        {
            var cachedUrls = existing.ToDictionary(kv => FormatViewKey(effectiveGender, kv.Key), kv => $"https://{CacheHost}/{kv.Value}");
            SendMessage(new { type = "itemRendered", itemKey, status = "ready", fromCache = true, views = cachedUrls });
            return;
        }

        if (parts.Count == 0)
        {
            SendMessage(new
            {
                type = "itemRendered",
                itemKey,
                status = isWeap ? "placeholder" : "failed",
                failedViews = missing.Select(a => FormatViewKey(effectiveGender, a)).ToArray(),
                reason = isWeap ? "No visible weapon model" : "No 3D model found for this item."
            });
            return;
        }

        if (!SessionImageStore.HasSufficientFreeDisk(_db.DataDirectory, out var freeGb))
        {
            SendMessage(new { type = "itemRendered", itemKey, status = "failed", reason = $"Less than 1 GB free disk space ({freeGb:F2} GB)." });
            return;
        }

        SendMessage(new { type = "itemViewState", itemKey, views = missing.Select(a => FormatViewKey(effectiveGender, a)).ToArray(), status = "drawing" });
        try
        {
            lock (_renderGate)
            {
                if (ct.IsCancellationRequested) return;
                _textureDecoder.RetainOnly(CollectTextureCacheKeys(req, catalog.Vfs));
                var actualReq = req with { RequestedViews = missing };
                var res = _renderer.Render(actualReq, catalog.Vfs, _logger);
                if (res.Success && res.ViewsJpeg.Count > 0)
                {
                    _sessionStore.StoreViews(cacheKey, res.ViewsJpeg);
                    var allViews = _sessionStore.GetCachedViewFileNames(cacheKey);
                    var urls = allViews.ToDictionary(kv => FormatViewKey(effectiveGender, kv.Key), kv => $"https://{CacheHost}/{kv.Value}");
                    SendMessage(new { type = "itemRendered", itemKey, status = "ready", fromCache = false, views = urls });
                    return;
                }

                var reason = res.FailureReason ?? "No visible geometry could be drawn.";
                var isPlaceholder = string.Equals(reason, "No visible weapon model", StringComparison.OrdinalIgnoreCase);
                SendMessage(new
                {
                    type = "itemRendered",
                    itemKey,
                    status = isPlaceholder ? "placeholder" : "failed",
                    failedViews = missing.Select(a => FormatViewKey(effectiveGender, a)).ToArray(),
                    reason
                });
            }
        }
        catch (Exception ex)
        {
            SendMessage(new
            {
                type = "itemRendered",
                itemKey,
                status = "failed",
                failedViews = missing.Select(a => FormatViewKey(effectiveGender, a)).ToArray(),
                reason = ex.Message
            });
        }
    }

    private void HandleExportItemsCsv(string[]? itemKeys)
    {
        if (_catalog is null) return;
        IReadOnlyList<SingleItemSummary> targets;
        if (itemKeys is { Length: > 0 })
        {
            var set = new HashSet<string>(itemKeys, StringComparer.OrdinalIgnoreCase);
            targets = _catalog.AllSingleItems.Where(i => set.Contains(i.FormKeyString)).ToArray();
        }
        else
        {
            targets = _catalog.AllSingleItems;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"items-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            InitialDirectory = ExportFolderHelper.GetExportInitialDirectory(_db)
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFolderHelper.RememberExportDirectory(_db, dlg.FileName);
        var count = CsvReportExporter.ExportSingleItemsToCsv(dlg.FileName, targets, _userEdits);
        SendMessage(new { type = "status", text = $"Exported {count} items to UTF-8 CSV.", autoHideMs = 4500 });
    }

    private void SwitchToFallbackDataDirectory(string fallbackDir, string reason)
    {
        LegacyDataMigrator.MigrateToPortableIfNeeded(fallbackDir);
        var oldSession = _sessionStore;
        var newDb = new AppDatabase(fallbackDir);
        var newBulk = new BulkUserTextService(newDb);
        var newSession = new SessionImageStore(fallbackDir);
        _db = newDb;
        _bulkText = newBulk;
        _sessionStore = newSession;
        _dataDirIsPortable = false;
        _logger.AttachLogFile(_db.LogFilePath);
        _logger.Warn(reason);
        _userEdits = _db.LoadAllUserEdits();
        _favorites = _db.LoadAllFavorites();
        try { oldSession.Dispose(); } catch { }

        Dispatcher.Invoke(() =>
        {
            try
            {
                WebView.CoreWebView2?.SetVirtualHostNameToFolderMapping(
                    CacheHost, _sessionStore.SessionDirectory, CoreWebView2HostResourceAccessKind.Allow);
            }
            catch { }
            if (!_fallbackNoticeShown)
            {
                _fallbackNoticeShown = true;
                SendMessage(new { type = "status", text = reason, autoHideMs = 9000 });
            }
            SendMessage(new { type = "appInfo", appInfo = BuildAppInfo() });
        });
    }

    private object BuildAppInfo()
    {
        SessionImageStore.HasSufficientFreeDisk(_db.DataDirectory, out var freeGb);
        var st = _catalog?.Stats;
        var disk = _db.GetStorageBreakdown(_sessionStore);
        return new
        {
            version = AppVersion,
            renderer = _renderer.RendererName,
            sourceName = _activeSource?.Label ?? "None",
            dataDir = AppLogger.AnonymizeText(_db.DataDirectory),
            dataDirDisplay = _db.DataDirectory,
            dataDirIsPortable = _dataDirIsPortable,
            logFilePath = _db.LogFilePath ?? string.Empty,
            troubleshootingLogEnabled = _troubleshootingLogEnabled,
            usageWarningsEnabled = _usageWarningsEnabled,
            useBodySlideBuild = _useBodySlideBuild,
            armorLists = st?.ArmorLeveledLists,
            weaponLists = st?.WeaponLeveledLists,
            totalLists = st is not null ? _catalog?.AllLists.Count : null,
            totalSingleItems = _catalog?.AllSingleItems.Count,
            baseGameArmorLists = st?.BaseGameArmorLeveledLists,
            skippedPlugins = st?.SkippedPlugins,
            memoryMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024),
            freeDiskGb = $"{freeGb:F1}",
            sessionImagesMb = $"{disk.SessionImagesBytes / (1024.0 * 1024.0):F2}",
            listIndexMb = $"{disk.ListIndexDbBytes / (1024.0 * 1024.0):F2}",
            logFileKb = $"{disk.LogFileBytes / 1024.0:F1}",
            userDataKb = $"{disk.UserDataBytes / 1024.0:F1}",
            totalStorageMb = $"{disk.TotalBytes / (1024.0 * 1024.0):F2}"
        };
    }

    private async Task SetWindowSizeAsync(double w, double h)
    {
        Width = w;
        Height = h;
        UpdateLayout();
        await WaitLayoutAsync();
        await Task.Delay(250);
    }

    private async Task WaitForRenderSettledAsync(int maxMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxMs && !_isClosing)
        {
            if (_activeListRenderTask is { IsCompleted: true } && sw.ElapsedMilliseconds > 600) break;
            await Task.Delay(120);
        }
        await Task.Delay(400);
    }

    private async Task RunAutomatedModeAsync()
    {
        var outDir = _testOutDir!;
        Directory.CreateDirectory(outDir);
        var lines = new List<string>();
        try
        {
            var mo2Opt = _sources.FirstOrDefault(s => s.Kind == SourceKind.Mo2 && string.Equals(s.ProfileName, "Default", StringComparison.OrdinalIgnoreCase))
                ?? _sources.FirstOrDefault(s => s.Kind == SourceKind.Mo2)
                ?? _sources.FirstOrDefault();

            if (_testMode == "smokelaunch")
            {
                await WaitLayoutAsync();
                await Task.Delay(500);
                var title = await EvalJsAsync("document.title");
                var loadedFonts = await EvalJsAsync("document.fonts ? Array.from(document.fonts).filter(f => f.status === 'loaded').length : 0");
                var filterButtons = await EvalJsAsync("document.querySelectorAll('#filterBar .filter-chip').length");
                lines.Add($"LAUNCH_OK=true");
                lines.Add($"title={title}");
                lines.Add($"loadedFonts={loadedFonts}");
                lines.Add($"filterButtons={filterButtons}");
                lines.Add($"embeddedResources={EmbeddedResources.Count}");
                await CaptureFullWindowPngAsync(Path.Combine(outDir, "launch-check.png"));
                File.WriteAllLines(Path.Combine(outDir, "launch-ok.txt"), lines);
                Close();
                return;
            }

            if (_testMode == "verifyleftovers")
            {
                lines.Add($"cleanedDeadSessions={_sessionStore.CleanedDeadSessionsCount}");
                var siblings = Directory.Exists(_sessionStore.RootDirectory)
                    ? Directory.GetDirectories(_sessionStore.RootDirectory).Length
                    : 0;
                lines.Add($"sessionDirsCountWithSelf={siblings}");
                File.WriteAllLines(Path.Combine(outDir, "verify-leftovers.txt"), lines);
                Close();
                return;
            }

            if (mo2Opt is null)
            {
                lines.Add("ERROR: No MO2 source found.");
                File.WriteAllLines(Path.Combine(outDir, "auto-error.txt"), lines);
                Close();
                return;
            }

            if (_testMode != "smokepartc")
            {
                await LoadSourceAsync(mo2Opt);
                await Task.Delay(500);
            }

            if (_testMode == "weaponsstep3")
            {
                // Memory point 1: right after catalog load
                var memLoad = MeasureProcessTree();
                lines.Add($"memAfterLoadMb={memLoad.TotalMb} (host={memLoad.HostMb}, web={memLoad.WebMb})");

                // 1) Pick a weapon list, DLC2DeathItemMiraak (mixed UseAll), and a big list with >= 100 direct cards
                var weapList = _catalog!.AllLists.FirstOrDefault(l => l.HasWeapon && !l.HasArmor && l.DirectAndNestedWeaponCount >= 4 && l.DirectAndNestedWeaponCount <= 20)
                    ?? _catalog.AllLists.FirstOrDefault(l => l.HasWeapon);
                var mixedList = _catalog.FindListByEditorId("DLC2DeathItemMiraak")
                    ?? _catalog.AllLists.FirstOrDefault(l => l.HasArmor && l.HasWeapon && l.FullSetCount >= 1)
                    ?? _catalog.AllLists.FirstOrDefault(l => l.HasArmor && l.HasWeapon);

                LeveledListSummary? bigList = null;
                var bestDirectCards = 0;
                foreach (var cand in _catalog.AllLists
                    .Where(l => l.HasWeapon || l.HasArmor)
                    .Select(l => (Summary: l, EntryCount: FormKey.TryFactory(l.FormKeyString, out var fk) && _catalog.TryGetRawLvli(fk, out var r) ? r.Entries.Count : 0))
                    .Where(x => x.EntryCount >= 40)
                    .OrderByDescending(x => x.EntryCount)
                    .Take(30))
                {
                    var d = _catalog.BuildListDetail(cand.Summary.FormKeyString);
                    if (d is null) continue;
                    if (d.Cards.Count > bestDirectCards)
                    {
                        bestDirectCards = d.Cards.Count;
                        bigList = cand.Summary;
                    }
                }

                lines.Add($"totalAllLists={_catalog.AllLists.Count}");
                lines.Add($"armorLists={_catalog.Stats.ArmorLeveledLists}");
                lines.Add($"weaponLists={_catalog.Stats.WeaponLeveledLists}");
                lines.Add($"singleItems={_catalog.AllSingleItems.Count}");
                lines.Add($"weaponList={weapList?.EditorId} ({weapList?.DirectAndNestedWeaponCount} weapons)");
                lines.Add($"mixedList={mixedList?.EditorId} (armor={mixedList?.DirectAndNestedArmorCount}, weap={mixedList?.DirectAndNestedWeaponCount})");
                lines.Add($"bigList={bigList?.EditorId} (directCards={bestDirectCards}, weap={bigList?.DirectAndNestedWeaponCount}, armor={bigList?.DirectAndNestedArmorCount})");

                // 2) Capture weapon list at 1920x1080 and 1280x720 + live test weapon Back view
                if (weapList is not null)
                {
                    await SetWindowSizeAsync(1920, 1080);
                    await EvalJsAsync($"window.__llvDebug.setDomain('weapons'); window.__llvDebug.openList({JsonSerializer.Serialize(weapList.FormKeyString)})");
                    await WaitForRenderSettledAsync(15000);
                    await EvalJsAsync("window.__llvDebug.selectFirstItem()");
                    await Task.Delay(500);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-weapons-1920x1080.png"));

                    // Live test: click Back view button on the selected weapon and wait until rendered
                    await EvalJsAsync("window.__llvDebug.clickDetailBackView()");
                    var swBack = Stopwatch.StartNew();
                    string backJson = "{}";
                    while (swBack.ElapsedMilliseconds < 15000)
                    {
                        await Task.Delay(300);
                        backJson = await EvalJsRawAsync("JSON.stringify(window.__llvDebug.getWeaponViewState())");
                        if (backJson.Contains("\"backUrl\":\"https://", StringComparison.OrdinalIgnoreCase) &&
                            backJson.Contains("\"imgComplete\":true", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                    lines.Add($"liveWeaponBackView={backJson}");

                    await SetWindowSizeAsync(1280, 720);
                    await Task.Delay(400);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-weapons-1280x720.png"));
                }

                // 3) Capture mixed list (DLC2DeathItemMiraak) at 1920x1080 and 1280x720
                if (mixedList is not null)
                {
                    await SetWindowSizeAsync(1920, 1080);
                    await EvalJsAsync($"window.__llvDebug.setDomain('all'); window.__llvDebug.openList({JsonSerializer.Serialize(mixedList.FormKeyString)})");
                    await WaitForRenderSettledAsync(18000);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-mixed-1920x1080.png"));

                    await SetWindowSizeAsync(1280, 720);
                    await Task.Delay(400);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-mixed-1280x720.png"));
                }

                // 4) Big-list visible-only proof + screenshot
                if (bigList is not null)
                {
                    await SetWindowSizeAsync(1920, 1080);
                    var beforeFiles = _sessionStore.FileCount;
                    var swBig = Stopwatch.StartNew();
                    await EvalJsAsync($"window.__llvDebug.setDomain('all'); window.__llvDebug.openList({JsonSerializer.Serialize(bigList.FormKeyString)})");
                    await WaitForRenderSettledAsync(20000);
                    await Task.Delay(600);
                    var openFiles = _sessionStore.FileCount;
                    var openStatsJson = await EvalJsRawAsync("JSON.stringify(window.__llvDebug.getBigListStats())");
                    lines.Add($"bigListOnOpenFilesDelta={openFiles - beforeFiles} (elapsedMs={swBig.ElapsedMilliseconds}) stats={openStatsJson}");
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-biglist-1920x1080.png"));

                    // Also capture enlarged view of a jewelry ring card to confirm no cropping in modal
                    await EvalJsAsync("window.__llvDebug.selectItemByName('Signet Ring'); window.__llvDebug.openEnlarged();");
                    await Task.Delay(500);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-jewelry-enlarged-1920x1080.png"));
                    await EvalJsAsync("window.__llvDebug.closeModals(); window.__llvDebug.closeDetails();");
                    await Task.Delay(250);

                    // Scroll down and verify additional visible cards render
                    await EvalJsAsync("window.__llvDebug.scrollGridTo(1400)");
                    await Task.Delay(400);
                    await WaitForRenderSettledAsync(20000);
                    await Task.Delay(600);
                    var afterScrollFiles = _sessionStore.FileCount;
                    var scrollStatsJson = await EvalJsRawAsync("JSON.stringify(window.__llvDebug.getBigListStats())");
                    lines.Add($"bigListAfterScrollFilesDelta={afterScrollFiles - openFiles} totalBigListFiles={afterScrollFiles - beforeFiles} stats={scrollStatsJson}");
                }

                // 5) Memory point 2: open Items view (All) and wait for initial visible batch
                await SetWindowSizeAsync(1920, 1080);
                await EvalJsAsync("window.__llvDebug.openItemsView('All')");
                await Task.Delay(3500);
                var memItems = MeasureProcessTree();
                lines.Add($"memAfterOpenItemsMb={memItems.TotalMb} (host={memItems.HostMb}, web={memItems.WebMb})");

                // 6) Memory point 3: browse through ~200 items (row height 62px -> ~12,400px)
                for (var step = 1; step <= 10; step++)
                {
                    await EvalJsAsync($"window.__llvDebug.scrollItemsTo({step * 1240})");
                    await Task.Delay(900);
                }
                await Task.Delay(1500);
                var memBrowse200 = MeasureProcessTree();
                lines.Add($"memAfterBrowse200Mb={memBrowse200.TotalMb} (host={memBrowse200.HostMb}, web={memBrowse200.WebMb})");

                // 7) Live UI tests on a single item in isolated _test-appdata
                await EvalJsAsync("window.__llvDebug.scrollItemsTo(0)");
                await Task.Delay(600);
                var testItemKey = JsonSerializer.Deserialize<string>(await EvalJsRawAsync("JSON.stringify(window.__llvDebug.selectSingleItemWithLists())")) ?? string.Empty;
                await Task.Delay(1500);
                lines.Add($"liveTestSingleItemKey={testItemKey}");

                if (!string.IsNullOrEmpty(testItemKey))
                {
                    var testItemObj = _catalog.GetSingleItem(testItemKey)!;
                    // 7a) UI alias + description edit
                    await EvalJsAsync("window.__llvDebug.editCurrentSingleItem('Live UI Alias Test', 'Saved via UI.')");
                    await Task.Delay(500);
                    var uiEditState = await EvalJsRawAsync("JSON.stringify(window.__llvDebug.getSingleItemDomState())");
                    lines.Add($"liveSingleItemUiEdit={uiEditState}");

                    // 7b) CSV import on that single item
                    var testFormId = testItemKey.Split(':')[0];
                    var csvLine = string.Join("\r\n", [
                        "plugin,FormID,editor ID,original name,alias,description",
                        $"{testItemObj.WinningPlugin},{testFormId},{testItemObj.EditorId},{testItemObj.DefaultName},Live CSV Alias Test,Imported via CSV."
                    ]);
                    var csvPreview = _bulkText.PreviewCsvImport(csvLine, _catalog.AllLists, _catalog.AllSingleItems);
                    _bulkText.ApplyCsvImport(csvPreview);
                    _userEdits = _db.LoadAllUserEdits();
                    SendEditsReloaded();
                    await Task.Delay(500);
                    var csvEditState = await EvalJsRawAsync("JSON.stringify(window.__llvDebug.getSingleItemDomState())");
                    lines.Add($"liveSingleItemCsvImport=changed:{csvPreview.ChangedRows},unknown:{csvPreview.UnknownRows} state={csvEditState}");

                    // 7c) JSON bulk reload on that single item
                    var jsonPath = _bulkText.EnsureEditableJsonFile([_catalog.AllLists[0]], [testItemObj]);
                    var updatedJson = File.ReadAllText(jsonPath, System.Text.Encoding.UTF8)
                        .Replace("Live CSV Alias Test", "Live JSON Alias Test")
                        .Replace("Imported via CSV.", "Reloaded via JSON.");
                    File.WriteAllText(jsonPath, updatedJson, System.Text.Encoding.UTF8);
                    HandleReloadBulkJson();
                    await Task.Delay(500);
                    var jsonEditState = await EvalJsRawAsync("JSON.stringify(window.__llvDebug.getSingleItemDomState())");
                    lines.Add($"liveSingleItemJsonReload={jsonEditState}");

                    // 7d) Click "Found in leveled lists" jump button and verify target list opened
                    var jumpExpected = JsonSerializer.Deserialize<string>(await EvalJsRawAsync("JSON.stringify(window.__llvDebug.clickFirstContainingList())")) ?? string.Empty;
                    await Task.Delay(1200);
                    var jumpAfter = await EvalJsRawAsync("JSON.stringify(window.__llvDebug.getSingleItemDomState())");
                    lines.Add($"liveContainingListJump=expected:{jumpExpected} after={jumpAfter}");
                }

                // 8) Capture Items view with Ring filter + first ring selected
                await SetWindowSizeAsync(1920, 1080);
                await EvalJsAsync("window.__llvDebug.openItemsView('Ring')");
                await Task.Delay(3500);
                await EvalJsAsync("window.__llvDebug.selectFirstSingleItem()");
                await Task.Delay(1200);
                await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-items-jewelry-1920x1080.png"));

                await SetWindowSizeAsync(1280, 720);
                await Task.Delay(400);
                await CaptureFullWindowPngAsync(Path.Combine(outDir, "step3-items-jewelry-1280x720.png"));

                File.WriteAllLines(Path.Combine(outDir, "step3-summary.txt"), lines);
                Close();
                return;
            }

            if (_testMode == "killseed")
            {
                var edid = _testArgs.ElementAtOrDefault(0);
                var sum = edid is not null ? _catalog!.FindListByEditorId(edid) : _catalog!.ArmorLists.FirstOrDefault(l => l.FullSetCount >= 2);
                if (sum is not null)
                {
                    HandleSelectList(sum.FormKeyString, 30);
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 20000 && _sessionStore.FileCount == 0)
                    {
                        await Task.Delay(100);
                    }
                    lines.Add($"seededSessionDir={_sessionStore.SessionDirectory}");
                    lines.Add($"seededFiles={_sessionStore.FileCount}");
                    File.WriteAllLines(Path.Combine(outDir, "kill-seed.txt"), lines);
                }
                Environment.Exit(9);
                return;
            }

            if (_testMode == "ondemand")
            {
                var targetEdid = _testArgs.ElementAtOrDefault(0) ?? string.Empty;
                var otherEdid = _testArgs.ElementAtOrDefault(1) ?? string.Empty;
                var target = _catalog!.FindListByEditorId(targetEdid) ?? _catalog.ArmorLists.First(l => l.FullSetCount >= 2);
                var other = _catalog.FindListByEditorId(otherEdid) ?? _catalog.ArmorLists.First(l => l.FormKeyString != target.FormKeyString);

                // 1) Measure time to FIRST picture and FULL list on target list
                var sw = Stopwatch.StartNew();
                double? firstPicMs = null;
                await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(target.FormKeyString)})");
                while (sw.ElapsedMilliseconds < 60000 && !_isClosing)
                {
                    if (firstPicMs is null && _sessionStore.FileCount >= 1)
                    {
                        firstPicMs = sw.Elapsed.TotalMilliseconds;
                    }
                    if (_activeListRenderTask is { IsCompleted: true }) break;
                    await Task.Delay(50);
                }
                var fullListMs = sw.Elapsed.TotalMilliseconds;
                var filesAfterFull = _sessionStore.FileCount;
                var maxRenderCountRun1 = _sessionRenderCounts.Count > 0 ? _sessionRenderCounts.Values.Max() : 0;

                // 2) Switch away mid-render test on a second pass: clear session store, open target, switch after 150ms
                _sessionStore.ClearSessionImages();
                _sessionRenderCounts.Clear();
                await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(target.FormKeyString)})");
                await Task.Delay(350);
                var countBeforeSwitch = _sessionStore.FileCount;
                await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(other.FormKeyString)})");
                await WaitForActiveRenderDoneAsync(30000);
                await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(target.FormKeyString)})");
                await WaitForActiveRenderDoneAsync(60000);
                var maxRenderCountAfterReturn = _sessionRenderCounts.Count > 0 ? _sessionRenderCounts.Values.Max() : 0;
                var duplicatedViews = _sessionRenderCounts.Count(kv => kv.Value > 1);

                // Report DB sizes
                var disk = _db.GetStorageBreakdown(_sessionStore);
                lines.Add($"target={target.EditorId} ({target.FormKeyString})");
                lines.Add($"firstPictureMs={firstPicMs:F0}");
                lines.Add($"fullListMs={fullListMs:F0}");
                lines.Add($"filesAfterFull={filesAfterFull}");
                lines.Add($"sessionImagesMb={disk.SessionImagesBytes / (1024.0 * 1024.0):F2}");
                lines.Add($"listIndexDbBytes={disk.ListIndexDbBytes}");
                lines.Add($"listIndexDbMb={disk.ListIndexDbBytes / (1024.0 * 1024.0):F2}");
                lines.Add($"userEditsDbBytes={disk.UserDataBytes}");
                lines.Add($"countBeforeSwitch={countBeforeSwitch}");
                lines.Add($"maxRenderCountRun1={maxRenderCountRun1}");
                lines.Add($"maxRenderCountAfterReturn={maxRenderCountAfterReturn}");
                lines.Add($"duplicatedViews={duplicatedViews}");
                lines.Add($"sessionDir={_sessionStore.SessionDirectory}");

                File.WriteAllLines(Path.Combine(outDir, "ondemand-report.txt"), lines);
                Close();
                return;
            }

            if (_testMode == "resourcebench")
            {
                var targetEdid = _testArgs.ElementAtOrDefault(0) ?? string.Empty;
                var target = _catalog!.FindListByEditorId(targetEdid) ?? _catalog.ArmorLists.First(l => l.FullSetCount >= 2);

                // Ensure idle with no list drawing yet
                await Task.Delay(2000);
                var sIdle = MeasureProcessTree();
                lines.Add($"[1_IDLE_AFTER_START] hostMb={sIdle.HostMb} webview2Mb={sIdle.WebMb} webview2Count={sIdle.WebCount} totalMb={sIdle.TotalMb} cpuMsSample=0");

                // Measure idle CPU over 3 seconds
                var cpuStart = GetTreeTotalCpuMs();
                await Task.Delay(3000);
                var cpuIdlePct = (GetTreeTotalCpuMs() - cpuStart) / (3000.0 * Environment.ProcessorCount) * 100.0;
                lines.Add($"[1_IDLE_CPU] totalCpuPct={cpuIdlePct:F2}%");

                // 2) Scrolling the 4,600-row virtualized list (must trigger ZERO renders)
                var filesBeforeScroll = _sessionStore.FileCount;
                var scrollCpu0 = GetTreeTotalCpuMs();
                for (var y = 0; y <= 150000; y += 5000)
                {
                    await EvalJsAsync($"window.__llvDebug.setScrollTop({y})");
                    await Task.Delay(40);
                }
                var sScroll = MeasureProcessTree();
                var scrollCpuPct = (GetTreeTotalCpuMs() - scrollCpu0) / (1500.0 * Environment.ProcessorCount) * 100.0;
                lines.Add($"[2_SCROLLING] hostMb={sScroll.HostMb} webview2Mb={sScroll.WebMb} webview2Count={sScroll.WebCount} totalMb={sScroll.TotalMb} totalCpuPct={scrollCpuPct:F2}% filesBefore={filesBeforeScroll} filesAfter={_sessionStore.FileCount}");

                // 3) Drawing target list (sample peak RAM & CPU while active)
                var drawCpu0 = GetTreeTotalCpuMs();
                var drawSw = Stopwatch.StartNew();
                await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(target.FormKeyString)})");
                long peakHost = 0, peakWeb = 0, peakTotal = 0;
                int peakWebCount = 0;
                while (drawSw.ElapsedMilliseconds < 60000 && !_isClosing)
                {
                    var s = MeasureProcessTree();
                    if (s.TotalMb > peakTotal)
                    {
                        peakHost = s.HostMb;
                        peakWeb = s.WebMb;
                        peakTotal = s.TotalMb;
                        peakWebCount = s.WebCount;
                    }
                    if (_activeListRenderTask is { IsCompleted: true } && drawSw.ElapsedMilliseconds > 500) break;
                    await Task.Delay(250);
                }
                var drawElapsed = drawSw.Elapsed.TotalMilliseconds;
                var drawCpuPct = (GetTreeTotalCpuMs() - drawCpu0) / (Math.Max(1.0, drawElapsed) * Environment.ProcessorCount) * 100.0;
                lines.Add($"[3_DRAWING_{target.EditorId}] elapsedMs={drawElapsed:F0} peakHostMb={peakHost} peakWebview2Mb={peakWeb} webview2Count={peakWebCount} peakTotalMb={peakTotal} avgCpuPct={drawCpuPct:F2}% files={_sessionStore.FileCount}");

                // 4) 1 minute after drawing (30s idle cleanup timer fires halfway through)
                await Task.Delay(TimeSpan.FromSeconds(62));
                var sAfter = MeasureProcessTree();
                var afterCpu0 = GetTreeTotalCpuMs();
                await Task.Delay(3000);
                var afterCpuPct = (GetTreeTotalCpuMs() - afterCpu0) / (3000.0 * Environment.ProcessorCount) * 100.0;
                lines.Add($"[4_ONE_MIN_AFTER] hostMb={sAfter.HostMb} webview2Mb={sAfter.WebMb} webview2Count={sAfter.WebCount} totalMb={sAfter.TotalMb} idleCpuPct={afterCpuPct:F2}%");

                // Also list .NET heap size vs native/WebView2 memory
                var managedMb = GC.GetTotalMemory(false) / (1024 * 1024);
                lines.Add($"[BREAKDOWN] managedHeapMb={managedMb} hostWorkingSetMb={sAfter.HostMb} webview2WorkingSetMb={sAfter.WebMb} listIndexDbMb={_db.GetStorageBreakdown(_sessionStore).ListIndexDbBytes / (1024.0 * 1024.0):F2}");

                File.WriteAllLines(Path.Combine(outDir, "resource-bench.txt"), lines);
                Close();
                return;
            }

            if (_testMode == "smokerelease")
            {
                Width = 1920;
                Height = 1080;
                await WaitLayoutAsync();
                _sessionProfileCache.Clear();

                // 1) Cold load MO2 Default explicitly (measuring every step)
                await LoadSourceAsync(mo2Opt, preserveActiveList: false);
                var tCold = _lastLoadTimings;
                lines.Add($"TIMING_MO2_COLD totalMs={tCold?.TotalMs:F0} srcMs={tCold?.SourceInitMs:F0} vfsMs={tCold?.VfsIndexMs:F0} stringsMs={tCold?.StringsStageMs:F0} pluginsMs={tCold?.PluginLoadMs:F0} analysisMs={tCold?.ListAnalysisMs:F0} dbMs={tCold?.DbSaveMs:F0}");

                // Capture loading overlay screenshot using Plain Skyrim switch
                var plainOpt = _sources.FirstOrDefault(s => s.Kind == SourceKind.PlainSkyrim);
                if (plainOpt is not null)
                {
                    var switchTask = LoadSourceAsync(plainOpt);
                    await Task.Delay(120);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "loading-overlay-1920x1080.png"));
                    lines.Add("CAPTURED: loading-overlay-1920x1080.png");
                    await switchTask;
                    var tPlain = _lastLoadTimings;
                    lines.Add($"TIMING_PLAIN_COLD totalMs={tPlain?.TotalMs:F0} srcMs={tPlain?.SourceInitMs:F0} vfsMs={tPlain?.VfsIndexMs:F0} stringsMs={tPlain?.StringsStageMs:F0} pluginsMs={tPlain?.PluginLoadMs:F0} analysisMs={tPlain?.ListAnalysisMs:F0} dbMs={tPlain?.DbSaveMs:F0}");

                    // Switch back to MO2 Default -> must hit session cache!
                    await LoadSourceAsync(mo2Opt);
                    var tCached = _lastLoadTimings;
                    lines.Add($"TIMING_MO2_CACHED totalMs={tCached?.TotalMs:F1} fromSessionCache={tCached?.FromSessionCache}");
                }

                // Wait for Dispatcher.BeginInvoke catalogLoaded + initial listDetail to settle in WebView2.
                await Task.Delay(800);

                // 2) Open primary test list from CLI args and wait for listDetail + front renders
                var primaryEdid = _testArgs.ElementAtOrDefault(0) ?? string.Empty;
                var secondaryEdid = _testArgs.ElementAtOrDefault(1) ?? string.Empty;
                var openSetEdid = _testArgs.ElementAtOrDefault(2) ?? string.Empty;
                var targets = _testArgs.Skip(2).Take(3).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
                var primaryList = !string.IsNullOrWhiteSpace(primaryEdid)
                    ? _catalog!.FindListByEditorId(primaryEdid)
                    : _catalog!.ArmorLists.FirstOrDefault(l => l.IsFullSetList);
                if (primaryList is not null)
                {
                    await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(primaryList.FormKeyString)})");
                    await Task.Delay(400);
                    await WaitForActiveRenderDoneAsync(90000);
                    await Task.Delay(400);
                    var openedKey = await EvalJsAsync("window.__llvDebug.getActiveListKey()");
                    lines.Add($"OPENED_PRIMARY_KEY={openedKey}");
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "primary-grid-wrapped-names-1920x1080.png"));
                    lines.Add("CAPTURED: primary-grid-wrapped-names-1920x1080.png");

                    // 3) Capture Front/Side/Back in BOTH Male and Female views for requested sets
                    foreach (var tgt in targets)
                    {
                        await EvalJsAsync($"window.__llvDebug.selectItemByName({JsonSerializer.Serialize(tgt)})");
                        await Task.Delay(250);
                        await EvalJsAsync("window.__llvDebug.openEnlarged()");
                        await Task.Delay(200);
                        await EvalJsAsync("window.__llvDebug.setSelectedGender('male')");
                        var modalVisible = await EvalJsAsync("!document.getElementById('enlargedModal').classList.contains('hidden')");
                        if (modalVisible != "true")
                        {
                            await EvalJsAsync("window.__llvDebug.openEnlarged()");
                            await Task.Delay(200);
                            modalVisible = await EvalJsAsync("!document.getElementById('enlargedModal').classList.contains('hidden')");
                        }
                        for (var w = 0; w < 120; w++)
                        {
                            var ok = await EvalJsAsync("window.__llvDebug.areEnlargedImagesReady('male')");
                            if (ok == "true") break;
                            await Task.Delay(250);
                        }
                        await Task.Delay(350);
                        await CaptureFullWindowPngAsync(Path.Combine(outDir, $"{tgt}_male_fsb.png"));
                        lines.Add($"CAPTURED: {tgt}_male_fsb.png (modalVisible={modalVisible})");

                        await EvalJsAsync("window.__llvDebug.setSelectedGender('female')");
                        for (var w = 0; w < 180; w++)
                        {
                            var ok = await EvalJsAsync("window.__llvDebug.areEnlargedImagesReady('female')");
                            if (ok == "true") break;
                            await Task.Delay(250);
                        }
                        await Task.Delay(350);
                        await CaptureFullWindowPngAsync(Path.Combine(outDir, $"{tgt}_female_fsb.png"));
                        lines.Add($"CAPTURED: {tgt}_female_fsb.png");

                        await EvalJsAsync("window.__llvDebug.closeModals()");
                        await Task.Delay(150);
                    }

                    // 4) Open set via "Open this list", verify pieces, then Back!
                    if (!string.IsNullOrWhiteSpace(openSetEdid))
                    {
                        await EvalJsAsync($"window.__llvDebug.selectItemByName({JsonSerializer.Serialize(openSetEdid)})");
                        await Task.Delay(200);
                        await EvalJsAsync("window.__llvDebug.clickOpenLinked()");
                        await Task.Delay(400);
                        await WaitForActiveRenderDoneAsync(60000);
                        await Task.Delay(400);
                        var setOpenCount = await EvalJsAsync("window.__llvDebug.getActiveDetailCount()");
                        var setMultiNote = await EvalJsAsync("window.__llvDebug.getMultiPickNote()");
                        var backDisabledAfterOpen = await EvalJsAsync("window.__llvDebug.getBackDisabled()");
                        lines.Add($"FIX1_OPEN_SET count={setOpenCount} multiNote={setMultiNote} backDisabled={backDisabledAfterOpen}");
                        await CaptureFullWindowPngAsync(Path.Combine(outDir, "opened-set-pieces-1920x1080.png"));
                        lines.Add("CAPTURED: opened-set-pieces-1920x1080.png");

                        await EvalJsAsync("window.__llvDebug.clickBack()");
                        await Task.Delay(600);
                        var keyAfterBack = await EvalJsAsync("window.__llvDebug.getActiveListKey()");
                        lines.Add($"FIX6_BACK_RETURNED={string.Equals(keyAfterBack.Trim('\"'), primaryList.FormKeyString, StringComparison.OrdinalIgnoreCase)} key={keyAfterBack}");
                    }

                    // 5) Reload keeps open list!
                    await LoadSourceAsync(mo2Opt, preserveActiveList: true);
                    var tReload = _lastLoadTimings;
                    lines.Add($"TIMING_MO2_RELOAD totalMs={tReload?.TotalMs:F0} srcMs={tReload?.SourceInitMs:F0} vfsMs={tReload?.VfsIndexMs:F0} stringsMs={tReload?.StringsStageMs:F0} pluginsMs={tReload?.PluginLoadMs:F0} analysisMs={tReload?.ListAnalysisMs:F0} dbMs={tReload?.DbSaveMs:F0}");
                    await Task.Delay(800);
                    await WaitForActiveRenderDoneAsync(60000);
                    await Task.Delay(400);
                    var keyAfterReload = await EvalJsAsync("window.__llvDebug.getActiveListKey()");
                    lines.Add($"FIX3_RELOAD_PRESERVED={string.Equals(keyAfterReload.Trim('\"'), primaryList.FormKeyString, StringComparison.OrdinalIgnoreCase)} key={keyAfterReload}");

                    // 6) Empty Favorites message
                    await EvalJsAsync("window.__llvDebug.setCategory('favorites')");
                    await Task.Delay(250);
                    var favEmptyMsg = await EvalJsAsync("window.__llvDebug.getEmptyListsMessage()");
                    lines.Add($"FIX4_EMPTY_FAVORITES_MSG={favEmptyMsg}");
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "empty-favorites-1920x1080.png"));
                    lines.Add("CAPTURED: empty-favorites-1920x1080.png");

                    // 7) CSV report export checks
                    var csvPrimary = Path.Combine(outDir, "report-primary.csv");
                    var primaryRows = CsvReportExporter.ExportListsToCsv(csvPrimary, _catalog, [primaryList], _userEdits);
                    var primaryText = File.ReadAllText(csvPrimary);
                    lines.Add($"FIX2_CSV_PRIMARY rows={primaryRows} hasLinkedListDup={primaryText.Contains("(linked list)")}");

                    if (!string.IsNullOrWhiteSpace(secondaryEdid))
                    {
                        var sec = _catalog.FindListByEditorId(secondaryEdid);
                        if (sec is not null)
                        {
                            var csvSec = Path.Combine(outDir, "report-secondary.csv");
                            var secRows = CsvReportExporter.ExportListsToCsv(csvSec, _catalog, [sec], _userEdits);
                            var secText = File.ReadAllText(csvSec);
                            lines.Add($"FIX2_CSV_SECONDARY rows={secRows} hasLinkedListDup={secText.Contains("(linked list)")}");
                        }
                    }

                    // 8) Zeroed mesh audit dump
                    var auditRows = _catalog.AuditZeroedMeshes(primaryList.EditorId);
                    File.WriteAllLines(
                        Path.Combine(outDir, "zeroed-audit-full.txt"),
                        auditRows.Select(r => $"[{r.SetName}] {r.PieceName} ({r.Gender}): {r.Kind} | {r.RawMesh} -> {r.Provider}"));
                    lines.Add($"ZEROED_AUDIT total={auditRows.Count} shapeData={auditRows.Count(r => r.Kind == ZeroedMeshResolutionKind.ShapeData)} original={auditRows.Count(r => r.Kind == ZeroedMeshResolutionKind.OriginalModMesh)} fallback={auditRows.Count(r => r.Kind == ZeroedMeshResolutionKind.BuiltMeshFallback)}");
                }

                File.WriteAllLines(Path.Combine(outDir, "smoke-release.txt"), lines);
                Close();
                return;
            }

            if (_testMode == "smokepartc")
            {
                var banditEdid = _testArgs.ElementAtOrDefault(0) ?? string.Empty;
                var leveledEdid = _testArgs.ElementAtOrDefault(1) ?? string.Empty;
                var detailTarget = _testArgs.ElementAtOrDefault(2) ?? "SteelPlate";

                // 1) First-start Step 1 & Step 2 with NOTHING loaded or rendered behind them!
                Width = 1920;
                Height = 1080;
                await WaitLayoutAsync();
                await EvalJsAsync("window.__llvDebug.openFirstStart()");
                await Task.Delay(250);
                await CaptureFullWindowPngAsync(Path.Combine(outDir, "first-start-step1-1920x1080.png"));
                lines.Add($"CAPTURED: first-start-step1-1920x1080.png (catalogLoaded={_catalog is not null}, sessionFiles={_sessionStore.FileCount}, selectedSourceIndex={SourceCombo.SelectedIndex}, saveReportEnabled={SaveReportButton.IsEnabled}, reloadEnabled={ReloadButton.IsEnabled})");

                await EvalJsAsync("window.__llvDebug.openFirstStartStep2('mo2')");
                await Task.Delay(250);
                await CaptureFullWindowPngAsync(Path.Combine(outDir, "first-start-step2-1920x1080.png"));
                lines.Add($"CAPTURED: first-start-step2-1920x1080.png (catalogLoaded={_catalog is not null}, sessionFiles={_sessionStore.FileCount})");
                await EvalJsAsync("window.__llvDebug.closeModals()");

                // Now load MO2 Default (simulating user clicking "Start browsing")
                await LoadSourceAsync(mo2Opt);
                await Task.Delay(400);

                // 2) Test all 5 search toggles with a temporary in-memory alias & description
                var bandit = _catalog!.FindListByEditorId(banditEdid);
                if (bandit is not null)
                {
                    await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(bandit.FormKeyString)})");
                    await WaitForActiveRenderDoneAsync(60000);
                    await EvalJsAsync($"window.__llvDebug.applyMockAliasAndDesc({JsonSerializer.Serialize(bandit.FormKeyString)}, 'Raider Chief Vault', 'High-tier heavy armor worn by camp leaders.')");

                    var cEdid = await EvalJsAsync($"window.__llvDebug.setSearch({JsonSerializer.Serialize(banditEdid)}, ['editorId'])");
                    var cAlias = await EvalJsAsync("window.__llvDebug.setSearch('Raider Chief Vault', ['alias'])");
                    var cDesc = await EvalJsAsync("window.__llvDebug.setSearch('camp leaders', ['description'])");
                    var cPlugin = await EvalJsAsync("window.__llvDebug.setSearch('Batch 2', ['plugin'])");
                    var cArmor = await EvalJsAsync("window.__llvDebug.setSearch('Steel Plate', ['armor'])");
                    lines.Add($"SEARCH_TOGGLES editorId={cEdid} alias={cAlias} description={cDesc} plugin={cPlugin} armor={cArmor}");

                    // Capture alias + original name + description + match snippet under row
                    await EvalJsAsync("window.__llvDebug.setSearch('camp leaders', ['description'])");
                    await Task.Delay(250);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "alias-and-search-1920x1080.png"));
                    lines.Add("CAPTURED: alias-and-search-1920x1080.png");

                    // Clear search & capture A8 loading states WITH "Try again" button on the failed card
                    await EvalJsAsync("window.__llvDebug.setSearch('', ['editorId'])");
                    await EvalJsAsync($"window.__llvDebug.selectItemByName({JsonSerializer.Serialize(detailTarget)})");
                    await EvalJsAsync("window.__llvDebug.setMockCardStates()");
                    await Task.Delay(300);
                    var retryBtnCount = await EvalJsAsync("document.querySelectorAll('.item-card [data-retry-card]').length");
                    lines.Add($"FAILED_CARD_RETRY_BUTTONS={retryBtnCount}");
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "a8-loading-states-1920x1080.png"));
                    lines.Add("CAPTURED: a8-loading-states-1920x1080.png");

                    // Test clicking the failed card's "Try again" button
                    await EvalJsAsync("document.querySelector('.item-card [data-retry-card]')?.click()");
                    await Task.Delay(600);
                    lines.Add("RETRY_CLICKED=true");

                    // Capture Save Report modal
                    await EvalJsAsync("window.__llvDebug.openSaveReport(true)");
                    await Task.Delay(200);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "save-report-modal-1920x1080.png"));
                    lines.Add("CAPTURED: save-report-modal-1920x1080.png");
                    await EvalJsAsync("window.__llvDebug.closeModals()");

                    // Capture CSV Import Preview modal
                    await EvalJsAsync("window.__llvDebug.showCsvImportPreview({ totalRows: 4, changedRows: 2, unchangedRows: 0, unknownRows: 1, brokenRows: 1, sampleIssues: ['Row 4: unknown list (Missing.esp 000999 NoSuch).', 'Row 5: missing required columns.'] })");
                    await Task.Delay(200);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, "csv-import-preview-1920x1080.png"));
                    lines.Add("CAPTURED: csv-import-preview-1920x1080.png");
                    await EvalJsAsync("window.__llvDebug.closeModals()");
                }

                // Clear empty default check log
                var sampleNonBlankDefaults = _catalog.ArmorLists.Count(l => !string.IsNullOrEmpty(l.DefaultDescription));
                lines.Add($"NON_BLANK_DEFAULT_DESCRIPTIONS={sampleNonBlankDefaults}");

                File.WriteAllLines(Path.Combine(outDir, "smoke-part-c.txt"), lines);
                Close();
                return;
            }

            if (_testMode == "smoke")
            {
                var banditEdid = _testArgs.ElementAtOrDefault(0) ?? string.Empty;
                var dwarvenEdid = _testArgs.ElementAtOrDefault(1) ?? string.Empty;
                var merchantEdid = _testArgs.ElementAtOrDefault(2) ?? string.Empty;
                var leveledEdid = _testArgs.ElementAtOrDefault(3) ?? string.Empty;
                var detailTarget = _testArgs.ElementAtOrDefault(4) ?? "Steel Plate";

                // Self-test WM_NCHITTEST for Snap Layouts (HTMAXBUTTON=9) and window border resize edges.
                lines.Add(RunNcHitTestSelfTest());

                // 1) Bandit boss sets (details open) at 1920x1080 and 1280x720
                var bandit = _catalog!.FindListByEditorId(banditEdid);
                if (bandit is not null)
                {
                    Width = 1920;
                    Height = 1080;
                    await WaitLayoutAsync();
                    await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(bandit.FormKeyString)})");
                    await WaitForActiveRenderDoneAsync(60000);
                    await EvalJsAsync($"window.__llvDebug.selectItemByName({JsonSerializer.Serialize(detailTarget)})");
                    await Task.Delay(400);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, $"v2-{banditEdid}-1920x1080.png"));
                    lines.Add($"CAPTURED: v2-{banditEdid}-1920x1080.png");

                    // Hover tooltip screenshot (target .card-chance-wrap which owns data-tip)
                    await EvalJsAsync("window.__llvDebug.showTooltipOn('.item-card .card-chance-wrap')");
                    await Task.Delay(250);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, $"v2-{banditEdid}-tooltip-1920x1080.png"));
                    lines.Add($"CAPTURED: v2-{banditEdid}-tooltip-1920x1080.png");
                    await EvalJsAsync("window.__llvDebug.hideTooltip()");

                    Width = 1280;
                    Height = 720;
                    await WaitLayoutAsync();
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, $"v2-{banditEdid}-1280x720.png"));
                    lines.Add($"CAPTURED: v2-{banditEdid}-1280x720.png");
                }

                // 2) Dwarven boss set list & Merchant stock list at 1920x1080
                var dwarven = _catalog.FindListByEditorId(dwarvenEdid);
                if (dwarven is not null)
                {
                    Width = 1920;
                    Height = 1080;
                    await WaitLayoutAsync();
                    await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(dwarven.FormKeyString)})");
                    await WaitForActiveRenderDoneAsync(60000);
                    await Task.Delay(350);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, $"v2-{dwarvenEdid}-1920x1080.png"));
                    lines.Add($"CAPTURED: v2-{dwarvenEdid}-1920x1080.png");
                }

                var merchant = _catalog.FindListByEditorId(merchantEdid);
                if (merchant is not null)
                {
                    Width = 1920;
                    Height = 1080;
                    await WaitLayoutAsync();
                    await EvalJsAsync($"window.__llvDebug.openList({JsonSerializer.Serialize(merchant.FormKeyString)})");
                    await WaitForActiveRenderDoneAsync(60000);
                    await Task.Delay(350);
                    await CaptureFullWindowPngAsync(Path.Combine(outDir, $"v2-{merchantEdid}-1920x1080.png"));
                    lines.Add($"CAPTURED: v2-{merchantEdid}-1920x1080.png");
                }

                // 3) Real list where level matters at TWO different level ranges (both 1920x1080 and 1280x720)
                LeveledListSummary? leveled = !string.IsNullOrWhiteSpace(leveledEdid)
                    ? _catalog.FindListByEditorId(leveledEdid)
                    : null;
                IReadOnlyList<LevelRangeOption>? leveledRanges = null;
                if (leveled is not null && FormKey.TryFactory(leveled.FormKeyString, out var lfk0))
                {
                    leveledRanges = _catalog.ComputeLevelRanges(lfk0);
                }
                if (leveled is null || leveledRanges is null || leveledRanges.Count < 2)
                {
                    // Pick a real 2-6 range leveled armor list dynamically so button row shows clearly.
                    foreach (var s in _catalog.ArmorLists)
                    {
                        if (!FormKey.TryFactory(s.FormKeyString, out var sfk)) continue;
                        var rs = _catalog.ComputeLevelRanges(sfk);
                        if (rs.Count is >= 2 and <= 6 && s.DirectAndNestedArmorCount >= 2)
                        {
                            leveled = s;
                            leveledRanges = rs;
                            break;
                        }
                    }
                }
                if (leveled is not null && leveledRanges is { Count: >= 2 })
                {
                    var lowRange = leveledRanges[0];
                    var highRange = leveledRanges[^1];
                    lines.Add($"LEVELED_LIST={leveled.EditorId} ({leveled.FormKeyString}) ranges=[{string.Join("] [", leveledRanges.Select(r => r.Label))}]");

                    foreach (var (tag, range) in new[] { ("high", highRange), ("low", lowRange) })
                    {
                        Width = 1920;
                        Height = 1080;
                        await WaitLayoutAsync();
                        await EvalJsAsync($"window.__llvDebug.openListAtLevel({JsonSerializer.Serialize(leveled.FormKeyString)}, {range.SampleLevel})");
                        await WaitForActiveRenderDoneAsync(60000);
                        await Task.Delay(350);
                        await CaptureFullWindowPngAsync(Path.Combine(outDir, $"v2-leveled-{tag}-1920x1080.png"));
                        lines.Add($"CAPTURED: v2-leveled-{tag}-1920x1080.png (lv={range.SampleLevel}, label='{range.Label}')");

                        Width = 1280;
                        Height = 720;
                        await WaitLayoutAsync();
                        await CaptureFullWindowPngAsync(Path.Combine(outDir, $"v2-leveled-{tag}-1280x720.png"));
                        lines.Add($"CAPTURED: v2-leveled-{tag}-1280x720.png (lv={range.SampleLevel}, label='{range.Label}')");
                    }
                }

                // 4) Trigger usage warning bar with lowered limits & verify text appears (never a popup)
                await EvalJsAsync("window.__llvDebug.showUsageWarning('memory', 'High memory use (1.8 GB)')");
                await EvalJsAsync("window.__llvDebug.showUsageWarning('cpu', 'High CPU use (70%)')");
                await Task.Delay(150);
                var barText = await EvalJsAsync("document.getElementById('usageWarningText')?.textContent || ''");
                lines.Add($"USAGE_WARNING_BAR={barText}");

                lines.Add($"peakRamMb={Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)}");
                var disk = _db.GetStorageBreakdown(_sessionStore);
                lines.Add($"listIndexDbMb={disk.ListIndexDbBytes / (1024.0 * 1024.0):F2}");
                lines.Add($"sessionImagesMb={disk.SessionImagesBytes / (1024.0 * 1024.0):F2}");
                File.WriteAllLines(Path.Combine(outDir, "smoke-v2.txt"), lines);
                Close();
            }
        }
        catch (Exception ex)
        {
            lines.Add($"ERROR: {ex}");
            File.WriteAllLines(Path.Combine(outDir, "auto-error.txt"), lines);
            Close();
        }
    }

    private async Task WaitForActiveRenderDoneAsync(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        await Task.Delay(150);
        while (sw.ElapsedMilliseconds < timeoutMs && !_isClosing)
        {
            if (_activeListRenderTask is null || _activeListRenderTask.IsCompleted) return;
            await Task.Delay(100);
        }
    }

    private async Task WaitLayoutAsync()
    {
        UpdateLayout();
        await EvalJsAsync("new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => r('ok'))))");
        await Task.Delay(300);
    }

    private string RunNcHitTestSelfTest()
    {
        const int WmNcHitTest = 0x0084;
        var hwnd = new WindowInteropHelper(this).Handle;
        IntPtr HitAt(Point screenPt)
        {
            var lp = new IntPtr(((int)screenPt.Y << 16) | ((int)screenPt.X & 0xFFFF));
            return Win32SendMessage(hwnd, WmNcHitTest, IntPtr.Zero, lp);
        }

        var maxCenter = MaxButton.PointToScreen(new Point(MaxButton.ActualWidth * 0.5, MaxButton.ActualHeight * 0.5));
        var leftEdge = PointToScreen(new Point(2, ActualHeight * 0.5));
        var rightEdge = PointToScreen(new Point(ActualWidth - 2, ActualHeight * 0.5));
        var bottomEdge = PointToScreen(new Point(ActualWidth * 0.5, ActualHeight - 2));
        return $"NCHITTEST maxBtn={HitAt(maxCenter)} (expect 9 HTMAXBUTTON) left={HitAt(leftEdge)} (expect 10 HTLEFT) right={HitAt(rightEdge)} (expect 11 HTRIGHT) bottom={HitAt(bottomEdge)} (expect 15 HTBOTTOM)";
    }

    private async Task CaptureFullWindowPngAsync(string pngPath)
    {
        // Composite the 44px WPF forged-iron title bar above the WebView2 preview so screenshots match the real window.
        using var webStream = new MemoryStream();
        await WebView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, webStream);
        webStream.Position = 0;

        var webDecoder = new System.Windows.Media.Imaging.PngBitmapDecoder(
            webStream,
            System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        var webBmp = webDecoder.Frames[0];
        var webW = webBmp.PixelWidth;
        var webH = webBmp.PixelHeight;

        var dpi = VisualTreeHelper.GetDpi(this);
        var barElement = (FrameworkElement)((Grid)OuterFrame.Child).Children[0];
        var barW = Math.Max(1, (int)Math.Round(barElement.ActualWidth * dpi.DpiScaleX));
        var barH = Math.Max(1, (int)Math.Round(barElement.ActualHeight * dpi.DpiScaleY));

        var barRtb = new System.Windows.Media.Imaging.RenderTargetBitmap(barW, barH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        barRtb.Render(barElement);

        var outW = Math.Max(webW, barW);
        var outH = barH + webH;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(barRtb, new Rect(0, 0, outW, barH));
            dc.DrawImage(webBmp, new Rect(0, barH, webW, webH));
        }

        var composed = new System.Windows.Media.Imaging.RenderTargetBitmap(outW, outH, 96, 96, PixelFormats.Pbgra32);
        composed.Render(dv);

        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(composed));
        using var fs = File.Create(pngPath);
        encoder.Save(fs);
    }

    private Task<string> EvalJsAsync(string script)
        => WebView.CoreWebView2.ExecuteScriptAsync(script);

    private async Task<string> EvalJsRawAsync(string script)
    {
        var raw = await WebView.CoreWebView2.ExecuteScriptAsync(script);
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            return JsonSerializer.Deserialize<string>(raw) ?? raw;
        }
        return raw;
    }

    private void SendMessage(object payload)
    {
        if (_isClosing || !_webReady) return;
        var json = JsonSerializer.Serialize(payload, _jsonOpts);
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            // Mirror listRenderProgress onto the WPF forged-iron title bar label as well.
            try
            {
                if (json.Contains("\"listRenderProgress\""))
                {
                    using var doc = JsonDocument.Parse(json);
                    var r = doc.RootElement;
                    var active = r.TryGetProperty("active", out var a) && a.GetBoolean();
                    var rendered = r.TryGetProperty("rendered", out var rd) ? rd.GetInt32() : 0;
                    var total = r.TryGetProperty("total", out var tot) ? tot.GetInt32() : 0;
                    if (active && total > 0)
                    {
                        RenderProgressLabel.Text = $"Rendering {rendered} of {total}";
                        RenderProgressLabel.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        RenderProgressLabel.Visibility = Visibility.Collapsed;
                        RenderProgressLabel.Text = string.Empty;
                    }
                }
            }
            catch { }

            if (WebView.CoreWebView2 is not null)
            {
                WebView.CoreWebView2.PostWebMessageAsJson(json);
            }
        });
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        _usageTimer.Stop();
        CancelIdleMemoryRelease();
        CancelActiveListRender();
        if (_activeItemsCts is not null)
        {
            try { _activeItemsCts.Cancel(); } catch { }
            _activeItemsCts.Dispose();
            _activeItemsCts = null;
        }
        _sourceCts?.Cancel();
        _sessionStore.Dispose();
    }

    private (long HostMb, long WebMb, int WebCount, long TotalMb) MeasureProcessTree()
    {
        var self = Process.GetCurrentProcess();
        var hostBytes = self.WorkingSet64;
        long webBytes = 0;
        var webCount = 0;
        foreach (var pid in GetDescendantPids(self.Id))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                webBytes += p.WorkingSet64;
                webCount++;
            }
            catch { }
        }
        return (hostBytes / (1024 * 1024), webBytes / (1024 * 1024), webCount, (hostBytes + webBytes) / (1024 * 1024));
    }

    private double GetTreeTotalCpuMs()
    {
        var total = 0.0;
        var self = Process.GetCurrentProcess();
        try { total += self.TotalProcessorTime.TotalMilliseconds; } catch { }
        foreach (var pid in GetDescendantPids(self.Id))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                total += p.TotalProcessorTime.TotalMilliseconds;
            }
            catch { }
        }
        return total;
    }

    private static List<int> GetDescendantPids(int rootPid)
    {
        var childrenMap = new Dictionary<int, List<int>>();
        var snapshot = CreateToolhelp32Snapshot(0x00000002 /* TH32CS_SNAPPROCESS */, 0);
        if (snapshot != IntPtr.Zero && snapshot != new IntPtr(-1))
        {
            try
            {
                var pe = new PROCESSENTRY32 { dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<PROCESSENTRY32>() };
                if (Process32First(snapshot, ref pe))
                {
                    do
                    {
                        var parent = (int)pe.th32ParentProcessID;
                        var child = (int)pe.th32ProcessID;
                        if (!childrenMap.TryGetValue(parent, out var list))
                        {
                            list = new List<int>();
                            childrenMap[parent] = list;
                        }
                        list.Add(child);
                    } while (Process32Next(snapshot, ref pe));
                }
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        var result = new List<int>();
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);
        var seen = new HashSet<int> { rootPid };
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!childrenMap.TryGetValue(cur, out var kids)) continue;
            foreach (var k in kids)
            {
                if (seen.Add(k))
                {
                    result.Add(k);
                    queue.Enqueue(k);
                }
            }
        }
        return result;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left; public int top; public int right; public int bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr Win32SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    private static string? TryFindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DragonbornsLedger.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }
}
