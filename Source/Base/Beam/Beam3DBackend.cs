using System;
using Verse;
using VisualTweaks.Beam3D;

namespace VisualTweaks
{
    /// <summary>
    /// One 3D presenter instance (per map). Implemented by the optional IsoRim
    /// compatibility assembly (VisualTweaksIsoRim); the base assembly never
    /// references IsoRim itself. Reads only the pure EffectModel snapshots
    /// (<see cref="PulseBeamModel"/>, <see cref="GraserBeamModel"/>,
    /// <see cref="OrbitalBeamModel"/>) — the drivers do not know how a beam is
    /// drawn.
    ///
    /// M2: one presenter and one seam for the whole beam family (pulse /
    /// pulse-compat / VGE / VWEL through DrawPulse, the Graser sweep and the
    /// VGE sustained anticraft beam through DrawGraser, orbital strikes through
    /// DrawOrbital), so the base layers share the same 3D-availability,
    /// failure-fallback and disposal contract.
    /// </summary>
    public interface IBeam3DPresenter : IDisposable
    {
        /// <summary>
        /// True while the 3D presenter can draw this frame (IsoRim's 3D view is
        /// on and has drawn a frame). False makes the base fall back to the 2D
        /// presenter for this frame, e.g. while the player has the 3D view off.
        /// </summary>
        bool Available { get; }

        void DrawPulse(Map map, in OverlayFrame frame, PulseBeamModel model);

        void DrawGraser(Map map, in OverlayFrame frame, GraserBeamModel model);

        void DrawOrbital(Map map, in OverlayFrame frame, OrbitalBeamModel model);
    }

    /// <summary>
    /// Registration seam between the base drivers and the optional IsoRim
    /// assembly (same handshake shape as <see cref="AOIntegration"/>).
    ///
    /// Without IsoRim (or when it failed its version check) every delegate here
    /// stays null and every beam keeps its exact 2D path.
    /// </summary>
    public static class Beam3DSeam
    {
        /// <summary>
        /// Creates the per-map 3D presenter, or null while the IsoRim assembly is
        /// not loaded. Injected once at startup by VisualTweaksIsoRim.
        /// </summary>
        public static Func<IBeam3DPresenter?>? CreatePresenter;

        /// <summary>
        /// Optional muzzle-height query for the firing thing (true cells over the
        /// feet). Injected by the IsoRim assembly and backed by Api.MuzzleHeight;
        /// null keeps the default height. Called once per shot on first capture.
        /// </summary>
        public static Func<Thing?, float>? ResolveMuzzleHeight;

        /// <summary>Default heights in true cells when no launcher height is known.</summary>
        public const float DefaultMuzzleHeight = 0.8f;
        public const float DefaultImpactHeight = 0.5f;
        public const float DefaultHeadHeight = 0.45f;

        /// <summary>
        /// True once an IsoRim assembly registered a presenter. Lets the base
        /// diagnostics log whether the 3D path is wired without referencing IsoRim.
        /// </summary>
        public static bool Registered => CreatePresenter != null;

        internal static float ResolveMuzzle(Thing? launcher, float fallback)
        {
            float muzzle = fallback;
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

            return muzzle;
        }

        internal static void FillPulseHeights(PulseBeamModel model, Thing? launcher, Thing? target = null)
        {
            float muzzle = ResolveMuzzle(launcher, DefaultMuzzleHeight);
            model.MuzzleHeight = muzzle;
            model.ImpactHeight = Math.Min(DefaultImpactHeight, muzzle);
            model.StartLift = Floor3DSeam.Lift(launcher);
            model.EndLift = Floor3DSeam.Lift(target);
        }

        internal static void FillGraserHeights(GraserBeamModel model, Thing? launcher, Thing? target = null)
        {
            float muzzle = ResolveMuzzle(launcher, DefaultMuzzleHeight);
            model.MuzzleHeight = muzzle;
            model.HeadHeight = Math.Min(DefaultHeadHeight, muzzle);
            model.StartLift = Floor3DSeam.Lift(launcher);
            model.EndLift = Floor3DSeam.Lift(target);
        }
    }
}