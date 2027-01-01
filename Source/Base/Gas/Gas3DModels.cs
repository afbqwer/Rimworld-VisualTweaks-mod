// Pure value types and 3D math for the M4 volumetric gas field.
//
// IMPORTANT: this file must stay free of UnityEngine / Verse / RimWorld
// references. The offline IsoRim Visual Lab compiles the very same file
// (Tools/IsoRimLab/IsoRimLab.csproj links it), so the Base gas driver, the
// IsoRim 3D presenter and the lab all consume one model, one slice mesh and
// one look table.

using System;
using VisualTweaks.ColdMist3D;

namespace VisualTweaks.Gas3D
{
    /// <summary>
    /// One frame of the gas density field as the 2D renderer already baked it.
    /// The presenter uses these values to place a true 3D slab over the same
    /// cell window: the cell textures only carry how much of each gas column
    /// exists, while height, billows and lighting are evaluated in TRUE space
    /// by the fragment shader.
    /// </summary>
    public sealed class GasVolumeModel
    {
        /// <summary>Lower-left world cell of the current density texture.</summary>
        public int OriginX;
        public int OriginZ;
        /// <summary>Baked window size in cells (the current texture covers this).</summary>
        public int Width = 16;
        public int Height = 16;

        /// <summary>Origin of the previous cross-fade texture (may differ from the current window).</summary>
        public int PrevOriginX;
        public int PrevOriginZ;

        /// <summary>Texture capacity in texels, used for the world -> uv mapping.</summary>
        public int TexW = 16;
        public int TexH = 16;

        /// <summary>
        /// Tight cell bounds of non-empty gas inside the baked window, relative to
        /// OriginX/OriginZ, already padded for the bilinear + wide-halo tail.
        /// The slab mesh is only drawn over this sub-rectangle (the uv mapping
        /// still uses OriginX / TexW), so an empty window ring costs no slice
        /// fragments. Width/Height &lt;= 0 means "no gas content".
        /// </summary>
        public int ContentMinX;
        public int ContentMinZ;
        public int ContentW;
        public int ContentH;

        public float Fade = 1f;
        /// <summary>Renderer-local shader clock in seconds (not absolute session time).</summary>
        public float Time;
        public float Opacity = 1f;
        /// <summary>User cluster-size control; larger = bigger billows.</summary>
        public float Scale = 1f;
        /// <summary>0..1 noise detail (shrinks at very low zoom).</summary>
        public float Detail = 1f;

        /// <summary>0 ambient drift, 1 local flow (AO wind texture).</summary>
        public int NoiseMode;
        public float Animation = 1f;
        /// <summary>Seconds already elapsed since the last wind publish, clamped by the driver.</summary>
        public float SincePublish;

        /// <summary>True: draw the deadlife dust channel; false: leave it to vanilla sprites.</summary>
        public bool DrawDust = true;

        public float AmbientDx;
        public float AmbientDz;
        public float AmbientVelX;
        public float AmbientVelZ;

        /// <summary>Flow texture span in world cells (flowCells * FlowCellSize).</summary>
        public float FlowSpanX = 1f;
        public float FlowSpanZ = 1f;

        public float Blur = 0.5f;
        public float Faint = 1f;
        public bool Cloudy;
        public float Sharpen;

        /// <summary>Gas ceiling in true cells; &lt;= 0 lets the presenter resolve WallHeight * look.HeightFraction.</summary>
        public float TopHeight;

        /// <summary>
        /// Optional AO water-mist channel (the gas field's mist term). When the
        /// 3D field draws it, this rides along as a separate shallow,
        /// ground-hugging cold mist slab inside the same presenter draw, so AO
        /// mist is no longer lost while the 3D gas field is active.
        /// </summary>
        public ColdMistVolumeModel? Mist;
    }

    /// <summary>
    /// Look constants shared by the 3D presenter and the lab: one table so the
    /// offline gate measures exactly the cloud the game draws.
    /// </summary>
    public struct Gas3DLook
    {
        /// <summary>Ceiling as a fraction of IsoRim's wall height.</summary>
        public float HeightFraction;
        /// <summary>Column density -> local density multiplier.</summary>
        public float DensityGain;
        /// <summary>Extinction coefficient per true cell (Beer-Lambert across the slab).</summary>
        public float Extinction;
        /// <summary>Fraction of the ceiling that even a thin wisp reaches.</summary>
        public float ThinTop;
        /// <summary>Vertical noise frequency relative to the horizontal frequency.</summary>
        public float NoiseFreqY;
        /// <summary>Slow volumetric billow-evolution speed.</summary>
        public float EvolveSpeed;
        /// <summary>Directional self-shadow contrast.</summary>
        public float LightGain;
        /// <summary>Grey lift applied to lit gas so dark dust remains readable.</summary>
        public float ScatterGain;
    }

    public static class Gas3DLooks
    {
        /// <summary>
        /// Number of horizontal integration slices. Each slice is an exact
        /// slab sample (thickness = ceiling / sliceCount) and is depth-tested
        /// on its own, so walls occlude the volume at its true height instead
        /// of as one flat card.
        /// </summary>
        public const int SliceCount = 96;

