// Deterministic tiling gradient-noise atlas for the M4 3D cold mist shader.
//
// The 2D cold mist shader (Shaders/VisualTweaksColdMist.frag.glsl) builds its
// vapour out of gradient noise calls evaluated per fragment. The 3D volume runs
// that same pipeline on 8 stacked slices, so evaluating six gradient noises per
// fragment (24 hashes per fragment, ~4000 ALU per screen pixel) would be the
// single most expensive part of the effect. Instead this atlas bakes the
// single-octave gradient fields once at load; the shader composes the 2D
// vapour (domain warp, three rotated octaves, detail, life field) from a
// handful of bilinear taps of that tile.
//
// Four independent single-octave gradient fields, all period 16 across the
// tile so one uv = lattice / Span rule works for every channel:
//   R = main field (octaves, detail and life tap this, exactly like the 2D
//       shader calls gradientNoise at several transforms of the same field);
//   G = independent second field (reserved: lateral variation / AO shapes);
//   B = independent third field (reserved: fine detail alternative);
//   A = broad warp field (domain warp, decorrelated from the main field).
//
// Each channel stores the 2D shader's gradientNoise() mapping 0.5 + 0.85 * raw
// clamped to 0..1, so thresholds tuned against the 2D shader carry over.
//
// Pure C# (no UnityEngine / Verse) so the game presenter, the gas presenter's
// mist pass and the offline IsoRim Visual Lab bake identical pixels.

using System;

namespace VisualTweaks.ColdMist3D
{
    public static class ColdMistNoise
    {
        /// <summary>Atlas edge in pixels (256x256 RGBA8, tiling).</summary>
        public const int Size = 256;

        /// <summary>Noise-lattice cells across one tile.</summary>
        public const float Span = 16f;

        private const int Directions = 256;
        private static readonly float[] GradX = new float[Directions];
        private static readonly float[] GradY = new float[Directions];

        static ColdMistNoise()
        {
            for (int i = 0; i < Directions; i++)
            {
                double a = (i + 0.5) * (Math.PI * 2.0 / Directions);
                GradX[i] = (float)Math.Cos(a);
                GradY[i] = (float)Math.Sin(a);
            }
        }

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
                    pixels[i + 0] = ToByte(Gradient(u, v, 16, 11));
                    pixels[i + 1] = ToByte(Gradient(u, v, 16, 37));
                    pixels[i + 2] = ToByte(Gradient(u, v, 16, 71));
                    pixels[i + 3] = ToByte(Gradient(u, v, 16, 97));
                }
            }
            return pixels;
        }

        /// <summary>
        /// Periodic gradient noise on a period x period lattice, mapped to the
        /// 2D shader's 0..1 range (0.5 + 0.85 * raw, clamped).
        /// </summary>
        private static float Gradient(float u, float v, int period, int seed)
        {
            float x = u * period;
            float y = v * period;
            int x0 = (int)Math.Floor(x);
            int y0 = (int)Math.Floor(y);
            float fx = x - x0;
            float fy = y - y0;
            float wx = fx * fx * (3f - 2f * fx);
            float wy = fy * fy * (3f - 2f * fy);

            int xa = Wrap(x0, period), xb = Wrap(x0 + 1, period);
            int ya = Wrap(y0, period), yb = Wrap(y0 + 1, period);

            float aa = Dot(xa, ya, seed, fx, fy);
            float ba = Dot(xb, ya, seed, fx - 1f, fy);
            float ab = Dot(xa, yb, seed, fx, fy - 1f);
            float bb = Dot(xb, yb, seed, fx - 1f, fy - 1f);

            float low = aa + (ba - aa) * wx;
            float high = ab + (bb - ab) * wx;
            float value = 0.5f + 0.85f * (low + (high - low) * wy);
            return value < 0f ? 0f : (value > 1f ? 1f : value);
        }

        private static float Dot(int ix, int iy, int seed, float dx, float dy)
        {
            int idx = (int)(Hash01(ix, iy, seed) * Directions) & (Directions - 1);
            return GradX[idx] * dx + GradY[idx] * dy;
        }

        private static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 0x8da6b343u
                    ^ (uint)y * 0xd8163841u
                    ^ (uint)seed * 0x9e3779b9u;
                h ^= h >> 15;
                h *= 0x2c1b3c6du;
                h ^= h >> 12;
                h *= 0x297a2d39u;
                h ^= h >> 15;
                return (h & 0xffffffu) * (1f / 16777216f);
            }
        }

        private static int Wrap(int value, int period)
        {
            int r = value % period;
            return r < 0 ? r + period : r;
        }

        private static byte ToByte(float value)
        {
            int b = (int)(value * 255f + 0.5f);
            if (b < 0) b = 0;
            else if (b > 255) b = 255;
            return (byte)b;
        }
    }
}
