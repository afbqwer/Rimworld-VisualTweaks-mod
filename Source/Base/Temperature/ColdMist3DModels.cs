// Pure value types and 3D math for the M4 ground-hugging cold mist volume.
//
// IMPORTANT: this file must stay free of UnityEngine / Verse / RimWorld
// references. The offline IsoRim Visual Lab compiles the very same file
// (Tools/IsoRimLab/IsoRimLab.csproj links it), so the Base cold mist driver,
// the AO mist channel in the gas field, the IsoRim 3D presenter and the lab
// all consume one model, one look table and one volume matrix.
//
// What the 2D effects were:
//   * room cold mist  (ColdMistRenderer): one view-sized quad over the cold
//     rooms' temperature mask, drawing a flat sheet of churning vapour;
//   * AO water mist   (mist channel of the gas field): one more density term
//     in the same flat gas quad, no height at all.
//
// What the 3D version is: a SHALLOW integration slab (a few slices from the
// ground up to ~0.35 cells) over the same baked mask. The mask only answers
// "how cold / how much mist is this column"; height, wisps, billowing top and
// lighting are evaluated in TRUE space by the fragment shader, and every slice
// is depth-tested on its own so walls and roofs clip the layer at its real
// height. That is deliberately a thin ground fog, not the 2D sheet bent upright.

using System;

namespace VisualTweaks.ColdMist3D
{
    /// <summary>
    /// One frame of the cold mist source mask as the 2D paths already baked it.
    /// </summary>
    public sealed class ColdMistVolumeModel
    {
        /// <summary>Lower-left world cell of the current mask window.</summary>
        public int OriginX;
        public int OriginZ;
        /// <summary>Window size in cells (the current texture covers this window).</summary>
        public int Width = 16;
        public int Height = 16;

        /// <summary>Origin of the previous cross-fade texture (density mode only).</summary>
        public int PrevOriginX;
        public int PrevOriginZ;

        /// <summary>Texture capacity in texels, used for the world -> uv mapping.</summary>
        public int TexW = 16;
        public int TexH = 16;

        /// <summary>
        /// True when the mask texture is the WHOLE map at one texel per cell (the
        /// room temperature mask, TexW/TexH = map size) instead of the Origin window.
        /// World -> uv then carries no window-origin offset:
        /// uv = (world.x / TexW, (world.z + shift) / TexH). False for the AO density
        /// field, whose texture only covers the Origin/PrevOrigin window.
        /// </summary>
        public bool FullMapMask;

        /// <summary>
        /// Tight cell bounds of non-empty mist inside the baked window, relative to
        /// OriginX/OriginZ, padded for the bilinear feather. The slab mesh is only
        /// drawn over this sub-rectangle (the uv mapping still uses OriginX / TexW),
        /// so an empty window ring costs no slice fragments. Width/Height &lt;= 0
        /// means "no mist content".
        /// </summary>
        public int ContentMinX;
        public int ContentMinZ;
        public int ContentW;
        public int ContentH;

        /// <summary>
        /// 0 = room temperature mask (R normalised temperature, A indoor flag),
        /// 1 = density field (R density, G open-cell mask, current/previous cross-fade).
        /// </summary>
        public int Mode;

        /// <summary>Renderer-local shader clock in seconds (not absolute session time).</summary>
        public float Time;
        /// <summary>Maximum opacity where the haze is thickest (settings.coldMistOpacity / gas opacity).</summary>
        public float Opacity = 0.3f;
        /// <summary>Haze patch size control; larger = broader banks.</summary>
        public float Scale = 1f;
        /// <summary>In-place churn speed.</summary>
        public float Speed = 2f;

        /// <summary>Room mode: normalised mask thresholds of the descending cold ramp.</summary>
        public float StartNorm;
        public float FullNorm;
        /// <summary>Room mode: 0 leaves only the densest wisps, 1 fills the whole cold room.</summary>
        public float Coverage = 0.5f;

        /// <summary>Density mode: 0 previous texture, 1 current texture.</summary>
        public float Fade = 1f;

        /// <summary>Density mode: accumulated noise displacement (noise units) and its velocity.</summary>
        public float DriftX;
        public float DriftZ;
        public float DriftVelX;
        public float DriftVelZ;
        public float SincePublish;

