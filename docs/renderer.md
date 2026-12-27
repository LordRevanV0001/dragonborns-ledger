# Renderer

Dragonborn's Ledger uses a built-in pure C# CPU software renderer (`src/Render/`). No external 3D program or GPU shader API is required.

## Pipeline: Mesh to JPEG

1. **Extract geometry (`NifSceneExtractor`):** Reads winning NIF meshes (zeroed BodySlide base meshes by default for armor/bodies, or record model paths for weapons/ammo/jewelry/shields), applies texture-set overrides (`TXST`), filters unwanted helper shapes (for example scabbards/sheaths, blood overlays, embedded body skin in single-piece renders, and quivers on ammo fallbacks), and resolves diffuse, normal, glow, and PBR RMAOS/environment mask assets.
2. **Load skeleton (`SkeletonPoseLoader`):** Reads the winning `skeleton.nif` or `skeleton_female.nif` and builds a map of bone world matrices.
3. **Apply skinning and pose (`NifSceneExtractor`):** Skinned vertices use bone skinning (`sum(weight * boneWorld * skinToBone)` from `NiSkinData`) without applying the shape's own transform on top. Unskinned shapes use their node hierarchy world transform.
4. **Orient object (`SoftwareArmorRenderer`):** Applies weapon, shield, or jewelry display orientation (details below).
5. **Decode textures (`DdsTextureDecoder`):** Streams the target mipmap directly from loose DDS files (reading only the 148-byte header and target mip range), falling back to a single-buffer decode for BSAs.
6. **Rasterize at 2× SSAA (`SoftwareArmorRenderer.RenderSingleAngleJpeg`):** Rasterizes triangles into a G-buffer and depth buffer in parallel horizontal bands:
   - **Pass 1:** Opaque and alpha-test cutout shapes.
   - **Pass 2:** Alpha-blended cloth/trim layers and additive `BSEffectShaderProperty` glow shapes.
   - **Pass 3:** Deferred GGX lighting, screen-space depth-crease ambient occlusion, ACES filmic tone mapping, and sRGB gamma conversion over the `#2f3335` studio background (with subtle center lift).
7. **Downsample and encode (`ImageCodec`):** Downsamples 2× back to the requested output size and encodes a JPEG (quality `92`).

## Texture Decoding

`DdsTextureDecoder` decodes BC-compressed textures via `BCnEncoder.Net` and supports uncompressed 24-bit and 32-bit RGB/BGR DDS files. For loose files, it reads only the header and the chosen mipmap bytes to keep memory usage low.

## Lighting Model

Each opaque pixel stores albedo, world normal, roughness, metallic, ambient occlusion, specular dielectric F0, and emissive RGB in a 14-float G-buffer. Pass 3 shades pixels with:

- Four directional lights (warm key, cool fill, rim, and back bounce) using a GGX microfacet BRDF with Schlick Fresnel.
- A hemisphere ambient term and simple sky/horizon reflection approximation.
- Screen-space depth-crease AO sampled across 24 radial offsets (radii `6`, `14`, and `30` in 2× SSAA space).
- ACES filmic tone mapping (`(x * (2.51x + 0.03)) / (x * (2.43x + 0.59) + 0.14)`) followed by `pow(mapped, 1 / 2.2)`.

## PBR vs Classic Materials

`NifSceneExtractor` classifies each shape into `ShapeMaterialKind`:

