using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Procedural beams, one tracked entry per Mote_BeamRepeaterLaser. The Mote
    /// stays alive as the attachment driver: the first frame its DrawMote prefix
    /// runs, the already-resolved transform (midpoint, rotation, length) seeds the
    /// auto-fitted quad. With the tracking option on, later frames rebuild the
    /// quad from the Mote's live transform (moving launchers / targets followed
    /// like vanilla); off (default) the fired-moment transform is kept. All visual
    /// detail lives in the fragment shader — an instance is just the quad
    /// transform plus a few floats.
    /// </summary>
    internal sealed class BeamLayer : IOverlayLayer
    {
        // Shared ground heat-mark layer: each pulse shot drops one mark at its
        // impact point when the pulse beam's "heat mark" option is on.
        private readonly HeatMarkLayer heatMarks;

        // Keyed by the driving Mote so every frame updates the same entry. Entries
        // deliberately outlive the visual while the Mote lives (an expired beam
        // must not be registered again by the next DrawMote call) and survive the
        // Mote for the rest of the configured life, holding the last transform.
        private readonly Dictionary<Mote, BeamInstance> beams =
            new Dictionary<Mote, BeamInstance>();

        // Reused every frame: entries to draw and expired keys to drop.
        private readonly List<BeamInstance> drawList = new List<BeamInstance>();
        private readonly List<Mote> removeList = new List<Mote>();

        private BeamRenderer? renderer;
        private bool errorLogged;

        internal BeamLayer(HeatMarkLayer heatMarks)
        {
            this.heatMarks = heatMarks;
        }

        /// <summary>
        /// Called once per drawn frame by the Mote.DrawMote prefix, after the Mote
        /// has resolved both links. <paramref name="rotation"/> is the Mote's
        /// exactRotation (Unity yaw, local +Z pointing at the second link) and
        /// <paramref name="length"/> its ExactScale.z (distance in cells).
        /// </summary>
        internal void Track(Mote mote, Map map, Vector3 center, float rotation, float length)
        {
            if (length < 1e-3f)
            {
                return;
            }

            // Auto-fit is cheap arithmetic and follows the current settings, so a
            // live slider change widens the quad together with the glow.
            ComputeGeometry(
                VisualTweaksSettings.beamHaloWidth,
                BeamRenderer.FlareWidth,
                VisualTweaksSettings.beamMuzzleSize,
                VisualTweaksSettings.beamImpactSize,
                BeamRenderer.ArcSize,
                out float quadW,
                out float pad);

            // Same transform MoteDualAttached + Graphic_Mote would have built for
            // the native quad (local +Z from muzzle to target, local X across),
            // except the width is our auto-fitted quadW instead of drawSize 1 and
            // the length carries a pad at each end for the muzzle/impact glow.
            Vector3 position = new Vector3(center.x, BeamRenderer.Altitude, center.z);
            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 forward = rotationQuat * Vector3.forward;
            float dirX = forward.x;
            float dirZ = forward.z;
            Vector3 scale = new Vector3(quadW, 1f, length + pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotationQuat, scale);

            // Bounding radius of the rotated quad, used for cheap view culling.
            float halfLength = (length + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            float radius = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth);

            if (beams.TryGetValue(mote, out BeamInstance beam))
            {
                // Existing entry: only follow the Mote's live transform when the
                // tracking option is on. Off (default) keeps the transform from
                // the frame the shot was fired, so a beam mid-flash does not
                // swing around when its launcher or target moves.
                if (!VisualTweaksSettings.beamTrackTargets)
                {
                    return;
                }

                beam.CenterX = center.x;
                beam.CenterZ = center.z;
                beam.Radius = radius;
                beam.Length = length;
                beam.QuadWidth = quadW;
                beam.Pad = pad;
                beam.Intensity = VisualTweaksSettings.beamIntensity;
                beam.DirX = dirX;
                beam.DirZ = dirZ;
                beam.Matrix = matrix;
                beams[mote] = beam;
                return;
            }

            // No artificial cap: each entry corresponds 1:1 to a live vanilla Mote,
            // which the game already created, ticks and would draw itself. Our
            // tracked/drawn count is therefore bounded by the live Mote population
            // (a Beam Repeater has at most ~3 in flight: 30 ticks of Mote life at
            // one shot per 10 ticks), and never exceeds what vanilla would have
            // drawn. A fixed cap would only drop visuals for valid Motes while the
            // prefix still suppresses their native draw.

            TickManager? tickManager = Find.TickManager;
            bool useTicks = tickManager != null;
            int startTick = tickManager?.TicksGame ?? 0;

            float life = Mathf.Clamp(
                VisualTweaksSettings.beamDuration,
                VisualTweaksSettings.MinBeamDuration,
                VisualTweaksSettings.MaxBeamDuration);

            // One heat mark at the impact point per pulse shot (default on). It
            // is dropped only on the first frame this Mote is tracked, so the
            // mark lands where the shot hit even when the beam itself follows a
            // moving target afterwards.
            float impactX = center.x + dirX * length * 0.5f;
            float impactZ = center.z + dirZ * length * 0.5f;
            if (VisualTweaksSettings.beamHeatMarkEnabled && GraserBeamBridge.HeatActive)
            {
                heatMarks.AddMark(impactX, impactZ);
            }

            // Optional vanilla scorch mark at the impact point (default on): the
            // same Fleck_BeamBurn the vanilla Graser drops on the ground under
            // its sweep head, spawned once per pulse shot where the shot hit.
            // It is independent from the procedural heat mark above — that one
            // is a short-lived glowing ember, this one is the vanilla dark burn
            // texture that lingers for about 10 seconds. No-op without Biotech
            // (the def is null) and in screenshot mode (Track is not called).
            if (VisualTweaksSettings.beamScorchMarkEnabled)
            {
                FleckDef? burnDef = BeamBridge.BeamBurnFleckDef;
                if (burnDef != null && map != null)
                {
                    // Altitude is set by the Fleck's own layer when drawn, so y
                    // is irrelevant; 0 matches vanilla's own spawn vector.
                    FleckMaker.Static(
                        new Vector3(impactX, 0f, impactZ),
                        map,
                        burnDef);
                }
            }

            beams.Add(mote, new BeamInstance
            {
                CenterX = center.x,
                CenterZ = center.z,
                Radius = radius,
                Length = length,
                QuadWidth = quadW,
                Pad = pad,
                Life = life,
                InvLife = 1f / life,
                Intensity = VisualTweaksSettings.beamIntensity,
                Seed = Rand.Value,
                DirX = dirX,
                DirZ = dirZ,
                Matrix = matrix,
                StartTick = startTick,
                StartRealtime = Time.realtimeSinceStartup,
                UseTicks = useTicks,
            });
        }

        /// <summary>
        /// Auto-fit of the quad from the visible radii, identical to
        /// computeGeometry() in Tools/BeamPreview.html:
        ///   lateral: flared halo + outer bloom tail, impact bloom, wide muzzle lobe,
        ///            the impact cross flash arms
        ///   along:   pad beyond the muzzle (radial glow), beyond the target
        ///            (radial glow + cross flash), and the soft halo wrap past
        ///            both ends
        /// At the muzzle the flare widens the halo by (1 + flareWidth * 0.85);
        /// that flared halo is the widest lateral glow, and the shader lets the
        /// halo / bloom fade past both beam ends over ~1.9 local haloW, so the
        /// pad has to cover that fade too. The impact cross flash is world-axis
        /// aligned, so its arm length (arcSize * 2.2) has to fit both axes. The
        /// +0.10 / +0.12 guard bands keep the shader's soft edge fade on the
        /// extreme tails instead of visible glow.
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

        public void Draw(Map map, in OverlayFrame frame)
        {
            if (!BeamBridge.Active)
            {
                // Feature switched off (or screenshot mode): drop everything so no
                // stale beam reappears when it is switched back on. The Motes
                // themselves are drawing vanilla again.
                if (beams.Count > 0)
                {
                    beams.Clear();
                }
                return;
            }

            if (beams.Count == 0)
            {
                return;
            }

            drawList.Clear();
            removeList.Clear();

            foreach (KeyValuePair<Mote, BeamInstance> pair in beams)
            {
                Mote mote = pair.Key;
                BeamInstance beam = pair.Value;
                float age = beam.AgeSeconds(frame.Tick);
                if (age >= beam.Life)
                {
                    // Expired. Keep the entry while the driving Mote is alive so
                    // its next DrawMote call does not start a fresh beam; drop it
                    // once the Mote is gone and the visual has finished.
                    if (mote.Destroyed || !mote.Spawned)
                    {
                        removeList.Add(mote);
                    }
                    continue;
                }

                drawList.Add(beam);
            }

            for (int i = 0; i < removeList.Count; i++)
            {
                beams.Remove(removeList[i]);
            }

            if (beams.Count == 0)
            {
                // Drop the high-water bucket capacity after a spike so an
                // exceptional burst does not pin memory for the session.
                beams.TrimExcess();
                return;
            }

            if (drawList.Count == 0)
            {
                return;
            }

            if (renderer == null)
            {
                renderer = new BeamRenderer();
            }

            try
            {
                renderer.Draw(frame.View, drawList, frame.Tick);
            }
            catch (Exception ex)
            {
                // A persistent draw failure must not spam the log or leave a broken
                // renderer alive. Disable the feature for this session instead.
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Beam draw failed: " + ex);
                }

                BeamBridge.DisableRuntime(ex.Message);
                renderer?.Dispose();
                renderer = null;
                beams.Clear();
            }
        }

        public void Dispose()
        {
            renderer?.Dispose();
            renderer = null;
            beams.Clear();
            drawList.Clear();
            removeList.Clear();
            errorLogged = false;
        }
    }

    internal struct BeamInstance
    {
        public float CenterX;
        public float CenterZ;

        // Half-diagonal of the rotated quad: conservative bounding circle for culling.
        public float Radius;

        public float Length;
        public float QuadWidth;
        public float Pad;
        public float Life;
        public float InvLife;
        public float Intensity;
        public float Seed;

        // World-space unit direction (x, z) from muzzle to target, read from the
        // quad's local +Z: the fragment shader converts its beam-local offset
        // from the impact point back to world axes for the world-aligned cross.
        public float DirX;
        public float DirZ;

        public Matrix4x4 Matrix;

        public int StartTick;
        public float StartRealtime;
        public bool UseTicks;

        public float AgeSeconds(int nowTick)
        {
            // Tick time freezes with a paused game and accelerates with game speed,
            // matching vanilla motes and the other tick-driven overlays. The +1
            // tick makes the shot visible on the frame it is fired: without it the
            // shader's attack ramp starts at t = 0 and the first frame draws black.
            float age = UseTicks
                ? (nowTick - StartTick + 1) / 60f
                : Time.realtimeSinceStartup - StartRealtime + (1f / 60f);

            return age > 0f ? age : 0f;
        }
    }
}
