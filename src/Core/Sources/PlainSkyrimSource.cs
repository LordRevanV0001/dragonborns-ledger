using System.Security.Cryptography;
using System.Text;
using GameFinder.RegistryUtils;
using GameFinder.StoreHandlers.GOG;
using GameFinder.StoreHandlers.Steam;
using DragonbornsLedger.Core.IO;
using NexusMods.Paths;

namespace DragonbornsLedger.Core.Sources;

public sealed class PlainSkyrimSource : IGameSource
{
    public const uint SteamAppId = 489830;
    public const long GogGameId = 1711230643;

    public SourceKind Kind => SourceKind.PlainSkyrim;
    public string DisplayName { get; }
    public string SourceId { get; }
    public string RootFolder => GameFolder;
    public string GameFolder { get; }
    public string BaseDataFolder { get; }
    public string? ProfileName => null;
    public string Language { get; }
    public IReadOnlyList<DataRoot> DataRoots { get; }
    public IReadOnlyList<PluginEntry> Plugins { get; }
    public IReadOnlyList<ArchiveEntry> Archives { get; }
    public IReadOnlyList<string> SkipFileSuffixes => Array.Empty<string>();
    public IReadOnlyList<string> SkipDirectories => Array.Empty<string>();
    public IReadOnlyList<string> ProtectedFolders { get; }

    public PlainSkyrimSource(
        string gameFolder,
        string? pluginsTxtPathOverride = null,
        string? iniFolderOverride = null,
        string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(gameFolder) || !Directory.Exists(gameFolder))
        {
            throw new DirectoryNotFoundException(
                $"The Skyrim folder '{gameFolder}' was not found. Please select the folder containing SkyrimSE.exe.");
        }

        GameFolder = Path.GetFullPath(gameFolder);
        BaseDataFolder = FindDataDirectory(GameFolder);
        if (!Directory.Exists(BaseDataFolder))
        {
            throw new DirectoryNotFoundException(
                $"Could not find a 'Data' folder inside '{GameFolder}'. Please select the Skyrim Special Edition folder.");
        }

        var isGog = Directory.EnumerateFiles(GameFolder, "goggame-*.info").Any();
        DisplayName = displayName ?? (isGog ? "Skyrim Special Edition (GOG)" : "Skyrim Special Edition");
        SourceId = ComputeId($"plain:{GameFolder.ToLowerInvariant()}");

        DataRoots = [new DataRoot("Data", BaseDataFolder, IsBaseData: true)];
        ProtectedFolders = [GameFolder];

        var ini = LoadIni(GameFolder, iniFolderOverride, isGog);
        Language = (ini.Get("General", "sLanguage") ?? "ENGLISH").Trim().ToUpperInvariant();

        var availablePlugins = SkyrimLoadOrderHelper.CollectRootFiles(
            DataRoots,
            SkipFileSuffixes,
            SkyrimLoadOrderHelper.IsPluginExtension);

        var pluginsTxt = pluginsTxtPathOverride ?? ResolveDefaultPluginsTxt(isGog);
        Plugins = BuildLoadOrder(GameFolder, pluginsTxt, availablePlugins);

