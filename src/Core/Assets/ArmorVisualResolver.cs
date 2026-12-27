using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.IO;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;

namespace DragonbornsLedger.Core.Assets;

public sealed record ResolvedShapeAssets(
    string ShapeName,
    uint ShaderType,
    uint ShaderFlags1,
    uint ShaderFlags2,
    IReadOnlyList<ResolvedAsset?> ResolvedTextureSlots,
    IReadOnlyList<string> RawTextureSlots);

public sealed record ResolvedMeshPart(
    FormKey SourceRecordKey,
    string SourcePlugin,
    string EditorId,
    string RequestedMeshPath,
    ResolvedAsset WinningMesh,
    IReadOnlyList<ResolvedShapeAssets> Shapes);

public sealed record ResolvedArmorVisuals(
    FormKey ArmorKey,
    string WinningPlugin,
    string EditorId,
    string DisplayName,
    IReadOnlyList<ResolvedMeshPart> Parts);

public sealed class ArmorVisualResolver
{
    public static readonly FormKey DefaultRaceKey = new(ModKey.FromNameAndExtension("Skyrim.esm"), 0x000019);
    public static readonly FormKey NordRaceKey = new(ModKey.FromNameAndExtension("Skyrim.esm"), 0x013746);

    private readonly record struct ArmaLite(
        FormKey Key,
        string Plugin,
        string EditorId,
        FormKey? RaceKey,
        IReadOnlyList<FormKey> AdditionalRaces,
        string? MaleMesh,
        string? FemaleMesh,
        FormKey? MaleSkinTxst,
        FormKey? FemaleSkinTxst,
        IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> MaleAltTextures,
        IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> FemaleAltTextures);

    private readonly record struct ArmorLite(
        FormKey Key,
        string Plugin,
        string EditorId,
        string Name,
        FormKey? TemplateArmor,
        IReadOnlyList<FormKey> Armatures);

    private readonly record struct TxstLite(
        FormKey Key,
        string?[] Slots);

    private readonly record struct HeadPartLite(
        FormKey Key,
        string Plugin,
        string EditorId,
        HeadPart.TypeEnum? Type,
        string? Mesh,
        FormKey? TextureSet);

    private readonly record struct RaceSkinLite(
        FormKey Key,
        FormKey? SkinArmor,
        FormKey? MaleFaceTxst,
        IReadOnlyList<FormKey> MaleHeadParts);

    private readonly VirtualFileIndex _vfs;
    private readonly Dictionary<FormKey, ArmorLite> _armors = new();
    private readonly Dictionary<FormKey, ArmaLite> _armas = new();
    private readonly Dictionary<FormKey, TxstLite> _txsts = new();
    private readonly Dictionary<FormKey, HeadPartLite> _headParts = new();
    private readonly Dictionary<FormKey, RaceSkinLite> _races = new();

    public int LoadedArmorCount => _armors.Count;
    public int LoadedArmorAddonCount => _armas.Count;
    public int LoadedTextureSetCount => _txsts.Count;

    public IEnumerable<(FormKey Key, string Plugin, string EditorId, string Name)> EnumerateArmors()
    {
        foreach (var a in _armors.Values)
        {
            yield return (a.Key, a.Plugin, a.EditorId, a.Name);
        }
    }

    public ArmorVisualResolver(VirtualFileIndex vfs, string safeAppDataDir, AppLogger? logger = null)
    {
        _vfs = vfs;
        var stringsFolder = vfs.StageWinningStringsFolder(safeAppDataDir);
        var targetLang = ParseMutagenLanguage(vfs.Source.Language);

        foreach (var plugin in vfs.Source.Plugins)
        {
            LoadSinglePlugin(plugin, stringsFolder, targetLang, logger);
        }
    }

