using System;
using System.Collections.Generic;
using Verse;

namespace VisualTweaks.ShieldRipple3D
{
    /// <summary>
    /// One 3D shield-ripple presenter (material + dome / bubble meshes, shared
    /// across maps). Implemented by the optional IsoRim compatibility assembly
    /// (VisualTweaksIsoRim); the base assembly never references IsoRim itself and
    /// only hands over the pure <see cref="ShieldRippleModel"/> list the shield
    /// ripple layer already aged for this frame.
    /// </summary>
    public interface IShieldRipple3DPresenter : IDisposable
    {
        /// <summary>True while IsoRim's 3D view is on and has drawn a frame; false falls back to the 2D ripple path.</summary>
        bool Available { get; }

        /// <summary>Draws every live shield ripple for one frame. The list is reused by the caller.</summary>
        void Draw(Map map, IReadOnlyList<ShieldRippleModel> models);
    }

    /// <summary>
    /// Registration seam between the base shield ripple layer and the optional
    /// IsoRim assembly (same handshake shape as Shield3DSeam and
    /// Shockwave3DSeam). Without IsoRim, or when IsoRim failed its version
    /// check, <see cref="CreatePresenter"/> stays null and every shield hit
    /// keeps its exact 2D path.
    /// </summary>
    public static class ShieldRipple3DSeam
    {
        /// <summary>Creates the shield ripple 3D presenter, or null while the IsoRim assembly is not loaded.</summary>
        public static Func<IShieldRipple3DPresenter?>? CreatePresenter;

        public static bool Registered => CreatePresenter != null;
    }

    /// <summary>
    /// Lazy holder + failure latch for the shield ripple 3D presenter. One
    /// process-wide instance: the material and the shell meshes do not depend on
    /// a map, and IsoRim's DrawnMatrix reads the current draw context. A presenter
    /// that throws is disabled once (one error log) and shield hits fall back to
    /// the 2D ripple for the rest of the session.
    /// </summary>
    internal static class ShieldRipple3DRuntime
    {
        private static IShieldRipple3DPresenter? presenter;
        private static bool tried;
        private static bool disabled;

        private static IShieldRipple3DPresenter? Ensure()
        {
            if (tried)
            {
                return presenter;
            }

            tried = true;
            Func<IShieldRipple3DPresenter?>? factory = ShieldRipple3DSeam.CreatePresenter;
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
                Log.Error("[Visual Tweaks] Shield ripple 3D presenter creation failed; keeping 2D shield ripples: " + ex);
            }

            return presenter;
        }

        /// <summary>
        /// Submits all live ripples in 3D. Returns false when there is no presenter,
        /// the 3D view is off, or the draw threw — the caller then runs its original
        /// 2D path with the same ripples.
        /// </summary>
        internal static bool TryDraw(Map? map, IReadOnlyList<ShieldRippleModel> models)
        {
            if (disabled || map == null || models == null || models.Count == 0)
            {
                return false;
            }

            IShieldRipple3DPresenter? p = Ensure();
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

                p.Draw(map, models);
                return true;
            }
            catch (Exception ex)
            {
                disabled = true;
                Log.Error("[Visual Tweaks] Shield ripple 3D draw failed, falling back to 2D shield ripples: " + ex);
                return false;
            }
        }
    }
}
