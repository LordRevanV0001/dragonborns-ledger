using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Render;

namespace DragonbornsLedger.Core.Tests;

public class WeaponRenderTests
{
    [Theory]
    [InlineData("Scb", false, "Scabbard")]
    [InlineData("IronSword_Scb", false, "Scabbard")]
    [InlineData("SteelBlade Scb", false, "Scabbard")]
    [InlineData("LeatherScabbard:0", false, "Scabbard")]
    [InlineData("WeaponSheath", false, "Scabbard")]
    [InlineData("EdgeBlood", false, "BloodEffect")]
    [InlineData("BloodEdge01", false, "BloodEffect")]
    [InlineData("1stPersonAkaviriKatana:0", false, null)]
    [InlineData("Quiver", true, "Quiver")]
    [InlineData("IronArrowQuiver:0", true, "Quiver")]
    [InlineData("Quiver", false, null)]
    [InlineData("IronSword", false, null)]
    [InlineData("Blade", false, null)]
    [InlineData("Grip", false, null)]
    [InlineData("BowMesh", false, null)]
    [InlineData("CrossbowStock", false, null)]
    public void GetWeaponShapeSkipReason_MatchesExpectedRule(string shapeName, bool isAmmoFallback, string? expected)
    {
        var actual = NifSceneExtractor.GetWeaponShapeSkipReason(shapeName, isAmmoFallback);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ComputeWeaponOrientationMatrix_AlignsSwordAlongZWithGripAtBottom()
    {
        // Sword lying along +Y from grip at origin (0,0,0) to tip at (0,80,0), blade width along X (-4..4).
        var verts = new List<Vector3>
        {
            new(-1f, 0f, -0.5f), new(1f, 0f, 0.5f),
            new(-4f, 15f, -0.5f), new(4f, 15f, 0.5f),
            new(-2f, 50f, -0.3f), new(2f, 50f, 0.3f),
            new(0f, 80f, 0f)
        };

        var rot = SoftwareArmorRenderer.ComputeWeaponOrientationMatrix(verts, WeaponCategory.Sword);
        var grip = Vector3.Transform(new Vector3(0f, 0f, 0f), rot);
        var tip = Vector3.Transform(new Vector3(0f, 80f, 0f), rot);
        var widthA = Vector3.Transform(new Vector3(-4f, 15f, 0f), rot);
        var widthB = Vector3.Transform(new Vector3(4f, 15f, 0f), rot);

        // Longest axis vertical (+Z), tip strictly above grip, grip near bottom.
        Assert.True(tip.Z > grip.Z + 70f, $"Expected tip Z ({tip.Z}) >> grip Z ({grip.Z})");
        // Broadside blade width faces camera along X.
        Assert.True(MathF.Abs(widthB.X - widthA.X) > 6f, $"Expected blade width along X, got {MathF.Abs(widthB.X - widthA.X)}");
    }

    [Fact]
    public void ComputeWeaponOrientationMatrix_FlipsUpsideDownWeaponSoGripIsAtBottom()
    {
        // Upside-down sword extending toward -Y from origin (0,0,0) to tip at (0,-75,0).
        var verts = new List<Vector3>
        {
            new(-1f, 0f, -0.5f), new(1f, 0f, 0.5f),
            new(-3f, -12f, -0.5f), new(3f, -12f, 0.5f),
            new(-1.5f, -45f, -0.3f), new(1.5f, -45f, 0.3f),
            new(0f, -75f, 0f)
        };

        var rot = SoftwareArmorRenderer.ComputeWeaponOrientationMatrix(verts, WeaponCategory.Sword);
        var grip = Vector3.Transform(new Vector3(0f, 0f, 0f), rot);
        var tip = Vector3.Transform(new Vector3(0f, -75f, 0f), rot);

        Assert.True(tip.Z > grip.Z + 65f, $"Expected flipped tip Z ({tip.Z}) >> grip Z ({grip.Z})");
    }

    [Fact]
    public void ComputeWeaponOrientationMatrix_KeepsSymmetricBowUprightWithCurveBroadside()
    {
        // Bow stave along Z (-60..+60), limbs curving toward -Y (0..-18), thin along X (-1..1).
        var verts = new List<Vector3>
        {
            new(-1f, 0f, 0f), new(1f, 0f, 0f),
            new(-1f, -5f, 30f), new(1f, -5f, -30f),
            new(-0.8f, -16f, 60f), new(0.8f, -16f, -60f)
        };

        var rot = SoftwareArmorRenderer.ComputeWeaponOrientationMatrix(verts, WeaponCategory.Bow);
        var topTip = Vector3.Transform(new Vector3(0f, -16f, 60f), rot);
        var botTip = Vector3.Transform(new Vector3(0f, -16f, -60f), rot);
        var grip = Vector3.Transform(Vector3.Zero, rot);

        Assert.True(topTip.Z > botTip.Z + 100f, $"Expected top tip Z ({topTip.Z}) >> bottom tip Z ({botTip.Z})");
        Assert.True(MathF.Abs(topTip.X - grip.X) > 10f, $"Expected bow curve along X, got {MathF.Abs(topTip.X - grip.X)}");
    }

    [Fact]
    public void ComputeWeaponOrientationMatrix_KeepsProjectileArrowTipAtTop()
    {
        // Skyrim projectile NIFs place arrowhead at Y=0 and shaft/fletching extending along -Y.
        var verts = new List<Vector3>
        {
            new(0f, 0f, 0f),
            new(-1f, -10f, 0f), new(1f, -10f, 0f),
            new(-3f, -60f, 0f), new(3f, -60f, 0f)
        };

        var rot = SoftwareArmorRenderer.ComputeWeaponOrientationMatrix(verts, WeaponCategory.Ammo);
        var tip = Vector3.Transform(new Vector3(0f, 0f, 0f), rot);
        var fletching = Vector3.Transform(new Vector3(0f, -60f, 0f), rot);

        Assert.True(tip.Z > fletching.Z + 50f, $"Expected arrow tip Z ({tip.Z}) >> fletching Z ({fletching.Z})");
    }

    [Fact]
    public void ComputeWeaponOrientationMatrix_KeepsWideCrossbowUpright()
    {
        // Crossbow whose arms (60u wide along X) are slightly wider than its stock (55u long along Y).
        var verts = new List<Vector3>
        {
            new(-30f, 20f, 0f), new(30f, 20f, 0f),
            new(0f, 25f, 0f), new(0f, -30f, 0f)
        };

        var rot = SoftwareArmorRenderer.ComputeWeaponOrientationMatrix(verts, WeaponCategory.Crossbow);
        var muzzle = Vector3.Transform(new Vector3(0f, 25f, 0f), rot);
        var butt = Vector3.Transform(new Vector3(0f, -30f, 0f), rot);
        var leftArm = Vector3.Transform(new Vector3(-30f, 20f, 0f), rot);
        var rightArm = Vector3.Transform(new Vector3(30f, 20f, 0f), rot);

        Assert.True(muzzle.Z > butt.Z + 50f, $"Expected crossbow muzzle Z ({muzzle.Z}) >> butt Z ({butt.Z})");
        Assert.True(MathF.Abs(rightArm.X - leftArm.X) > 55f, $"Expected arms horizontal along X, got {MathF.Abs(rightArm.X - leftArm.X)}");
    }

    [Theory]
    [InlineData(10f, 3f, 86f)]   // Tall slender warhammer / mace
    [InlineData(56f, 10f, 55f)]  // Wide crossbow
    [InlineData(25f, 5f, 115f)]  // Upright bow
    public void ComputeProjectedMarginBounds_WeaponLeavesClearMarginOnAllSides(float widthX, float depthY, float heightZ)
    {
        var verts = new List<Vector3>
        {
            new(-widthX * 0.5f, -depthY * 0.5f, -heightZ * 0.4f),
            new( widthX * 0.5f,  depthY * 0.5f,  heightZ * 0.6f),
            new(-widthX * 0.5f,  depthY * 0.5f,  heightZ * 0.6f),
            new( widthX * 0.5f, -depthY * 0.5f, -heightZ * 0.4f)
        };

        const int W = 1024;
        const int H = 1024;
        SoftwareArmorRenderer.ComputeProjectedMarginBounds(
            verts, W, H, MathF.PI, RenderMode.Weapon,
            out var minX, out var maxX, out var minY, out var maxY);

        Assert.True(minX >= 0.08f * W, $"Left margin too small: minX={minX} (W={W})");
        Assert.True(maxX <= 0.92f * W, $"Right margin too small: maxX={maxX} (W={W})");
        Assert.True(minY >= 0.08f * H, $"Top margin too small: minY={minY} (H={H})");
        Assert.True(maxY <= 0.92f * H, $"Bottom margin too small: maxY={maxY} (H={H})");
    }

    [Fact]
    public void IsPlaceholderFlatWeaponMesh_RejectsFlatDiscAndAcceptsRealWeapons()
    {
        // Flat 2-triangle disc (like h2h\grip.nif)
        Assert.True(SoftwareArmorRenderer.IsPlaceholderFlatWeaponMesh(2, new Vector3(-0.2f, -0.2f, 0f), new Vector3(0.2f, 0.2f, 0f)));
        // Tiny sub-1.5-unit stub
        Assert.True(SoftwareArmorRenderer.IsPlaceholderFlatWeaponMesh(12, new Vector3(-0.3f, -0.3f, -0.3f), new Vector3(0.3f, 0.3f, 0.3f)));
        // Real 3D dagger
        Assert.False(SoftwareArmorRenderer.IsPlaceholderFlatWeaponMesh(948, new Vector3(-3.7f, -8.8f, -0.9f), new Vector3(3.0f, 32.1f, 2.4f)));
        // Real 3D bolt
        Assert.False(SoftwareArmorRenderer.IsPlaceholderFlatWeaponMesh(108, new Vector3(-1.3f, -21.1f, -0.5f), new Vector3(1.3f, 0f, 1.4f)));
    }

    [Fact]
    public void TryComputeRingOrientationMatrix_OrientsGemRingAndSkipsPlainBand()
    {
        // Plain circular band in XY plane (symmetric -> returns false)
        var plainBand = new List<Vector3>();
        for (var i = 0; i < 32; i++)
        {
            var a = i * MathF.Tau / 32f;
            plainBand.Add(new Vector3(MathF.Cos(a), MathF.Sin(a), -0.15f));
            plainBand.Add(new Vector3(MathF.Cos(a), MathF.Sin(a), 0.15f));
        }
        Assert.False(SoftwareArmorRenderer.TryComputeRingOrientationMatrix(plainBand, out _, out _));

        // Asymmetric gem/signet ring with raised bezel pointing toward +X
        var gemRing = new List<Vector3>(plainBand);
        for (var i = 0; i < 16; i++)
        {
            var dy = (i % 4 - 1.5f) * 0.12f;
            var dz = (i / 4 - 1.5f) * 0.12f;
            gemRing.Add(new Vector3(1.65f, dy, dz));
        }
        var oriented = SoftwareArmorRenderer.TryComputeRingOrientationMatrix(gemRing, out var rot, out var center);
        Assert.True(oriented, "Expected asymmetric gem ring to be oriented toward the camera.");

        var rotatedGem = Vector3.Transform(new Vector3(1.65f, 0f, 0f) - center, rot);
        // At camera angle PI, +Y faces the camera. Gem should point generally toward +Y.
        Assert.True(rotatedGem.Y > 0.3f, $"Expected gem facing toward camera (+Y), got Y={rotatedGem.Y:F3}");
    }

    [Fact]
    public void TryComputeRingOrientationMatrix_OrientsFlatSignetRingFlushWithBandRadius()
    {
        // Circular band in XY plane with uniform outer radius 1.0, plus a flat signet plate at +X
        // that stays within 1.08x radius (below radial protrusion threshold) but widens along Z and concentrates vertices.
        var signetRing = new List<Vector3>();
        for (var i = 0; i < 32; i++)
        {
            var a = i * MathF.Tau / 32f;
            signetRing.Add(new Vector3(MathF.Cos(a), MathF.Sin(a), -0.18f));
            signetRing.Add(new Vector3(MathF.Cos(a), MathF.Sin(a), 0.18f));
        }
        for (var iy = 0; iy < 6; iy++)
        {
            for (var iz = 0; iz < 8; iz++)
            {
                var y = (iy - 2.5f) * 0.08f;
                var z = (iz - 3.5f) * 0.16f;
                signetRing.Add(new Vector3(1.06f, y, z));
            }
        }

        var oriented = SoftwareArmorRenderer.TryComputeRingOrientationMatrix(signetRing, out var rot, out var center);
        Assert.True(oriented, "Expected flat signet ring flush with band radius to be oriented toward the camera.");

        var rotatedSignet = Vector3.Transform(new Vector3(1.06f, 0f, 0f) - center, rot);
        Assert.True(rotatedSignet.Y > 0.25f, $"Expected flat signet face pointing toward camera (+Y), got Y={rotatedSignet.Y:F3}");
    }

    [Fact]
    public void TryComputeRingOrientationMatrix_OrientsTwinCrestSymmetricSignetRing()
    {
        // Circular band in XY plane with exact 180-degree symmetric protruding crests at +X and -X.
        // First-order direction averaging cancels out, so nematic double-angle orientation must align one crest toward +Y.
        var ring = new List<Vector3>();
        for (var i = 0; i < 32; i++)
        {
            var a = i * MathF.Tau / 32f;
            ring.Add(new Vector3(MathF.Cos(a), MathF.Sin(a), -0.15f));
            ring.Add(new Vector3(MathF.Cos(a), MathF.Sin(a), 0.15f));
        }
        foreach (var sign in new[] { 1f, -1f })
        {
            for (var iy = 0; iy < 3; iy++)
            {
                for (var iz = 0; iz < 4; iz++)
                {
                    ring.Add(new Vector3(sign * 1.40f, (iy - 1) * 0.08f, (iz - 1.5f) * 0.10f));
                }
            }
        }

        var oriented = SoftwareArmorRenderer.TryComputeRingOrientationMatrix(ring, out var rot, out var center);
        Assert.True(oriented, "Expected 180-degree symmetric twin-crest ring to be oriented toward the camera.");

        var c1 = Vector3.Transform(new Vector3(1.40f, 0f, 0f) - center, rot);
        var c2 = Vector3.Transform(new Vector3(-1.40f, 0f, 0f) - center, rot);
        Assert.True(MathF.Max(c1.Y, c2.Y) > 0.35f, $"Expected one crest facing toward camera (+Y), got Y1={c1.Y:F3}, Y2={c2.Y:F3}");
    }

    [Fact]
    public void TryComputeShieldOrientationMatrix_StandsThickFlatAndTiltedShieldsUprightFacingCamera()
    {
        // Thick heater shield lying flat on XY (dx=48, dy=66, dz=20 -> dz/dx=0.42 > old 0.35 threshold), front at -Z.
        var flatShield = new List<Vector3>
        {
            new(-24f, -33f, -10f), new(24f, -33f, -10f),
            new(-24f, 33f, -10f),  new(24f, 33f, -10f),
            new(-24f, -33f, 10f),  new(24f, -33f, 10f),
            new(-24f, 33f, 10f),   new(24f, 33f, 10f),
            new(0f, 0f, -10f),     new(0f, 0f, 10f)
        };
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(flatShield, out var rotFlat, out var ctrFlat));
        var front = Vector3.Transform(new Vector3(0f, 0f, -10f) - ctrFlat, rotFlat);
        var top = Vector3.Transform(new Vector3(0f, 33f, 0f) - ctrFlat, rotFlat);
        Assert.True(front.Y > 8f, $"Expected flat shield front (-Z) facing camera (+Y), got Y={front.Y:F2}");
        Assert.True(top.Z > 25f, $"Expected flat shield top (+Y) pointing upright (+Z), got Z={top.Z:F2}");

        // Tilted 45° around X (like Hearthguard Shield where dx == dz)
        var tilt = Matrix4x4.CreateRotationX(MathF.PI / 4f);
        var tiltedShield = flatShield.Select(v => Vector3.Transform(v, tilt)).ToList();
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(tiltedShield, out var rotTilt, out var ctrTilt));
        var frontTilt = Vector3.Transform(Vector3.Transform(new Vector3(0f, 0f, -10f), tilt) - ctrTilt, rotTilt);
        var topTilt = Vector3.Transform(Vector3.Transform(new Vector3(0f, 33f, 0f), tilt) - ctrTilt, rotTilt);
        Assert.True(MathF.Abs(frontTilt.Y) > 8f, $"Expected tilted shield face normal aligned to Y, got Y={frontTilt.Y:F2}");
        Assert.True(MathF.Abs(topTilt.Z) > 25f, $"Expected tilted shield long axis upright along Z, got Z={topTilt.Z:F2}");
    }

    [Fact]
    public void TryComputeShieldOrientationMatrix_UsesMeshEquippedUpSoWideBucklerAndTallShieldAgree()
    {
        // Slightly wide buckler lying flat on XY (dx=24 > dy=22, aspect=1.09 < 1.15), authored with top at +Y and front at -Z.
        var wideBuckler = new List<Vector3>
        {
            new(-12f, -11f, -4f), new(12f, -11f, -4f),
            new(-12f, 11f, -4f),  new(12f, 11f, -4f),
            new(-12f, -11f, 4f),  new(12f, -11f, 4f),
            new(-12f, 11f, 4f),   new(12f, 11f, 4f),
            new(0f, 0f, -4f),     new(0f, 0f, 4f)
        };
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(wideBuckler, out var rotBuckler, out var ctrBuckler));
        var bucklerTop = Vector3.Transform(new Vector3(0f, 11f, 0f) - ctrBuckler, rotBuckler);
        var bucklerFront = Vector3.Transform(new Vector3(0f, 0f, -4f) - ctrBuckler, rotBuckler);
        var bucklerRight = Vector3.Transform(new Vector3(12f, 0f, 0f) - ctrBuckler, rotBuckler);
        Assert.True(bucklerTop.Z > 10f, $"Expected slightly wide buckler (aspect<1.15) equipped top (+Y) to point up (+Z), got Z={bucklerTop.Z:F2}");
        Assert.True(bucklerFront.Y > 3f, $"Expected wide buckler front (-Z) to face camera (+Y), got Y={bucklerFront.Y:F2}");
        Assert.True(MathF.Abs(bucklerRight.X) > 10f, $"Expected slightly wide buckler width to stay horizontal along X, got X={bucklerRight.X:F2}");

        // Tall shield lying flat on XY (dy=54 > dx=36), also authored with top at +Y and front at -Z.
        var tallShield = new List<Vector3>
        {
            new(-18f, -27f, -5f), new(18f, -27f, -5f),
            new(-18f, 27f, -5f),  new(18f, 27f, -5f),
            new(-18f, -27f, 5f),  new(18f, -27f, 5f),
            new(-18f, 27f, 5f),   new(18f, 27f, 5f),
            new(0f, 0f, -5f),     new(0f, 0f, 5f)
        };
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(tallShield, out var rotTall, out var ctrTall));
        var tallTop = Vector3.Transform(new Vector3(0f, 27f, 0f) - ctrTall, rotTall);
        var tallFront = Vector3.Transform(new Vector3(0f, 0f, -5f) - ctrTall, rotTall);
        Assert.True(tallTop.Z > 24f, $"Expected tall shield equipped top (+Y) to point up (+Z), got Z={tallTop.Z:F2}");
        Assert.True(tallFront.Y > 4f, $"Expected tall shield front (-Z) to face camera (+Y), got Y={tallFront.Y:F2}");
    }

    [Fact]
    public void TryComputeShieldOrientationMatrix_RotatesElongatedHorizontalTaperedShieldWithWiderHalfOnTop()
    {
        // Horizontal tapered shield (aspect = 80 / 40 = 2.0 >= 1.15, ~90° from equipped up +Y):
        // +X half is wide (y in [-20, 20], width 40), -X half tapers to a narrow point (y in [-4, 4], width 8).
        var verts = new List<Vector3>
        {
            new(-40f, -4f, -3f), new(-40f, 4f, -3f), new(-40f, 0f, -3f),
            new(-30f, -6f, -3f), new(-30f, 6f, -3f), new(-30f, 0f, -3f),
            new(0f, -14f, -3f),  new(0f, 14f, -3f),
            new(30f, -20f, -3f), new(30f, 20f, -3f), new(30f, 0f, -3f),
            new(40f, -19f, -3f), new(40f, 19f, -3f), new(40f, 0f, -3f),
            new(-40f, -4f, 3f),  new(-40f, 4f, 3f),
            new(40f, -19f, 3f),  new(40f, 19f, 3f)
        };

        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(verts, out var rot, out var ctr));
        var wideEnd = Vector3.Transform(new Vector3(40f, 0f, 0f) - ctr, rot);
        var narrowEnd = Vector3.Transform(new Vector3(-40f, 0f, 0f) - ctr, rot);
        Assert.True(wideEnd.Z > 30f, $"Expected wider half (+X) to point up (+Z), got Z={wideEnd.Z:F2}");
        Assert.True(narrowEnd.Z < -30f, $"Expected narrow half (-X) to point down (-Z), got Z={narrowEnd.Z:F2}");
        Assert.True(MathF.Abs(wideEnd.X) < 5f, $"Expected long axis to be vertical (X≈0), got X={wideEnd.X:F2}");
    }

    [Fact]
    public void TryComputeShieldOrientationMatrix_RotatesSymmetricElongatedShieldDeterministically()
    {
        // Symmetric horizontal oval/rectangle (aspect = 70 / 32 = 2.19 >= 1.15, ~90° from equipped up +Y).
        var verts = new List<Vector3>
        {
            new(-35f, -16f, -3f), new(35f, -16f, -3f),
            new(-35f, 16f, -3f),  new(35f, 16f, -3f),
            new(-25f, -16f, -3f), new(25f, -16f, -3f),
            new(-25f, 16f, -3f),  new(25f, 16f, -3f),
            new(-35f, -16f, 3f),  new(35f, -16f, 3f),
            new(-35f, 16f, 3f),   new(35f, 16f, 3f),
            new(0f, 0f, -3f),     new(0f, 0f, 3f)
        };
        var reversed = verts.AsEnumerable().Reverse().ToList();

        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(verts, out var rot1, out var ctr1));
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(reversed, out var rot2, out var ctr2));

        var end1Pos = Vector3.Transform(new Vector3(35f, 0f, 0f) - ctr1, rot1);
        var end2Pos = Vector3.Transform(new Vector3(35f, 0f, 0f) - ctr2, rot2);
        Assert.True(MathF.Abs(end1Pos.Z) > 30f, $"Expected long axis vertical, got Z={end1Pos.Z:F2}");
        Assert.True(MathF.Sign(end1Pos.Z) == MathF.Sign(end2Pos.Z),
            $"Expected deterministic orientation regardless of vertex order, got Z1={end1Pos.Z:F2}, Z2={end2Pos.Z:F2}");
        Assert.True(end1Pos.Z > 30f && end2Pos.Z > 30f,
            $"Expected deterministic rotation aligning +X (equippedRight = Cross(-Z, +Y)) to +Z, got Z1={end1Pos.Z:F2}, Z2={end2Pos.Z:F2}");
    }

    [Fact]
    public void TryComputeShieldOrientationMatrix_RotatesDiagonalElongatedShieldBySmallerAngle()
    {
        // Tall tapered shield (aspect = 70 / 32 = 2.19) rotated 45° from +Y toward +X.
        var rot45 = Matrix4x4.CreateRotationZ(-MathF.PI / 4f);
        var baseVerts = new List<Vector3>
        {
            new(-16f, -35f, -3f), new(16f, -35f, -3f),
            new(-16f, 35f, -3f),  new(16f, 35f, -3f),
            new(-16f, -25f, -3f), new(16f, -25f, -3f),
            new(-16f, 25f, -3f),  new(16f, 25f, -3f),
            new(-16f, -35f, 3f),  new(16f, -35f, 3f),
            new(-16f, 35f, 3f),   new(16f, 35f, 3f),
            new(0f, 0f, -3f),     new(0f, 0f, 3f)
        };
        var diagonal = baseVerts.Select(v => Vector3.Transform(v, rot45)).ToList();
        var origTop = Vector3.Transform(new Vector3(0f, 35f, 0f), rot45);

        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(diagonal, out var rot, out var ctr));
        var rotatedTop = Vector3.Transform(origTop - ctr, rot);
        Assert.True(rotatedTop.Z > 30f, $"Expected diagonal shield's upper end (closer to +Y) to rotate up (+Z), got Z={rotatedTop.Z:F2}");
        Assert.True(MathF.Abs(rotatedTop.X) < 5f, $"Expected diagonal shield long axis to become vertical (X≈0), got X={rotatedTop.X:F2}");
    }

    [Fact]
    public void TryComputeShieldOrientationMatrix_LeavesNearlyVerticalAndNearlySquareShieldsUnchanged()
    {
        // Elongated shield tilted only 12° (<= 20° threshold): should keep equipped up (+Y) without snapping.
        var rot12 = Matrix4x4.CreateRotationZ(-12f * MathF.PI / 180f);
        var elongatedVerts = new List<Vector3>
        {
            new(-15f, -35f, -3f), new(15f, -35f, -3f),
            new(-15f, 35f, -3f),  new(15f, 35f, -3f),
            new(-15f, -35f, 3f),  new(15f, -35f, 3f),
            new(-15f, 35f, 3f),   new(15f, 35f, 3f),
            new(0f, 0f, -3f),     new(0f, 0f, 3f)
        };
        var tilted12 = elongatedVerts.Select(v => Vector3.Transform(v, rot12)).ToList();
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(tilted12, out var rotTilted, out var ctrTilted));
        var equippedUpOut = Vector3.Transform(new Vector3(0f, 20f, 0f) - ctrTilted, rotTilted);
        Assert.True(MathF.Abs(equippedUpOut.X) < 0.5f && equippedUpOut.Z > 19f,
            $"Expected <=20° tilted shield to keep equipped up (+Y), got ({equippedUpOut.X:F2}, {equippedUpOut.Y:F2}, {equippedUpOut.Z:F2})");

        // Nearly square horizontal shield (aspect = 42 / 38 = 1.105 < 1.15): should keep equipped up (+Y).
        var nearlySquare = new List<Vector3>
        {
            new(-21f, -19f, -3f), new(21f, -19f, -3f),
            new(-21f, 19f, -3f),  new(21f, 19f, -3f),
            new(-21f, -19f, 3f),  new(21f, -19f, 3f),
            new(-21f, 19f, 3f),   new(21f, 19f, 3f),
            new(0f, 0f, -3f),     new(0f, 0f, 3f)
        };
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(nearlySquare, out var rotSq, out var ctrSq));
        var sqTop = Vector3.Transform(new Vector3(0f, 19f, 0f) - ctrSq, rotSq);
        var sqRight = Vector3.Transform(new Vector3(21f, 0f, 0f) - ctrSq, rotSq);
        Assert.True(sqTop.Z > 18f && MathF.Abs(sqTop.X) < 0.5f,
            $"Expected nearly square shield (aspect<1.15) to keep equipped up (+Y), got ({sqTop.X:F2}, {sqTop.Z:F2})");
        Assert.True(MathF.Abs(sqRight.X) > 20f,
            $"Expected nearly square shield width to stay horizontal, got X={sqRight.X:F2}");

        // Mildly elongated horizontal shield (aspect = 25.7 / 22.6 = 1.137 >= 1.12): should rotate vertical.
        var mildElongated = new List<Vector3>
        {
            new(-12.85f, -11.3f, -3f), new(12.85f, -11.3f, -3f),
            new(-12.85f, 11.3f, -3f),  new(12.85f, 11.3f, -3f),
            new(-12.85f, -11.3f, 3f),  new(12.85f, -11.3f, 3f),
            new(-12.85f, 11.3f, 3f),   new(12.85f, 11.3f, 3f),
            new(0f, 0f, -3f),          new(0f, 0f, 3f)
        };
        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(mildElongated, out var rotMild, out var ctrMild));
        var mildEnd = Vector3.Transform(new Vector3(12.85f, 0f, 0f) - ctrMild, rotMild);
        Assert.True(MathF.Abs(mildEnd.Z) > 12f && MathF.Abs(mildEnd.X) < 1f,
            $"Expected aspect=1.137 horizontal shield to rotate vertical, got ({mildEnd.X:F2}, {mildEnd.Z:F2})");
    }

    [Fact]
    public void TryComputeShieldOrientationMatrix_KeepsAlreadyUprightShieldWhenDenseDetailSkewsPca()
    {
        // Already-upright tall shield (dx=40, dy=60 -> eqAspect=1.50) with dense diagonal ornament vertices
        // concentrated in the (+X,+Y) and (-X,-Y) corners that pull PCA's e1 axis >20° away from +Y.
        var verts = new List<Vector3>
        {
            new(-20f, -30f, -4f), new(20f, -30f, -4f),
            new(-20f, 30f, -4f),  new(20f, 30f, -4f),
            new(-20f, -30f, 4f),  new(20f, -30f, 4f),
            new(-20f, 30f, 4f),   new(20f, 30f, 4f)
        };
        for (var i = 0; i < 40; i++)
        {
            var t = (i % 5 - 2) * 0.6f;
            verts.Add(new Vector3(18f + t, 22f + t, -4f));
            verts.Add(new Vector3(-18f - t, -22f - t, -4f));
        }

        Assert.True(SoftwareArmorRenderer.TryComputeShieldOrientationMatrix(verts, out var rot, out var ctr));
        var topOut = Vector3.Transform(new Vector3(0f, 30f, 0f) - ctr, rot);
        Assert.True(topOut.Z > 29f && MathF.Abs(topOut.X) < 1.5f,
            $"Expected already-upright shield with PCA-skewing detail to stay upright, got ({topOut.X:F2}, {topOut.Z:F2})");
    }

    [Fact]
    public void EffectGlowOverlay_BlackCornersDoNotPaintOpaqueBlackBoxOverBackground()
    {
        var dummyAsset = new ResolvedAsset("textures\\test\\glow.dds", AssetOriginKind.LooseFile, "test", "test\\glow.dds");

        // Small opaque base quad at center (X in [-6, 6], Z in [-6, 6]).
        var baseShape = new ExtractedShape(
            "test.nif", "Base",
            [new(-6f, 0f, -6f), new(6f, 0f, -6f), new(6f, 0f, 6f), new(-6f, 0f, 6f)],
            [new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f)],
            null,
            [0, 1, 2, 0, 2, 3],
            ShapeMaterialKind.Classic,
            false, false, 1f, -1, false,
            Vector3.Zero, 0f, 1f,
            dummyAsset, null, null, null);
        var baseTex = new DecodedTexture(4, 4, Enumerable.Repeat(new byte[] { 180, 160, 120, 255 }, 16).SelectMany(b => b).ToArray());

        // Larger additive EffectGlow quad extending across X in [-20, 20], Z in [-20, 20].
        // Outer corners are black with alpha=255 (typical additive billboard texture), while a bright band at X=14 glows cyan.
        var glowShape = new ExtractedShape(
            "test.nif", "GlowQuad",
            [new(-20f, -0.5f, -20f), new(20f, -0.5f, -20f), new(20f, -0.5f, 20f), new(-20f, -0.5f, 20f)],
            [new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f)],
            null,
            [0, 1, 2, 0, 2, 3],
            ShapeMaterialKind.EffectGlow,
            false, false, 1f, -1, true,
            new Vector3(0.4f, 0.8f, 1.0f), 1.5f, 1f,
            dummyAsset, null, null, null);

        const int tw = 8, th = 8;
        var glowPixels = new byte[tw * th * 4];
        for (var y = 0; y < th; y++)
        {
            for (var x = 0; x < tw; x++)
            {
                var off = (y * tw + x) * 4;
                // Bright glow strip on the right middle (u ~ 0.15-0.25 at angle PI maps near right/left edge outside base).
                if ((x == 1 || x == 6) && (y == 3 || y == 4))
                {
                    glowPixels[off] = 255;
                    glowPixels[off + 1] = 255;
                    glowPixels[off + 2] = 255;
                    glowPixels[off + 3] = 255;
                }
                else
                {
                    // Solid black texel with opaque alpha=255 — previously painted a black box over the background.
                    glowPixels[off] = 0;
                    glowPixels[off + 1] = 0;
                    glowPixels[off + 2] = 0;
                    glowPixels[off + 3] = 255;
                }
            }
        }
        var glowTex = new DecodedTexture(tw, th, glowPixels);

        var renderer = new SoftwareArmorRenderer();
        var jpg = renderer.RenderExtractedShapesForTest([(baseShape, baseTex), (glowShape, glowTex)], 128, 128, MathF.PI);

        using var ms = new MemoryStream(jpg);
        var decoder = new JpegBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var fmt = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[fmt.PixelWidth * fmt.PixelHeight * 4];
        fmt.CopyPixels(pixels, fmt.PixelWidth * 4, 0);

        (byte R, byte G, byte B) PixelAt(int x, int y)
        {
            var i = (y * fmt.PixelWidth + x) * 4;
            return (pixels[i + 2], pixels[i + 1], pixels[i]);
        }

        // Inside the EffectGlow quad corner (outside the base quad): must match studio background (~47, 51, 53), NOT black (0,0,0).
        var corner = PixelAt(20, 20);
        Assert.True(corner.R >= 40 && corner.G >= 44 && corner.B >= 46,
            $"Expected black EffectGlow corner not to darken studio background, got RGB=({corner.R},{corner.G},{corner.B})");

        // At the glowing strip outside the base quad (mid-Y, left/right side): must be brighter than studio background.
        var maxGlowB = 0;
        for (var x = 0; x < fmt.PixelWidth; x++)
        {
            if (x >= 46 && x <= 82) continue; // skip base quad center
            var px = PixelAt(x, 64);
            if (px.B > maxGlowB) maxGlowB = px.B;
        }
        Assert.True(maxGlowB > 100, $"Expected additive EffectGlow strip to emit bright blue glow over background, max B={maxGlowB}");
    }
}
