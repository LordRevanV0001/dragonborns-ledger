namespace DragonbornsLedger.Core.IO;

public static class FileReadRetry
{
    public const FileShare SafeReadShare = FileShare.ReadWrite | FileShare.Delete;

    public static byte[] ReadAllBytes(string path, int maxAttempts = 5, int initialDelayMs = 120)
    {
        Exception? lastError = null;
        var delay = initialDelayMs;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                var beforeInfo = new FileInfo(path);
                if (!beforeInfo.Exists)
                {
                    throw new FileNotFoundException($"The file '{path}' could not be found. Check that the folder has not moved.", path);
                }

                var expectedLength = beforeInfo.Length;
                var expectedWriteUtc = beforeInfo.LastWriteTimeUtc;

                byte[] buffer;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, SafeReadShare))
                {
                    buffer = new byte[fs.Length];
                    var totalRead = 0;
                    while (totalRead < buffer.Length)
                    {
                        var read = fs.Read(buffer, totalRead, buffer.Length - totalRead);
                        if (read == 0)
                        {
                            break;
                        }
                        totalRead += read;
                    }

                    if (totalRead != buffer.Length)
                    {
                        Array.Resize(ref buffer, totalRead);
                    }
                }

                var afterInfo = new FileInfo(path);
                if (afterInfo.Exists &&
                    (afterInfo.Length != expectedLength || afterInfo.LastWriteTimeUtc != expectedWriteUtc) &&
                    attempt < maxAttempts)
                {
                    Thread.Sleep(delay);
                    delay = Math.Min(delay * 2, 1500);
                    continue;
                }

                return buffer;
            }
            catch (IOException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 1500);
            }
            catch (UnauthorizedAccessException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 1500);
            }
        }

        throw new IOException(
            $"Could not read '{path}' because another program kept changing or locking it. Close modding tools and try again.",
            lastError);
    }

    public static string[] ReadAllLines(string path, int maxAttempts = 4)
    {
        var bytes = ReadAllBytes(path, maxAttempts);
        using var ms = new MemoryStream(bytes);
        using var sr = new StreamReader(ms, detectEncodingFromByteOrderMarks: true);
        var lines = new List<string>();
        while (sr.ReadLine() is { } line)
        {
            lines.Add(line);
        }
        return lines.ToArray();
    }

    public static FileStream OpenReadShared(string path, int maxAttempts = 4, int initialDelayMs = 120)
    {
        Exception? lastError = null;
        var delay = initialDelayMs;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, SafeReadShare);
            }
            catch (IOException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 1500);
            }
        }

        throw new IOException(
            $"Could not open '{path}' for reading because it is locked by another program. Close modding tools and try again.",
            lastError);
    }
}

public static class StoragePathGuard
{
    public static bool IsInsideProtectedFolder(
        string storagePath,
        IEnumerable<string> protectedSourceFolders,
        out string? matchedProtectedFolder)
    {
        matchedProtectedFolder = null;
        if (string.IsNullOrWhiteSpace(storagePath))
        {
            return false;
        }

        var fullStorage = NormalizeDir(storagePath);
        foreach (var rawProtected in protectedSourceFolders)
        {
            if (string.IsNullOrWhiteSpace(rawProtected))
            {
                continue;
            }

            var fullProtected = NormalizeDir(rawProtected);
            if (fullStorage.StartsWith(fullProtected, StringComparison.OrdinalIgnoreCase))
            {
                matchedProtectedFolder = rawProtected;
                return true;
            }
        }
        return false;
    }

    public static void EnsureSafeStorageDirectory(string storagePath, IEnumerable<string> protectedSourceFolders)
    {
        if (string.IsNullOrWhiteSpace(storagePath))
        {
            throw new ArgumentException("Please choose a valid folder for the app's cache and saved data.");
        }

        if (IsInsideProtectedFolder(storagePath, protectedSourceFolders, out var matched))
        {
            throw new InvalidOperationException(
                $"Refusing to store app data inside '{matched}'. Game and mod manager folders are strictly read-only; choose a separate app data folder.");
        }
    }

    private static string NormalizeDir(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full + Path.DirectorySeparatorChar;
    }
}
