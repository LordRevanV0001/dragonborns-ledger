using System.Globalization;
using System.Text;
using System.Text.Json;
using DragonbornsLedger.Core.Records;

namespace DragonbornsLedger.Core.Storage;

public sealed record CsvImportRowChange(
    string ListKey,
    string Alias,
    string Description);

public sealed record CsvImportPreview(
    int TotalRows,
    int ChangedRows,
    int UnchangedRows,
    int UnknownRows,
    int BrokenRows,
    IReadOnlyList<CsvImportRowChange> Changes,
    IReadOnlyList<string> SampleIssues);

public sealed record BulkJsonReloadResult(
    int LoadedCount,
    int ChangedCount,
    string? BackupPath);

/// <summary>
/// Handles editable JSON bulk files, UTF-8 BOM CSV export/import (Excel-compatible),
/// automatic timestamped backups, and empty-cell preservation.
/// </summary>
public sealed class BulkUserTextService
{
    public const string EditableJsonFileName = "user-texts.json";
    public static readonly string[] CsvHeader = ["plugin", "FormID", "editor ID", "original name", "alias", "description"];

    private readonly AppDatabase _db;
    private readonly string _editableJsonPath;
    private readonly string _backupDir;

    public string EditableJsonPath => _editableJsonPath;
    public string BackupDirectory => _backupDir;

    public BulkUserTextService(AppDatabase db)
    {
        _db = db;
        _editableJsonPath = Path.Combine(db.DataDirectory, EditableJsonFileName);
        _backupDir = Path.Combine(db.DataDirectory, "backups");
    }

