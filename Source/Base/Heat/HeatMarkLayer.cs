using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Shared ground heat-mark store and draw layer. Marks come from two sources:
    /// the sweeping beam (a chain deposited along the sweep head's path) and,
    /// when its option is on, the pulse beam (one mark at each shot's impact
    /// point). Both feed this single layer, so every live mark across both beams
    /// is drawn in one instanced batch.
    ///
    /// Marks are independent of the Mote that created them: they outlive it and
    /// cool over heatMarkCool seconds (tick time, so they freeze while paused
    /// and follow game speed). Turning a beam's switch off only stops new marks;
    /// marks already on the ground fade out naturally.
    /// </summary>
    internal sealed class HeatMarkLayer : IOverlayLayer
    {
        // Safety ceiling for live marks. Marks only live heatMarkCool seconds,
        // so in normal play this is only approached when many Grasers sweep at
        // once; the oldest (coolest) marks are dropped instead of growing without
        // bound. Also keeps the whole set inside one instanced draw call.
        internal const int MaxHeatMarks = 960;

        // Ground heat marks, oldest first (deposit order).
        private readonly List<HeatMark> heatMarks = new List<HeatMark>();
        private readonly List<HeatMark> drawMarks = new List<HeatMark>();

        private HeatMarkRenderer? renderer;
        private bool errorLogged;

        /// <summary>Adds one mark timestamped with the current tick / realtime.</summary>
        internal void AddMark(float x, float z)
        {
            AddMark(x, z, 1f);
        }

        /// <summary>
        /// Adds one mark scaled relative to the shared heatMarkSize setting.
        /// VGE ship beams pass their drawSize width factor so a 2-cell-wide
        /// beam leaves a correspondingly larger ember.
        /// </summary>
        internal void AddMark(float x, float z, float sizeScale)
        {
            TickManager? tickManager = Find.TickManager;
            bool useTicks = tickManager != null;
            int nowTick = tickManager?.TicksGame ?? 0;
            AddMark(x, z, nowTick, Time.realtimeSinceStartup, useTicks, sizeScale);
        }

        internal void AddMark(
            float x,
            float z,
            int nowTick,
            float realtime,
            bool useTicks,
            float sizeScale = 1f)
        {
            // Not adapted to IsoRim's 3D view (ground-plane embers): auto-disabled
            // while that view is live, so no new marks are queued and the next flat
            // frame starts clean.
            if (IsoRim3DGate.Suppressed)
            {
                return;
            }

            if (heatMarks.Count >= MaxHeatMarks)
            {
                // Oldest = coolest; dropping it is the least visible choice.
                heatMarks.RemoveAt(0);
            }

            heatMarks.Add(new HeatMark
            {
                X = x,
                Z = z,
                Seed = Rand.Value,
                BirthTick = nowTick,
                BirthRealtime = realtime,
                UseTicks = useTicks,
                SizeScale = sizeScale > 0f ? sizeScale : 1f,
            });
        }

        public void Draw(Map map, in OverlayFrame frame)
        {
            // Auto-disabled in IsoRim's 3D view; AddMark queues nothing while it is
            // live and any pre-existing marks expire by age when the flat view returns.
            if (IsoRim3DGate.Suppressed)
            {
                return;
            }

            if (!GraserBeamBridge.HeatActive)
            {
                if (heatMarks.Count > 0)
                {
                    heatMarks.Clear();
                }

                return;
            }

            if (heatMarks.Count == 0)
            {
                return;
            }

            // Expire cooled marks and compact the list in place (order preserved).
            drawMarks.Clear();
            float cool = Mathf.Max(VisualTweaksSettings.heatMarkCool, 0.05f);
            int live = 0;
            for (int i = 0; i < heatMarks.Count; i++)
            {
                HeatMark mark = heatMarks[i];
                if (mark.AgeSeconds(frame.Tick, frame.Realtime) >= cool)
                {
                    continue;
                }

                heatMarks[live++] = mark;
                drawMarks.Add(mark);
            }

            if (live < heatMarks.Count)
            {
                heatMarks.RemoveRange(live, heatMarks.Count - live);
            }

            if (drawMarks.Count == 0)
            {
                return;
            }

            if (renderer == null)
            {
                renderer = new HeatMarkRenderer();
            }

            try
            {
                renderer.Draw(frame.View, drawMarks, frame.Tick, frame.Realtime);
            }
            catch (Exception ex)
            {
                // A persistent draw failure must not spam the log or leave a
                // broken renderer alive. Disable only the heat marks.
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Heat mark draw failed: " + ex);
                }

                GraserBeamBridge.DisableHeatRuntime(ex.Message);
                renderer?.Dispose();
                renderer = null;
                heatMarks.Clear();
                drawMarks.Clear();
            }
        }

        public void Dispose()
        {
            renderer?.Dispose();
            renderer = null;
            heatMarks.Clear();
            drawMarks.Clear();
            errorLogged = false;
        }
    }

    internal struct HeatMark
    {
        public float X;
        public float Z;
        public float Seed;
        public int BirthTick;
        public float BirthRealtime;
        public bool UseTicks;

        // Relative size multiplier (1 for pulse / Graser marks; VGE passes its
        // drawSize width factor).
        public float SizeScale;

        public float AgeSeconds(int nowTick, float realtime)
        {
            float age = UseTicks
                ? (nowTick - BirthTick) / 60f
                : realtime - BirthRealtime;
            return age > 0f ? age : 0f;
        }
    }
}
