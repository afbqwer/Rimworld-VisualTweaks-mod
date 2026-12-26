using System;
using Verse;
using VisualTweaks.Beam3D;

namespace VisualTweaks
{
    /// <summary>
    /// One 3D presenter instance (per map). Implemented by the optional IsoRim
    /// compatibility assembly (VisualTweaksIsoRim); the base assembly never
    /// references IsoRim itself. Reads only the pure <see cref="PulseBeamModel"/>
    /// EffectModel snapshot — the driver does not know how the beam is drawn.
    /// </summary>
    public interface IPulseBeamPresenter3D : IDisposable
    {
        /// <summary>
        /// True while the 3D presenter can draw this frame (IsoRim's 3D view is
        /// on and has drawn a frame). False makes the base fall back to the 2D
        /// presenter for this frame, e.g. while the player has the 3D view off.
        /// </summary>
        bool Available { get; }

        void Draw(Map map, in OverlayFrame frame, PulseBeamModel model);
    }

    /// <summary>
    /// Registration seam between the base driver and the optional IsoRim
    /// assembly (same handshake shape as <see cref="AOIntegration"/>).
    ///
    /// Without IsoRim (or when it failed its version check) every delegate here
    /// stays null and the pulse beam keeps its exact 2D path.
    /// </summary>
    public static class PulseBeam3D
    {
        /// <summary>
        /// Creates the per-map 3D presenter, or null while the IsoRim assembly is
        /// not loaded. Injected once at startup by VisualTweaksIsoRim.
        /// </summary>
        public static Func<IPulseBeamPresenter3D?>? CreatePresenter;

        /// <summary>
        /// Optional muzzle-height query for the firing thing (true cells over the
        /// feet). Injected by the IsoRim assembly and backed by Api.MuzzleHeight;
        /// null keeps the default height. Called once per shot on first capture.
        /// </summary>
        public static Func<Thing?, float>? ResolveMuzzleHeight;

        /// <summary>Height of the impact end when no target height is known, in true cells.</summary>
        public const float DefaultMuzzleHeight = 0.8f;
        public const float DefaultImpactHeight = 0.5f;

        /// <summary>
        /// True once an IsoRim assembly registered a presenter. Lets the base
        /// diagnostics log whether the 3D path is wired without referencing IsoRim.
        /// </summary>
        public static bool Registered => CreatePresenter != null;

        internal static void FillHeights(PulseBeamModel model, Thing? launcher)
        {
            float muzzle = DefaultMuzzleHeight;
            Func<Thing?, float>? resolver = ResolveMuzzleHeight;
            if (resolver != null)
            {
                try
                {
                    float h = resolver(launcher);
                    if (h > 0f && !float.IsNaN(h) && !float.IsInfinity(h))
                    {
                        muzzle = h;
                    }
                }
                catch (Exception)
                {
                    // A failing height query must never drop the shot: keep the default.
                }
            }

            model.MuzzleHeight = muzzle;
            model.ImpactHeight = Math.Min(DefaultImpactHeight, muzzle);
        }
    }
}