    public string CreateBackup()
    {
        Directory.CreateDirectory(_backupDir);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var path = Path.Combine(_backupDir, $"user-texts-{stamp}.json");
        File.WriteAllText(path, _db.ExportUserEditsJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    public string EnsureEditableJsonFile(
        IReadOnlyList<LeveledListSummary>? lists = null,
        IReadOnlyList<SingleItemSummary>? singleItems = null)
    {
        Directory.CreateDirectory(_db.DataDirectory);
        var edits = _db.LoadAllUserEdits();
        var targets = new List<TextTarget>();
        if (lists is { Count: > 0 })
        {
            foreach (var l in lists)
                targets.Add(new TextTarget(l.FormKeyString, l.WinningPlugin, l.OriginPlugin, l.EditorId, l.DefaultName));
        }
        if (singleItems is { Count: > 0 })
        {
            foreach (var it in singleItems)
                targets.Add(new TextTarget(it.FormKeyString, it.WinningPlugin, null, it.EditorId, it.DefaultName));
        }

        var entries = targets.Count > 0
            ? targets.Select(t =>
            {
                edits.TryGetValue(t.FormKeyString, out var e);
                return new
                {
                    listKey = t.FormKeyString,
                    plugin = t.WinningPlugin,
                    formId = t.FormKeyString.Split(':')[0],
                    editorId = t.EditorId,
                    originalName = t.DefaultName,
                    alias = e?.CustomName ?? string.Empty,
                    description = e?.CustomDescription ?? string.Empty
                };
            }).ToArray()
            : edits.Values.OrderBy(e => e.ListKey, StringComparer.OrdinalIgnoreCase)
                .Select(e => new
                {
                    listKey = e.ListKey,
                    plugin = e.ListKey.Contains(':') ? e.ListKey.Split(':')[1] : string.Empty,
                    formId = e.ListKey.Split(':')[0],
                    editorId = string.Empty,
                    originalName = string.Empty,
                    alias = e.CustomName,
                    description = e.CustomDescription
                }).ToArray();

        var json = JsonSerializer.Serialize(new { version = 1, entries }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_editableJsonPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return _editableJsonPath;
    }

    public BulkJsonReloadResult ReloadEditableJson(
        IReadOnlyList<LeveledListSummary> lists,
        IReadOnlyList<SingleItemSummary>? singleItems = null)
    {
        if (!File.Exists(_editableJsonPath))
        {
            throw new FileNotFoundException("Editable JSON file does not exist yet.", _editableJsonPath);
        }

        var backupPath = CreateBackup();
        var json = File.ReadAllText(_editableJsonPath, Encoding.UTF8);
        var lookup = BuildTargetLookup(lists, singleItems);
        var current = _db.LoadAllUserEdits();
        var loaded = 0;
        var changed = 0;

        using var doc = JsonDocument.Parse(json);
        JsonElement arr;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            arr = doc.RootElement;
        }
        else if (doc.RootElement.TryGetProperty("entries", out var entriesEl) && entriesEl.ValueKind == JsonValueKind.Array)
        {
            arr = entriesEl;
        }
        else if (doc.RootElement.TryGetProperty("Edits", out var editsEl) && editsEl.ValueKind == JsonValueKind.Array)
        {
            arr = editsEl;
        }
        else
        {
            throw new InvalidDataException("JSON must contain an array or an 'entries' array.");
        }

        foreach (var el in arr.EnumerateArray())
        {
            var rawKey = GetStringProp(el, "listKey") ?? GetStringProp(el, "ListKey");
            var plugin = GetStringProp(el, "plugin") ?? string.Empty;
            var formId = GetStringProp(el, "formId") ?? string.Empty;
            var editorId = GetStringProp(el, "editorId") ?? string.Empty;

            var matched = MatchTarget(lookup, rawKey, plugin, formId, editorId);
            var key = matched?.FormKeyString ?? rawKey;
            if (string.IsNullOrWhiteSpace(key)) continue;

            loaded++;
            var aliasRaw = GetStringProp(el, "alias") ?? GetStringProp(el, "CustomName") ?? string.Empty;
            var descRaw = GetStringProp(el, "description") ?? GetStringProp(el, "CustomDescription") ?? string.Empty;
            current.TryGetValue(key, out var existing);

            // Empty string preserves existing text only if property was omitted; explicit empty string keeps existing too for safety.
            var newAlias = aliasRaw.Trim().Length > 0 ? aliasRaw.Trim() : (existing?.CustomName ?? string.Empty);
            var newDesc = descRaw.Trim().Length > 0 ? descRaw.Trim() : (existing?.CustomDescription ?? string.Empty);

            if (newAlias != (existing?.CustomName ?? string.Empty) || newDesc != (existing?.CustomDescription ?? string.Empty))
            {
                _db.SaveUserEdit(key, newAlias, newDesc);
                changed++;
            }
        }

        return new BulkJsonReloadResult(loaded, changed, backupPath);
    }

    public void ExportCsv(
        string outputPath,
        IReadOnlyList<LeveledListSummary> lists,
        IReadOnlyList<SingleItemSummary>? singleItems = null)
    {
        var edits = _db.LoadAllUserEdits();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", CsvHeader.Select(EscapeCsv)));

        foreach (var l in lists)
        {
            edits.TryGetValue(l.FormKeyString, out var edit);
            var formId = l.FormKeyString.Contains(':') ? l.FormKeyString.Split(':')[0] : l.FormKeyString;
            var row = new[]
            {
                l.WinningPlugin,
                formId,
                l.EditorId,
                l.DefaultName,
                edit?.CustomName ?? string.Empty,
                edit?.CustomDescription ?? string.Empty
            };
            sb.AppendLine(string.Join(",", row.Select(EscapeCsv)));
        }

        if (singleItems is { Count: > 0 })
        {
            foreach (var it in singleItems)
            {
                edits.TryGetValue(it.FormKeyString, out var edit);
                var formId = it.FormKeyString.Contains(':') ? it.FormKeyString.Split(':')[0] : it.FormKeyString;
                var row = new[]
                {
                    it.WinningPlugin,
                    formId,
                    it.EditorId,
                    it.DefaultName,
                    edit?.CustomName ?? string.Empty,
                    edit?.CustomDescription ?? string.Empty
                };
                sb.AppendLine(string.Join(",", row.Select(EscapeCsv)));
            }
        }

        // UTF-8 BOM ensures Excel detects UTF-8 characters properly on double-click open.
        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public CsvImportPreview PreviewCsvImport(
        string csvContent,
        IReadOnlyList<LeveledListSummary> lists,
        IReadOnlyList<SingleItemSummary>? singleItems = null)
    {
        var rows = ParseCsvRows(csvContent);
        if (rows.Count == 0)
        {
            return new CsvImportPreview(0, 0, 0, 0, 0, Array.Empty<CsvImportRowChange>(), ["CSV file is empty."]);
        }

        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToArray();
        var iPlugin = FindCol(header, "plugin");
        var iFormId = FindCol(header, "formid", "form id");
        var iEdid = FindCol(header, "editor id", "editorid");
        var iAlias = FindCol(header, "alias", "custom name", "customname");
        var iDesc = FindCol(header, "description", "custom description", "customdescription");

        if (iAlias < 0 && iDesc < 0)
        {
            return new CsvImportPreview(
                rows.Count - 1, 0, 0, 0, rows.Count - 1,
                Array.Empty<CsvImportRowChange>(),
                ["Header must include 'alias' and/or 'description' columns."]);
        }

        var lookup = BuildTargetLookup(lists, singleItems);
        var current = _db.LoadAllUserEdits();
        var changes = new List<CsvImportRowChange>();
        var issues = new List<string>();
        var unchanged = 0;
        var unknown = 0;
        var broken = 0;

        for (var r = 1; r < rows.Count; r++)
        {
            var cols = rows[r];
            if (cols.Count == 0 || cols.All(string.IsNullOrWhiteSpace)) continue;

            if (cols.Count < Math.Max(iPlugin, Math.Max(iFormId, iEdid)) + 1)
            {
                broken++;
                if (issues.Count < 10) issues.Add($"Row {r + 1}: missing required columns.");
                continue;
            }

            var plugin = iPlugin >= 0 && iPlugin < cols.Count ? UnescapeCsvFormulaPrefix(cols[iPlugin]).Trim() : string.Empty;
            var formId = iFormId >= 0 && iFormId < cols.Count ? UnescapeCsvFormulaPrefix(cols[iFormId]).Trim() : string.Empty;
            var edid = iEdid >= 0 && iEdid < cols.Count ? UnescapeCsvFormulaPrefix(cols[iEdid]).Trim() : string.Empty;

            if (plugin.Length == 0 && formId.Length == 0 && edid.Length == 0)
            {
                broken++;
                if (issues.Count < 10) issues.Add($"Row {r + 1}: no plugin, FormID, or editor ID.");
                continue;
            }

            var matched = MatchTarget(lookup, null, plugin, formId, edid);
            if (matched is null)
            {
                unknown++;
                if (issues.Count < 10) issues.Add($"Row {r + 1}: unknown list or item ({plugin} {formId} {edid}).");
                continue;
            }

            current.TryGetValue(matched.FormKeyString, out var existing);
            var rawAlias = iAlias >= 0 && iAlias < cols.Count ? UnescapeCsvFormulaPrefix(cols[iAlias]).Trim() : string.Empty;
            var rawDesc = iDesc >= 0 && iDesc < cols.Count ? UnescapeCsvFormulaPrefix(cols[iDesc]).Trim() : string.Empty;

            // Empty cell changes nothing!
            var finalAlias = rawAlias.Length > 0 ? rawAlias : (existing?.CustomName ?? string.Empty);
            var finalDesc = rawDesc.Length > 0 ? rawDesc : (existing?.CustomDescription ?? string.Empty);

            if (finalAlias != (existing?.CustomName ?? string.Empty) || finalDesc != (existing?.CustomDescription ?? string.Empty))
            {
                changes.Add(new CsvImportRowChange(matched.FormKeyString, finalAlias, finalDesc));
            }
            else
            {
                unchanged++;
            }
        }

        return new CsvImportPreview(rows.Count - 1, changes.Count, unchanged, unknown, broken, changes, issues);
    }

    public string ApplyCsvImport(CsvImportPreview preview)
    {
        var backupPath = CreateBackup();
        foreach (var ch in preview.Changes)
        {
            _db.SaveUserEdit(ch.ListKey, ch.Alias, ch.Description);
        }
        return backupPath;
    }

    private sealed record TextTarget(
        string FormKeyString,
        string WinningPlugin,
        string? OriginPlugin,
        string EditorId,
        string DefaultName);

    private sealed record TargetLookup(
        Dictionary<string, TextTarget> ByFormKey,
        Dictionary<string, TextTarget> ByEditorId);

    private static TargetLookup BuildTargetLookup(
        IReadOnlyList<LeveledListSummary> lists,
        IReadOnlyList<SingleItemSummary>? singleItems)
    {
        var byFk = new Dictionary<string, TextTarget>(StringComparer.OrdinalIgnoreCase);
        var byEdid = new Dictionary<string, TextTarget>(StringComparer.OrdinalIgnoreCase);

        void Add(TextTarget t)
        {
            byFk.TryAdd(t.FormKeyString, t);
            var id = t.FormKeyString.Contains(':') ? t.FormKeyString.Split(':')[0] : t.FormKeyString;
            if (!string.IsNullOrWhiteSpace(t.OriginPlugin))
                byFk.TryAdd($"{id}:{t.OriginPlugin}", t);
            if (!string.IsNullOrWhiteSpace(t.WinningPlugin))
                byFk.TryAdd($"{id}:{t.WinningPlugin}", t);
            if (!string.IsNullOrWhiteSpace(t.EditorId))
                byEdid.TryAdd(t.EditorId, t);
        }

        foreach (var l in lists)
            Add(new TextTarget(l.FormKeyString, l.WinningPlugin, l.OriginPlugin, l.EditorId, l.DefaultName));

        if (singleItems is not null)
        {
            foreach (var it in singleItems)
                Add(new TextTarget(it.FormKeyString, it.WinningPlugin, null, it.EditorId, it.DefaultName));
        }

        return new TargetLookup(byFk, byEdid);
    }

    private static TextTarget? MatchTarget(
        TargetLookup lookup,
        string? rawKey,
        string plugin,
        string formId,
        string editorId)
    {
        if (!string.IsNullOrWhiteSpace(rawKey) && lookup.ByFormKey.TryGetValue(rawKey.Trim(), out var byRaw))
            return byRaw;
        if (formId.Length > 0 && plugin.Length > 0 && lookup.ByFormKey.TryGetValue($"{formId}:{plugin}", out var byPair))
            return byPair;
        if (editorId.Length > 0 && lookup.ByEditorId.TryGetValue(editorId, out var byEd))
            return byEd;
        return null;
    }

    private static int FindCol(string[] header, params string[] names)
    {
        for (var i = 0; i < header.Length; i++)
        {
            if (names.Contains(header[i], StringComparer.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private static string? GetStringProp(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        return null;
    }

    private static bool IsFormulaTriggerChar(char ch)
        => ch is '=' or '+' or '-' or '@' or '\t' or '\r';

    public static string UnescapeCsvFormulaPrefix(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Length >= 2 && value[0] == '\'' && IsFormulaTriggerChar(value[1]))
        {
            return value[1..];
        }
        return value;
    }

    public static string EscapeCsv(string? value)
    {
        var s = value ?? string.Empty;
        if (s.Length > 0 && IsFormulaTriggerChar(s[0]) &&
            !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            s = "'" + s;
        }
        if (s.IndexOfAny([',', '"', '\r', '\n']) >= 0)
        {
            return $"\"{s.Replace("\"", "\"\"")}\"";
        }
        return s;
    }

    public static List<List<string>> ParseCsvRows(string content)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(content)) return rows;
        if (content[0] == '\uFEFF') content = content[1..];

        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch == '\r')
            {
                if (i + 1 < content.Length && content[i + 1] == '\n') i++;
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else if (ch == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else
            {
                field.Append(ch);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
