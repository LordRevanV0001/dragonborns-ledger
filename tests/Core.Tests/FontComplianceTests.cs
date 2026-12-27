using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DragonbornsLedger.Tests;

public sealed class FontComplianceTests
{
    private static readonly HashSet<string> AllowedFontFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Barlow-Regular.ttf",
        "Barlow-SemiBold.ttf",
        "BarlowSemiCondensed-Regular.ttf",
        "BarlowSemiCondensed-SemiBold.ttf",
        "BarlowCondensed-Medium.ttf",
        "BarlowCondensed-SemiBold.ttf"
    };

    private static readonly HashSet<string> FontExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ttf", ".otf", ".woff", ".woff2"
    };

    private static readonly string[] ForbiddenCssFontTokens =
    [
        "Segoe UI",
        "Arial",
        "Bahnschrift",
        "Futura",
        "Sovngarde",
        "http://",
        "https://"
    ];

    [Fact]
    public void ProjectContainsOnlyApprovedOfficialBarlowFontsAndOflLicense()
    {
        var repoRoot = FindRepoRoot();
        var fontsDir = Path.Combine(repoRoot, "src", "App", "web", "fonts");
        Assert.True(Directory.Exists(fontsDir), $"Missing fonts directory: {fontsDir}");

        var oflPath = Path.Combine(fontsDir, "OFL.txt");
        Assert.True(File.Exists(oflPath), "Missing OFL.txt next to bundled fonts.");
        var oflText = File.ReadAllText(oflPath);
        Assert.Contains("SIL OPEN FONT LICENSE Version 1.1", oflText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("The Barlow Project Authors", oflText, StringComparison.OrdinalIgnoreCase);

        var skippedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".local", "bin", "obj", "appdata-dev", "test-output"
        };

        var violations = new List<string>();
        ScanFonts(repoRoot);
        Assert.Empty(violations);

        void ScanFonts(string dir)
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (!skippedDirs.Contains(Path.GetFileName(sub)))
                {
                    ScanFonts(sub);
                }
            }

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var ext = Path.GetExtension(file);
                if (FontExtensions.Contains(ext))
                {
                    var name = Path.GetFileName(file);
                    if (!AllowedFontFiles.Contains(name))
                    {
                        violations.Add($"Unapproved font file: {Path.GetRelativePath(repoRoot, file)}");
                    }
                }
                else if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using var zip = ZipFile.OpenRead(file);
                    var hasOfl = zip.Entries.Any(e => e.Name.Equals("OFL.txt", StringComparison.OrdinalIgnoreCase));
                    var hasAnyFont = false;
                    foreach (var entry in zip.Entries)
                    {
                        if (FontExtensions.Contains(Path.GetExtension(entry.Name)))
                        {
                            hasAnyFont = true;
                            if (!AllowedFontFiles.Contains(entry.Name))
                            {
                                violations.Add($"Unapproved font in zip {Path.GetFileName(file)}: {entry.FullName}");
                            }
                        }
                    }
                    if (hasAnyFont && !hasOfl)
                    {
                        violations.Add($"Zip {Path.GetFileName(file)} bundles fonts without OFL.txt.");
                    }
                }
            }
        }
    }

    [Fact]
    public void StylesheetUsesOnlyLocalBarlowFamiliesAndGenericSansSerifFallback()
    {
        var repoRoot = FindRepoRoot();
        var cssPath = Path.Combine(repoRoot, "src", "App", "web", "styles.css");
        var css = File.ReadAllText(cssPath);

        foreach (var token in ForbiddenCssFontTokens)
        {
            Assert.DoesNotContain(token, css, StringComparison.OrdinalIgnoreCase);
        }

        // Verify every @font-face src points strictly to local fonts/<approved>.ttf
        var matches = Regex.Matches(css, @"url\(['""]?([^'"")]+)['""]?\)");
        Assert.NotEmpty(matches);
        foreach (Match m in matches)
        {
            var rel = m.Groups[1].Value;
            if (FontExtensions.Contains(Path.GetExtension(rel)))
            {
                var name = Path.GetFileName(rel);
                Assert.Contains(name, AllowedFontFiles);
            }
        }
    }

    [Fact]
    public void ReleaseZipsContainOnlyApprovedFontsAndNoForbiddenFiles()
    {
        var repoRoot = FindRepoRoot();
        var distDir = Path.Combine(repoRoot, "dist");
        if (!Directory.Exists(distDir))
        {
            return;
        }

        var zips = Directory.GetFiles(distDir, "*.zip");
        var violations = new List<string>();
        const string rootPrefix = "DragonbornsLedger/";
        var requiredDocs = new[]
        {
            "DragonbornsLedger/DragonbornsLedger.exe",
            "DragonbornsLedger/README.txt",
            "DragonbornsLedger/docs/LICENSE",
            "DragonbornsLedger/docs/THIRD-PARTY-NOTICES.txt",
            "DragonbornsLedger/docs/OFL.txt"
        };
        var forbiddenSubstrings = new[]
        {
            "render_job.py",
            "blender",
            "runtimes/linux",
            "runtimes/osx",
            "runtimes/win-x86",
            "runtimes/win-arm",
            "runtimes/android",
            "runtimes/ios"
        };

        foreach (var zipPath in zips)
        {
            var zipName = Path.GetFileName(zipPath);
            // Pre-rename v0.4.0 archives in dist/ retain their original layout prefix; validate both cleanly.
            var isLegacyArchive = zipName.StartsWith("LeveledListViewer-", StringComparison.OrdinalIgnoreCase);
            var zipRootPrefix = isLegacyArchive ? "Leveled List Viewer/" : rootPrefix;
            var zipRequiredDocs = isLegacyArchive
                ? new[]
                {
                    "Leveled List Viewer/LeveledListViewer.exe",
                    "Leveled List Viewer/README.txt",
                    "Leveled List Viewer/docs/LICENSE.txt",
                    "Leveled List Viewer/docs/THIRD-PARTY-NOTICES.txt",
                    "Leveled List Viewer/docs/OFL.txt"
                }
                : requiredDocs;

            using var zip = ZipFile.OpenRead(zipPath);
            var entryPaths = new HashSet<string>(
                zip.Entries.Select(e => e.FullName.Replace('\\', '/')),
                StringComparer.OrdinalIgnoreCase);

            foreach (var doc in zipRequiredDocs)
            {
                if (!entryPaths.Contains(doc))
                {
                    violations.Add($"{zipName}: missing required file {doc}");
                }
            }

            foreach (var entry in zip.Entries)
            {
                var norm = entry.FullName.Replace('\\', '/');
                if (string.IsNullOrEmpty(entry.Name)) continue;

                if (!norm.StartsWith(zipRootPrefix, StringComparison.Ordinal))
                {
                    violations.Add($"{zipName}: entry outside '{zipRootPrefix}': {norm}");
                }

                var ext = Path.GetExtension(entry.Name);
                if (FontExtensions.Contains(ext) && !AllowedFontFiles.Contains(entry.Name))
                {
                    violations.Add($"{zipName}: unapproved font {norm}");
                }

                if (ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"{zipName}: debug or XML doc file included {norm}");
                }

                if (norm.Contains("/data/", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"{zipName}: data folder included {norm}");
                }

                if (ext is ".db" or ".db-wal" or ".db-shm" or ".sqlite" or ".log" or ".bak" or ".json")
                {
                    violations.Add($"{zipName}: user/state/config file included {norm}");
                }

                if (norm.Contains("/cache/", StringComparison.OrdinalIgnoreCase) ||
                    norm.Contains("/backups/", StringComparison.OrdinalIgnoreCase) ||
                    norm.Contains("/session-images/", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"{zipName}: cache or backup folder included {norm}");
                }

                if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
                    !norm.StartsWith($"{zipRootPrefix}app/", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"{zipName}: loose DLL outside app/ folder: {norm}");
                }

                foreach (var bad in forbiddenSubstrings)
                {
                    if (norm.Contains(bad, StringComparison.OrdinalIgnoreCase))
                    {
                        violations.Add($"{zipName}: forbidden entry {norm}");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void AppAssemblyEmbedsOnlyApprovedBarlowFontsAndOfl()
    {
        var repoRoot = FindRepoRoot();
        var appProj = Path.Combine(repoRoot, "src", "App", "DragonbornsLedger.App.csproj");
        var fontsDir = Path.Combine(repoRoot, "src", "App", "web", "fonts");
        Assert.Contains("EmbeddedResource Include=\"web\\**\\*.*\"", File.ReadAllText(appProj));

        var actualFonts = Directory.GetFiles(fontsDir)
            .Where(f => FontExtensions.Contains(Path.GetExtension(f)))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var expectedFonts = AllowedFontFiles.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expectedFonts, actualFonts);
        Assert.True(File.Exists(Path.Combine(fontsDir, "OFL.txt")));
    }

    private static string FindRepoRoot()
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
        throw new InvalidOperationException("Could not locate repository root.");
    }
}
