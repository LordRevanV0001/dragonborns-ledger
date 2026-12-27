using System.Collections.Concurrent;

namespace DragonbornsLedger.Core.Storage;

public sealed class SessionImageStore : IDisposable
{
    public const long DefaultMaxBytes = 200L * 1024 * 1024; // 200 MB
    public const long MinFreeDiskBytes = 1L * 1024 * 1024 * 1024; // 1 GB
    private const string LockFileName = "session.lock";

    private sealed class StoredView
    {
        public required string CacheKey;
        public required string ViewName;
        public required string FileName;
        public required string FullPath;
        public long ByteSize;
        public long LastAccessTicks;
    }

    private readonly string _rootDir;
    private readonly string _sessionDir;
    private readonly long _maxBytes;
    private readonly object _lock = new();
    private readonly Dictionary<string, StoredView> _views = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _protectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private FileStream? _lockStream;
    private long _totalBytes;
    private long _accessCounter;
    private bool _disposed;

    public string RootDirectory => _rootDir;
    public string SessionDirectory => _sessionDir;
    public long MaxBytes => _maxBytes;

    public long TotalBytes
    {
        get { lock (_lock) return _totalBytes; }
    }

    public int FileCount
    {
        get { lock (_lock) return _views.Count; }
    }

    public int EvictedCount { get; private set; }
    public int CleanedDeadSessionsCount { get; private set; }