        // Same gas colours as the 2D shader defaults (vanilla tints).
        public const float SmokeR = 0.784f, SmokeG = 0.784f, SmokeB = 0.784f;
        public const float ToxR = 0.706f, ToxG = 0.839f, ToxB = 0.094f;
        public const float RotR = 0.839f, RotG = 0.353f, RotB = 0.094f;
        public const float DustR = 0.020f, DustG = 0.080f, DustB = 0.320f;

        public static Gas3DLook Default
        {
            get
            {
                return new Gas3DLook
                {
                    // Dense plumes rise well ABOVE a room wall (1.4 x WallHeight):
                    // tox gas / blind smoke sitting below the wall top read as a
                    // ground stain instead of a drifting cloud. Thin columns still
                    // stay low (ThinTop), so the silhouette keeps its height range.
                    HeightFraction = 1.40f,
                    DensityGain = 0.95f,
                    Extinction = 1.65f,
                    ThinTop = 0.42f,
                    NoiseFreqY = 1.15f,
                    // Deliberately slow: the cloud billows evolve in place and
                    // drift with the wind; nothing rotates like a sprite sheet.
                    EvolveSpeed = 0.55f,
                    LightGain = 0.95f,
                    ScatterGain = 0.50f,
                };
            }
        }

    }

    public static class GasVolumeMath
    {
        /// <summary>
        /// Builds the integration slab mesh: <paramref name="slices"/> horizontal
        /// quads in unit window space. Position = (u, height01, v), so the vertex
        /// matrix maps the unit square onto the baked cell window and height01
        /// onto the true gas ceiling.
        ///
        /// Slices are ordered top (nearest to an above-ground camera) to bottom
        /// so standard alpha blending composites the volume front-to-back-ish
        /// without a per-frame CPU sort.
        /// </summary>
        public static void BuildSliceMesh(
            int slices,
            out float[] positions,
            out ushort[] indices)
        {
            slices = Math.Max(2, slices);
            positions = new float[slices * 4 * 3];
            indices = new ushort[slices * 6];

            int vp = 0;
            int ip = 0;
            for (int s = 0; s < slices; s++)
            {
                float h = 1f - (s + 0.5f) / slices;
                int v0 = s * 4;

                positions[vp++] = 0f; positions[vp++] = h; positions[vp++] = 0f;
                positions[vp++] = 1f; positions[vp++] = h; positions[vp++] = 0f;
                positions[vp++] = 1f; positions[vp++] = h; positions[vp++] = 1f;
                positions[vp++] = 0f; positions[vp++] = h; positions[vp++] = 1f;

                indices[ip++] = (ushort)v0;
                indices[ip++] = (ushort)(v0 + 1);
                indices[ip++] = (ushort)(v0 + 2);
                indices[ip++] = (ushort)v0;
                indices[ip++] = (ushort)(v0 + 2);
                indices[ip++] = (ushort)(v0 + 3);
            }
        }

        /// <summary>
        /// Column-major TRS matrix for the unit slice mesh in IsoRim drawn space:
        /// x -> originX + u * width, z -> originZ + v * height, y (height01) ->
        /// true height / squash. The 3D presenter builds it directly in IsoRim
        /// drawn space (rows already placed, storey height in m[13]); it is NOT
        /// wrapped in Api.DrawnMatrix — the row is already in the ground band.
        /// </summary>
        public static void BuildVolumeMatrix(
            float originX,
            float originZ,
            float width,
            float height,
            float topHeight,
            float squash,
            float[] m)
        {
            float safeSquash = squash > 1e-6f ? squash : 0.003f;
            if (m.Length < 16)
            {
                throw new ArgumentException("matrix buffer must hold 16 floats", nameof(m));
            }

            // column 0 (u -> world x)
            m[0] = width; m[1] = 0f; m[2] = 0f; m[3] = 0f;
            // column 1 (height01 -> drawn y)
            m[4] = 0f; m[5] = topHeight / safeSquash; m[6] = 0f; m[7] = 0f;
            // column 2 (v -> world z)
            m[8] = 0f; m[9] = 0f; m[10] = height; m[11] = 0f;
            // column 3 (translation in true x/z, ground y = 0)
            m[12] = originX; m[13] = 0f; m[14] = originZ; m[15] = 1f;
        }

        /// <summary>Resolves the true gas ceiling from IsoRim's wall height and the shared look.</summary>
        public static float ResolveTopHeight(float wallHeight, Gas3DLook look)
        {
            float wh = wallHeight > 0.05f ? wallHeight : 2.5f;
            float top = wh * look.HeightFraction;
            return top < 0.45f ? 0.45f : top;
        }

        public static float EffectiveTopHeight(GasVolumeModel model, float wallHeight, Gas3DLook look)
        {
            if (model.TopHeight > 0.05f)
            {
                return model.TopHeight;
            }

            return ResolveTopHeight(wallHeight, look);
        }
    }
}