        var availableBsas = SkyrimLoadOrderHelper.CollectRootFiles(
            DataRoots,
            SkipFileSuffixes,
            f => f.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase));

        Archives = SkyrimLoadOrderHelper.BuildArchiveOrder(ini, Plugins, availableBsas);
    }

    public static IReadOnlyList<string> DiscoverInstalls()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(dir);
                if (File.Exists(Path.Combine(full, "SkyrimSE.exe")) && seen.Add(full))
                {
                    found.Add(full);
                }
            }
            catch
            {
                // Ignore inaccessible paths during auto-discovery.
            }
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var fs = FileSystem.Shared;
                var reg = WindowsRegistry.Shared;

                var steam = new SteamHandler(fs, reg);
                foreach (var res in steam.FindAllGames())
                {
                    if (res.IsT0 && res.AsT0.AppId.Value == SteamAppId)
                    {
                        TryAdd(res.AsT0.Path.GetFullPath());
                    }
                }

                var gog = new GOGHandler(reg, fs);
                foreach (var res in gog.FindAllGames())
                {
                    if (res.IsT0 && res.AsT0.Id.Value == GogGameId)
                    {
                        TryAdd(res.AsT0.Path.GetFullPath());
                    }
                }
            }
        }
        catch
        {
            // Fall through to drive library scan if registry lookup fails.
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            TryAdd(Path.Combine(drive.RootDirectory.FullName, "SteamLibrary", "steamapps", "common", "Skyrim Special Edition"));
            TryAdd(Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "Steam", "steamapps", "common", "Skyrim Special Edition"));
            TryAdd(Path.Combine(drive.RootDirectory.FullName, "GOG Games", "Skyrim Anniversary Edition"));
            TryAdd(Path.Combine(drive.RootDirectory.FullName, "GOG Games", "Skyrim Special Edition"));
        }

        return found;
    }

    internal static string FindDataDirectory(string gameFolder)
    {
        var candidate = Path.Combine(gameFolder, "Data");
        if (Directory.Exists(candidate))
        {
            return candidate;
        }

        foreach (var sub in Directory.EnumerateDirectories(gameFolder))
        {
            if (Path.GetFileName(sub).Equals("data", StringComparison.OrdinalIgnoreCase))
            {
                return sub;
            }
        }

        return candidate;
    }

    private static IniSectionData LoadIni(string gameFolder, string? iniFolderOverride, bool isGog)
    {
        var ini = new IniSectionData();
        ini.OverlayFile(Path.Combine(gameFolder, "Skyrim_Default.ini"));

        var docsDir = iniFolderOverride;
        if (string.IsNullOrWhiteSpace(docsDir))
        {
            var myGames = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games",
                isGog ? "Skyrim Special Edition GOG" : "Skyrim Special Edition");
            docsDir = myGames;
        }

        if (Directory.Exists(docsDir))
        {
            ini.OverlayFile(Path.Combine(docsDir, "Skyrim.ini"));
            ini.OverlayFile(Path.Combine(docsDir, "SkyrimCustom.ini"));
        }

        return ini;
    }

    private static string? ResolveDefaultPluginsTxt(bool isGog)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return null;
        }

        var path = Path.Combine(
            localAppData,
            isGog ? "Skyrim Special Edition GOG" : "Skyrim Special Edition",
            "plugins.txt");

        return File.Exists(path) ? path : null;
    }

    private static IReadOnlyList<PluginEntry> BuildLoadOrder(
        string gameFolder,
        string? pluginsTxtPath,
        IReadOnlyDictionary<string, (string FullPath, string ProviderName)> availablePlugins)
    {
        var orderedNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string name)
        {
            if (availablePlugins.ContainsKey(name) && seen.Add(name))
            {
                orderedNames.Add(name);
            }
        }

        foreach (var master in SkyrimLoadOrderHelper.BaseMasters)
        {
            TryAdd(master);
        }

        foreach (var cc in SkyrimLoadOrderHelper.ReadCccPlugins(gameFolder))
        {
            TryAdd(cc);
        }

        if (!string.IsNullOrWhiteSpace(pluginsTxtPath) && File.Exists(pluginsTxtPath))
        {
            foreach (var raw in FileReadRetry.ReadAllLines(pluginsTxtPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith('*'))
                {
                    var name = line[1..].Trim();
                    if (SkyrimLoadOrderHelper.IsPluginExtension(name))
                    {
                        TryAdd(name);
                    }
                }
            }
        }

        var result = new List<PluginEntry>(orderedNames.Count);
        for (var i = 0; i < orderedNames.Count; i++)
        {
            var found = availablePlugins[orderedNames[i]];
            result.Add(new PluginEntry(Path.GetFileName(found.FullPath), found.FullPath, found.ProviderName, i));
        }

        return result;
    }

    internal static string ComputeId(string raw)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }
}