    public ResolvedArmorVisuals? ResolveArmor(FormKey armorKey)
    {
        if (!_armors.TryGetValue(armorKey, out var armor))
        {
            return null;
        }

        var armatures = ResolveEffectiveArmatures(armor);
        var parts = new List<ResolvedMeshPart>();

        foreach (var armaKey in armatures)
        {
            if (!_armas.TryGetValue(armaKey, out var arma) || !SupportsHumanRace(arma))
            {
                continue;
            }

            var useMale = !string.IsNullOrWhiteSpace(arma.MaleMesh);
            var rawMesh = useMale ? arma.MaleMesh : arma.FemaleMesh;
            if (string.IsNullOrWhiteSpace(rawMesh))
            {
                continue;
            }

            var winningMesh = ResolveWeight100Mesh(rawMesh);
            if (winningMesh is null)
            {
                continue;
            }

            var altTextures = useMale ? arma.MaleAltTextures : arma.FemaleAltTextures;
            var skinTxst = useMale ? arma.MaleSkinTxst : arma.FemaleSkinTxst;
            var part = BuildResolvedMeshPart(arma.Key, arma.Plugin, arma.EditorId, rawMesh, winningMesh, altTextures, skinTxst);
            if (part is not null)
            {
                parts.Add(part);
            }
        }

        return new ResolvedArmorVisuals(armor.Key, armor.Plugin, armor.EditorId, armor.Name, parts);
    }

    public IReadOnlyList<ResolvedMeshPart> ResolveMaleHumanSkinAndHead()
    {
        var parts = new List<ResolvedMeshPart>();
        RaceSkinLite? race = null;
        if (_races.TryGetValue(NordRaceKey, out var nord))
        {
            race = nord;
        }
        else if (_races.TryGetValue(DefaultRaceKey, out var def))
        {
            race = def;
        }

        if (race?.SkinArmor is { } skinKey)
        {
            var skinVis = ResolveArmor(skinKey);
            if (skinVis is not null)
            {
                parts.AddRange(skinVis.Parts);
            }
        }

        if (race is not null)
        {
            foreach (var hpKey in race.Value.MaleHeadParts)
            {
                if (!_headParts.TryGetValue(hpKey, out var hp) || string.IsNullOrWhiteSpace(hp.Mesh))
                {
                    continue;
                }

                if (hp.Type is not (HeadPart.TypeEnum.Face or HeadPart.TypeEnum.Eyes or HeadPart.TypeEnum.Eyebrows))
                {
                    continue;
                }

                var winningMesh = ResolveWeight100Mesh(hp.Mesh);
                if (winningMesh is null)
                {
                    continue;
                }

                var txst = hp.TextureSet ?? (hp.Type == HeadPart.TypeEnum.Face ? race.Value.MaleFaceTxst : null);
                var part = BuildResolvedMeshPart(
                    hp.Key,
                    hp.Plugin,
                    hp.EditorId,
                    hp.Mesh,
                    winningMesh,
                    Array.Empty<(string, int, FormKey)>(),
                    txst);
                if (part is not null)
                {
                    parts.Add(part);
                }
            }
        }

        return parts;
    }

    public ResolvedAsset? ResolveWeight100Mesh(string rawMeshPath)
    {
        var norm = NifTextureScanner.NormalizeMeshPath(rawMeshPath);
        if (norm.Length == 0)
        {
            return null;
        }

        if (norm.EndsWith("_0.nif", StringComparison.OrdinalIgnoreCase))
        {
            var weight100 = norm[..^6] + "_1.nif";
            var res100 = _vfs.Resolve(weight100);
            if (res100 is not null)
            {
                return res100;
            }
        }

        var exact = _vfs.Resolve(norm);
        if (exact is not null)
        {
            return exact;
        }

        if (norm.EndsWith(".nif", StringComparison.OrdinalIgnoreCase) &&
            !norm.EndsWith("_1.nif", StringComparison.OrdinalIgnoreCase))
        {
            var try1 = norm[..^4] + "_1.nif";
            return _vfs.Resolve(try1);
        }

        return null;
    }

