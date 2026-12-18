using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Procedural orbital-strike beam layer, one tracked entry per
    /// <see cref="CompOrbitalBeam"/> (PowerBeam, Bombardment and any other
    /// strike def carrying this comp). The vanilla comp stays alive and keeps
    /// its own tick clock, sustainer sound and destruction; our PostDraw prefix
    /// hands the resolved impact position, beam axis, length, colour and
    /// tick-derived envelope to this layer each frame, and the native two
    /// textured quads are skipped.
    ///
    /// Deliberately separate from the pulse beam / Graser sweep layers: no
    /// shared source flag, no shared renderer, no shared settings. Only the
    /// generic overlay infrastructure (IOverlayLayer, OverlayFrame, the
    /// Waylith shader bridge) and the shared map-edge fade math
    /// (<see cref="BeamEdgeFade"/>) are reused.
    /// </summary>
    internal sealed class OrbitalBeamLayer : IOverlayLayer
    {
        private readonly Dictionary<CompOrbitalBeam, OrbitalBeamInstance> beams =
            new Dictionary<CompOrbitalBeam, OrbitalBeamInstance>();

        private readonly List<OrbitalBeamInstance> drawBeams = new List<OrbitalBeamInstance>();
        private readonly List<CompOrbitalBeam> removeList = new List<CompOrbitalBeam>();

        private OrbitalBeamRenderer? beamRenderer;
        private bool errorLogged;

        /// <summary>
        /// Per-frame entry from the CompOrbitalBeam.PostDraw prefix. Geometry
        /// mirrors the vanilla PostDraw: <paramref name="impact"/> is the host
        /// thing's draw position, <paramref name="dir"/> is the
        /// sky-entry-to-impact unit axis (downward), <paramref name="length"/>
        /// is the vanilla beam world length
        /// (<c>(mapSize.z - impact.z) * 1.4142135</c>).
        /// </summary>
        internal void Track(
            CompOrbitalBeam comp,
            Map map,
            Vector3 impact,
            Vector3 dir,
            float length,
            float width,
            Color color,
            float ageSec,
            float alpha,
            float head,
            float flash,
            float seed)
        {
            if (length < 1e-3f)
            {
                return;
            }

            float w = width > 0f ? width : 8f;
            float flow = VisualTweaksSettings.orbitalBeamFlow;
            float intensity = VisualTweaksSettings.orbitalBeamIntensity;

            ComputeGeometry(w, out float quadW, out float pad);

            // Map-edge extension + fade: on space maps with no edge cover the
            // sky-side tail dissolves past the border instead of hard-cutting
            // outside the map rect.
            BeamEdgeFade.ComputeStartFadeFromImpact(
                map,
                impact.x,
                impact.z,
                dir.x,
                dir.z,
                length,
                BeamEdgeFade.EdgeFadeLength(pad, 1f),
                out float extendStart,
                out float startFade);
            float drawLength = length + extendStart;

            // Local +Z follows the downward axis (sky entry -> impact), the
            // same convention as the Graser beam: along 0 at the entry end,
            // along drawLength at the impact end.
            float rotation = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 center = impact - dir * drawLength * 0.5f;
            Vector3 position = new Vector3(
                center.x,
                OrbitalBeamRenderer.Altitude,
                center.z);
            Vector3 scale = new Vector3(quadW, 1f, drawLength + pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotationQuat, scale);

            float halfLength = (drawLength + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            float radius = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth);

            Color core = ResolveCoreColor(color);
            Color halo = ResolveHaloColor(core);

            if (beams.TryGetValue(comp, out OrbitalBeamInstance beam))
            {
                beam.CenterX = center.x;
                beam.CenterZ = center.z;
                beam.Radius = radius;
                beam.Length = drawLength;
                beam.OrigLength = length;
                beam.ExtendStart = extendStart;
                beam.StartFade = startFade;
                beam.Width = w;
                beam.QuadWidth = quadW;
                beam.Pad = pad;
                beam.AgeSec = ageSec;
                beam.Alpha = alpha;
                beam.Head = head;
                beam.Flash = flash;
                beam.Seed = seed;
                beam.Intensity = intensity;
                beam.FlowSpeed = flow;
                beam.CoreR = core.r;
                beam.CoreG = core.g;
                beam.CoreB = core.b;
                beam.HaloR = halo.r;
                beam.HaloG = halo.g;
                beam.HaloB = halo.b;
                beam.Matrix = matrix;
                beams[comp] = beam;
                return;
            }

            beams.Add(comp, new OrbitalBeamInstance
            {
                CenterX = center.x,
                CenterZ = center.z,
                Radius = radius,
                Length = drawLength,
                OrigLength = length,
                ExtendStart = extendStart,
                StartFade = startFade,
                Width = w,
                QuadWidth = quadW,
                Pad = pad,
                AgeSec = ageSec,
                Alpha = alpha,
                Head = head,
                Flash = flash,
                Seed = seed,
                Intensity = intensity,
                FlowSpeed = flow,
                CoreR = core.r,
                CoreG = core.g,
                CoreB = core.b,
                HaloR = halo.r,
                HaloG = halo.g,
                HaloB = halo.b,
                Matrix = matrix,
            });
        }

        /// <summary>
        /// Auto-fit of the beam quad from the impact radii, identical to
        /// orbGeometry() in Tools/OrbitalBeamPreview.html: the impact bloom's
        /// tail, the spokes and the expanding rings bound the quad; too small a
        /// quad hard-cuts the glow on its edge.
        /// </summary>
        private static void ComputeGeometry(float w, out float quadW, out float pad)
        {
            float haloW = Math.Max(w * 0.130f, 0.22f);
            float iR = Math.Max(w * 0.30f, 0.65f);
            float ringMax = Math.Max(w * 0.62f, 2.6f);
            float spokeExt = iR * 2.5f;
            float halfW = Math.Max(
                Math.Max(haloW * 4.6f, iR * 2.6f),
                Math.Max(spokeExt, ringMax * 1.05f)) + 0.15f;
            pad = Math.Max(
                Math.Max(iR * 2.4f, haloW * 3.5f),
                ringMax * 0.85f) + 0.15f;
            quadW = halfW * 2f;
        }

        /// <summary>
        /// Core colour: the def's real colour lifted toward white for the
        /// white-hot centre, so a warm-white PowerBeam reads near white while a
        /// red Bombardment still reads red.
        /// </summary>
        private static Color ResolveCoreColor(Color defColor)
        {
            Color core = Color.Lerp(defColor, Color.white, 0.5f);
            core.a = 1f;
            return core;
        }

        /// <summary>
        /// Halo colour derived from the core, mirroring the Graser shader's
        /// haloFromCore: a near-neutral core keeps the warm ember rim, a
        /// saturated core keeps its own hue lifted slightly lighter.
        /// </summary>
        private static Color ResolveHaloColor(Color core)
        {
            Vector3 c = new Vector3(core.r, core.g, core.b);
            Vector3 warm = new Vector3(1.00f, 0.58f, 0.20f);

            float mx = Mathf.Max(c.x, Mathf.Max(c.y, c.z));
            float mn = Mathf.Min(c.x, Mathf.Min(c.y, c.z));
            float sat = (mx - mn) / Mathf.Max(mx, 1e-4f);

            Vector3 sameHue = Vector3.Lerp(c, Vector3.one, 0.10f);
            sameHue = Vector3.Lerp(sameHue, warm, 0.08f);
            Vector3 halo = Vector3.Lerp(warm, sameHue, Smoothstep(0.12f, 0.55f, sat));

            return new Color(halo.x, halo.y, halo.z, 1f);
        }

        private static float Smoothstep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        public void Draw(Map map, in OverlayFrame frame)
        {
            if (!OrbitalBeamBridge.Active)
            {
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

            drawBeams.Clear();
            removeList.Clear();

            foreach (KeyValuePair<CompOrbitalBeam, OrbitalBeamInstance> pair in beams)
            {
                CompOrbitalBeam comp = pair.Key;
                ThingWithComps? parent = comp.parent;
                if (parent == null || parent.Destroyed || !parent.Spawned)
                {
                    removeList.Add(comp);
                    continue;
                }

                drawBeams.Add(pair.Value);
            }

            for (int i = 0; i < removeList.Count; i++)
            {
                beams.Remove(removeList[i]);
            }

            if (beams.Count == 0)
            {
                beams.TrimExcess();
            }

            if (drawBeams.Count == 0)
            {
                return;
            }

            if (beamRenderer == null)
            {
                beamRenderer = new OrbitalBeamRenderer();
            }

            try
            {
                beamRenderer.Draw(frame.View, drawBeams);
            }
            catch (Exception ex)
            {
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Orbital beam draw failed: " + ex);
                }

                OrbitalBeamBridge.DisableRuntime(ex.Message);
                beamRenderer?.Dispose();
                beamRenderer = null;
                beams.Clear();
                drawBeams.Clear();
            }
        }

        public void Dispose()
        {
            beamRenderer?.Dispose();
            beamRenderer = null;
            beams.Clear();
            drawBeams.Clear();
            removeList.Clear();
            errorLogged = false;
        }
    }

    internal struct OrbitalBeamInstance
    {
        public float CenterX;
        public float CenterZ;
        public float Radius;

        public float Length;
        public float OrigLength;
        public float ExtendStart;
        public float StartFade;
        public float Width;
        public float QuadWidth;
        public float Pad;
        public float AgeSec;
        public float Alpha;
        public float Head;
        public float Flash;
        public float Seed;
        public float Intensity;
        public float FlowSpeed;

        public float CoreR;
        public float CoreG;
        public float CoreB;
        public float HaloR;
        public float HaloG;
        public float HaloB;

        public Matrix4x4 Matrix;
    }
}
