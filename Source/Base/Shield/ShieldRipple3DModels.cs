// Pure value types and 3D math for the shield hit ripple (IsoRim 3D family:
// "受击涟漪"). The 2D ripple is a ring painted on a ground quad and clipped at the
// dome silhouette; the 3D ripple is the same disturbance evaluated on the real
// shield shell: a geodesic compression ring running outwards along the surface
// from the hit point, bending the scene (and the shell's own glow) through a
// scene-grab lens.
//
// IMPORTANT: this file must stay free of UnityEngine / Verse / RimWorld
// references. The offline IsoRim Visual Lab compiles the very same file
// (Tools/IsoRimLab/IsoRimLab.csproj links it), so the Base shield ripple layer,
// the IsoRim presenter and the lab all consume one model, one look table and
// one set of timing curves.

using System;

namespace VisualTweaks.ShieldRipple3D
{
    /// <summary>One live shield-hit ripple, as the Base shield ripple layer hands it to the 3D presenter.</summary>
    public sealed class ShieldRippleModel
    {
        /// <summary>False: dome hemisphere (projector / interceptor shield). True: personal bubble (full ellipsoid around a pawn).</summary>
        public bool Bubble;

        /// <summary>Shell centre in true-space world cells (dome: CenterY = 0).</summary>
        public float CenterX;
        public float CenterZ;
        public float CenterY;

        /// <summary>Shield radius in true cells.</summary>
        public float Radius = 3f;

        /// <summary>Vertical ellipsoid aspect (bubble = Shield3DMath.PersonalBubbleGeometry, dome = 1).</summary>
        public float AspectY = 1f;

        /// <summary>Layout/bridge lift of the shield host in true cells above its own floor (0 on the ground).</summary>
        public float LiftY;

        /// <summary>Unit direction from the shell centre towards the hit point (true space, local to the shell).</summary>
        public float DirX, DirY, DirZ;

        /// <summary>Final geodesic arc length of the ripple front on the shell, in true cells (the 2D ripple's radius).</summary>
        public float ArcRadius = 1f;

        /// <summary>Seconds since spawn.</summary>
        public float Age;

        /// <summary>Total lifetime in seconds.</summary>
        public float Life = 0.5f;

        /// <summary>Strength scale (the layer's damage-driven intensity, settings slider included).</summary>
        public float Intensity = 1f;

        /// <summary>0..1 random seed: fixes the organic wobble of the front per ripple.</summary>
        public float Seed;

        /// <summary>Shell tint (linear 0..1), used for the crest glow.</summary>
        public float TintR = 0.78f, TintG = 0.93f, TintB = 1f;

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
    /// Look table shared by the IsoRim presenter and the lab. Mirrors the look
    /// slots of VisualTweaks3DShieldRipple.frag.glsl (see the slot list in that
    /// file's header).
    /// </summary>
    public struct ShieldRipple3DLook
    {
        /// <summary>Crest band sigma as a fraction of the final angular radius.</summary>
        public float BandWidth;

        /// <summary>Rarefaction wake length (behind the crest) as a fraction of the final angular radius.</summary>
        public float TailLength;

        /// <summary>Organic wobble of the front as a fraction of the final angular radius.</summary>
        public float WarpAmp;

        /// <summary>Crest lens displacement as a fraction of the shell's projected radius (px).</summary>
        public float RefractGain;

        /// <summary>Per-channel dispersion split on the crest lens (0 = achromatic).</summary>
        public float Dispersion;

        /// <summary>Multiplicative brightness lift inside the band.</summary>
        public float LiftGain;

        /// <summary>Additive tinted crest glow gain (scaled by the ripple strength).</summary>
        public float GlintGain;

        /// <summary>Crest sharpening exponent for the glow.</summary>
        public float RidgePow;

        /// <summary>How much the rarefaction wake cancels the crest lens (negative lens behind the front).</summary>
        public float WakeDim;

        /// <summary>How far the glow colour leans from the shell tint towards white.</summary>
        public float HotMix;
    }

