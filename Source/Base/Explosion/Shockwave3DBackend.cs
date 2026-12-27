using System;
using System.Collections.Generic;
using Verse;
using VisualTweaks.Shockwave3D;

namespace VisualTweaks
{
    /// <summary>
    /// One 3D shockwave presenter (material + dome mesh, shared across maps).
    /// Implemented by the optional IsoRim compatibility assembly
    /// (VisualTweaksIsoRim); the base assembly never references IsoRim itself and
    /// only hands over the pure <see cref="ShockwaveModel"/> list the explosion
    /// layer already aged for this frame.
    /// </summary>
    public interface IShockwave3DPresenter : IDisposable
    {
        /// <summary>True while IsoRim's 3D view is on and has drawn a frame; false falls back to the 2D ripple path.</summary>
        bool Available { get; }

        /// <summary>Draws every live blast wave for one frame. The list is reused by the caller.</summary>
        void Draw(Map map, IReadOnlyList<ShockwaveModel> models);
    }

    /// <summary>
    /// Registration seam between the base explosion layer and the optional IsoRim
    /// assembly (same handshake shape as <see cref="Shield3DSeam"/> and
    /// <see cref="Beam3DSeam"/>). Without IsoRim, or when IsoRim failed its
    /// version check, <see cref="CreatePresenter"/> stays null and every explosion
    /// keeps its exact 2D path.
    /// </summary>
    public static class Shockwave3DSeam
    {
        /// <summary>Creates the shockwave 3D presenter, or null while the IsoRim assembly is not loaded.</summary>
        public static Func<IShockwave3DPresenter?>? CreatePresenter;

        public static bool Registered => CreatePresenter != null;
    }

    /// <summary>
    /// Lazy holder + failure latch for the shockwave 3D presenter. One process-wide
    /// instance: the material and the dome mesh do not depend on a map, and
    /// IsoRim's DrawnMatrix reads the current draw context. A presenter that throws
    /// is disabled once (one error log) and the explosions fall back to the 2D
    /// ripple for the rest of the session.
    /// </summary>
    internal static class Shockwave3DRuntime
    {
        private static IShockwave3DPresenter? presenter;
        private static bool tried;
        private static bool disabled;

        private static IShockwave3DPresenter? Ensure()
        {
            if (tried)
            {
                return presenter;
            }

            tried = true;
            Func<IShockwave3DPresenter?>? factory = Shockwave3DSeam.CreatePresenter;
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
                Log.Error("[Visual Tweaks] Shockwave 3D presenter creation failed; keeping 2D shockwaves: " + ex);
            }

            return presenter;
        }

        /// <summary>
        /// Submits all live waves in 3D. Returns false when there is no presenter,
        /// the 3D view is off, or the draw threw — the caller then runs its original
        /// 2D path with the same waves.
        /// </summary>
        internal static bool TryDraw(Map? map, IReadOnlyList<ShockwaveModel> models)
        {
            if (disabled || map == null || models == null || models.Count == 0)
            {
                return false;
            }

            IShockwave3DPresenter? p = Ensure();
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
                Log.Error("[Visual Tweaks] Shockwave 3D draw failed, falling back to 2D shockwaves: " + ex);
                return false;
            }
        }
    }
}