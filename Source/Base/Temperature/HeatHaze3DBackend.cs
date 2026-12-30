using System;
using UnityEngine;
using Verse;
using VisualTweaks.HeatHaze3D;

namespace VisualTweaks
{
    /// <summary>
    /// Optional 3D presenter for the high-temperature air shimmer, implemented
    /// by the IsoRim compatibility assembly. The base assembly never references
    /// IsoRim: it only hands over the pure model snapshot and the mask texture
    /// the existing 2D bake already produced.
    /// </summary>
    public interface IHeatHaze3DPresenter : IDisposable
    {
        /// <summary>True while IsoRim's 3D view is live and the scene depth needed for strict occlusion is present.</summary>
        bool Available { get; }

        /// <summary>Draws the 3D heat plume for one frame; false falls back to the 2D heat-haze quad.</summary>
        bool Draw(Map map, HeatHazeVolumeModel model, Texture2D mask);
    }

    /// <summary>
    /// Registration seam between the Base heat-haze renderer and the optional
    /// IsoRim assembly. Without IsoRim (or after a failed version check)
    /// CreatePresenter stays null and the 2D path is untouched.
    /// </summary>
    public static class HeatHaze3DSeam
    {
        public static Func<IHeatHaze3DPresenter?>? CreatePresenter;

        public static bool Registered => CreatePresenter != null;
    }

    /// <summary>
    /// Lazy holder + failure latch for the heat-haze 3D presenter. Any failure
    /// (creation, missing scene depth, shader, draw) logs once, latches 3D off
    /// for the session and lets the Base renderer keep its original 2D path.
    /// </summary>
    internal static class HeatHaze3DRuntime
    {
        private static IHeatHaze3DPresenter? presenter;
        private static bool tried;
        private static bool disabled;

        internal static bool Active
        {
            get
            {
                if (disabled)
                {
                    return false;
                }

                IHeatHaze3DPresenter? p = Ensure();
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

        private static IHeatHaze3DPresenter? Ensure()
        {
            if (tried)
            {
                return presenter;
            }

            tried = true;
            Func<IHeatHaze3DPresenter?>? factory = HeatHaze3DSeam.CreatePresenter;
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
                Log.Error("[Visual Tweaks] Heat haze 3D presenter creation failed; keeping 2D heat haze: " + ex);
            }

            return presenter;
        }

        internal static bool TryDraw(Map? map, HeatHazeVolumeModel model, Texture2D mask)
        {
            if (disabled || map == null)
            {
                return false;
            }

            IHeatHaze3DPresenter? p = Ensure();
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

                return p.Draw(map, model, mask);
            }
            catch (Exception ex)
            {
                disabled = true;
                Log.Error("[Visual Tweaks] Heat haze 3D disabled, falling back to 2D heat haze: " + ex);
                return false;
            }
        }
    }
}