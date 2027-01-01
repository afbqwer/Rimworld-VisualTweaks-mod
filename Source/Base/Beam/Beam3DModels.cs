// Pure value types and 3D math for the Graser sweep beam and the orbital
// strike column (M2 of the IsoRim 3D beam family).
//
// IMPORTANT: this file must stay free of UnityEngine / Verse / RimWorld
// references. The offline IsoRim Visual Lab compiles the very same file
// (Tools/IsoRimLab/IsoRimLab.csproj links it), so the driver (Base layers),
// the 3D presenter (IsoRim assembly) and the lab all consume one model and
// one matrix math path.

using System;

namespace VisualTweaks.Beam3D
{
    /// <summary>
    /// EffectModel for one Graser sweep beam (vanilla Graser / VFES wide /
    /// Alpha Mechs cloud style, all sharing the vanilla sweep Mote) or one
    /// VGE chapter-2 sustained anticraft beam. Pure snapshot of the driver
    /// state; the 2D presenter converts it back to the original quad and the
    /// 3D presenter builds the volumetric ribbon + welding-arc flare from it.
    /// </summary>
    public sealed class GraserBeamModel
    {
        // ---- transform (world, xz plane: 1 cell = 1 unit) --------------------
        public float CenterX;
        public float CenterZ;
        public float RotationDeg;
        /// <summary>Full draw length along the axis (includes map-edge extensions).</summary>
        public float Length;
        public float DirX;
        public float DirZ;

        // ---- auto-fitted quad geometry (shared by 2D and 3D) -----------------
        public float QuadWidth;
        public float Pad;
        public float Radius;

        // ---- look / envelope --------------------------------------------------
        public float AgeSecs;
        public float Alpha;
        public float Intensity;
        public float Seed;
        public float CoreR = 1f;
        public float CoreG = 1f;
        public float CoreB = 1f;
        public float WidthScale = 1f;
        public float Cloud;
        public bool IsVge;
        public float StartEdgeFade;
        public float EndEdgeFade;

        // ---- 3D heights in true cells (3D presenter only) ---------------------
        public float MuzzleHeight = 0.8f;
        public float HeadHeight = 0.45f;
        /// <summary>Layout lift (stair step / bridge deck) of the launcher in true cells above its floor.</summary>
        public float StartLift;
        /// <summary>Layout lift of the sweep head anchor (0 for a cell target).</summary>
        public float EndLift;

        // ---- raw true-space endpoints (IsoRim stacked floors only) -------------
        /// <summary>
        /// Non-zero when <see cref="StartX"/>/<see cref="StartZ"/>/<see cref="EndX"/>/<see cref="EndZ"/>
        /// hold the attach links' raw true-space map positions. 0 keeps the legacy
        /// Center ± Dir * Length/2 derivation (ground path / 2D / lab).
        /// </summary>
        public float RawEnds;
        public float StartX;
        public float StartZ;
        public float EndX;
        public float EndZ;

        // ---- driver-only state (never drawn: heat mark chain) -----------------
        public float MarkX;
        public float MarkZ;
        public bool HeatPrimed;

        public bool CloudEnabled => Cloud > 0.5f;
    }

    /// <summary>
    /// Material-level constants of the 3D Graser shaders
    /// (VisualTweaks3DGraser.*). Mirrors the 2D GraserBeamRenderer constants and
    /// reads the same VisualTweaksSettings sliders in GraserBeamLooks.Read().
    /// </summary>
    public sealed class GraserBeamLook
    {
        // _Shape: core width, sheath width, halo width, energy frequency
        public float CoreWidth = 0.055f;
        public float SheathWidth = 0.11f;
        public float HaloWidth = 0.30f;
        public float EnergyFreq = 0.8f;
        // _Flow: energy speed, pulse spacing, pulse speed, pulse amount
        public float EnergySpeed = 8f;
        public float PulseSpacing = 2.6f;
        public float PulseSpeed = 2.6f;
        public float PulseAmt = 0.5f;
        // _Sustain: modulation, shimmer amount, shimmer speed, strike boost
        public float Modulation = 0.30f;
        public float ShimmerAmt = 0.10f;
        public float ShimmerSpeed = 3f;
        public float StrikeBoost = 0.8f;
        // _TimeK: strike decay, envelope power
        public float StrikeDecay = 8f;
        public float EnvPow = 0.75f;
        // _Gain: core gain, halo gain (station gains are folded in GainScale)
        public float CoreGain = 0.90f;
        public float HaloGain = 0.50f;
        public float GainScale = 1f;
        // _Ends: muzzle size, head size, flare length, flare width
        public float MuzzleSize = 0.30f;
        public float ImpactSize = 0.40f;
        public float FlareLen = 0.65f;
        public float FlareWidth = 1.0f;
        // _Arc: welding arc size, arm width, flicker, gain
        public float ArcSize = 0.50f;
        public float ArcWidth = 0.035f;
        public float ArcFlicker = 0.35f;
        public float ArcGain = 1.20f;
        // _HaloColor: warm ember halo reference for neutral cores
        public float HaloR = 1.00f;
        public float HaloG = 0.36f;
        public float HaloB = 0.18f;
        // _Cloud: gain, uv scale, scroll A, scroll B (AM cloud style)
        public float CloudGain = 0.35f;
        public float CloudUvScale = 0.25f;
        public float CloudScrollA = -4f;
        public float CloudScrollB = 3f;
        // AM style widens the core / sheath relative to the stock sweep.
        public float AmCoreScale = 2.4f;
    }

