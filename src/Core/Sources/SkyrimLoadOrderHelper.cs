namespace DragonbornsLedger.Core.Sources;

internal static class SkyrimLoadOrderHelper
{
    public static readonly string[] BaseMasters =
    [
        "Skyrim.esm",
        "Update.esm",
        "Dawnguard.esm",
        "HearthFires.esm",
        "Dragonborn.esm"
    ];

    public static readonly string[] DefaultResourceArchives =
    [
        "Skyrim - Misc.bsa",
        "Skyrim - Shaders.bsa",
        "Skyrim - Interface.bsa",
        "Skyrim - Animations.bsa",
        "Skyrim - Meshes0.bsa",
        "Skyrim - Meshes1.bsa",
        "Skyrim - Sounds.bsa",
        "Skyrim - Voices_en0.bsa",
        "Skyrim - Textures0.bsa",
        "Skyrim - Textures1.bsa",
        "Skyrim - Textures2.bsa",
        "Skyrim - Textures3.bsa",
        "Skyrim - Textures4.bsa",
        "Skyrim - Textures5.bsa",
        "Skyrim - Textures6.bsa",
        "Skyrim - Textures7.bsa",
        "Skyrim - Textures8.bsa",
        "Skyrim - Patch.bsa"
    ];

    public static bool IsPluginExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return ext.Equals(".esm", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".esp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".esl", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSkippedFileName(string name, IReadOnlyList<string> skipSuffixes)
    {
        for (var i = 0; i < skipSuffixes.Count; i++)
        {
            if (name.EndsWith(skipSuffixes[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static IReadOnlyList<string> ReadCccPlugins(string gameFolder)
    {
        var cccPath = Path.Combine(gameFolder, "Skyrim.ccc");
        if (!File.Exists(cccPath))
        {
            return Array.Empty<string>();
        }

        return IO.FileReadRetry.ReadAllLines(cccPath)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && IsPluginExtension(l))
            .ToArray();
    }

    public static Dictionary<string, (string FullPath, string ProviderName)> CollectRootFiles(
        IReadOnlyList<DataRoot> dataRoots,
        IReadOnlyList<string> skipSuffixes,
        Func<string, bool> predicate)
    {
        var winners = new Dictionary<string, (string FullPath, string ProviderName)>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < dataRoots.Count; i++)
        {
            var root = dataRoots[i];
            if (!Directory.Exists(root.FullPath))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root.FullPath))
            {
                var name = Path.GetFileName(file);
                if (IsSkippedFileName(name, skipSuffixes) || !predicate(name))
                {
                    continue;
                }

                // DataRoots are ordered highest-priority first, so first seen wins.
                winners.TryAdd(name, (file, root.Name));
            }
        }

        return winners;
    }

    public static IReadOnlyList<ArchiveEntry> BuildArchiveOrder(
        IniSectionData ini,
        IReadOnlyList<PluginEntry> activePlugins,
        IReadOnlyDictionary<string, (string FullPath, string ProviderName)> availableBsas)
    {
        var orderedNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddArchive(string archiveName)
        {
            if (availableBsas.ContainsKey(archiveName) && seen.Add(archiveName))
            {
                orderedNames.Add(archiveName);
            }
        }

        var list1 = IniSectionData.ParseCsvList(ini.Get("Archive", "sResourceArchiveList"));
        var list2 = IniSectionData.ParseCsvList(ini.Get("Archive", "sResourceArchiveList2"));
        if (list1.Count == 0 && list2.Count == 0)
        {
            foreach (var def in DefaultResourceArchives)
            {
                TryAddArchive(def);
            }
        }
        else
        {
            foreach (var a in list1)
            {
                TryAddArchive(a);
            }
            foreach (var a in list2)
            {
                TryAddArchive(a);
            }
        }

        foreach (var plugin in activePlugins)
        {
            var stem = Path.GetFileNameWithoutExtension(plugin.FileName);
            TryAddArchive($"{stem}.bsa");
            TryAddArchive($"{stem} - Textures.bsa");
        }

        var entries = new List<ArchiveEntry>(orderedNames.Count);
        for (var i = 0; i < orderedNames.Count; i++)
        {
            var key = orderedNames[i];
            var found = availableBsas[key];
            entries.Add(new ArchiveEntry(Path.GetFileName(found.FullPath), found.FullPath, found.ProviderName, i));
        }

        return entries;
    }
}
