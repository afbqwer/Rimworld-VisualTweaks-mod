using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Procedural sweeping beams and their ground heat marks, one tracked entry
    /// per Mote_GraserBeamBase. The vanilla Mote stays alive and is driven by
    /// Verb_ShootBeam exactly as before (it moves the sweep head every tick and
    /// owns the fade-in / fade-out through Mote.Alpha); every frame its
    /// DrawMote prefix hands us the resolved transform, Alpha, AgeSecs and
    /// instance colour. We rebuild the auto-fitted quad from the live transform
    /// and deposit ground heat marks along the head's path.
    ///
    /// Unlike the pulse beam there is no separate lifetime: the sweep lasts as
    /// long as the Mote lives and fades with Mote.Alpha. Heat marks outlive the
    /// Mote and cool independently over graserHeatCool seconds (tick time, so
    /// they freeze while paused and follow game speed).
    /// </summary>
    internal sealed class GraserBeamLayer : IOverlayLayer
    {
        // Distance between deposited heat marks along the sweep head's path, in
        // cells (preview default 0.10). This is a position history: corners in
        // the sweep bend the chain instead of snapping a directional trail.
        private const float HeatSpacing = 0.10f;

        // A single frame cannot reasonably move the head more than a few cells;
        // stop depositing after this many marks and resync to the head so a
        // teleport (or a modded verb) never floods the list.
        private const int MaxHeatStepsPerFrame = 64;

        // Safety ceiling for live marks. Marks only live graserHeatCool seconds,
        // so in normal play this is never reached; when many Grasers sweep at
        // once the oldest (coolest) marks are dropped instead of growing without
        // bound. Also keeps the whole set inside one instanced draw call.
        internal const int MaxHeatMarks = 960;

        private readonly Dictionary<Mote, GraserBeamInstance> beams =
            new Dictionary<Mote, GraserBeamInstance>();

        // Ground heat marks, oldest first (deposit order).
        private readonly List<GraserHeatMark> heatMarks = new List<GraserHeatMark>();

        // Reused every frame.
        private readonly List<GraserBeamInstance> drawBeams = new List<GraserBeamInstance>();
        private readonly List<GraserHeatMark> drawMarks = new List<GraserHeatMark>();
        private readonly List<Mote> removeList = new List<Mote>();

        private GraserBeamRenderer? beamRenderer;
        private GraserHeatRenderer? heatRenderer;
        private bool errorLogged;

        /// <summary>
        /// Called once per drawn frame by the Mote.DrawMote prefix, after the
        /// MoteDualAttached has resolved both links. center / rotation / length
        /// are the live transform the native quad would use; alpha is
        /// Mote.Alpha (fade-in, maintained plateau, fade-out); ageSecs is
        /// Mote.AgeSecs; instanceColor is Mote.instanceColor (white in vanilla).
        /// </summary>
        internal void Track(
            Mote mote,
            Vector3 center,
            float rotation,
            float length,
            float alpha,
            float ageSecs,
            Color instanceColor)
        {
            if (length < 1e-3f)
            {
                return;
            }

            ComputeGeometry(
                VisualTweaksSettings.graserHaloWidth,
                GraserBeamRenderer.FlareWidth,
                VisualTweaksSettings.graserMuzzleSize,
                VisualTweaksSettings.graserImpactSize,
                VisualTweaksSettings.graserArcSize,
                out float quadW,
                out float pad);

            Vector3 position = new Vector3(center.x, GraserBeamRenderer.Altitude, center.z);
            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 forward = rotationQuat * Vector3.forward;
            float dirX = forward.x;
            float dirZ = forward.z;
            Vector3 scale = new Vector3(quadW, 1f, length + pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotationQuat, scale);

            float halfLength = (length + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            float radius = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth);

            // Sweep head = the second attach link, half a beam length ahead of
            // the exact midpoint along local +Z.
            float headX = center.x + dirX * length * 0.5f;
            float headZ = center.z + dirZ * length * 0.5f;

            Color core = ResolveCoreColor(instanceColor);

            TickManager? tickManager = Find.TickManager;
            bool useTicks = tickManager != null;
            int nowTick = tickManager?.TicksGame ?? 0;
            float realtime = Time.realtimeSinceStartup;

            if (beams.TryGetValue(mote, out GraserBeamInstance beam))
            {
                if (alpha > 0f)
                {
                    DepositHeat(ref beam.MarkX, ref beam.MarkZ, headX, headZ, nowTick, realtime, useTicks);
                }

                beam.CenterX = center.x;
                beam.CenterZ = center.z;
                beam.Radius = radius;
                beam.Length = length;
                beam.QuadWidth = quadW;
                beam.Pad = pad;
                beam.AgeSecs = ageSecs;
                beam.Alpha = alpha;
                beam.Intensity = VisualTweaksSettings.graserIntensity;
                beam.DirX = dirX;
                beam.DirZ = dirZ;
                beam.CoreR = core.r;
                beam.CoreG = core.g;
                beam.CoreB = core.b;
                beam.Matrix = matrix;
                beams[mote] = beam;
                return;
            }

            if (alpha > 0f)
            {
                AddHeatMark(headX, headZ, nowTick, realtime, useTicks);
            }

            beams.Add(mote, new GraserBeamInstance
            {
                CenterX = center.x,
                CenterZ = center.z,
                Radius = radius,
                Length = length,
                QuadWidth = quadW,
                Pad = pad,
                AgeSecs = ageSecs,
                Alpha = alpha,
                Intensity = VisualTweaksSettings.graserIntensity,
                Seed = Rand.Value,
                DirX = dirX,
                DirZ = dirZ,
                CoreR = core.r,
                CoreG = core.g,
                CoreB = core.b,
                Matrix = matrix,
                MarkX = headX,
                MarkZ = headZ,
            });
        }

        private static Color ResolveCoreColor(Color instanceColor)
        {
            // The beam's real colour: the same product the native Graphic_Mote
            // would tint its texture with (graphicData.color * instanceColor).
            // Vanilla leaves both white, so the vanilla Graser's core is white;
            // the halo hue is derived from that in the shader.
            Color core = instanceColor * GraserBeamBridge.MoteDefColor;
            core.a = 1f;
            return core;
        }

        private void AddHeatMark(float x, float z, int nowTick, float realtime, bool useTicks)
        {
            if (heatMarks.Count >= MaxHeatMarks)
            {
                // Oldest = coolest; dropping it is the least visible choice.
                heatMarks.RemoveAt(0);
            }

            heatMarks.Add(new GraserHeatMark
            {
                X = x,
                Z = z,
                Seed = Rand.Value,
                BirthTick = nowTick,
                BirthRealtime = realtime,
                UseTicks = useTicks,
            });
        }

        private void DepositHeat(
            ref float markX,
            ref float markZ,
            float headX,
            float headZ,
            int nowTick,
            float realtime,
            bool useTicks)
        {
            for (int step = 0; step < MaxHeatStepsPerFrame; step++)
            {
                float dx = headX - markX;
                float dz = headZ - markZ;
                float dist = Mathf.Sqrt(dx * dx + dz * dz);
                if (dist < HeatSpacing)
                {
                    return;
                }

                float f = HeatSpacing / dist;
                markX += dx * f;
                markZ += dz * f;
                AddHeatMark(markX, markZ, nowTick, realtime, useTicks);
            }

            // The head moved an implausible distance in one frame: resync rather
            // than leaving a long straight chain of marks across the map.
            markX = headX;
            markZ = headZ;
        }

        public void Draw(Map map, in OverlayFrame frame)
        {
            if (!GraserBeamBridge.Active)
            {
                if (beams.Count > 0)
                {
                    beams.Clear();
                }

                if (heatMarks.Count > 0)
                {
                    heatMarks.Clear();
                }

                return;
            }

            // Vanilla hides motes during cutscenes / clean screenshots; hide the
            // replacement and the ground marks with them.
            if (Find.UIRoot.HideMotes)
            {
                return;
            }

            drawBeams.Clear();
            removeList.Clear();

            foreach (KeyValuePair<Mote, GraserBeamInstance> pair in beams)
            {
                Mote mote = pair.Key;
                GraserBeamInstance beam = pair.Value;
                if (mote.Destroyed || !mote.Spawned)
                {
                    removeList.Add(mote);
                    continue;
                }

                if (beam.Alpha > 0f)
                {
                    drawBeams.Add(beam);
                }
            }

            for (int i = 0; i < removeList.Count; i++)
            {
                beams.Remove(removeList[i]);
            }

            if (beams.Count == 0)
            {
                beams.TrimExcess();
            }

            // Expire cooled marks and compact the list in place (order preserved).
            drawMarks.Clear();
            float cool = Mathf.Max(VisualTweaksSettings.graserHeatCool, 0.05f);
            int live = 0;
            for (int i = 0; i < heatMarks.Count; i++)
            {
                GraserHeatMark mark = heatMarks[i];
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

            if (drawBeams.Count == 0 && drawMarks.Count == 0)
            {
                return;
            }

            if (drawBeams.Count > 0 && beamRenderer == null)
            {
                beamRenderer = new GraserBeamRenderer();
            }

            if (drawMarks.Count > 0 && heatRenderer == null)
            {
                heatRenderer = new GraserHeatRenderer();
            }

            try
            {
                if (beamRenderer != null && drawBeams.Count > 0)
                {
                    beamRenderer.Draw(frame.View, drawBeams);
                }

                if (heatRenderer != null && drawMarks.Count > 0)
                {
                    heatRenderer.Draw(frame.View, drawMarks, frame.Tick, frame.Realtime);
                }
            }
            catch (Exception ex)
            {
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Graser beam draw failed: " + ex);
                }

                GraserBeamBridge.DisableRuntime(ex.Message);
                beamRenderer?.Dispose();
                beamRenderer = null;
                heatRenderer?.Dispose();
                heatRenderer = null;
                beams.Clear();
                heatMarks.Clear();
            }
        }

        public void Dispose()
        {
            beamRenderer?.Dispose();
            beamRenderer = null;
            heatRenderer?.Dispose();
            heatRenderer = null;
            beams.Clear();
            heatMarks.Clear();
            drawBeams.Clear();
            drawMarks.Clear();
            removeList.Clear();
            errorLogged = false;
        }

        /// <summary>
        /// Auto-fit of the beam quad from the visible radii, identical to
        /// computeGeometry() in Tools/GraserBeamPreview.html:
        ///   lateral: flared halo + outer bloom tail, sweep-head bloom, wide
        ///            muzzle lobe, the welding-arc cross arms
        ///   along:   pad beyond the muzzle / head (radial glows + arc arms) and
        ///            the soft halo wrap past both ends
        /// Heat marks are a separate ground layer and are not bounded by this quad.
        /// </summary>
        internal static void ComputeGeometry(
            float haloW,
            float flareWidth,
            float muzzleSize,
            float impactSize,
            float arcSize,
            out float quadW,
            out float pad)
        {
            float effHalo = haloW * (1f + flareWidth * 0.85f);
            float arcExt = arcSize * 2.2f;
            float halfW = Mathf.Max(
                Mathf.Max(effHalo * 4.6f, impactSize * 2.6f),
                Mathf.Max(muzzleSize * 3.0f, arcExt)) + 0.10f;
            pad = Mathf.Max(
                Mathf.Max(impactSize * 2.9f, muzzleSize * 3.0f),
                Mathf.Max(effHalo * 2.0f, arcExt)) + 0.12f;
            quadW = halfW * 2f;
        }
    }

    internal struct GraserBeamInstance
    {
        public float CenterX;
        public float CenterZ;
        public float Radius;

        public float Length;
        public float QuadWidth;
        public float Pad;
        public float AgeSecs;
        public float Alpha;
        public float Intensity;
        public float Seed;

        // World-space unit direction (x, z) from muzzle to sweep head, read from
        // the quad's local +Z: the fragment shader converts its beam-local
        // offset from the head back to world axes for the world-aligned cross.
        public float DirX;
        public float DirZ;

        // Effective beam colour: Mote instanceColor * def graphicData.color
        // (white for the vanilla Graser).
        public float CoreR;
        public float CoreG;
        public float CoreB;

        public Matrix4x4 Matrix;

        // Last deposited heat-mark position on this sweep's head path.
        public float MarkX;
        public float MarkZ;
    }

    internal struct GraserHeatMark
    {
        public float X;
        public float Z;
        public float Seed;
        public int BirthTick;
        public float BirthRealtime;
        public bool UseTicks;

        public float AgeSeconds(int nowTick, float realtime)
        {
            float age = UseTicks
                ? (nowTick - BirthTick) / 60f
                : realtime - BirthRealtime;
            return age > 0f ? age : 0f;
        }
    }
}