    public static class GraserBeamMath
    {
        /// <summary>Auto-fit of the quad; identical to the original Graser layer math.</summary>
        public static void ComputeGeometry(
            float haloW,
            float flareWidth,
            float muzzleSize,
            float impactSize,
            float arcSize,
            out float quadW,
            out float pad)
        {
            float effHalo = haloW * (1f + flareWidth * 0.85f);
            float arcExt = arcSize * 2.2f;
            float halfW = MathF.Max(
                MathF.Max(effHalo * 4.6f, impactSize * 2.6f),
                MathF.Max(muzzleSize * 3.0f, arcExt)) + 0.10f;
            pad = MathF.Max(
                MathF.Max(impactSize * 2.9f, muzzleSize * 3.0f),
                MathF.Max(effHalo * 2.0f, arcExt)) + 0.12f;
            quadW = halfW * 2f;
        }

        public static void ApplyGeometry(GraserBeamModel model, GraserBeamLook look)
        {
            float ws = model.WidthScale > 0f ? model.WidthScale : 1f;
            ComputeGeometry(
                look.HaloWidth * ws,
                look.FlareWidth,
                look.MuzzleSize * ws,
                look.ImpactSize * ws,
                look.ArcSize * ws,
                out float quadW,
                out float pad);
            model.QuadWidth = quadW;
            model.Pad = pad;
            float halfLength = (model.Length + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            model.Radius = MathF.Sqrt(halfLength * halfLength + halfWidth * halfWidth);
        }

        public static void ResolveEnds(
            GraserBeamModel model,
            out float startX,
            out float startY,
            out float startZ,
            out float endX,
            out float endY,
            out float endZ)
        {
            float half = model.Length * 0.5f;
            startX = model.CenterX - model.DirX * half;
            startZ = model.CenterZ - model.DirZ * half;
            endX = model.CenterX + model.DirX * half;
            endZ = model.CenterZ + model.DirZ * half;
            startY = model.MuzzleHeight;
            endY = model.HeadHeight;
        }

        public static bool BuildRibbon(
            GraserBeamModel model,
            float camForwardX,
            float camForwardY,
            float camForwardZ,
            float squash,
            out BeamRibbon ribbon)
        {
            ResolveEnds(
                model,
                out float sx,
                out float sy,
                out float sz,
                out float ex,
                out float ey,
                out float ez);
            return BeamRibbonMath.BuildRibbonBetween(
                sx,
                sy,
                sz,
                ex,
                ey,
                ez,
                model.QuadWidth,
                model.Pad,
                camForwardX,
                camForwardY,
                camForwardZ,
                squash,
                out ribbon);
        }

        /// <summary>Half size (true cells) of the square welding-arc billboard at the sweep head.</summary>
        public static float HeadFlareHalfSize(GraserBeamLook look, float widthScale)
        {
            float ws = widthScale > 0f ? widthScale : 1f;
            return MathF.Max(MathF.Max(look.ArcSize * ws * 2.0f, look.ImpactSize * ws * 2.2f), 0.25f);
        }
    }

    /// <summary>
    /// EffectModel for one orbital strike (CompOrbitalBeam / PowerBeam /
    /// Bombardment). Carries both the 2D quad reconstruction fields (unchanged
    /// 2D presenter) and the 3D column/ground fields.
    /// </summary>
    public sealed class OrbitalBeamModel
    {
        // ---- strike geometry --------------------------------------------------
        public float ImpactX;
        public float ImpactZ;
        /// <summary>Props.width of the vanilla strike (default 8 cells).</summary>
        public float Width = 8f;
        /// <summary>Vanilla beam world length (horizontal strike length, cells).</summary>
        public float OrigLength;
        /// <summary>2D along position of the descending head (0..OrigLength + extend).</summary>
        public float Head;
        public float ExtendStart;
        public float StartFade;

