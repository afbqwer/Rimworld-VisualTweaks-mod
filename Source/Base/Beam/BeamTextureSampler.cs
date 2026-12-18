using UnityEngine;

namespace VisualTweaks
{
    /// <summary>
    /// Extracts the representative hue of a beam sprite. Beam sprites are
    /// white-hot at the core and coloured at the soft edges, so a plain mean
    /// of opaque texels is nearly white; the saturated fringe is the beam's
    /// real hue. Pure CPU on this engine (Waylith): GetPixels32 reads the
    /// CPU-side pixel buffer. Callers sample once per def and cache the result,
    /// never per frame.
    /// </summary>
    internal static class BeamTextureSampler
    {
        internal static Color AverageOpaque(Texture2D texture, Color fallback)
        {
            Color32[] pixels = texture.GetPixels32();
            long plainR = 0, plainG = 0, plainB = 0;
            int plainCount = 0;
            double satR = 0, satG = 0, satB = 0, satWeight = 0;
            int satCount = 0;

            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 pixel = pixels[i];
                if (pixel.a < 32)
                {
                    continue;
                }

                plainR += pixel.r;
                plainG += pixel.g;
                plainB += pixel.b;
                plainCount++;

                float mx = Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b));
                float mn = Mathf.Min(pixel.r, Mathf.Min(pixel.g, pixel.b));
                float sat = (mx - mn) / Mathf.Max(mx, 1e-4f);
                if (sat <= 0.30f)
                {
                    continue;
                }

                // Weight by coverage and saturation: a solid, vivid edge
                // contributes most; a faint or washed-out tint contributes
                // least. This yields the hue the halo should glow with.
                float weight = (pixel.a / 255f) * sat;
                satR += pixel.r * weight;
                satG += pixel.g * weight;
                satB += pixel.b * weight;
                satWeight += weight;
                satCount++;
            }

            if (plainCount == 0)
            {
                return fallback;
            }

            if (satCount >= 8 && satWeight > 0.0)
            {
                return new Color(
                    (float)(satR / satWeight) / 255f,
                    (float)(satG / satWeight) / 255f,
                    (float)(satB / satWeight) / 255f,
                    1f);
            }

            return new Color(
                plainR / (float)plainCount / 255f,
                plainG / (float)plainCount / 255f,
                plainB / (float)plainCount / 255f,
                1f);
        }
    }
}
