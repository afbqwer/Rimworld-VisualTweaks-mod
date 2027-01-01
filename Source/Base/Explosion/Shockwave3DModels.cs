using System;

namespace VisualTweaks.Shockwave3D
{
    /// <summary>
    /// One live blast wave, as the Base explosion layer hands it to the optional
    /// IsoRim 3D presenter (and as the lab fixture builds it, so both ends run the
    /// exact same numbers).
    ///
    /// Unlike the 2D ripple (a flat ground quad whose ring sweeps a painted band),
    /// the 3D shockwave is an expanding hemispherical compression shell standing
    /// on the blast centre: the fragment stage evaluates a real shell normal, a
    /// scene-grab refraction lens and the vapour / dust sheath on that surface,
    /// so the wave reads as a volume from every orbit angle and bends whatever is
    /// behind it (ground, walls, the fireball inside).
    /// </summary>
    public sealed class ShockwaveModel
    {
        /// <summary>Blast centre in true-space world cells.</summary>
        public float CenterX;
        public float CenterZ;

        /// <summary>Final front radius in true cells: the shell reaches this at the end of its life.</summary>
        public float Radius;

        /// <summary>Extra true-space lift above the blast's own floor (0 for a ground-level blast).</summary>
        public float LiftY;

        /// <summary>Seconds since spawn (tick time while a tick manager exists).</summary>
        public float Age;

        /// <summary>Total lifetime in seconds.</summary>
        public float Life;

        /// <summary>Strength scale (radius factor x the global intensity slider).</summary>
        public float Intensity;

        /// <summary>0..1 random seed: fixes the vapour noise per blast.</summary>
        public float Seed;

        /// <summary>Optional directional mask (degrees, same bearing convention as the 2D ripple). AngleMax &lt; 0 = full circle.</summary>
        public float AngleMinDeg;
        public float AngleMaxDeg;

        /// <summary>Normalised age 0..1.</summary>
        public float NormalizedAge()
        {
            if (!(Life > 1e-4f))
            {
                return 1f;
            }

            float t = Age / Life;
            return t < 0f ? 0f : (t > 1f ? 1f : t);
        }
    }

    /// <summary>
    /// Look table shared by the IsoRim presenter and the lab. Mirrors the 16-vec4
    /// material block of VisualTweaks3DShockwave.frag.glsl (see the slot list in
    /// that file's header).
    /// </summary>
    public struct Shockwave3DLook
    {
        /// <summary>Shell height as a fraction of its radius (1 = hemisphere).</summary>
        public float HeightRatio;

        /// <summary>Limb filament sharpness (power of 1 - N.V).</summary>
        public float RimPow;

        // Emission gains (vapour / dust sheath).
        public float RimGlow;
        public float SheathGain;
        public float StreakGain;
        public float DustGain;
        public float BaseRingGain;
        public float FlashGain;

        // Scene-grab refraction lens.
        public float RefractBody;
        public float RefractRim;
        public float RimLensPow;
        public float Dispersion;
        public float TintGain;

        // Palette (linear 0..1).
        public float HotR, HotG, HotB;
        public float CoolR, CoolG, CoolB;
        public float DustR, DustG, DustB;
    }

    public static class Shockwave3DLooks
    {
        /// <summary>
        /// Resolves the look for one blast. Slightly larger blasts read thinner and
        /// cooler (more air swept, less direct fire light); intensity only scales
        /// emission, never the lens, so a dim blast still distorts the scene.
        /// </summary>
        public static Shockwave3DLook Resolve(float radius, float intensity)
        {
            float sizeT = Clamp01((radius - 1f) / 11f);
            _ = intensity;
            Shockwave3DLook l = default;
            l.HeightRatio = 1.0f;
            l.RimPow = Lerp(7.6f, 6.2f, sizeT);
            l.RimGlow = Lerp(1.75f, 1.45f, sizeT);
            l.SheathGain = Lerp(0.60f, 0.50f, sizeT);
            l.StreakGain = Lerp(0.85f, 0.70f, sizeT);
            l.DustGain = Lerp(1.18f, 0.98f, sizeT);
            l.BaseRingGain = Lerp(0.95f, 0.78f, sizeT);
            l.FlashGain = 0.90f;
            l.RefractBody = Lerp(0.125f, 0.095f, sizeT);
            l.RefractRim = Lerp(0.86f, 0.64f, sizeT);
            l.RimLensPow = 2.6f;
            l.Dispersion = 0.20f;
            l.TintGain = 1.025f;

            // Hot phase: fire-lit vapour (warm peach). Cool phase: condensed air
            // (pale cyan-white). Dust: warm grey-brown.
            l.HotR = 1.00f; l.HotG = 0.80f; l.HotB = 0.55f;
            l.CoolR = 0.78f; l.CoolG = 0.90f; l.CoolB = 1.00f;
            l.DustR = 0.66f; l.DustG = 0.56f; l.DustB = 0.46f;
            return l;
        }

        private static float Clamp01(float v)
        {
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }

        private static float Lerp(float a, float b, float t)
        {
            return a + (b - a) * t;
        }
    }

    /// <summary>
    /// Timing and matrix helpers. The fragment shader mirrors Expansion (the mesh
    /// is scaled on the CPU, so the shader does not re-derive it), Envelope and
    /// Heat; the lab metrics call these same functions for the expected front.
    /// </summary>
    public static class Shockwave3DMath
    {
        /// <summary>Front radius as a fraction of the final radius at t = 0.</summary>
        public const float StartFraction = 0.035f;

        /// <summary>Lifetime fraction at which the emission starts fading out.</summary>
        public const float FadeStart = 0.55f;

        /// <summary>Heat phase: warm while t &lt; HeatEnd, then cools to condensation.</summary>
        public const float HeatRate = 1.8f;

        /// <summary>Decelerating supersonic front: fast at first, coasting at the end (same curve as the 2D ripple).</summary>
        public static float Expansion(float t)
        {
            t = Clamp01(t);
            float inv = 1f - t;
            return StartFraction + (1f - StartFraction) * (1f - inv * inv);
        }

        /// <summary>Current front radius in true cells.</summary>
        public static float FrontRadius(float radius, float t)
        {
            return MathF.Max(radius, 0.01f) * Expansion(t);
        }

        /// <summary>Emission envelope 1 → 0 over the last 45% of the lifetime.</summary>
        public static float Envelope(float t)
        {
            return 1f - SmoothStep(FadeStart, 1f, t);
        }

        /// <summary>1 while the blast is still fire-hot, 0 once it has cooled to condensation.</summary>
        public static float Heat(float t)
        {
            float h = MathF.Max(0f, 1f - HeatRate * Clamp01(t));
            return h * h;
        }

        /// <summary>
        /// Column-major dome matrix in IsoRim DRAWN space: unit hemisphere scaled to
        /// (frontRadius, frontRadius * heightRatio / squash, frontRadius) at the
        /// blast centre on the ground.
        /// </summary>
        public static void BuildShockMatrix(
            float centerX, float centerZ, float frontRadius, float heightRatio, float squash, float[] m)
        {
            Shield3D.Shield3DMath.BuildShellMatrix(
                centerX, centerZ, 0f, MathF.Max(frontRadius, 0.01f), MathF.Max(heightRatio, 0.1f), squash, m);
        }

        public static float SmoothStep(float a, float b, float x)
        {
            if (MathF.Abs(b - a) < 1e-6f)
            {
                return x < a ? 0f : 1f;
            }

            float t = Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static float Clamp01(float v)
        {
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }
    }
}