    private ResolvedMeshPart? BuildResolvedMeshPart(
        FormKey recKey,
        string pluginName,
        string editorId,
        string requestedMesh,
        ResolvedAsset winningMesh,
        IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> altTextures,
        FormKey? skinTxstKey)
    {
        if (!_vfs.TryReadAllBytes(winningMesh.RelativePath, out var nifBytes, out _))
        {
            return null;
        }

        var scanned = NifTextureScanner.ScanShapes(nifBytes);
        var shapeList = new List<ResolvedShapeAssets>(scanned.Count);

        for (var idx = 0; idx < scanned.Count; idx++)
        {
            var sh = scanned[idx];
            var rawSlots = new string[Math.Max(9, sh.TextureSlots.Count)];
            for (var s = 0; s < sh.TextureSlots.Count; s++)
            {
                rawSlots[s] = sh.TextureSlots[s];
            }

            // Apply skin TextureSet override when shape uses SkinTint (1), Facegen (2), or FacegenRGBTint (5) or empty diffuse
            var isSkinShader = sh.ShaderType is 1 or 2 or 5;
            if (skinTxstKey is { } skKey &&
                _txsts.TryGetValue(skKey, out var skTxst) &&
                (isSkinShader || string.IsNullOrWhiteSpace(rawSlots[0])))
            {
                OverlayTxstSlots(rawSlots, skTxst, isSkinShader);
            }

            // Apply AlternateTextures matching by shape name (or 3D index fallback)
            foreach (var alt in altTextures)
            {
                var nameMatches = !string.IsNullOrEmpty(alt.ShapeName) &&
                    alt.ShapeName.Equals(sh.ShapeName, StringComparison.OrdinalIgnoreCase);
                var indexMatches = string.IsNullOrEmpty(alt.ShapeName) && alt.Index == idx;
                if ((nameMatches || indexMatches) && _txsts.TryGetValue(alt.Txst, out var altTxst))
                {
                    OverlayTxstSlots(rawSlots, altTxst, isSkinShader);
                }
            }

            var resolvedSlots = new ResolvedAsset?[rawSlots.Length];
            for (var s = 0; s < rawSlots.Length; s++)
            {
                var normSlot = NifTextureScanner.NormalizeTextureSlotPath(rawSlots[s]);
                if (normSlot.Length > 0)
                {
                    resolvedSlots[s] = _vfs.Resolve(normSlot);
                }
            }

            shapeList.Add(new ResolvedShapeAssets(
                sh.ShapeName,
                sh.ShaderType,
                sh.ShaderFlags1,
                sh.ShaderFlags2,
                resolvedSlots,
                rawSlots));
        }

        return new ResolvedMeshPart(recKey, pluginName, editorId, requestedMesh, winningMesh, shapeList);
    }

    private static void OverlayTxstSlots(string[] rawSlots, TxstLite txst, bool isSkinShader)
    {
        // Bethesda TXST (TX00..TX07) -> NIF BSShaderTextureSet (0..7) mapping:
        // TX00 Diffuse -> 0
        // TX01 NormalOrGloss -> 1
        // TX02 EnvironmentMaskOrSubsurfaceTint -> 2 for Skin shaders, 5 for standard/env/PBR (_rmaos)
        // TX03 GlowOrDetailMap -> 2 (or 3 if skin already occupied 2)
        // TX04 Height -> 3
        // TX05 Environment -> 4 (cubemap)
        // TX06 Multilayer -> 6 (multilayer / PBR fuzz)
        // TX07 BacklightMaskOrSpecular -> 7
        if (!string.IsNullOrWhiteSpace(txst.Slots[0]))
        {
            var newDiff = txst.Slots[0]!;
            rawSlots[0] = newDiff;

            // General rule for non-PBR TXST applied to a PBR mesh:
            // If TXST replaces diffuse with a non-PBR path and does not supply TX02 (_rmaos),
            // clear any inherited PBR _rmaos in slot 5 so the shape shades as Classic.
            if (!newDiff.Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) &&
                !newDiff.Contains("/pbr/", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(txst.Slots[2]) &&
                rawSlots.Length > 5 &&
                !string.IsNullOrWhiteSpace(rawSlots[5]) &&
                (rawSlots[5].Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) ||
                 rawSlots[5].EndsWith("_rmaos.dds", StringComparison.OrdinalIgnoreCase)))
            {
                rawSlots[5] = string.Empty;
            }
        }