        /// <summary>Mist ceiling in true cells; &lt;= 0 lets the presenter resolve WallHeight * look.HeightFraction.</summary>
        public float TopHeight;
    }

    /// <summary>
    /// Look constants shared by the 3D presenter and the lab: one table so the
    /// offline gate measures exactly the haze the game draws.
    /// </summary>
    public struct ColdMist3DLook
    {
        /// <summary>Ceiling as a fraction of IsoRim's wall height.</summary>
        public float HeightFraction;
        /// <summary>Mask density -> local density multiplier.</summary>
        public float DensityGain;
        /// <summary>Extinction coefficient per true cell (Beer-Lambert across the shallow slab).</summary>
        public float Extinction;
        /// <summary>How fast density dies off with height inside the slab.</summary>
        public float FallExp;
        /// <summary>Fraction of the ceiling that even a thin wisp reaches.</summary>
        public float ThinReach;
        /// <summary>Base horizontal noise frequency at haze size 1 (cells^-1).</summary>
        public float NoiseFreq;
        /// <summary>Vertical noise frequency relative to the horizontal one.</summary>
        public float NoiseFreqY;
        /// <summary>Slow in-place churn speed.</summary>
        public float EvolveSpeed;
        /// <summary>Domain-warp strength (curling wisps instead of lattice blobs).</summary>
        public float WarpAmount;
        /// <summary>How strongly the 3D noise cuts the billowing top / carves holes.</summary>
        public float TopCarve;
        /// <summary>Thin wisp colour (near white).</summary>
        public float ThinR, ThinG, ThinB;
        /// <summary>Denser core colour (cooler, greyer).</summary>
        public float ThickR, ThickG, ThickB;
    }

    public static class ColdMist3DLooks
    {
        /// <summary>
        /// Number of horizontal integration slices. The slab is only ~0.35 cells
        /// tall, so 16 slices give a denser vertical sample spacing than the gas
        /// slab (96 slices over the ~3.5-cell gas ceiling, ~0.036 cells per slice).
        /// </summary>
        public const int SliceCount = 16;

        public static ColdMist3DLook Default
        {
            get
            {
                return new ColdMist3DLook
                {
                    HeightFraction = 0.14f,
                    DensityGain = 1.0f,
                    Extinction = 9.0f,
                    FallExp = 2.4f,
                    ThinReach = 0.55f,
                    NoiseFreq = 0.78f,
                    NoiseFreqY = 3.2f,
                    // Slow churn in place: the haze never slides across the map.
                    EvolveSpeed = 0.55f,
                    WarpAmount = 1.15f,
                    TopCarve = 0.50f,
                    // Same pale cool identity as the 2D cold mist shader.
                    ThinR = 0.84f, ThinG = 0.89f, ThinB = 0.97f,
                    ThickR = 0.68f, ThickG = 0.77f, ThickB = 0.90f,
                };
            }
        }
    }

    public static class ColdMistVolumeMath
    {
        /// <summary>
        /// Column-major TRS matrix for the unit slice mesh in IsoRim drawn space:
        /// x -> originX + u * width, z -> originZ + v * height, y (height01) ->
        /// true height / squash. The 3D presenter builds it directly in IsoRim
        /// drawn space (rows already placed, storey height in m[13]); it is NOT
        /// wrapped in Api.DrawnMatrix. Same contract as GasVolumeMath.BuildVolumeMatrix.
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

        /// <summary>Resolves the true mist ceiling from IsoRim's wall height and the shared look.</summary>
        public static float ResolveTopHeight(float wallHeight, ColdMist3DLook look)
        {
            float wh = wallHeight > 0.05f ? wallHeight : 2.5f;
            float top = wh * look.HeightFraction;
            if (top < 0.12f)
            {
                return 0.12f;
            }

            return top > 1.0f ? 1.0f : top;
        }

        public static float EffectiveTopHeight(ColdMistVolumeModel model, float wallHeight, ColdMist3DLook look)
        {
            if (model.TopHeight > 0.05f)
            {
                return model.TopHeight;
            }

            return ResolveTopHeight(wallHeight, look);
        }
    }
}