    public SessionImageStore(string appDataDirectory, long maxBytes = DefaultMaxBytes)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));

        _rootDir = Path.GetFullPath(Path.Combine(appDataDirectory, "session-images"));
        _maxBytes = maxBytes;
        Directory.CreateDirectory(_rootDir);

        var sessionName = $"pid-{Environment.ProcessId}-{Guid.NewGuid():N}"[..Math.Min(28, $"pid-{Environment.ProcessId}-".Length + 12)];
        _sessionDir = Path.Combine(_rootDir, sessionName);
        Directory.CreateDirectory(_sessionDir);

        _lockStream = new FileStream(
            Path.Combine(_sessionDir, LockFileName),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);

        CleanedDeadSessionsCount = CleanupDeadSiblingSessions();
    }

    public int CleanupDeadSiblingSessions()
    {
        var cleaned = 0;
        if (!Directory.Exists(_rootDir)) return 0;

        foreach (var dir in Directory.EnumerateDirectories(_rootDir))
        {
            var full = Path.GetFullPath(dir);
            if (string.Equals(full, Path.GetFullPath(_sessionDir), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Ensure target is strictly a direct child inside _rootDir.
            if (!IsDirectChildOfRoot(full)) continue;

            var lockPath = Path.Combine(full, LockFileName);
            if (File.Exists(lockPath))
            {
                try
                {
                    using var test = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    // Acquired exclusive lock => owner process is dead/killed. Safe to delete.
                }
                catch (IOException)
                {
                    // Another live instance holds this lock. Never touch its pictures.
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }
            }

            try
            {
                Directory.Delete(full, recursive: true);
                cleaned++;
            }
            catch
            {
                // Ignore transient file locks during cleanup.
            }
        }

        return cleaned;
    }

    public void SetProtectedKeys(IEnumerable<string> cacheKeys)
    {
        lock (_lock)
        {
            _protectedKeys = new HashSet<string>(
                cacheKeys.Where(k => !string.IsNullOrWhiteSpace(k)),
                StringComparer.OrdinalIgnoreCase);
            var tick = Interlocked.Increment(ref _accessCounter);
            foreach (var v in _views.Values)
            {
                if (_protectedKeys.Contains(v.CacheKey))
                {
                    v.LastAccessTicks = tick;
                }
            }
        }
    }

    public bool HasView(string cacheKey, string viewName)
    {
        if (string.IsNullOrWhiteSpace(cacheKey) || string.IsNullOrWhiteSpace(viewName)) return false;
        var mapKey = MakeMapKey(cacheKey, viewName);
        lock (_lock)
        {
            if (!_views.TryGetValue(mapKey, out var entry)) return false;
            if (!File.Exists(entry.FullPath))
            {
                _totalBytes -= entry.ByteSize;
                _views.Remove(mapKey);
                return false;
            }
            entry.LastAccessTicks = Interlocked.Increment(ref _accessCounter);
            return true;
        }
    }

    public Dictionary<string, string> GetCachedViewFileNames(string cacheKey)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(cacheKey)) return result;

        lock (_lock)
        {
            var tick = Interlocked.Increment(ref _accessCounter);
            List<string>? missingKeys = null;
            foreach (var kv in _views)
            {
                if (!kv.Value.CacheKey.Equals(cacheKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (!File.Exists(kv.Value.FullPath))
                {
                    missingKeys ??= new List<string>();
                    missingKeys.Add(kv.Key);
                    continue;
                }
                kv.Value.LastAccessTicks = tick;
                result[kv.Value.ViewName] = kv.Value.FileName;
            }

            if (missingKeys is not null)
            {
                foreach (var mk in missingKeys)
                {
                    _totalBytes -= _views[mk].ByteSize;
                    _views.Remove(mk);
                }
            }
        }

        return result;
    }

    public Dictionary<string, string> StoreViews(string cacheKey, IReadOnlyDictionary<string, byte[]> viewsJpeg)
    {
        if (_disposed) return new Dictionary<string, string>();
        var saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rawView, bytes) in viewsJpeg)
        {
            var view = rawView.ToLowerInvariant();
            var fileName = $"{cacheKey}_{view}.jpg";
            var fullPath = Path.Combine(_sessionDir, fileName);
            var tmpPath = fullPath + ".tmp";
            File.WriteAllBytes(tmpPath, bytes);
            File.Move(tmpPath, fullPath, overwrite: true);

            var mapKey = MakeMapKey(cacheKey, view);
            lock (_lock)
            {
                if (_views.TryGetValue(mapKey, out var old))
                {
                    _totalBytes -= old.ByteSize;
                }

                _views[mapKey] = new StoredView
                {
                    CacheKey = cacheKey,
                    ViewName = view,
                    FileName = fileName,
                    FullPath = fullPath,
                    ByteSize = bytes.LongLength,
                    LastAccessTicks = Interlocked.Increment(ref _accessCounter)
                };
                _totalBytes += bytes.LongLength;
            }

            saved[view] = fileName;
        }

        EvictIfNeeded();
        return saved;
    }

    public void ClearSessionImages(bool keepProtected = false)
    {
        lock (_lock)
        {
            var toRemove = _views.Values
                .Where(v => !keepProtected || !_protectedKeys.Contains(v.CacheKey))
                .ToList();

            foreach (var v in toRemove)
            {
                TryDeleteFileInsideSession(v.FullPath);
                _totalBytes -= v.ByteSize;
                _views.Remove(MakeMapKey(v.CacheKey, v.ViewName));
            }
            if (_totalBytes < 0) _totalBytes = 0;
        }
    }

    private void EvictIfNeeded()
    {
        lock (_lock)
        {
            if (_totalBytes <= _maxBytes) return;

            var candidates = _views.Values
                .Where(v => !_protectedKeys.Contains(v.CacheKey))
                .OrderBy(v => v.LastAccessTicks)
                .ToList();

            foreach (var v in candidates)
            {
                if (_totalBytes <= _maxBytes) break;
                TryDeleteFileInsideSession(v.FullPath);
                _totalBytes -= v.ByteSize;
                _views.Remove(MakeMapKey(v.CacheKey, v.ViewName));
                EvictedCount++;
            }

            if (_totalBytes < 0) _totalBytes = 0;
        }
    }

    private void TryDeleteFileInsideSession(string fullPath)
    {
        try
        {
            var norm = Path.GetFullPath(fullPath);
            var prefix = Path.GetFullPath(_sessionDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(norm)) File.Delete(norm);
        }
        catch
        {
            // Ignore transient read lock from WebView2.
        }
    }

    private bool IsDirectChildOfRoot(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath.TrimEnd(Path.DirectorySeparatorChar));
        return parent is not null &&
               string.Equals(Path.GetFullPath(parent), Path.GetFullPath(_rootDir), StringComparison.OrdinalIgnoreCase);
    }

    private static string MakeMapKey(string cacheKey, string viewName) => $"{cacheKey}|{viewName}";

    public static bool HasSufficientFreeDisk(string path, out double freeGb)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "C:\\";
            var di = new DriveInfo(root);
            freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
            return di.AvailableFreeSpace >= MinFreeDiskBytes;
        }
        catch
        {
            freeGb = 999;
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_lock)
        {
            _views.Clear();
            _totalBytes = 0;
        }

        try
        {
            _lockStream?.Dispose();
            _lockStream = null;
        }
        catch { }

        try
        {
            if (IsDirectChildOfRoot(Path.GetFullPath(_sessionDir)) && Directory.Exists(_sessionDir))
            {
                Directory.Delete(_sessionDir, recursive: true);
            }
        }
        catch
        {
            // If a file is still briefly held at exit, next startup removes this unlocked folder cleanly.
        }
    }
}