        if (!string.IsNullOrWhiteSpace(txst.Slots[1])) rawSlots[1] = txst.Slots[1]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[2])) rawSlots[isSkinShader ? 2 : 5] = txst.Slots[2]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[3])) rawSlots[2] = txst.Slots[3]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[4])) rawSlots[3] = txst.Slots[4]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[5])) rawSlots[4] = txst.Slots[5]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[6]) && rawSlots.Length > 6) rawSlots[6] = txst.Slots[6]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[7]) && rawSlots.Length > 7) rawSlots[7] = txst.Slots[7]!;
    }

    private IReadOnlyList<FormKey> ResolveEffectiveArmatures(ArmorLite armor)
    {
        if (armor.Armatures.Count > 0)
        {
            return armor.Armatures;
        }

        var cur = armor.TemplateArmor;
        var visited = new HashSet<FormKey> { armor.Key };
        while (cur is { } tKey && visited.Add(tKey) && _armors.TryGetValue(tKey, out var tmpl))
        {
            if (tmpl.Armatures.Count > 0)
            {
                return tmpl.Armatures;
            }
            cur = tmpl.TemplateArmor;
        }

        return Array.Empty<FormKey>();
    }

    private static bool SupportsHumanRace(ArmaLite arma)
    {
        if (arma.RaceKey is null || arma.RaceKey == DefaultRaceKey || arma.RaceKey == NordRaceKey)
        {
            return true;
        }

        for (var i = 0; i < arma.AdditionalRaces.Count; i++)
        {
            var r = arma.AdditionalRaces[i];
            if (r == DefaultRaceKey || r == NordRaceKey)
            {
                return true;
            }
        }

        return false;
    }

    private void LoadSinglePlugin(PluginEntry plugin, string stringsFolder, Language targetLang, AppLogger? logger)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                var readParams = new BinaryReadParameters
                {
                    StringsParam = new StringsReadParameters
                    {
                        StringsFolderOverride = stringsFolder,
                        TargetLanguage = targetLang
                    }
                };

                using var mod = SkyrimMod.CreateFromBinaryOverlay(
                    new ModPath(ModKey.FromFileName(plugin.FileName), plugin.FullPath),
                    SkyrimRelease.SkyrimSE,
                    readParams);

                foreach (var txst in mod.TextureSets)
                {
                    if (txst.IsDeleted) continue;
                    var slots = new string?[8];
                    slots[0] = txst.Diffuse?.GivenPath;
                    slots[1] = txst.NormalOrGloss?.GivenPath;
                    slots[2] = txst.EnvironmentMaskOrSubsurfaceTint?.GivenPath;
                    slots[3] = txst.GlowOrDetailMap?.GivenPath;
                    slots[4] = txst.Height?.GivenPath;
                    slots[5] = txst.Environment?.GivenPath;
                    slots[6] = txst.Multilayer?.GivenPath;
                    slots[7] = txst.BacklightMaskOrSpecular?.GivenPath;
                    _txsts[txst.FormKey] = new TxstLite(txst.FormKey, slots);
                }

                foreach (var arma in mod.ArmorAddons)
                {
                    if (arma.IsDeleted) continue;
                    var addRaces = arma.AdditionalRaces.Select(r => r.FormKey).ToArray();
                    var mAlt = ExtractAltTextures(arma.WorldModel?.Male);
                    var fAlt = ExtractAltTextures(arma.WorldModel?.Female);
                    FormKey? mSkin = arma.SkinTexture?.Male is { IsNull: false } ms ? ms.FormKey : null;
                    FormKey? fSkin = arma.SkinTexture?.Female is { IsNull: false } fsKey ? fsKey.FormKey : null;

                    _armas[arma.FormKey] = new ArmaLite(
                        arma.FormKey,
                        plugin.FileName,
                        arma.EditorID ?? string.Empty,
                        arma.Race.IsNull ? null : arma.Race.FormKey,
                        addRaces,
                        arma.WorldModel?.Male?.File.GivenPath,
                        arma.WorldModel?.Female?.File.GivenPath,
                        mSkin,
                        fSkin,
                        mAlt,
                        fAlt);
                }

                foreach (var armo in mod.Armors)
                {
                    if (armo.IsDeleted) continue;
                    var name = ResolveTranslatedString(armo.Name, targetLang) ?? armo.EditorID ?? armo.FormKey.ToString();
                    _armors[armo.FormKey] = new ArmorLite(
                        armo.FormKey,
                        plugin.FileName,
                        armo.EditorID ?? string.Empty,
                        name,
                        armo.TemplateArmor.IsNull ? null : armo.TemplateArmor.FormKey,
                        armo.Armature.Select(a => a.FormKey).ToArray());
                }

                if (plugin.FileName.Equals("Skyrim.esm", StringComparison.OrdinalIgnoreCase) ||
                    _races.Count > 0)
                {
                    foreach (var hp in mod.HeadParts)
                    {
                        if (hp.IsDeleted) continue;
                        _headParts[hp.FormKey] = new HeadPartLite(
                            hp.FormKey,
                            plugin.FileName,
                            hp.EditorID ?? string.Empty,
                            hp.Type,
                            hp.Model?.File.GivenPath,
                            hp.TextureSet.IsNull ? null : hp.TextureSet.FormKey);
                    }

                    foreach (var race in mod.Races)
                    {
                        if (race.IsDeleted) continue;
                        if (race.FormKey != NordRaceKey && race.FormKey != DefaultRaceKey)
                        {
                            continue;
                        }

                        var mHead = race.HeadData?.Male;
                        var hps = mHead?.HeadParts
                            .Where(p => p.Head is { IsNull: false })
                            .Select(p => p.Head.FormKey)
                            .ToArray() ?? Array.Empty<FormKey>();
                        FormKey? mFaceTxst = mHead?.DefaultFaceTexture is { IsNull: false } dft ? dft.FormKey : null;

                        _races[race.FormKey] = new RaceSkinLite(
                            race.FormKey,
                            race.Skin.IsNull ? null : race.Skin.FormKey,
                            mFaceTxst,
                            hps);
                    }
                }

                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(150 * attempt);
            }
            catch (Exception ex)
            {
                logger?.LogSkippedPlugin(plugin.FileName, ex.Message);
                return;
            }
        }
    }

    private static IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> ExtractAltTextures(IModelGetter? model)
    {
        if (model?.AlternateTextures is not { Count: > 0 } alts)
        {
            return Array.Empty<(string, int, FormKey)>();
        }

        return alts
            .Where(a => !a.NewTexture.IsNull)
            .Select(a => (a.Name ?? string.Empty, a.Index, a.NewTexture.FormKey))
            .ToArray();
    }

    public static string? ResolveTranslatedString(ITranslatedStringGetter? str, Language targetLanguage)
    {
        if (str is null)
        {
            return null;
        }

        if (str.TryLookup(targetLanguage, out var localized) && !string.IsNullOrWhiteSpace(localized))
        {
            return localized;
        }

        if (targetLanguage != Language.English &&
            str.TryLookup(Language.English, out var english) &&
            !string.IsNullOrWhiteSpace(english))
        {
            return english;
        }

        return string.IsNullOrWhiteSpace(str.String) ? null : str.String;
    }

    public static Language ParseMutagenLanguage(string? rawLanguage)
    {
        if (string.IsNullOrWhiteSpace(rawLanguage))
        {
            return Language.English;
        }

        return rawLanguage.Trim().ToUpperInvariant() switch
        {
            "FRENCH" => Language.French,
            "GERMAN" => Language.German,
            "ITALIAN" => Language.Italian,
            "SPANISH" => Language.Spanish,
            "POLISH" => Language.Polish,
            "RUSSIAN" => Language.Russian,
            "JAPANESE" => Language.Japanese,
            "CHINESE" => Language.Chinese,
            _ => Language.English
        };
    }
}
