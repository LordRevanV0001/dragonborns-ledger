using System.Text.Json;

namespace DragonbornsLedger.Core.Diagnostics;

public sealed record DelevelOverhaulEntry(
    string Plugin,
    string Label,
    string Tooltip);

/// <summary>
/// Loads editable de-leveled overhaul badges from data/delevel-overhauls.json so no mod names live in source code.
/// </summary>
public static class DelevelOverhaulConfig
{
    public static IReadOnlyList<DelevelOverhaulEntry> LoadFromFile(string path)
    {
        if (!File.Exists(path)) return Array.Empty<DelevelOverhaulEntry>();
        try
        {
            var json = File.ReadAllText(path);
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var entries = JsonSerializer.Deserialize<List<DelevelOverhaulEntry>>(json, opts);
            if (entries is null) return Array.Empty<DelevelOverhaulEntry>();
            return entries
                .Where(e => !string.IsNullOrWhiteSpace(e.Plugin) && !string.IsNullOrWhiteSpace(e.Label))
                .ToArray();
        }
        catch
        {
            return Array.Empty<DelevelOverhaulEntry>();
        }
    }

    public static DelevelOverhaulEntry? FindMatch(
        IReadOnlyList<DelevelOverhaulEntry> entries,
        IEnumerable<string> activePluginFileNames)
    {
        if (entries.Count == 0) return null;
        var activeSet = new HashSet<string>(activePluginFileNames, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (activeSet.Contains(entry.Plugin))
            {
                return entry;
            }
        }
        return null;
    }
}