        // ---- 2D quad reconstruction (unchanged 2D presenter) ------------------
        public float CenterX;
        public float CenterZ;
        public float Radius;
        public float Length;
        public float QuadWidth;
        public float Pad;
        public float RotationDeg;
        public float DirX;
        public float DirZ;

        // ---- envelope / palette ----------------------------------------------
        public float AgeSec;
        public float Alpha;
        public float Flash;
        public float Seed;
        public float HeatRadius;
        public float Intensity;
        public float FlowSpeed;
        public float CoreR = 1f;
        public float CoreG = 1f;
        public float CoreB = 1f;
        public float HaloR = 1f;
        public float HaloG = 0.58f;
        public float HaloB = 0.20f;

        /// <summary>
        /// Layout lift (stair step / bridge deck) of the strike host thing in true
        /// cells above its floor; 0 for a cell target / no floor layout.
        /// </summary>
        public float LiftY;

        /// <summary>Fraction of the sky column descended so far (0..1, 1 = landed).</summary>
        public float Progress => OrigLength > 1e-3f ? Clamp01(Head / OrigLength) : 1f;

        public bool Landed => Progress >= 0.999f;

        private static float Clamp01(float v)
        {
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }
    }

    /// <summary>
    /// Derived 3D column geometry constants of the orbital strike (pure math so
    /// the presenter and the lab shader fixtures agree):
    ///   radius     = visible glow radius of the column (true cells)
    ///   height     = sky height of the column (true cells)
    ///   progress   = descent fraction (0..1)
    ///   coreBase   = white-hot core half width (cells)
    ///   haloBase   = halo sigma half width (cells)
    ///   iR         = impact furnace radius (cells)
    ///   ringMax    = outer radius of the expanding ground rings (cells)
    ///   groundHalf = half size of the ground decal quad (cells)
    /// </summary>
    public struct OrbitalColumnShape
    {
        public float Radius;
        public float Height;
        public float Progress;
        public float CoreBase;
        public float HaloBase;
        public float ImpactRadius;
        public float RingMax;
        public float GroundHalf;

        public const float ColumnBaseLift = 0.02f;
        public const float GroundLift = 0.04f;
    }

    public static class OrbitalBeamMath
    {
        public const float ColumnBaseLift = OrbitalColumnShape.ColumnBaseLift;
        public const float GroundLift = OrbitalColumnShape.GroundLift;

        /// <summary>2D auto-fit of the vanilla orbital quad (unchanged).</summary>
        public static void ComputeGeometry(float w, out float quadW, out float pad)
        {
            float haloW = Math.Max(w * 0.130f, 0.22f);
            float iR = Math.Max(w * 0.30f, 0.65f);
            float ringMax = Math.Max(w * 0.62f, 2.6f);
            float spokeExt = iR * 2.5f;
            float halfW = Math.Max(
                Math.Max(haloW * 4.6f, iR * 2.6f),
                Math.Max(spokeExt, ringMax * 1.05f)) + 0.15f;
            pad = Math.Max(
                Math.Max(iR * 2.4f, haloW * 3.5f),
                ringMax * 0.85f) + 0.15f;
            quadW = halfW * 2f;
        }

        public static OrbitalColumnShape ResolveShape(OrbitalBeamModel model)
        {
            float w = model.Width > 0.2f ? model.Width : 8f;
            float coreBase = Math.Max(w * 0.050f, 0.07f);
            float haloBase = Math.Max(w * 0.130f, 0.22f);
            float iR = Math.Max(w * 0.30f, 0.65f);
            float ringMax = Math.Max(w * 0.62f, 2.6f);
            float groundHalf = Math.Max(Math.Max(iR * 2.6f, ringMax * 1.10f), 1.0f) + 0.2f;

            OrbitalColumnShape shape = new OrbitalColumnShape
            {
                Radius = haloBase * 3.05f,
                Height = Math.Max(14f, w * 2.0f),
                Progress = model.Progress,
                CoreBase = coreBase,
                HaloBase = haloBase,
                ImpactRadius = iR,
                RingMax = ringMax,
                GroundHalf = groundHalf,
            };
            return shape;
        }

