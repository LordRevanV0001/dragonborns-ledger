using DragonbornsLedger.Core.IO;

namespace DragonbornsLedger.Core.Sources;

public sealed class Mo2Source : IGameSource
{
    public SourceKind Kind => SourceKind.Mo2;
    public string DisplayName { get; }
    public string SourceId { get; }
    public string RootFolder { get; }
    public string GameFolder { get; }
    public string BaseDataFolder { get; }
    public string? ProfileName { get; }
    public string Language { get; }
    public IReadOnlyList<DataRoot> DataRoots { get; }
    public IReadOnlyList<PluginEntry> Plugins { get; }
    public IReadOnlyList<ArchiveEntry> Archives { get; }
    public IReadOnlyList<string> SkipFileSuffixes { get; }
    public IReadOnlyList<string> SkipDirectories { get; }
    public IReadOnlyList<string> ProtectedFolders { get; }
    public IReadOnlyList<string> AvailableProfiles { get; }

    public string ModsDirectory { get; }
    public string ProfilesDirectory { get; }
    public string OverwriteDirectory { get; }

    public Mo2Source(string instanceFolder, string? profileNameOverride = null, string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(instanceFolder) || !Directory.Exists(instanceFolder))
        {
            throw new DirectoryNotFoundException(
                $"The Mod Organizer 2 folder '{instanceFolder}' was not found. Please pick a folder containing ModOrganizer.ini.");
        }

        RootFolder = Path.GetFullPath(instanceFolder);
        var mo2IniPath = Path.Combine(RootFolder, "ModOrganizer.ini");
        if (!File.Exists(mo2IniPath))
        {
            throw new FileNotFoundException(
                $"Could not find 'ModOrganizer.ini' in '{RootFolder}'. Please pick a valid Mod Organizer 2 instance folder.",
                mo2IniPath);
        }

        var mo2Ini = new IniSectionData();
        mo2Ini.OverlayFile(mo2IniPath);

        var baseDirRaw = mo2Ini.Get("Settings", "base_directory") ?? mo2Ini.Get("General", "base_directory");
        var baseDir = string.IsNullOrWhiteSpace(baseDirRaw)
            ? RootFolder
            : IniSectionData.ExpandMo2Path(baseDirRaw, RootFolder, ".");

        ModsDirectory = IniSectionData.ExpandMo2Path(mo2Ini.Get("Settings", "mod_directory"), baseDir, "mods");
        ProfilesDirectory = IniSectionData.ExpandMo2Path(mo2Ini.Get("Settings", "profiles_directory"), baseDir, "profiles");
        OverwriteDirectory = IniSectionData.ExpandMo2Path(mo2Ini.Get("Settings", "overwrite_directory"), baseDir, "overwrite");

        var rawGamePath = mo2Ini.Get("General", "gamePath");
        if (string.IsNullOrWhiteSpace(rawGamePath))
        {
            throw new InvalidOperationException(
                $"ModOrganizer.ini in '{RootFolder}' does not define 'gamePath'. Open Mod Organizer 2 settings once to configure the Skyrim path.");
        }

        GameFolder = IniSectionData.ExpandMo2Path(rawGamePath, baseDir, ".");
        if (!Directory.Exists(GameFolder))
        {
            throw new DirectoryNotFoundException(
                $"The Skyrim game folder '{GameFolder}' configured in ModOrganizer.ini does not exist.");
        }

        BaseDataFolder = PlainSkyrimSource.FindDataDirectory(GameFolder);
        if (!Directory.Exists(BaseDataFolder))
        {
            throw new DirectoryNotFoundException(
                $"Could not find a 'Data' folder inside '{GameFolder}'.");
        }

        AvailableProfiles = Directory.Exists(ProfilesDirectory)
            ? Directory.EnumerateDirectories(ProfilesDirectory)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : Array.Empty<string>();

        var chosenProfile = !string.IsNullOrWhiteSpace(profileNameOverride)
            ? profileNameOverride.Trim()
            : (mo2Ini.Get("General", "selected_profile") ?? AvailableProfiles.FirstOrDefault() ?? "Default");

