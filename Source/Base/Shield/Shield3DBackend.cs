using System;
using Verse;
using VisualTweaks.Shield3D;

namespace VisualTweaks
{
    /// <summary>
    /// One 3D shield presenter (materials + shell meshes, shared across maps).
    /// Implemented by the optional IsoRim compatibility assembly
    /// (VisualTweaksIsoRim); the base assembly never references IsoRim itself and
    /// only hands over the pure <see cref="ShieldShellModel"/> snapshot the
    /// renderers already build for the 2D path.
    /// </summary>
    public interface IShield3DPresenter : IDisposable
    {
        /// <summary>True while IsoRim's 3D view is on and has drawn a frame; false falls back to the 2D shield path.</summary>
        bool Available { get; }

        /// <summary>Draws the base shell and its live impacts for one frame.</summary>
        void Draw(Map map, ShieldShellModel model);
    }

    /// <summary>
    /// Registration seam between the base shield renderers and the optional IsoRim
    /// assembly (same handshake shape as <see cref="Beam3DSeam"/>). Without IsoRim,
    /// or when IsoRim failed its version check, <see cref="CreatePresenter"/> stays
    /// null and every shield keeps its exact 2D path.
    /// </summary>
    public static class Shield3DSeam
    {
        /// <summary>Creates the shield 3D presenter, or null while the IsoRim assembly is not loaded.</summary>
        public static Func<IShield3DPresenter?>? CreatePresenter;

        public static bool Registered => CreatePresenter != null;
    }

    /// <summary>
    /// Lazy holder + failure latch for the shield 3D presenter. The presenter is a
    /// single process-wide instance: materials and the two shell meshes do not
    /// depend on a map, and IsoRim's DrawnMatrix reads the current draw context.
    /// A presenter that throws is disabled once (one error log) and the shields
    /// fall back to the 2D path for the rest of the session.
    /// </summary>
    internal static class Shield3DRuntime
    {
        private static IShield3DPresenter? presenter;
        private static bool tried;
        private static bool disabled;

        /// <summary>True when a 3D presenter exists and the 3D view is live this frame.</summary>
        internal static bool Active
        {
            get
            {
                if (disabled)
                {
                    return false;
                }

                IShield3DPresenter? p = Ensure();
                if (p == null)
                {
                    return false;
                }

                try
                {
                    return p.Available;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        private static IShield3DPresenter? Ensure()
        {
            if (tried)
            {
                return presenter;
            }

            tried = true;
            Func<IShield3DPresenter?>? factory = Shield3DSeam.CreatePresenter;
            if (factory == null)
            {
                return null;
            }

            try
            {
                presenter = factory();
            }
            catch (Exception ex)
            {
                disabled = true;
                Log.Error("[Visual Tweaks] Shield 3D presenter creation failed; keeping 2D shields: " + ex);
            }

            return presenter;
        }

        /// <summary>
        /// Submits one shell in 3D. Returns false when there is no presenter, the 3D
        /// view is off, or the draw threw — the caller then runs its original 2D path.
        /// </summary>
        internal static bool TryDraw(Map? map, ShieldShellModel model)
        {
            if (disabled || map == null)
            {
                return false;
            }

            IShield3DPresenter? p = Ensure();
            if (p == null)
            {
                return false;
            }

            try
            {
                if (!p.Available)
                {
                    return false;
                }

                p.Draw(map, model);
                return true;
            }
            catch (Exception ex)
            {
                disabled = true;
                Log.Error("[Visual Tweaks] Shield 3D draw failed, falling back to 2D shields: " + ex);
                return false;
            }
        }
    }
}