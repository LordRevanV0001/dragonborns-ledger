using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.IO;
using DragonbornsLedger.Core.Localization;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;

namespace DragonbornsLedger.Tests;

public sealed class VfsAndSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public VfsAndSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "llv_tests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup lock in temp folder.
        }
    }

    [Fact]
    public void SourceHygiene_NoHardcodedModNamesOrUserPathsInTrackedSource()
    {
        var repoRoot = FindRepoRoot();

        // Build forbidden tokens dynamically so this test file itself does not spell them literally.
        var forbidden = new List<string>
        {
            string.Concat("Req", "uiem"),
            string.Concat("PG ", "Patcher"),
            string.Concat("PG", "Patcher"),
            string.Concat("BodySlide", "OutPut")
        };

        var localForbiddenFile = Path.Combine(repoRoot, ".local", "forbidden-words.txt");
        if (File.Exists(localForbiddenFile))
        {
            if (!string.IsNullOrWhiteSpace(Environment.UserName))
            {
                forbidden.Add(Environment.UserName);
            }

            foreach (var rawLine in File.ReadAllLines(localForbiddenFile))
            {
                var line = rawLine.Trim();
                if (line.Length > 0 && !line.StartsWith('#'))
                {
                    forbidden.Add(line);
                }
            }
        }

        var allowedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".csproj", ".slnx", ".html", ".css", ".js", ".json", ".py"
        };

        var skippedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".local", "bin", "obj", "appdata-dev", "test-output"
        };

        var violations = new List<string>();
        ScanDir(repoRoot);

        Assert.Empty(violations);

        void ScanDir(string dir)
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (!skippedDirs.Contains(name))
                {
                    ScanDir(sub);
                }
            }

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var ext = Path.GetExtension(file);
                if (!allowedExts.Contains(ext))
                {
                    continue;
                }

                var relPath = Path.GetRelativePath(repoRoot, file);
                var isDelevelDataFile = relPath.EndsWith("delevel-overhauls.json", StringComparison.OrdinalIgnoreCase);
                var content = File.ReadAllText(file);
                foreach (var token in forbidden)
                {
                    if (isDelevelDataFile && token.Equals(string.Concat("Req", "uiem"), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (content.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        violations.Add($"{relPath} contains forbidden token '{token}'");
                    }
                }
            }
        }
    }

    [Fact]
    public void StoragePathGuard_RefusesWritingInsideGameOrMo2Folders()
    {
        var gameDir = Path.Combine(_tempRoot, "Game");
        var mo2Dir = Path.Combine(_tempRoot, "MO2");
        var safeDir = Path.Combine(_tempRoot, "AppData");
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(mo2Dir);

        Assert.Throws<InvalidOperationException>(() =>
            StoragePathGuard.EnsureSafeStorageDirectory(Path.Combine(gameDir, "Data", "cache"), [gameDir, mo2Dir]));

        Assert.Throws<InvalidOperationException>(() =>
            StoragePathGuard.EnsureSafeStorageDirectory(mo2Dir, [gameDir, mo2Dir]));

        StoragePathGuard.EnsureSafeStorageDirectory(safeDir, [gameDir, mo2Dir]);
    }

    [Fact]
    public void AppLogger_RemovesUserAndMachineNamesFromReport()
    {
        var logger = new AppLogger();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        logger.Info($"Reading {userProfile}\\Documents\\My Games\\Skyrim.ini on {Environment.MachineName} for {Environment.UserName}");

        var report = logger.BuildAnonymizedReport("0.1.0", new Dictionary<string, string>
        {
            ["Path"] = $"{userProfile}\\AppData\\Local"
        });

        Assert.DoesNotContain(Environment.UserName, report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, report, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<USER_PROFILE>", report);
    }

    [Fact]
    public void Mo2Source_PortableAndGlobalCustomFolders_RespectsPriorityHiddenFilesAndBsaWinners()
    {
        // Setup fake game folder + base Data
        var gameDir = Path.Combine(_tempRoot, "FakeSkyrim");
        var baseData = Path.Combine(gameDir, "Data");
        Directory.CreateDirectory(baseData);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");
        File.WriteAllBytes(Path.Combine(baseData, "Skyrim.esm"), [1]);
        File.WriteAllText(Path.Combine(gameDir, "Skyrim.ccc"), "ccTest001.esl\n");
        File.WriteAllBytes(Path.Combine(baseData, "ccTest001.esl"), [1]);

        // Base BSA (lowest priority) + ModA BSA (higher BSA priority)
        WriteSyntheticV104Bsa(Path.Combine(baseData, "Skyrim - Meshes0.bsa"),
            ("meshes\\armor\\test", "helmet.nif", Encoding.ASCII.GetBytes("BASE_BSA")),
            ("meshes\\armor\\test", "cuirass.nif", Encoding.ASCII.GetBytes("BASE_CUIRASS")));

        // Custom external folders for MO2
        var customMods = Path.Combine(_tempRoot, "CustomModsDir");
        var customProfiles = Path.Combine(_tempRoot, "CustomProfilesDir");
        var customOverwrite = Path.Combine(_tempRoot, "CustomOverwriteDir");
        Directory.CreateDirectory(customMods);
        Directory.CreateDirectory(customProfiles);
        Directory.CreateDirectory(customOverwrite);

        // ModHigh (top of modlist -> wins over ModLow)
        var modHigh = Path.Combine(customMods, "ModHigh");
        var modLow = Path.Combine(customMods, "ModLow");
        var modDisabled = Path.Combine(customMods, "ModDisabled");
        Directory.CreateDirectory(Path.Combine(modHigh, "meshes", "armor", "test"));
        Directory.CreateDirectory(Path.Combine(modLow, "meshes", "armor", "test"));
        Directory.CreateDirectory(Path.Combine(modDisabled, "meshes", "armor", "test"));

        File.WriteAllBytes(Path.Combine(modLow, "ModLow.esp"), [1]);
        WriteSyntheticV104Bsa(Path.Combine(modLow, "ModLow.bsa"),
            ("meshes\\armor\\test", "helmet.nif", Encoding.ASCII.GetBytes("MODLOW_BSA")));

        File.WriteAllText(Path.Combine(modLow, "meshes", "armor", "test", "boots.nif"), "MODLOW_LOOSE");
        File.WriteAllText(Path.Combine(modHigh, "meshes", "armor", "test", "boots.nif"), "MODHIGH_LOOSE");
        File.WriteAllText(Path.Combine(modHigh, "meshes", "armor", "test", "cuirass.nif.mohidden"), "HIDDEN");
        File.WriteAllText(Path.Combine(modDisabled, "meshes", "armor", "test", "boots.nif"), "DISABLED_MOD");

        File.WriteAllText(Path.Combine(customOverwrite, "overwrite_marker.txt"), "OW");

        var profDir = Path.Combine(customProfiles, "My Custom Profile");
        Directory.CreateDirectory(profDir);
        File.WriteAllText(Path.Combine(profDir, "settings.ini"), "[General]\nLocalSettings=true\n");
        File.WriteAllText(Path.Combine(profDir, "skyrim.ini"),
            "[General]\nsLanguage=FRENCH\n[Archive]\nsResourceArchiveList=Skyrim - Meshes0.bsa\n");
        File.WriteAllText(Path.Combine(profDir, "modlist.txt"),
            "# comment\n-ModDisabled\n+ModHigh\n+SomeSection_separator\n+ModLow\n");
        File.WriteAllText(Path.Combine(profDir, "plugins.txt"),
            "*ModLow.esp\n");
        File.WriteAllText(Path.Combine(profDir, "loadorder.txt"),
            "Skyrim.esm\nccTest001.esl\nModLow.esp\n");

        // Global MO2 layout under fake %LOCALAPPDATA%\ModOrganizer\InstanceA
        var fakeLocalAppData = Path.Combine(_tempRoot, "FakeLocalAppData");
        var globalInst = Path.Combine(fakeLocalAppData, "ModOrganizer", "SkyrimGlobalTest");
        Directory.CreateDirectory(globalInst);
        File.WriteAllText(Path.Combine(globalInst, "ModOrganizer.ini"),
            $"""
            [General]
            gameName=Skyrim Special Edition
            gamePath=@ByteArray({gameDir.Replace("\\", "\\\\")})
            selected_profile=@ByteArray(My Custom Profile)
            [Settings]
            mod_directory={customMods.Replace("\\", "/")}
            profiles_directory={customProfiles.Replace("\\", "/")}
            overwrite_directory={customOverwrite.Replace("\\", "/")}
            skip_file_suffixes=.mohidden
            """);

        var discovered = Mo2Source.DiscoverGlobalInstances(fakeLocalAppData);
        Assert.Single(discovered);

        var source = new Mo2Source(discovered[0]);
        Assert.Equal("FRENCH", source.Language);
        Assert.Equal("My Custom Profile", source.ProfileName);
        Assert.Equal(3, source.Plugins.Count); // Skyrim.esm, ccTest001.esl, ModLow.esp

        var vfs = new VirtualFileIndex(source);

        // Loose ModHigh beats Loose ModLow (and Disabled mod is ignored)
        var boots = vfs.Resolve("meshes/armor/test/boots.nif");
        Assert.NotNull(boots);
        Assert.Equal(AssetOriginKind.LooseFile, boots!.OriginKind);
        Assert.Equal("ModHigh", boots.ProviderName);
        Assert.Equal("MODHIGH_LOOSE", Encoding.UTF8.GetString(vfs.ReadAllBytes("meshes/armor/test/boots.nif")));

        // Later plugin BSA (ModLow.bsa) beats earlier base archive (Skyrim - Meshes0.bsa)
        var helmet = vfs.Resolve("meshes\\armor\\test\\helmet.nif");
        Assert.NotNull(helmet);
        Assert.Equal(AssetOriginKind.BsaArchive, helmet!.OriginKind);
        Assert.Equal("ModLow.bsa", helmet.ArchiveFileName);
        Assert.Equal("MODLOW_BSA", Encoding.ASCII.GetString(vfs.ReadAllBytes("meshes/armor/test/helmet.nif")));

        // .mohidden file is never resolved; falls through to base BSA cuirass.nif
        Assert.Null(vfs.Resolve("meshes/armor/test/cuirass.nif.mohidden"));
        var cuirass = vfs.Resolve("meshes/armor/test/cuirass.nif");
        Assert.NotNull(cuirass);
        Assert.Equal("Skyrim - Meshes0.bsa", cuirass!.ArchiveFileName);
    }

    [Fact]
    public void StringTableParser_ReadsStringsAndDlStringsUtf8AndLatin1()
    {
        var strBlob = BuildStringsBlob(isDlStrings: false, (10u, "Armure de fer"), (25u, "Casque d'acier"));
        var parsed = StringTableParser.Parse(strBlob, SkyrimStringsKind.Strings);
        Assert.Equal("Armure de fer", parsed[10u]);
        Assert.Equal("Casque d'acier", parsed[25u]);

        var dlBlob = BuildStringsBlob(isDlStrings: true, (99u, "Increases Health by <mag> points."));
        var parsedDl = StringTableParser.Parse(dlBlob, SkyrimStringsKind.DlStrings);
        Assert.Equal("Increases Health by <mag> points.", parsedDl[99u]);
    }

    private static byte[] BuildStringsBlob(bool isDlStrings, params (uint Id, string Text)[] entries)
    {
        using var dataMs = new MemoryStream();
        var offsets = new List<(uint Id, uint Offset)>();
        Span<byte> lenBuf = stackalloc byte[4];
        foreach (var (id, text) in entries)
        {
            var off = (uint)dataMs.Position;
            offsets.Add((id, off));
            var utf8 = Encoding.UTF8.GetBytes(text + "\0");
            if (isDlStrings)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)utf8.Length);
                dataMs.Write(lenBuf);
            }
            dataMs.Write(utf8);
        }

        var dataBytes = dataMs.ToArray();
        using var outMs = new MemoryStream();
        using var bw = new BinaryWriter(outMs);
        bw.Write((uint)entries.Length);
        bw.Write((uint)dataBytes.Length);
        foreach (var (id, off) in offsets)
        {
            bw.Write(id);
            bw.Write(off);
        }
        bw.Write(dataBytes);
        return outMs.ToArray();
    }

    private static void WriteSyntheticV104Bsa(string path, params (string Folder, string File, byte[] Content)[] files)
    {
        var grouped = files.GroupBy(f => f.Folder.ToLowerInvariant()).ToArray();
        var folderCount = grouped.Length;
        var fileCount = files.Length;
        var totalFolderNameLen = grouped.Sum(g => g.Key.Length + 1);
        var totalFileNameLen = grouped.Sum(g => g.Sum(x => x.File.Length + 1));

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        bw.Write(Encoding.ASCII.GetBytes("BSA\0"));
        bw.Write(104u); // version 104
        bw.Write(36u);  // folder offset
        bw.Write(0x03u); // has folder names + file names, uncompressed
        bw.Write((uint)folderCount);
        bw.Write((uint)fileCount);
        bw.Write((uint)totalFolderNameLen);
        bw.Write((uint)totalFileNameLen);
        bw.Write(0u); // fileFlags

        var folderRecordsPos = ms.Position;
        for (var i = 0; i < folderCount; i++)
        {
            bw.Write(0UL); // hash
            bw.Write((uint)grouped[i].Count());
            bw.Write(0u); // placeholder offset
        }

        var fileRecordFixups = new List<(long OffsetPos, byte[] Data)>();
        var folderBlockOffsets = new uint[folderCount];
        for (var i = 0; i < folderCount; i++)
        {
            folderBlockOffsets[i] = (uint)(ms.Position + totalFileNameLen);
            var fBytes = Encoding.ASCII.GetBytes(grouped[i].Key + "\0");
            bw.Write((byte)fBytes.Length);
            bw.Write(fBytes);
            foreach (var item in grouped[i])
            {
                bw.Write(0UL); // hash
                bw.Write((uint)item.Content.Length);
                var offPos = ms.Position;
                bw.Write(0u); // placeholder data offset
                fileRecordFixups.Add((offPos, item.Content));
            }
        }

        foreach (var g in grouped)
        {
            foreach (var item in g)
            {
                bw.Write(Encoding.ASCII.GetBytes(item.File.ToLowerInvariant() + "\0"));
            }
        }

        // Write file payloads and fixup offsets
        foreach (var (offPos, data) in fileRecordFixups)
        {
            var payloadOffset = (uint)ms.Position;
            bw.Write(data);
            var endPos = ms.Position;
            ms.Position = offPos;
            bw.Write(payloadOffset);
            ms.Position = endPos;
        }

        // Fixup folder offsets
        var finalPos = ms.Position;
        ms.Position = folderRecordsPos;
        for (var i = 0; i < folderCount; i++)
        {
            ms.Position += 12;
            bw.Write(folderBlockOffsets[i]);
        }
        ms.Position = finalPos;

        File.WriteAllBytes(path, ms.ToArray());
    }

    [Fact]
    public void DefaultDataDirectory_IsUnderLocalAppDataAndNotInsideRepoOrApp()
    {
        var defaultDir = Path.GetFullPath(DragonbornsLedger.Core.Storage.AppDatabase.GetDefaultDataDirectory());
        var localApp = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var repoRoot = Path.GetFullPath(FindRepoRoot());
        var appBase = Path.GetFullPath(AppContext.BaseDirectory);

        Assert.StartsWith(localApp, defaultDir, StringComparison.OrdinalIgnoreCase);
        Assert.False(defaultDir.StartsWith(repoRoot, StringComparison.OrdinalIgnoreCase));
        Assert.False(defaultDir.StartsWith(appBase, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AppLogger_StripsUserNamesMachineNamesAndAbsoluteDrivePaths()
    {
        var tempLog = Path.Combine(Path.GetTempPath(), $"llv_log_{Guid.NewGuid():N}", "app.log");
        try
        {
            var user = Environment.UserName;
            var pc = Environment.MachineName;
            var logger = new DragonbornsLedger.Core.Diagnostics.AppLogger();
            logger.AttachLogFile(tempLog);
            logger.FileLoggingEnabled = true;

            logger.Info($@"Opened C:\Users\{user}\Documents\test.txt on {pc} and X:\Games\ModFolder\plugins\test.esp");
            var written = File.ReadAllText(tempLog);
            var report = logger.BuildAnonymizedReport("0.4.0");

            Assert.DoesNotContain(user, written, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(pc, written, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"X:\Games\ModFolder", written, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"X:\Games\ModFolder", report, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<PATH>", written);
        }
        finally
        {
            var dir = Path.GetDirectoryName(tempLog);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DragonbornsLedger.slnx")))
        {
            dir = dir.Parent;
        }
        return dir!.FullName;
    }
}
