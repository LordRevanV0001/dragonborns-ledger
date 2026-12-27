using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Vfs;

namespace DragonbornsLedger.Render;

public sealed class BlenderArmorRenderer : IArmorRenderer
{
    private readonly string _blenderExePath;
    private readonly string _scriptPath;
    private readonly DdsTextureDecoder _textureDecoder;
    private readonly bool _forceCpu;

    public string RendererName => _forceCpu ? "Blender 5.2.6 (CPU)" : "Blender 5.2.6";
    public string RendererVersion => "blender-5.2.6-1.0";
    public string LastDeviceUsed { get; private set; } = "Unknown";
    public long PeakCombinedWorkingSetBytes { get; private set; }

    public BlenderArmorRenderer(
        string blenderExePath,
        string? scriptPath = null,
        bool forceCpu = false,
        DdsTextureDecoder? textureDecoder = null)
    {
        _blenderExePath = blenderExePath;
        _forceCpu = forceCpu;
        _textureDecoder = textureDecoder ?? new DdsTextureDecoder(maxCachedTextures: 32);
        _scriptPath = scriptPath ?? ResolveDefaultScriptPath();
    }

    public ArmorRenderResult Render(
        ArmorRenderRequest request,
        VirtualFileIndex vfs,
        AppLogger? logger = null)
    {
        var sw = Stopwatch.StartNew();
        var cacheKey = RenderCacheKeyBuilder.Compute(request, vfs, RendererVersion);
        var localSkipped = new List<SkippedShapeEntry>();

        if (!File.Exists(_blenderExePath))
        {
            return new ArmorRenderResult(
                false, cacheKey, new Dictionary<string, byte[]>(),
                sw.Elapsed.TotalMilliseconds, 0, 0,
                $"Blender executable not found at '{_blenderExePath}'.", localSkipped);
        }

        List<ExtractedShape> shapes;
        try
        {
            shapes = NifSceneExtractor.ExtractScene(request, vfs, logger, localSkipped);
        }
        catch (Exception ex)
        {
            logger?.Error($"Failed to extract geometry for Blender render '{request.Label}'.", ex);
            return new ArmorRenderResult(
                false, cacheKey, new Dictionary<string, byte[]>(),
                sw.Elapsed.TotalMilliseconds, 0, 0,
                $"Mesh extraction error: {ex.Message}", localSkipped);
        }
        if (shapes.Count == 0)
        {
            return new ArmorRenderResult(
                false, cacheKey, new Dictionary<string, byte[]>(),
                sw.Elapsed.TotalMilliseconds, 0, 0,
                "No visible armor geometry remained after filtering.", localSkipped);
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "llv_blender_" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tempDir);

        try
        {
            var exportedTex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? ExportTexPng(Core.Sources.ResolvedAsset? asset, bool forceOpaqueAlpha = false)
            {
                if (asset is null) return null;
                var mapKey = $"{asset.RelativePath}:opaque={forceOpaqueAlpha}";
                if (exportedTex.TryGetValue(mapKey, out var existing))
                {
                    return existing;
                }

                var key = $"{vfs.Source.SourceId}:{asset.RelativePath}@{asset.ProviderName}";
                var decoded = _textureDecoder.DecodeOrGetCached(
                    key,
                    (off, len) => vfs.TryReadRange(asset.RelativePath, off, len, out var sl) ? sl : null,
                    () => vfs.TryReadAllBytes(asset.RelativePath, out var b, out _) ? b : null,
                    targetMinDimension: 1024,
                    maxDimensionCap: 2048);
                if (decoded is null) return null;

                byte[] pixels = decoded.Rgba;
                if (forceOpaqueAlpha)
                {
                    pixels = (byte[])decoded.Rgba.Clone();
                    for (var p = 3; p < pixels.Length; p += 4)
                    {
                        pixels[p] = 255;
                    }
                }

                var pngPath = Path.Combine(tempDir, $"tex_{exportedTex.Count}.png");
                File.WriteAllBytes(pngPath, ImageCodec.EncodePng(pixels, decoded.Width, decoded.Height));
                exportedTex[mapKey] = pngPath;
                return pngPath;
            }

            var shapeEntries = new List<object>();
            var totalTris = 0;
            for (var i = 0; i < shapes.Count; i++)
            {
                var sh = shapes[i];
                var forceOpaque = sh.AlphaTestThreshold < 0 && sh.MaterialKind != ShapeMaterialKind.EffectGlow;
                var diffPng = ExportTexPng(sh.DiffuseAsset, forceOpaqueAlpha: forceOpaque);
                if (diffPng is null) continue;

                var meshBinPath = Path.Combine(tempDir, $"shape_{i}.bin");
                WriteMeshBin(meshBinPath, sh);
                totalTris += sh.Triangles.Length / 3;

                shapeEntries.Add(new
                {
                    name = sh.ShapeName,
                    meshBin = meshBinPath,
                    kind = sh.MaterialKind.ToString(),
                    isModelSpaceNormal = sh.IsModelSpaceNormal,
                    isEnvMap = sh.IsEnvironmentMapped,
                    alphaThreshold = sh.AlphaTestThreshold,
                    emissiveColor = new[] { sh.EmissiveColor.X, sh.EmissiveColor.Y, sh.EmissiveColor.Z },
                    emissiveMult = sh.EmissiveMultiple,
                    diffusePng = diffPng,
                    normalPng = ExportTexPng(sh.NormalAsset),
                    rmaosPng = sh.MaterialKind == ShapeMaterialKind.Pbr ? ExportTexPng(sh.RmaosOrEnvMaskAsset) : null,
                    glowPng = ExportTexPng(sh.GlowAsset)
                });
            }

            var viewDefs = request.Mode == RenderMode.FullSet
                ? new (string Name, float Angle)[]
                {
                    (RenderViewNames.Front, MathF.PI),
                    (RenderViewNames.Side, MathF.PI * 1.5f),
                    (RenderViewNames.Back, 0f)
                }
                : [(RenderViewNames.Single, MathF.PI + 0.28f)];

            var viewJson = viewDefs.Select(v => new
            {
                name = v.Name,
                angle = v.Angle,
                outputJpeg = Path.Combine(tempDir, $"out_{v.Name}.jpg")
            }).ToArray();

            var metaOut = Path.Combine(tempDir, "meta.json");
            var jobPath = Path.Combine(tempDir, "job.json");
            File.WriteAllText(jobPath, JsonSerializer.Serialize(new
            {
                width = request.Width,
                height = request.Height,
                forceCpu = _forceCpu,
                metaOut,
                shapes = shapeEntries,
                views = viewJson
            }));

            var psi = new ProcessStartInfo(_blenderExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--background");
            psi.ArgumentList.Add("--factory-startup");
            psi.ArgumentList.Add("--python");
            psi.ArgumentList.Add(_scriptPath);
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(jobPath);

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start Blender process.");

            // Sample combined working set while Blender runs
            var selfProc = Process.GetCurrentProcess();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            while (!proc.WaitForExit(150))
            {
                try
                {
                    proc.Refresh();
                    selfProc.Refresh();
                    var combined = selfProc.WorkingSet64 + proc.WorkingSet64;
                    if (combined > PeakCombinedWorkingSetBytes)
                    {
                        PeakCombinedWorkingSetBytes = combined;
                    }
                }
                catch
                {
                    // Process exited during refresh.
                }
            }

            Task.WaitAll(stdoutTask, stderrTask);
            if (proc.ExitCode != 0)
            {
                return new ArmorRenderResult(
                    false, cacheKey, new Dictionary<string, byte[]>(),
                    sw.Elapsed.TotalMilliseconds, 0, 0,
                    $"Blender exited with code {proc.ExitCode}: {stderrTask.Result}", localSkipped);
            }

            if (File.Exists(metaOut))
            {
                using var md = JsonDocument.Parse(File.ReadAllText(metaOut));
                if (md.RootElement.TryGetProperty("device", out var dv))
                {
                    LastDeviceUsed = dv.GetString() ?? "Unknown";
                }
            }

            var views = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in viewJson)
            {
                if (File.Exists(v.outputJpeg))
                {
                    views[v.name] = File.ReadAllBytes(v.outputJpeg);
                }
            }

            return new ArmorRenderResult(
                views.Count == viewJson.Length,
                cacheKey,
                views,
                sw.Elapsed.TotalMilliseconds,
                shapeEntries.Count,
                totalTris,
                views.Count == viewJson.Length ? null : "Blender did not produce all expected output images.",
                localSkipped);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void WriteMeshBin(string path, ExtractedShape sh)
    {
        var vCount = sh.Positions.Length;
        var tCount = sh.Triangles.Length / 3;
        var hasVc = sh.VertexColors is not null && sh.VertexColors.Length >= vCount;
        var vStride = hasVc ? 36 : 20;
        var buf = new byte[12 + vCount * vStride + tCount * 12];
        var span = buf.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[..4], (uint)vCount);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), (uint)tCount);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8, 4), hasVc ? 1u : 0u);
        var o = 12;
        for (var i = 0; i < vCount; i++)
        {
            var p = sh.Positions[i];
            var uv = i < sh.Uvs.Length ? sh.Uvs[i] : default;
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o, 4), p.X);
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o + 4, 4), p.Y);
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o + 8, 4), p.Z);
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o + 12, 4), uv.X);
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o + 16, 4), uv.Y);
            o += 20;
            if (hasVc)
            {
                var vc = sh.VertexColors![i];
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o, 4), vc.X);
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o + 4, 4), vc.Y);
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o + 8, 4), vc.Z);
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(o + 12, 4), vc.W);
                o += 16;
            }
        }
        for (var i = 0; i < tCount * 3; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(o, 4), (uint)sh.Triangles[i]);
            o += 4;
        }
        File.WriteAllBytes(path, buf);
    }

    private static string ResolveDefaultScriptPath()
    {
        var candidate = Path.Combine(AppContext.BaseDirectory, "blender", "render_job.py");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var srcScript = Path.Combine(dir.FullName, "src", "Render", "blender", "render_job.py");
            if (File.Exists(srcScript))
            {
                return srcScript;
            }
            dir = dir.Parent;
        }

        return candidate;
    }
}
