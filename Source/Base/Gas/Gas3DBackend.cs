using System;
using UnityEngine;
using Verse;
using VisualTweaks.Gas3D;

namespace VisualTweaks
{
    /// <summary>
    /// One 3D gas presenter (material + integration slab mesh, shared across
    /// maps). Implemented by the optional IsoRim compatibility assembly
    /// (VisualTweaksIsoRim); the base assembly never references IsoRim itself
    /// and only hands over the pure <see cref="GasVolumeModel"/> snapshot plus
    /// the density textures the 2D path already baked.
    /// </summary>
    public interface IGas3DPresenter : IDisposable
    {
        /// <summary>True while IsoRim's 3D view is on and has drawn a frame; false falls back to the 2D gas path.</summary>
        bool Available { get; }

        /// <summary>Draws the gas volume for one frame; returns true when 3D draw was submitted.</summary>
        bool Draw(Map map, GasVolumeModel model, GasVolumeTextures textures);
    }

    /// <summary>Density textures owned by the Base gas renderer for the current frame.</summary>
    public sealed class GasVolumeTextures
    {
        public readonly Texture2D? GasCur;
        public readonly Texture2D? GasPrev;
        public readonly Texture2D? WideCur;
        public readonly Texture2D? WidePrev;
        public readonly Texture2D? Wind;

        /// <summary>AO water-mist density halves (optional; null when the mist channel is empty).</summary>
        public readonly Texture2D? MistCur;
        public readonly Texture2D? MistPrev;

        public GasVolumeTextures(
            Texture2D? gasCur,
            Texture2D? gasPrev,
            Texture2D? wideCur,
            Texture2D? widePrev,
            Texture2D? wind,
            Texture2D? mistCur = null,
            Texture2D? mistPrev = null)
        {
            GasCur = gasCur;
            GasPrev = gasPrev;
            WideCur = wideCur;
            WidePrev = widePrev;
            Wind = wind;
            MistCur = mistCur;
            MistPrev = mistPrev;
        }
    }

    /// <summary>
    /// Registration seam between the base gas renderer and the optional IsoRim
    /// assembly (same handshake shape as <see cref="Shield3DSeam"/>). Without
    /// IsoRim, or when IsoRim failed its version check, <see cref="CreatePresenter"/>
    /// stays null and the gas field keeps its exact 2D path.
    /// </summary>
    public static class Gas3DSeam
    {
        /// <summary>Creates the gas 3D presenter, or null while the IsoRim assembly is not loaded.</summary>
        public static Func<IGas3DPresenter?>? CreatePresenter;

        public static bool Registered => CreatePresenter != null;
    }

    /// <summary>
    /// Lazy holder + failure latch for the gas 3D presenter. A presenter that
    /// throws is disabled once (one error log) and the gas field falls back to
    /// the 2D quad for the rest of the session.
    /// </summary>
    internal static class Gas3DRuntime
    {
        private static IGas3DPresenter? presenter;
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

                IGas3DPresenter? p = Ensure();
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

        private static IGas3DPresenter? Ensure()
        {
            if (tried)
            {
                return presenter;
            }

            tried = true;
            Func<IGas3DPresenter?>? factory = Gas3DSeam.CreatePresenter;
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
                Log.Error("[Visual Tweaks] Gas 3D presenter creation failed; keeping 2D gas: " + ex);
            }

            return presenter;
        }

        /// <summary>
        /// Submits one gas volume in 3D. Returns false when there is no
        /// presenter, the 3D view is off, or the draw threw — the caller then
        /// runs its original 2D path.
        /// </summary>
        internal static bool TryDraw(Map? map, GasVolumeModel model, GasVolumeTextures textures)
        {
            if (disabled || map == null)
            {
                return false;
            }

            IGas3DPresenter? p = Ensure();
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

                return p.Draw(map, model, textures);
            }
            catch (Exception ex)
            {
                disabled = true;
                Log.Error("[Visual Tweaks] Gas 3D draw failed, falling back to 2D gas: " + ex);
                return false;
            }
        }
    }
}