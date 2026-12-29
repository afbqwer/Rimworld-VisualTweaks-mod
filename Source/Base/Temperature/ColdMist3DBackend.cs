using System;
using UnityEngine;
using Verse;
using VisualTweaks.ColdMist3D;

namespace VisualTweaks
{
    /// <summary>
    /// One 3D cold mist presenter (material + shallow integration slab mesh,
    /// shared across maps). Implemented by the optional IsoRim compatibility
    /// assembly (VisualTweaksIsoRim); the base assembly never references IsoRim
    /// itself and only hands over the pure <see cref="ColdMistVolumeModel"/>
    /// snapshot plus the mask textures the 2D paths already baked.
    /// </summary>
    public interface IColdMist3DPresenter : IDisposable
    {
        /// <summary>True while IsoRim's 3D view is on and has drawn a frame; false falls back to the 2D mist path.</summary>
        bool Available { get; }

        /// <summary>Draws the cold mist layer for one frame; returns true when 3D draw was submitted.</summary>
        bool Draw(Map map, ColdMistVolumeModel model, ColdMist3DTextures textures);
    }

    /// <summary>Mask textures owned by the Base renderers for the current frame.</summary>
    public sealed class ColdMist3DTextures
    {
        /// <summary>Current mask (room temperature mask, or the AO mist density half).</summary>
        public readonly Texture2D? MaskCur;

        /// <summary>Previous density half for the AO mist cross-fade; null falls back to MaskCur.</summary>
        public readonly Texture2D? MaskPrev;

        public ColdMist3DTextures(Texture2D? maskCur, Texture2D? maskPrev)
        {
            MaskCur = maskCur;
            MaskPrev = maskPrev;
        }
    }

    /// <summary>
    /// Registration seam between the Base cold mist renderers and the optional
    /// IsoRim assembly (same handshake shape as <see cref="Gas3DSeam"/>). Without
    /// IsoRim, or when IsoRim failed its version check, <see cref="CreatePresenter"/>
    /// stays null and the cold mist keeps its exact 2D paths.
    /// </summary>
    public static class ColdMist3DSeam
    {
        /// <summary>Creates the cold mist 3D presenter, or null while the IsoRim assembly is not loaded.</summary>
        public static Func<IColdMist3DPresenter?>? CreatePresenter;

        public static bool Registered => CreatePresenter != null;
    }

    /// <summary>
    /// Lazy holder + failure latch for the cold mist 3D presenter. A presenter
    /// that throws is disabled once (one error log) and the 2D paths run again
    /// for the rest of the session.
    /// </summary>
    internal static class ColdMist3DRuntime
    {
        private static IColdMist3DPresenter? presenter;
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

                IColdMist3DPresenter? p = Ensure();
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

        private static IColdMist3DPresenter? Ensure()
        {
            if (tried)
            {
                return presenter;
            }

            tried = true;
            Func<IColdMist3DPresenter?>? factory = ColdMist3DSeam.CreatePresenter;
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
                Log.Error("[Visual Tweaks] Cold mist 3D presenter creation failed; keeping 2D cold mist: " + ex);
            }

            return presenter;
        }

        /// <summary>
        /// Submits one cold mist volume in 3D. Returns false when there is no
        /// presenter, the 3D view is off, or the draw threw — the caller then
        /// runs its original 2D path.
        /// </summary>
        internal static bool TryDraw(Map? map, ColdMistVolumeModel model, ColdMist3DTextures textures)
        {
            if (disabled || map == null)
            {
                return false;
            }

            IColdMist3DPresenter? p = Ensure();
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
                Log.Error("[Visual Tweaks] Cold mist 3D draw failed, falling back to 2D cold mist: " + ex);
                return false;
            }
        }
    }
}