- **`Skin`:** Shader type `5`, or character skin textures outside eyes/brows/hair. Uses a warmer skin albedo tint, fixed roughness `0.50`, and blends model-space normal maps (`_msn.dds` or shader flag) with smooth vertex normals.
- **`Pbr`:** Non-skin shapes with a slot-5 texture (`rmaosOrMaskAsset`) located under `\pbr\`, ending in `_rmaos.dds`, or carrying shader flag `0x00800000`. Reads roughness (`R`), metallic (`G`), ambient occlusion (`B`), and dielectric specular (`A`) directly from the RMAOS map.
- **`Classic`:** Derives roughness and dielectric specular from the normal map alpha channel. If environment mapping is enabled (shader type `1` or flag `0x00000080`), scales metallic from the environment mask or normal alpha and `EnvironmentMapScale`.
- **`EffectGlow`:** Shapes with `BSEffectShaderProperty`.

## Transparency and Glow

- **Alpha-test cutout:** `NiAlphaProperty` with test flag `0x0200` discards pixels whose diffuse alpha is at or below `Threshold`.
- **Alpha-blended overlays:** `NiAlphaProperty` with blend flag `0x0001` (when `lighting.Alpha < 0.98`) blends over existing opaque geometry in Pass 2.
- **Emissive glow maps:** Classic/PBR shapes with glow shader type `2` or flag `0x00000040` add their glow map (or tinted albedo when no glow map is present) to the emissive G-buffer channels.
- **Additive `EffectGlow` billboards:** Only non-zero RGB energy is accumulated into the emissive channels; `EffectGlow` never marks empty background pixels as opaque, so black/transparent billboard corners do not paint dark boxes over the background. Pass 3 composites any emissive energy over empty background pixels using ACES tone mapping.

## Framing and Stray-Piece Filtering

`SoftwareArmorRenderer.ComputeBoundsAndFraming` projects the vertices at the viewing angle and scales them to fill:

- `82%` of the frame for weapons (`RenderMode.Weapon`).
- `84%` of the frame for jewelry (`IsJewelry = true`).
- `92%` of the frame for armor, clothing, shields, and full sets.

For `RenderMode.SinglePiece` and `RenderMode.Weapon`, `CollectFramingVertices` and `ComputeFramingVertexMask` ignore tiny far-away stray shapes (`diag < 0.30 * maxDiag` and `distance > 1.20 * maxDiag`) and tiny far-away welded connected components (`diag < 0.25 * maxDiag` and `distance > 1.20 * maxDiag`). Equal-sized parts (such as pairs of boots or gauntlets) and small nearby details (such as a clasp on a pendant) are always kept.

## Orientation Rules

### Weapons
- Oriented vertically along the longest axis with the grip at the bottom (arrows/bolts tip-up; bows upright).
- Flat placeholder meshes (≤4 triangles with minimum extent `< 0.05`, or max extent `< 1.5`) return `"No visible weapon model"` instead of rendering a disc (`IsPlaceholderFlatWeaponMesh`).
- Views: `front` and on-demand `back`.

### Shields (`TryComputeShieldOrientationMatrix`)
- Uses PCA to find the shield plane normal (`e3`) and longest in-plane axis (`e1`).
- Flat shields (`|e3.Z| >= 0.35`) face `-Z` toward the camera; upright shields keep `+Y`.
- Defaults to the mesh's own equipped up axis projected onto the shield plane.
- For elongated shields (`aspect >= 1.12`) whose long axis is `> 20°` from equipped up **and** either `eqAspect < 1.0` or `eqAspect < 0.75 * aspect`, rotates the long axis vertical:
  - Tilt `<= 75°`: chooses the smaller rotation from equipped up.
  - Tilt `> 75°` (near 90°): compares outer-half widths (`±0.15 * span1`) and places the wider half on top, narrowing end down; if within `5%`, rotates deterministically toward `equippedRight`.

### Rings (`TryComputeRingOrientationMatrix`)
- Detects raised gems/settings extending `>= 1.12x` past the median band radius.
- For 180°-symmetric twin-crest signet rings, uses the double-angle nematic vector `(cos 2θ, sin 2θ)` to align one crest toward the camera.
- For flat flush signet plates (radius close to the band), checks in-plane centroid offset (`>= 0.18 * medianDist`) paired with an angular axial-width spike (`>= 1.50x`) or vertex-density spike (`>= 2.5x`).
- Tilts oriented gem/signet rings `~32°` up and `~25°` yaw so both the face and part of the band are visible. Plain circular bands keep the default ring tilt.

## Known Limits

- No physics simulation (HDT/SMP capes, hair, or skirts render in their static mesh pose).
- No dynamic face morphs, warpaint overlays, or runtime shader effects.
- Complex multi-pass animated NIF controllers (such as spinning particles or scrolling UV effects) render at their static base frame.
- A few non-standard shield meshes with painted asymmetrical emblems or diagonal sculpting may still appear rotated relative to their artwork.
- Non-standard DDS formats or corrupted textures fail cleanly with `"Couldn't draw this armor"` / `"Couldn't draw this weapon"` and a **Try again** button.