        var profileFolder = Path.Combine(ProfilesDirectory, chosenProfile);
        if (!Directory.Exists(profileFolder))
        {
            throw new DirectoryNotFoundException(
                $"Mod Organizer 2 profile '{chosenProfile}' was not found in '{ProfilesDirectory}'. Available profiles: {string.Join(", ", AvailableProfiles)}");
        }

        ProfileName = Path.GetFileName(profileFolder);
        var instanceTitle = Path.GetFileName(RootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        DisplayName = displayName ?? $"{instanceTitle} ({ProfileName})";
        SourceId = PlainSkyrimSource.ComputeId($"mo2:{RootFolder.ToLowerInvariant()}:{ProfileName.ToLowerInvariant()}");

        var rawSuffixes = IniSectionData.ParseCsvList(mo2Ini.Get("Settings", "skip_file_suffixes"));
        SkipFileSuffixes = rawSuffixes.Count > 0 ? rawSuffixes : [".mohidden"];

        var rawSkipDirs = IniSectionData.ParseCsvList(mo2Ini.Get("Settings", "skip_directories"));
        SkipDirectories = rawSkipDirs.Count > 0 ? rawSkipDirs : [".git"];

        // Protect MO2's data folders (from ModOrganizer.ini) and the whole Skyrim folder,
        // while allowing tools placed in a sibling folder such as MO2\tools\DragonbornsLedger\data.
        ProtectedFolders = new[] { ModsDirectory, ProfilesDirectory, OverwriteDirectory, GameFolder }
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        DataRoots = BuildDataRoots(profileFolder, ModsDirectory, OverwriteDirectory, BaseDataFolder);

        var skyrimIni = LoadEffectiveSkyrimIni(mo2Ini, profileFolder, GameFolder);
        Language = (skyrimIni.Get("General", "sLanguage") ?? "ENGLISH").Trim().ToUpperInvariant();

        var availablePlugins = SkyrimLoadOrderHelper.CollectRootFiles(
            DataRoots,
            SkipFileSuffixes,
            SkyrimLoadOrderHelper.IsPluginExtension);

        Plugins = BuildMo2PluginLoadOrder(profileFolder, GameFolder, availablePlugins);

        var availableBsas = SkyrimLoadOrderHelper.CollectRootFiles(
            DataRoots,
            SkipFileSuffixes,
            f => f.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase));

