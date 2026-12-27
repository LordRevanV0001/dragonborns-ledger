using System.Text.RegularExpressions;
using DragonbornsLedger.Core.IO;

namespace DragonbornsLedger.Core.Sources;

public sealed class IniSectionData
{
    private readonly Dictionary<string, Dictionary<string, string>> _sections =
        new(StringComparer.OrdinalIgnoreCase);

    public void OverlayFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var lines = FileReadRetry.ReadAllLines(path);
        OverlayLines(lines);
    }

    public void OverlayLines(IEnumerable<string> lines)
    {
        var currentSection = string.Empty;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']') && line.Length >= 2)
            {
                currentSection = line[1..^1].Trim();
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (!_sections.TryGetValue(currentSection, out var dict))
            {
                dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _sections[currentSection] = dict;
            }

            dict[key] = CleanValue(value);
        }
    }

    public string? Get(string section, string key)
    {
        return _sections.TryGetValue(section, out var dict) && dict.TryGetValue(key, out var val)
            ? val
            : null;
    }

    public bool GetBool(string section, string key, bool defaultValue)
    {
        var raw = Get(section, key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        if (raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1")
        {
            return true;
        }

        if (raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw == "0")
        {
            return false;
        }

        return defaultValue;
    }

    public static string CleanValue(string raw)
    {
        var v = raw.Trim();

        if (v.Length >= 2 && v.StartsWith('"') && v.EndsWith('"'))
        {
            v = v[1..^1];
        }

        var byteArrayMatch = Regex.Match(v, @"^@ByteArray\((.*)\)$");
        if (byteArrayMatch.Success)
        {
            v = byteArrayMatch.Groups[1].Value;
        }

        v = v.Replace(@"\\", @"\");
        return v.Trim();
    }

    public static string ExpandMo2Path(string? rawValue, string baseDir, string defaultRelative)
    {
        var val = string.IsNullOrWhiteSpace(rawValue)
            ? Path.Combine(baseDir, defaultRelative)
            : Regex.Replace(rawValue, "%BASE_DIR%", _ => baseDir, RegexOptions.IgnoreCase);

        val = val.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (!Path.IsPathRooted(val))
        {
            val = Path.Combine(baseDir, val);
        }

        return Path.GetFullPath(val);
    }

    public static IReadOnlyList<string> ParseCsvList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<string>();
        }

        return raw
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Length > 0)
            .ToArray();
    }
}
