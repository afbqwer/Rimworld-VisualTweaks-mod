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
        public const int SliceCount = 32;

        /// <summary>
        /// Fragment-shader ray-march steps for the FAST raymarched 3D gas path.
        /// Geometry is a single box shell (true-space front faces, 24 verts);
        /// each fragment marches along its view ray through the box with this
        /// many jittered steps. Six steps gives a soft, plausible volumetric
        /// cloud at roughly 1/4 of the old 24-slice fill/tap cost and removes
        /// slice-band / wall-clipping artifacts entirely (no per-slice depth
        /// granularity: the box front face is depth-tested once per pixel).
        /// </summary>
        public const int RaySteps = 6;

        /// <summary>
        /// Geometry headroom above the nominal ceiling. The shader's soft top
        /// cut still has density between height 1.0 and ~1.42, so the view-slice
        /// box is extended to 1.5x; otherwise every depth slice's top face
        /// would clip dense gas and leave horizontal stair-steps.
        /// </summary>
        public const float ViewTopHeadroom = 1.5f;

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

    /// <summary>
    /// Deterministic tiling noise atlas for the 3D gas shader. The texture is a
    /// 4x4 grid of 128x128 noise slices (16 vertical layers, 2 px replicated
    /// border per tile) rather than one 2D field: R holds the 3-octave 3D value
    /// fbm's horizontal slice for that height, G/B hold the two single-octave
    /// warp fields. The shader tri-linearly blends two adjacent layers, which
    /// reproduces the old per-fragment 3D hash fbm shape (round, isotropic
    /// billows) with 4 bilinear taps instead of 40 hashes per slice.
    /// Pure C# so the game and the offline lab build the exact same pixels.
    /// </summary>
    public static class Gas3DNoise
    {
        /// <summary>Atlas edge in pixels (128x128 RGBA8, tiling).</summary>
        public const int Size = 128;

        /// <summary>Noise-space units (fbm lattice cells) across one tile.</summary>
        public const float Span = 16f;

        /// <summary>
        /// Builds one compact 128x128 RGBA8 tiling atlas for the FAST 3D gas
        /// path: R/G are two independent raw-value fbm billow fields (3
        /// octaves, period 16) blended by height phase in the shader, B is a
        /// fine detail field (period 32, 2 octaves), A is a low-frequency
        /// phase warp (period 8, 2 octaves). One bilinear fetch returns all
        /// four channels, which keeps the fragment cost to 1 noise tap per
        /// slice instead of a tri-linear 3D slice atlas.
        /// </summary>
        public static byte[] BuildPixels()
        {
            int size = Size;
            byte[] pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    int i = (y * size + x) * 4;
                    pixels[i + 0] = ToByte(Fbm2(u, v, 16, 11, 3));
                    pixels[i + 1] = ToByte(Fbm2(u, v, 16, 37, 3));
                    pixels[i + 2] = ToByte(Fbm2(u, v, 32, 71, 2));
                    pixels[i + 3] = ToByte(Fbm2(u, v, 8, 97, 2));
                }
            }
            return pixels;
        }

        private static float ValueNoise2(float x, float y, int period, int seed)
        {
            int x0 = (int)Math.Floor(x);
            int y0 = (int)Math.Floor(y);
            float fx = x - x0;
            float fy = y - y0;
            float wx = fx * fx * (3f - 2f * fx);
            float wy = fy * fy * (3f - 2f * fy);

            int xa = Wrap(x0, period), xb = Wrap(x0 + 1, period);
            int ya = Wrap(y0, period), yb = Wrap(y0 + 1, period);
            float c00 = Hash3(xa, ya, 0, seed);
            float c10 = Hash3(xb, ya, 0, seed);
            float c01 = Hash3(xa, yb, 0, seed);
            float c11 = Hash3(xb, yb, 0, seed);
            float low = c00 + (c10 - c00) * wx;
            float high = c01 + (c11 - c01) * wx;
            return low + (high - low) * wy;
        }

        private static float Fbm2(float u, float v, int basePeriod, int seed, int octaves)
        {
            float sum = 0f;
            float amp = 0.55f;
            float norm = 0f;
            for (int o = 0; o < octaves; o++)
            {
                int period = basePeriod << o;
                sum += amp * ValueNoise2(u * period, v * period, period, seed + o * 131);
                norm += amp;
                amp *= 0.5f;
            }
            return sum / norm;
        }

        private static byte ToByte(float value)
        {
            int b = (int)(value * 255f + 0.5f);
            if (b < 0) b = 0;
            else if (b > 255) b = 255;
            return (byte)b;
        }

        private static int Wrap(int value, int period)
        {
            int r = value % period;
            return r < 0 ? r + period : r;
        }

        private static float Hash3(int x, int y, int z, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 0x8da6b343u
                    ^ (uint)y * 0xd8163841u
                    ^ (uint)z * 0xcb1ab31fu
                    ^ (uint)seed * 0x9e3779b9u;
                h ^= h >> 15;
                h *= 0x2c1b3c6du;
                h ^= h >> 12;
                h *= 0x297a2d39u;
                h ^= h >> 15;
                return (h & 0xFFFFFFu) / 16777216f;
            }
        }

        private const int Period = 16;

        private static float ValueNoise3(float x, float y, float z, int seed)
        {
            int x0 = (int)Math.Floor(x);
            int y0 = (int)Math.Floor(y);
            int z0 = (int)Math.Floor(z);
            float fx = x - x0;
            float fy = y - y0;
            float fz = z - z0;
            float wx = fx * fx * (3f - 2f * fx);
            float wy = fy * fy * (3f - 2f * fy);
            float wz = fz * fz * (3f - 2f * fz);

            int xa = Wrap(x0, Period), xb = Wrap(x0 + 1, Period);
            int ya = Wrap(y0, Period), yb = Wrap(y0 + 1, Period);
            int za = Wrap(z0, Period), zb = Wrap(z0 + 1, Period);

            float c000 = Hash3(xa, ya, za, seed);
            float c100 = Hash3(xb, ya, za, seed);
            float c010 = Hash3(xa, yb, za, seed);
            float c110 = Hash3(xb, yb, za, seed);
            float c001 = Hash3(xa, ya, zb, seed);
            float c101 = Hash3(xb, ya, zb, seed);
            float c011 = Hash3(xa, yb, zb, seed);
            float c111 = Hash3(xb, yb, zb, seed);

            float low = c000 + (c100 - c000) * wx;
            float high = c010 + (c110 - c010) * wx;
            float z0v = low + (high - low) * wy;
            low = c001 + (c101 - c001) * wx;
            high = c011 + (c111 - c011) * wx;
            float z1v = low + (high - low) * wy;
            return z0v + (z1v - z0v) * wz;
        }

        // Fixed integer shears/offsets between octaves (period-preserving, so
        // the atlas keeps tiling at the tile edges) hide the value-noise grid.
        private static float Octave1(float x, float y, float z)
        {
            return ValueNoise3(
                (x + z) * 2f + 17.31f,
                (y - x) * 2f - 9.73f,
                z * 2f + 5.17f,
                142);
        }

        private static float Octave2(float x, float y, float z)
        {
            return ValueNoise3(
                (x - y) * 4f - 7.13f,
                (y + z) * 4f + 11.47f,
                (z - x) * 4f + 3.71f,
                273);
        }

        private static float Fbm3(float x, float y, float z)
        {
            float a = ValueNoise3(x, y, z, 11);
            float b = Octave1(x, y, z);
            float c = Octave2(x, y, z);
            return a * 0.52f + b * 0.30f + c * 0.18f;
        }
    }

    public static class GasVolumeMath
    {
        /// <summary>True-space camera basis used to build view-aligned gas slices.</summary>
        public struct GasViewCamera
        {
            public float Fx, Fy, Fz;
            public float Rx, Ry, Rz;
            public float Ux, Uy, Uz;
            public bool Perspective;
            public float Ex, Ey, Ez;
            public float TanHalf;
            public float Aspect;
        }

        private static readonly int[] BoxEdgeA = { 0, 2, 4, 6, 0, 1, 4, 5, 0, 1, 2, 3 };
        private static readonly int[] BoxEdgeB = { 1, 3, 5, 7, 2, 3, 6, 7, 4, 5, 6, 7 };

        private static float ViewDepth(float x, float y, float z, in GasViewCamera c)
        {
            float dx = c.Perspective ? x - c.Ex : x;
            float dy = c.Perspective ? y - c.Ey : y;
            float dz = c.Perspective ? z - c.Ez : z;
            return dx * c.Fx + dy * c.Fy + dz * c.Fz;
        }

        private static void ProjectSlicePoint(
            float x, float y, float z, float depth, in GasViewCamera c,
            out float u, out float v)
        {
            if (c.Perspective)
            {
                float dx = x - c.Ex;
                float dy = y - c.Ey;
                float dz = z - c.Ez;
                float inv = 1f / Math.Max(depth, 1e-3f) / Math.Max(c.TanHalf, 1e-4f);
                u = (dx * c.Rx + dy * c.Ry + dz * c.Rz) * inv / Math.Max(c.Aspect, 1e-4f);
                v = (dx * c.Ux + dy * c.Uy + dz * c.Uz) * inv;
            }
            else
            {
                u = x * c.Rx + y * c.Ry + z * c.Rz;
                v = x * c.Ux + y * c.Uy + z * c.Uz;
            }
        }

        /// <summary>
        /// Builds a camera-facing integration stack for one gas box (true-space
        /// min corner + width/depth/base/ceiling). Each slice is the cross-section
        /// of the box with a plane perpendicular to the camera forward axis; its
        /// four vertices cover that cross-section's projected bounds, so every
        /// camera ray through the box hits every depth interval exactly once.
        ///
        /// Vertices are written to <paramref name="positions"/> as true-space
        /// (x, trueHeight, z) in slices*4 order, near -> far, ready to be drawn
        /// with <see cref="BuildSquashMatrix"/>. Returns the true-space step
        /// between adjacent slice planes (the Beer-Lambert path length per
        /// slice). The box is padded by the caller's content bounds, where the
        /// density field is already zero, so tight cross-section quads never
        /// clip visible gas.
        /// </summary>
        public static float BuildViewSliceMesh(
            float minX,
            float minZ,
            float width,
            float depth,
            float baseY,
            float topHeight,
            int slices,
            in GasViewCamera cam,
            float[] positions)
        {
            slices = Math.Max(2, slices);
            if (positions == null || positions.Length < slices * 12)
            {
                throw new ArgumentException("positions buffer must hold slices * 4 vertices", nameof(positions));
            }

            float x1 = minX + Math.Max(width, 0.01f);
            float z1 = minZ + Math.Max(depth, 0.01f);
            float y1 = baseY + Math.Max(topHeight, 0.01f);
            float minD = float.MaxValue;
            float maxD = float.MinValue;
            bool nearClip = false;

            for (int i = 0; i < 8; i++)
            {
                float px = (i & 1) == 0 ? minX : x1;
                float py = (i & 2) == 0 ? baseY : y1;
                float pz = (i & 4) == 0 ? minZ : z1;
                float d = ViewDepth(px, py, pz, cam);
                if (cam.Perspective && d <= 0.12f)
                {
                    nearClip = true;
                }
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }

            if (maxD <= minD + 1e-4f)
            {
                maxD = minD + Math.Max(topHeight, 0.5f);
            }

            // Entire box is behind the camera: collapse to zero-area quads.
            if (cam.Perspective && maxD <= 0.2f)
            {
                for (int i = 0; i < slices * 12; i++) positions[i] = 0f;
                return Math.Max(topHeight, 0.5f) / slices;
            }

            float sliceStep;
            if (nearClip)
            {
                // Camera is inside / touching the gas box. Cover the whole view
                // and march from the near plane to the farthest corner.
                float nearD = 0.2f;
                float farD = maxD;
                if (farD <= nearD + 0.1f)
                {
                    farD = nearD + Math.Max(topHeight, 2f);
                }

                float step = (farD - nearD) / slices;
                sliceStep = step;
                for (int s = 0; s < slices; s++)
                {
                    float d = nearD + (s + 0.5f) * step;
                    float tan = Math.Max(cam.TanHalf, 1e-4f) * d;
                    float tanX = tan * Math.Max(cam.Aspect, 1e-4f);
                    const float U0 = -1.2f, U1 = 1.2f, V0 = -1.2f, V1 = 1.2f;
                    int p = s * 12;
                    WriteViewVertex(positions, p + 0, U0, V0, d, tanX, tan, cam);
                    WriteViewVertex(positions, p + 3, U1, V0, d, tanX, tan, cam);
                    WriteViewVertex(positions, p + 6, U1, V1, d, tanX, tan, cam);
                    WriteViewVertex(positions, p + 9, U0, V1, d, tanX, tan, cam);
                }

                return sliceStep;
            }

            float range = maxD - minD;
            sliceStep = range / slices;

            for (int s = 0; s < slices; s++)
            {
                float d = minD + (s + 0.5f) * sliceStep;
                float minU = float.MaxValue, maxU = float.MinValue;
                float minV = float.MaxValue, maxV = float.MinValue;

                for (int e = 0; e < 12; e++)
                {
                    int ia = BoxEdgeA[e];
                    int ib = BoxEdgeB[e];
                    float ax = (ia & 1) == 0 ? minX : x1;
                    float ay = (ia & 2) == 0 ? baseY : y1;
                    float az = (ia & 4) == 0 ? minZ : z1;
                    float bx = (ib & 1) == 0 ? minX : x1;
                    float by = (ib & 2) == 0 ? baseY : y1;
                    float bz = (ib & 4) == 0 ? minZ : z1;
                    float da = ViewDepth(ax, ay, az, cam);
                    float db = ViewDepth(bx, by, bz, cam);
                    if ((da - d) * (db - d) > 0f || Math.Abs(db - da) < 1e-7f)
                    {
                        continue;
                    }

                    float t = (d - da) / (db - da);
                    if (t < 0f) t = 0f;
                    else if (t > 1f) t = 1f;
                    float px = ax + (bx - ax) * t;
                    float py = ay + (by - ay) * t;
                    float pz = az + (bz - az) * t;
                    ProjectSlicePoint(px, py, pz, d, cam, out float u, out float v);
                    if (u < minU) minU = u;
                    if (u > maxU) maxU = u;
                    if (v < minV) minV = v;
                    if (v > maxV) maxV = v;
                }

                if (minU == float.MaxValue)
                {
                    // Grazing numerical miss: collapse this slice (no pixels).
                    int p = s * 12;
                    for (int k = 0; k < 12; k++) positions[p + k] = 0f;
                    continue;
                }

                if (cam.Perspective)
                {
                    const float Limit = 1.25f;
                    if (minU > Limit || maxU < -Limit || minV > Limit || maxV < -Limit)
                    {
                        int p = s * 12;
                        for (int k = 0; k < 12; k++) positions[p + k] = 0f;
                        continue;
                    }
                    if (minU < -Limit) minU = -Limit;
                    if (maxU > Limit) maxU = Limit;
                    if (minV < -Limit) minV = -Limit;
                    if (maxV > Limit) maxV = Limit;
                }

                float tan = Math.Max(cam.TanHalf, 1e-4f) * d;
                float tanX = tan * Math.Max(cam.Aspect, 1e-4f);
                int vp = s * 12;
                WriteViewVertex(positions, vp + 0, minU, minV, d, tanX, tan, cam);
                WriteViewVertex(positions, vp + 3, maxU, minV, d, tanX, tan, cam);
                WriteViewVertex(positions, vp + 6, maxU, maxV, d, tanX, tan, cam);
                WriteViewVertex(positions, vp + 9, minU, maxV, d, tanX, tan, cam);
            }

            return sliceStep;
        }

        private static void WriteViewVertex(
            float[] positions, int offset, float u, float v, float d,
            float tanX, float tanY, in GasViewCamera cam)
        {
            if (cam.Perspective)
            {
                positions[offset + 0] = cam.Ex + cam.Fx * d + cam.Rx * (u * tanX) + cam.Ux * (v * tanY);
                positions[offset + 1] = cam.Ey + cam.Fy * d + cam.Ry * (u * tanX) + cam.Uy * (v * tanY);
                positions[offset + 2] = cam.Ez + cam.Fz * d + cam.Rz * (u * tanX) + cam.Uz * (v * tanY);
            }
            else
            {
                positions[offset + 0] = cam.Fx * d + cam.Rx * u + cam.Ux * v;
                positions[offset + 1] = cam.Fy * d + cam.Ry * u + cam.Uy * v;
                positions[offset + 2] = cam.Fz * d + cam.Rz * u + cam.Uz * v;
            }
        }

        /// <summary>Two-triangle-per-slice index buffer shared by every view stack.</summary>
        public static void BuildViewSliceIndices(int slices, out ushort[] indices)
        {
            slices = Math.Max(2, slices);
            indices = new ushort[slices * 6];
            int ip = 0;
            for (int s = 0; s < slices; s++)
            {
                int v0 = s * 4;
                indices[ip++] = (ushort)v0;
                indices[ip++] = (ushort)(v0 + 1);
                indices[ip++] = (ushort)(v0 + 2);
                indices[ip++] = (ushort)v0;
                indices[ip++] = (ushort)(v0 + 2);
                indices[ip++] = (ushort)(v0 + 3);
            }
        }

        /// <summary>
        /// True-space box shell for the FAST raymarched gas path: 6 faces x 4
        /// vertices = 24 vertices (72 floats). The shader discards back faces
        /// by intersecting the view ray forward from the fragment (back faces
        /// leave the box immediately, tExit &lt;= 0), so winding / cull mode do
        /// not matter and every pixel shades at most one fragment.
        /// </summary>
        public static void BuildRayBoxMesh(
            float minX, float minZ, float width, float depth, float baseY, float topY, float[] positions)
        {
            if (positions == null || positions.Length < 72)
            {
                throw new ArgumentException("ray box buffer must hold 72 floats", nameof(positions));
            }
            float maxX = minX + width;
            float maxZ = minZ + depth;
            int o = 0;
            // -X, +X, -Z, +Z, -Y, +Y; each quad is 4 vertices.
            WriteQuad(positions, ref o, minX, baseY, minZ, minX, baseY, maxZ, minX, topY, maxZ, minX, topY, minZ);
            WriteQuad(positions, ref o, maxX, baseY, maxZ, maxX, baseY, minZ, maxX, topY, minZ, maxX, topY, maxZ);
            WriteQuad(positions, ref o, maxX, baseY, minZ, minX, baseY, minZ, minX, topY, minZ, maxX, topY, minZ);
            WriteQuad(positions, ref o, minX, baseY, maxZ, maxX, baseY, maxZ, maxX, topY, maxZ, minX, topY, maxZ);
            WriteQuad(positions, ref o, minX, baseY, maxZ, maxX, baseY, maxZ, maxX, baseY, minZ, minX, baseY, minZ);
            WriteQuad(positions, ref o, minX, topY, minZ, maxX, topY, minZ, maxX, topY, maxZ, minX, topY, maxZ);
        }

        private static void WriteQuad(
            float[] p, ref int o,
            float ax, float ay, float az, float bx, float by, float bz,
            float cx, float cy, float cz, float dx, float dy, float dz)
        {
            p[o++] = ax; p[o++] = ay; p[o++] = az;
            p[o++] = bx; p[o++] = by; p[o++] = bz;
            p[o++] = cx; p[o++] = cy; p[o++] = cz;
            p[o++] = dx; p[o++] = dy; p[o++] = dz;
        }

        /// <summary>Index buffer for the 6 box faces (24 vertices, 36 indices).</summary>
        public static void BuildRayBoxIndices(out ushort[] indices)
        {
            indices = new ushort[36];
            int ip = 0;
            for (int face = 0; face < 6; face++)
            {
                int v0 = face * 4;
                indices[ip++] = (ushort)v0;
                indices[ip++] = (ushort)(v0 + 1);
                indices[ip++] = (ushort)(v0 + 2);
                indices[ip++] = (ushort)v0;
                indices[ip++] = (ushort)(v0 + 2);
                indices[ip++] = (ushort)(v0 + 3);
            }
        }

        /// <summary>
        /// Column-major matrix mapping true-space vertices into IsoRim DRAWN
        /// space (y / squash) for the gas shader's model matrix.
        /// </summary>
        public static void BuildSquashMatrix(float squash, float[] m)
        {
            float safeSquash = squash > 1e-6f ? squash : 0.003f;
            if (m == null || m.Length < 16)
            {
                throw new ArgumentException("matrix buffer must hold 16 floats", nameof(m));
            }

            float inv = 1f / safeSquash;
            m[0] = 1f; m[1] = 0f; m[2] = 0f; m[3] = 0f;
            m[4] = 0f; m[5] = inv; m[6] = 0f; m[7] = 0f;
            m[8] = 0f; m[9] = 0f; m[10] = 1f; m[11] = 0f;
            m[12] = 0f; m[13] = 0f; m[14] = 0f; m[15] = 1f;
        }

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