        Archives = SkyrimLoadOrderHelper.BuildArchiveOrder(skyrimIni, Plugins, availableBsas);
    }

    public static IReadOnlyList<string> DiscoverGlobalInstances(string? localAppDataOverride = null)
    {
        var localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return Array.Empty<string>();
        }

        var moRoot = Path.Combine(localAppData, "ModOrganizer");
        if (!Directory.Exists(moRoot))
        {
            return Array.Empty<string>();
        }

        var results = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(moRoot))
        {
            var iniPath = Path.Combine(dir, "ModOrganizer.ini");
            if (!File.Exists(iniPath))
            {
                continue;
            }

            try
            {
                var ini = new IniSectionData();
                ini.OverlayFile(iniPath);
                var gameName = ini.Get("General", "gameName") ?? string.Empty;
                if (gameName.Length == 0 || gameName.Contains("Skyrim", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(Path.GetFullPath(dir));
                }
            }
            catch
            {
                // Ignore unreadable directories during scan.
            }
        }

        return results;
    }

    private static IReadOnlyList<DataRoot> BuildDataRoots(
        string profileFolder,
        string modsDirectory,
        string overwriteDirectory,
        string baseDataFolder)
    {
        var roots = new List<DataRoot>();

        if (Directory.Exists(overwriteDirectory))
        {
            roots.Add(new DataRoot("overwrite", overwriteDirectory, IsBaseData: false));
        }

        var modlistPath = Path.Combine(profileFolder, "modlist.txt");
        if (File.Exists(modlistPath))
        {
            // MO2 writes modlist.txt with highest-priority mods at the top and lowest-priority mods at the bottom.
            foreach (var raw in FileReadRetry.ReadAllLines(modlistPath))
            {
                if (string.IsNullOrWhiteSpace(raw) || raw[0] == '#')
                {
                    continue;
                }

                var prefix = raw[0];
                if (prefix != '+')
                {
                    continue;
                }

                var modName = raw[1..].Trim();
                if (modName.Length == 0 || modName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var modFolder = Path.Combine(modsDirectory, modName);
                if (Directory.Exists(modFolder))
                {
                    roots.Add(new DataRoot(modName, modFolder, IsBaseData: false));
                }
            }
        }

        roots.Add(new DataRoot("Data", baseDataFolder, IsBaseData: true));
        return roots;
    }

    private static IniSectionData LoadEffectiveSkyrimIni(
        IniSectionData mo2Ini,
        string profileFolder,
        string gameFolder)
    {
        var ini = new IniSectionData();
        ini.OverlayFile(Path.Combine(gameFolder, "Skyrim_Default.ini"));

        var useLocalInis = mo2Ini.GetBool("Settings", "profile_local_inis", defaultValue: false);
        var profileSettingsPath = Path.Combine(profileFolder, "settings.ini");
        if (File.Exists(profileSettingsPath))
        {
            var profSettings = new IniSectionData();
            profSettings.OverlayFile(profileSettingsPath);
            useLocalInis = profSettings.GetBool("General", "LocalSettings", useLocalInis);
        }

        var profileSkyrimIni = Path.Combine(profileFolder, "skyrim.ini");
        if (useLocalInis && File.Exists(profileSkyrimIni))
        {
            ini.OverlayFile(profileSkyrimIni);
            ini.OverlayFile(Path.Combine(profileFolder, "skyrimcustom.ini"));
            ini.OverlayFile(Path.Combine(profileFolder, "initweaks.ini"));
        }
        else
        {
            var docsIniDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games",
                "Skyrim Special Edition");
            ini.OverlayFile(Path.Combine(docsIniDir, "Skyrim.ini"));
            ini.OverlayFile(Path.Combine(docsIniDir, "SkyrimCustom.ini"));
            ini.OverlayFile(Path.Combine(profileFolder, "initweaks.ini"));
        }

        return ini;
    }

    private static IReadOnlyList<PluginEntry> BuildMo2PluginLoadOrder(
        string profileFolder,
        string gameFolder,
        IReadOnlyDictionary<string, (string FullPath, string ProviderName)> availablePlugins)
    {
        var enabledPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var master in SkyrimLoadOrderHelper.BaseMasters)
        {
            if (availablePlugins.ContainsKey(master))
            {
                enabledPlugins.Add(master);
            }
        }

        foreach (var cc in SkyrimLoadOrderHelper.ReadCccPlugins(gameFolder))
        {
            if (availablePlugins.ContainsKey(cc))
            {
                enabledPlugins.Add(cc);
            }
        }

        var pluginsTxtPath = Path.Combine(profileFolder, "plugins.txt");
        var pluginsTxtOrdered = new List<string>();
        if (File.Exists(pluginsTxtPath))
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
                    if (SkyrimLoadOrderHelper.IsPluginExtension(name) && availablePlugins.ContainsKey(name))
                    {
                        enabledPlugins.Add(name);
                        pluginsTxtOrdered.Add(name);
                    }
                }
            }
        }

        var orderedNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddActive(string name)
        {
            if (enabledPlugins.Contains(name) && availablePlugins.ContainsKey(name) && seen.Add(name))
            {
                orderedNames.Add(name);
            }
        }

        var loadOrderTxtPath = Path.Combine(profileFolder, "loadorder.txt");
        if (File.Exists(loadOrderTxtPath))
        {
            foreach (var raw in FileReadRetry.ReadAllLines(loadOrderTxtPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                TryAddActive(line);
            }
        }

        // Ensure fixed masters, CC plugins, and any remaining enabled plugins in plugins.txt are included.
        foreach (var master in SkyrimLoadOrderHelper.BaseMasters)
        {
            TryAddActive(master);
        }
        foreach (var cc in SkyrimLoadOrderHelper.ReadCccPlugins(gameFolder))
        {
            TryAddActive(cc);
        }
        foreach (var p in pluginsTxtOrdered)
        {
            TryAddActive(p);
        }

        var result = new List<PluginEntry>(orderedNames.Count);
        for (var i = 0; i < orderedNames.Count; i++)
        {
            var found = availablePlugins[orderedNames[i]];
            result.Add(new PluginEntry(Path.GetFileName(found.FullPath), found.FullPath, found.ProviderName, i));
        }

        return result;
    }
}