        /// <summary>
        /// Column model matrix in drawn space: local unit cylinder (xz in -1..1,
        /// y in 0..1) -> world xz radius * R, world height 0..H (y drawn as
        /// height / squash), based just above the impact ground point.
        /// </summary>
        public static bool BuildColumnMatrix(
            OrbitalBeamModel model,
            OrbitalColumnShape shape,
            float squash,
            out float[] matrix)
        {
            matrix = Array.Empty<float>();
            if (!(squash > 1e-6f) || !(shape.Radius > 1e-4f) || !(shape.Height > 1e-4f))
            {
                return false;
            }

            float invS = 1f / squash;
            float yScale = shape.Height * invS;
            float[] m = new float[16];
            // column 0: local X -> world X * radius
            m[0] = shape.Radius;
            m[1] = 0f;
            m[2] = 0f;
            m[3] = 0f;
            // column 1: local Y -> world up * height (drawn: / squash)
            m[4] = 0f;
            m[5] = yScale;
            m[6] = 0f;
            m[7] = 0f;
            // column 2: local Z -> world Z * radius
            m[8] = 0f;
            m[9] = 0f;
            m[10] = shape.Radius;
            m[11] = 0f;
            // column 3: impact ground point lifted just off the ground plane
            m[12] = model.ImpactX;
            m[13] = ColumnBaseLift * invS;
            m[14] = model.ImpactZ;
            m[15] = 1f;
            matrix = m;
            return true;
        }

        /// <summary>
        /// Ground decal matrix in drawn space: plane10 (local -0.5..0.5) mapped
        /// to a horizontal square of half size shape.GroundHalf, centred on the
        /// impact and lifted just above the ground plane.
        /// </summary>
        public static bool BuildGroundMatrix(
            OrbitalBeamModel model,
            OrbitalColumnShape shape,
            float squash,
            out float[] matrix)
        {
            matrix = Array.Empty<float>();
            if (!(squash > 1e-6f) || !(shape.GroundHalf > 1e-4f))
            {
                return false;
            }

            float size = shape.GroundHalf * 2f;
            float invS = 1f / squash;
            float[] m = new float[16];
            m[0] = size;
            m[1] = 0f;
            m[2] = 0f;
            m[3] = 0f;
            m[4] = 0f;
            m[5] = invS;
            m[6] = 0f;
            m[7] = 0f;
            m[8] = 0f;
            m[9] = 0f;
            m[10] = size;
            m[11] = 0f;
            m[12] = model.ImpactX;
            m[13] = GroundLift * invS;
            m[14] = model.ImpactZ;
            m[15] = 1f;
            matrix = m;
            return true;
        }

        /// <summary>
        /// Unit cylinder mesh used by the 3D orbital column: SIDES sides around
        /// the vertical axis, two rings (y = 0 bottom, y = 1 top), radius 1 in
        /// xz. UV.x = side / SIDES (0..1), UV.y = height (0..1), normals radial
        /// (cos, 0, sin) in the local xz plane.
        /// </summary>
        public const int ColumnSides = 16;

        public static void BuildUnitCylinder(
            out float[] positions,
            out float[] normals,
            out float[] uvs,
            out ushort[] indices)
        {
            int sides = ColumnSides;
            int vertCount = (sides + 1) * 2;
            positions = new float[vertCount * 3];
            normals = new float[vertCount * 3];
            uvs = new float[vertCount * 2];
            indices = new ushort[sides * 6];

            for (int i = 0; i <= sides; i++)
            {
                float u = (float)i / sides;
                float a = u * MathF.PI * 2f;
                float c = MathF.Cos(a);
                float s = MathF.Sin(a);
                int bottom = i * 2;
                int top = bottom + 1;
                // bottom ring (y = 0)
                positions[bottom * 3] = c;
                positions[bottom * 3 + 1] = 0f;
                positions[bottom * 3 + 2] = s;
                normals[bottom * 3] = c;
                normals[bottom * 3 + 1] = 0f;
                normals[bottom * 3 + 2] = s;
                uvs[bottom * 2] = u;
                uvs[bottom * 2 + 1] = 0f;
                // top ring (y = 1)
                positions[top * 3] = c;
                positions[top * 3 + 1] = 1f;
                positions[top * 3 + 2] = s;
                normals[top * 3] = c;
                normals[top * 3 + 1] = 0f;
                normals[top * 3 + 2] = s;
                uvs[top * 2] = u;
                uvs[top * 2 + 1] = 1f;
            }

            int k = 0;
            for (int i = 0; i < sides; i++)
            {
                ushort b0 = (ushort)(i * 2);
                ushort t0 = (ushort)(i * 2 + 1);
                ushort b1 = (ushort)((i + 1) * 2);
                ushort t1 = (ushort)((i + 1) * 2 + 1);
                // outward-facing winding is irrelevant (additive, no cull), but
                // keep a consistent CCW strip: (b0, t0, b1) (t0, t1, b1).
                indices[k++] = b0;
                indices[k++] = t0;
                indices[k++] = b1;
                indices[k++] = t0;
                indices[k++] = t1;
                indices[k++] = b1;
            }
        }
    }
}