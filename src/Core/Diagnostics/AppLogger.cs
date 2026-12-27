using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace DragonbornsLedger.Core.Diagnostics;

public sealed record SkippedShapeEntry(
    string MeshPath,
    string ShapeName,
    string Rule,
    string Detail);

public sealed record SkippedPluginEntry(
    string PluginName,
    string Reason);

public sealed class AppLogger
{
    public const long MaxLogFileBytes = 5L * 1024 * 1024; // 5 MB

    private readonly ConcurrentQueue<string> _entries = new();
    private readonly ConcurrentQueue<SkippedShapeEntry> _skippedShapes = new();
    private readonly ConcurrentQueue<SkippedPluginEntry> _skippedPlugins = new();
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly object _fileLock = new();
    private string? _logFilePath;
    private long _maxLogBytes = MaxLogFileBytes;
    private volatile bool _fileLoggingEnabled;

    public string? LogFilePath => _logFilePath;
    public bool FileLoggingEnabled
    {
        get => _fileLoggingEnabled;
        set => _fileLoggingEnabled = value;
    }
    public IReadOnlyCollection<string> Entries => _entries.ToArray();
    public IReadOnlyCollection<SkippedShapeEntry> SkippedShapes => _skippedShapes.ToArray();
    public IReadOnlyCollection<SkippedPluginEntry> SkippedPlugins => _skippedPlugins.ToArray();
    public IReadOnlyCollection<string> Errors => _errors.ToArray();

    public void AttachLogFile(string logFilePath, long maxBytes = MaxLogFileBytes)
    {
        lock (_fileLock)
        {
            _logFilePath = Path.GetFullPath(logFilePath);
            _maxLogBytes = maxBytes;
            var dir = Path.GetDirectoryName(_logFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            TrimLogFileIfNeeded();
        }
    }

    public void ClearLogFile()
    {
        lock (_fileLock)
        {
            if (_logFilePath is not null && File.Exists(_logFilePath))
            {
                try { File.WriteAllText(_logFilePath, string.Empty); } catch { }
            }
        }
    }

    public void Info(string message) => AppendLine($"[{DateTime.UtcNow:O}] INFO  {message}");

    public void Warn(string message) => AppendLine($"[{DateTime.UtcNow:O}] WARN  {message}");

    public void Error(string userFacingMessage, Exception? ex = null)
    {
        var full = ex is null ? userFacingMessage : $"{userFacingMessage} ({ex.GetType().Name}: {ex.Message})";
        _errors.Enqueue(full);
        AppendLine($"[{DateTime.UtcNow:O}] ERROR {full}");
    }

    private void AppendLine(string line)
    {
        _entries.Enqueue(line);
        while (_entries.Count > 2000) _entries.TryDequeue(out _);

        // Only write to disk while troubleshooting logging is explicitly turned on by the user.
        if (!_fileLoggingEnabled || _logFilePath is null) return;
        lock (_fileLock)
        {
            try
            {
                File.AppendAllText(_logFilePath, AnonymizeText(line) + Environment.NewLine);
                TrimLogFileIfNeeded();
            }
            catch
            {
                // Ignore transient log I/O failures.
            }
        }
    }

    private void TrimLogFileIfNeeded()
    {
        if (_logFilePath is null || !File.Exists(_logFilePath)) return;
        try
        {
            var info = new FileInfo(_logFilePath);
            if (info.Length <= _maxLogBytes) return;

            // Keep the newest half when exceeding 5 MB cap.
            var keep = (int)Math.Min(info.Length, _maxLogBytes / 2);
            using var fs = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(-keep, SeekOrigin.End);
            var tail = new byte[keep];
            var read = fs.Read(tail, 0, keep);
            fs.Close();

            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (tail[i] == (byte)'\n') { start = i + 1; break; }
            }
            File.WriteAllBytes(_logFilePath, tail.AsSpan(start, read - start).ToArray());
        }
        catch { }
    }

    public void LogSkippedShape(string meshPath, string shapeName, string rule, string detail)
    {
        _skippedShapes.Enqueue(new SkippedShapeEntry(meshPath, shapeName, rule, detail));
    }

    public void LogSkippedPlugin(string pluginName, string reason)
    {
        _skippedPlugins.Enqueue(new SkippedPluginEntry(pluginName, reason));
        Warn($"Skipped plugin '{pluginName}': {reason}");
    }

    public string BuildAnonymizedReport(string appVersion, IReadOnlyDictionary<string, string>? settings = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Dragonborn's Ledger — Diagnostic Report");
        sb.AppendLine($"Generated (UTC): {DateTime.UtcNow:O}");
        sb.AppendLine($"App Version: {appVersion}");
        sb.AppendLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"OS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        sb.AppendLine();

        if (settings is { Count: > 0 })
        {
            sb.AppendLine("=== Settings ===");
            foreach (var kv in settings)
            {
                sb.AppendLine($"{kv.Key}: {AnonymizeText(kv.Value)}");
            }
            sb.AppendLine();
        }

        sb.AppendLine($"=== Errors ({_errors.Count}) ===");
        foreach (var err in _errors)
        {
            sb.AppendLine(AnonymizeText(err));
        }
        sb.AppendLine();

        sb.AppendLine($"=== Skipped Plugins ({_skippedPlugins.Count}) ===");
        foreach (var sp in _skippedPlugins)
        {
            sb.AppendLine($"{sp.PluginName}: {AnonymizeText(sp.Reason)}");
        }
        sb.AppendLine();

        sb.AppendLine($"=== Skipped Shapes ({_skippedShapes.Count}) ===");
        foreach (var ss in _skippedShapes)
        {
            sb.AppendLine($"{AnonymizeText(ss.MeshPath)} | {ss.ShapeName} | Rule={ss.Rule} | {AnonymizeText(ss.Detail)}");
        }
        sb.AppendLine();

        sb.AppendLine("=== Log Entries ===");
        foreach (var line in _entries)
        {
            sb.AppendLine(AnonymizeText(line));
        }

        return AnonymizeText(sb.ToString());
    }

    public static string AnonymizeText(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var text = input;

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            text = ReplaceIgnoreCase(text, userProfile, "<USER_PROFILE>");
            text = ReplaceIgnoreCase(text, userProfile.Replace('\\', '/'), "<USER_PROFILE>");
        }

        text = Regex.Replace(text, @"[A-Za-z]:[\\/]Users[\\/][^\\/\r\n""'<>|]+", "<USER_PROFILE>", RegexOptions.IgnoreCase);

        var userName = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 2)
        {
            text = ReplaceIgnoreCase(text, userName, "<USER>");
        }

        var machineName = Environment.MachineName;
        if (!string.IsNullOrWhiteSpace(machineName) && machineName.Length >= 2)
        {
            text = ReplaceIgnoreCase(text, machineName, "<PC>");
        }

        // Strip any remaining absolute Windows drive path so reports and troubleshooting logs never leak personal paths.
        text = Regex.Replace(text, @"[A-Za-z]:[\\/][^\r\n""'<>|;]+", "<PATH>");

        return text;
    }

    private static string ReplaceIgnoreCase(string source, string oldValue, string newValue)
    {
        return Regex.Replace(source, Regex.Escape(oldValue), _ => newValue, RegexOptions.IgnoreCase);
    }
}