    public static class ShieldRipple3DLooks
    {
        /// <summary>
        /// One look for every ripple: a thin snap, not a blast wave. The band is
        /// narrower than the 2D quad ripple (a shell has room to spare in every
        /// direction), the lens is driven by the true surface normal, and the
        /// crest glow is a compact glint tinted by the shell.
        /// </summary>
        public static ShieldRipple3DLook Default => new ShieldRipple3DLook
        {
            BandWidth = 0.12f,
            TailLength = 0.16f,
            WarpAmp = 0.032f,
            RefractGain = 0.085f,
            Dispersion = 0.18f,
            LiftGain = 0.06f,
            GlintGain = 0.34f,
            RidgePow = 2.2f,
            WakeDim = 0.30f,
            HotMix = 0.35f,
        };

        public static ShieldRipple3DLook Resolve()
        {
            return Default;
        }
    }

    /// <summary>
    /// Timing and geometry helpers. The fragment shader mirrors Expansion,
    /// CollapseInner / CollapseOuter and Envelope; the lab metrics and presenter
    /// call these same functions for the expected front.
    /// </summary>
    public static class ShieldRipple3DMath
    {
        /// <summary>Front angle as a fraction of the final angular radius at t = 0 (same as the 2D ripple's 0.02/1.15).</summary>
        public const float StartFraction = 0.023f;

        /// <summary>Lifetime fraction where the inner (trailing) sigma starts shrinking.</summary>
        public const float CollapseInnerStart = 0.55f;

        /// <summary>Lifetime fraction where the outer (leading) sigma starts shrinking.</summary>
        public const float CollapseOuterStart = 0.68f;

        /// <summary>Lifetime fraction where the whole ring starts fading out.</summary>
        public const float FadeStart = 0.85f;

        /// <summary>Fast at first, then slowing down: same curve as the 2D ripple front.</summary>
        public static float Expansion(float t)
        {
            t = Clamp01(t);
            float inv = 1f - t;
            return 1f - inv * inv;
        }

        /// <summary>Final geodesic angle (rad) the ripple covers: arc length / shell radius.</summary>
        public static float MaxAngle(float arcRadius, float shellRadius)
        {
            float angle = MathF.Max(arcRadius, 0.01f) / MathF.Max(shellRadius, 0.05f);
            return Math.Clamp(angle, 0.02f, 2.6f);
        }

        /// <summary>Current front angle (rad) at normalised age t.</summary>
        public static float FrontAngle(float arcRadius, float shellRadius, float t)
        {
            return MaxAngle(arcRadius, shellRadius)
                * (StartFraction + (1f - StartFraction) * Expansion(t));
        }

        /// <summary>Crest sigma multiplier on the inner (trailing) side.</summary>
        public static float CollapseInner(float t)
        {
            return SmoothStep(CollapseInnerStart, 1f, t);
        }

        /// <summary>Crest sigma multiplier on the outer (leading) side.</summary>
        public static float CollapseOuter(float t)
        {
            return SmoothStep(CollapseOuterStart, 1f, t);
        }

        /// <summary>Emission envelope: 1 until FadeStart, then eases to 0 at the end of life.</summary>
        public static float Envelope(float t)
        {
            return 1f - SmoothStep(FadeStart, 1f, t);
        }

        /// <summary>
        /// Unit hit direction on the shell from a horizontal outward bearing and
        /// an elevation (raw upward component before normalisation). The dome
        /// uses the same elevation convention as the M3 impact styles; the
        /// bubble sits the hit near equator height around the wearer.
        /// </summary>
        public static void Direction(float outwardX, float outwardZ, float elevation, out float x, out float y, out float z)
        {
            x = outwardX;
            y = elevation;
            z = outwardZ;
            Shield3D.ShieldShellModel.Normalize(ref x, ref y, ref z);
        }

        /// <summary>
        /// Column-major shell matrix in IsoRim DRAWN space: unit shell scaled to
        /// (radius, radius * aspectY / squash, radius) at the shell centre.
        /// </summary>
        public static void BuildRippleMatrix(
            float centerX, float centerZ, float centerY, float radius, float aspectY, float squash, float[] m)
        {
            Shield3D.Shield3DMath.BuildShellMatrix(
                centerX, centerZ, centerY, MathF.Max(radius, 0.01f), MathF.Max(aspectY, 0.25f), squash, m);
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
