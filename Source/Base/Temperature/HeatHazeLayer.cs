using System;
using System.Collections.Generic;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// A transient radial hot spot fed by another overlay layer (today the
    /// orbital strike beam impact) and stamped into the heat-haze mask's
    /// direct-source channel alongside fires and heat pushers. Coordinates are
    /// world cells; strength is 0..1 in the same scale as a fire plume.
    /// </summary>
    internal struct HeatHazeHotspot
    {
        public float X;
        public float Z;
        public float Radius;
        public float Strength;
    }

    /// <summary>
    /// The high-temperature air shimmer.
    /// </summary>
    internal sealed class HeatHazeLayer : IOverlayLayer
    {
        private HeatHazeRenderer? renderer;
        private bool errorLogged;
        private readonly List<HeatHazeHotspot> externalHotspots = new List<HeatHazeHotspot>();

        /// <summary>
        /// Replaces the extra hot spots supplied by another overlay layer this
        /// frame. They are stamped like any other direct heat source and obey
        /// the heat-haze settings (enable switch, intensity, amplitude, fire
        /// boost). Passing an empty list clears them.
        /// </summary>
        internal void SetExternalHotspots(List<HeatHazeHotspot> hotspots)
        {
            externalHotspots.Clear();
            if (hotspots != null && hotspots.Count > 0)
            {
                externalHotspots.AddRange(hotspots);
            }
        }

        internal void ClearExternalHotspots()
        {
            externalHotspots.Clear();
        }

        public void Draw(Map map, in OverlayFrame frame)
        {
            if (!HeatHazeBridge.Active)
            {
                return;
            }

            if (renderer == null)
            {
                renderer = new HeatHazeRenderer();
            }

            try
            {
                renderer.Draw(
                    map,
                    frame.View,
                    frame.Paused,
                    frame.Speed,
                    externalHotspots);
            }
            catch (Exception ex)
            {
                // A persistent draw failure must not spam the log or leave a broken
                // renderer alive. Disable the feature for this session instead.
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Heat haze draw failed: " + ex);
                }

                HeatHazeBridge.DisableRuntime(ex.Message);
                renderer?.Dispose();
                renderer = null;
            }
        }

        public void Dispose()
        {
            renderer?.Dispose();
            renderer = null;
            errorLogged = false;
            externalHotspots.Clear();
        }
    }
}
