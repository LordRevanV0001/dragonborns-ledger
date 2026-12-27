using DragonbornsLedger.Core.IO;

namespace DragonbornsLedger.Core.Storage;

public sealed record DataDirectoryResolution(
    string Path,
    bool IsPortable,
    string? FallbackReason);

/// <summary>
/// Resolves the app's portable "data" folder next to the real executable (never the single-file %TEMP% extraction folder),
/// falling back to %LOCALAPPDATA%\DragonbornsLedger if unwritable or inside a protected game/MO2 folder.
/// </summary>
public static class DataDirectoryResolver
{
    public const string PortableFolderName = "data";

    public static string ResolveRealExecutableDirectory()
    {
        var procPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(procPath))
        {
            var dir = Path.GetDirectoryName(procPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return Path.GetFullPath(dir);
            }
        }
        return Path.GetFullPath(AppContext.BaseDirectory);
    }

    public static string GetFallbackAppDataDirectory(string? localAppDataOverride = null)
    {
        var local = !string.IsNullOrWhiteSpace(localAppDataOverride)
            ? localAppDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.GetFullPath(Path.Combine(local, "DragonbornsLedger"));
    }

    public static DataDirectoryResolution ResolveStartupDataDirectory(
        string? exeDirOverride = null,
        string? localAppDataOverride = null,
        IEnumerable<string>? protectedFolders = null,
        Func<string, bool>? canWriteProbe = null)
    {
        var exeDir = !string.IsNullOrWhiteSpace(exeDirOverride)
            ? Path.GetFullPath(exeDirOverride)
            : ResolveRealExecutableDirectory();
        var portableDir = Path.GetFullPath(Path.Combine(exeDir, PortableFolderName));
        var fallbackDir = GetFallbackAppDataDirectory(localAppDataOverride);

        if (protectedFolders is not null &&
            StoragePathGuard.IsInsideProtectedFolder(portableDir, protectedFolders, out var matched))
        {
            return new DataDirectoryResolution(
                fallbackDir,
                IsPortable: false,
                $"Using your user AppData folder because the portable data folder is inside protected folder '{matched}'.");
        }

        var writable = canWriteProbe is not null ? canWriteProbe(portableDir) : CanCreateAndWriteDirectory(portableDir);
        if (!writable)
        {
            return new DataDirectoryResolution(
                fallbackDir,
                IsPortable: false,
                "Could not write to the 'data' folder next to DragonbornsLedger.exe (read-only location). Using your user AppData folder instead.");
        }

        return new DataDirectoryResolution(portableDir, IsPortable: true, FallbackReason: null);
    }

    public static bool CanCreateAndWriteDirectory(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            var probe = Path.Combine(directoryPath, $".write-test-{Guid.NewGuid():N}");
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0);
            }
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
