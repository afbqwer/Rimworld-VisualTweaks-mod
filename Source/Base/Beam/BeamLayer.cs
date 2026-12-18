using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>Which def / switch family an entry belongs to.</summary>
    internal enum BeamSource
    {
        Pulse = 0,
        Vge = 1,
        Vwel = 2
    }

    /// <summary>
    /// Procedural beams, one tracked entry per Mote_BeamRepeaterLaser (pulse) or
    /// one of VGE's beam defs (VGE_Mote_BeamRepeaterLaser, VGE_Mote_AnticraftBeam).
    /// The Mote stays alive as
    /// the attachment driver: the first frame its DrawMote prefix runs, the
    /// already-resolved transform (midpoint, rotation, length) seeds the
    /// auto-fitted quad. With the tracking option on, later frames rebuild the
    /// quad from the Mote's live transform (moving launchers / targets followed
    /// like vanilla); off (default) the fired-moment transform is kept. All
    /// visual detail lives in the fragment shader — an instance is just the quad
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
        // Keyed by the driving Thing so the VEF laser graphic (a Thing, not a
        // Mote) can share the layer with the vanilla beam Motes. Every frame
        // updates the same entry; an expired visual keeps its entry while the
        // driver is alive so it is never registered twice.
        private readonly Dictionary<Thing, BeamInstance> beams =
            new Dictionary<Thing, BeamInstance>();

        // Reused every frame: entries to draw and expired keys to drop.
        private readonly List<BeamInstance> drawList = new List<BeamInstance>();
        private readonly List<Thing> removeList = new List<Thing>();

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
                Source = BeamSource.Pulse,
                WidthScale = 1f,
                Alpha = 1f,
                Sustain = 0f,
                StartTick = startTick,
                StartRealtime = Time.realtimeSinceStartup,
                UseTicks = useTicks,
            });
        }

        /// <summary>
        /// VGE beam, spawned in one of the defs VgeBeamBridge resolved:
        /// VGE_Mote_BeamRepeaterLaser (0.3 s pulse, Chapter 1 and Chapter 2's
        /// emitter / caster beams) or VGE_Mote_AnticraftBeam (Chapter 2's enemy
        /// anticraft beam, 0.1 + 9.8 + 0.1 = 10 s sustained hold). Unlike the
        /// pulse beam it is clocked by the Mote's own age and lifespan, not by
        /// the pulse duration setting, and its fade rides Mote.Alpha so a def
        /// with different fade times keeps its timing. The def's drawSize width
        /// factor (2x for VGE) scales every lateral dimension and the quad fit;
        /// each def's own values are passed in. A sustained def (long solid
        /// phase) holds instead of decaying; the shader gets that flag through
        /// _BeamD.z.
        ///
        /// Cross-map strikes spawn two independent beams on two maps. The beam on
        /// the source map ends at an out-of-bounds cell at the map edge (a virtual
        /// endpoint, not an impact); the beam on the target map starts at an
        /// in-bounds edge cell (tagged inbound at spawn). Each virtual end is
        /// extended past the map border and faded to zero along the beam axis,
        /// with its endpoint flare suppressed (ComputeEdgeFade): on maps with
        /// the vanilla edge cover the faded tail sits outside the map and is
        /// hidden by the cover (clean cutoff at the border), while on maps
        /// without an edge cover (space / orbit maps) the beam dissolves past
        /// the border instead of ending in a floating flare.
        /// Marks are only allowed at a real in-map endpoint, never at the
        /// outbound edge.
        /// </summary>
        internal void TrackVge(
            Map map,
            Mote mote,
            Vector3 start,
            Vector3 end,
            float alpha,
            float ageSecs,
            float lifespan,
            Vector2 landingOffset,
            bool endOutside,
            bool inbound,
            float widthScale,
            float intensityScale,
            bool sustained)
        {
            float life = Mathf.Max(lifespan, 0.05f);
            if (ageSecs >= life)
            {
                return;
            }

            // "Natural landing": VGE spawns the Mote with offsetB zero, so a
            // cell-targeted shot's beam ends dead centre of the tile while the
            // projectile actually lands at destination (cell centre + a small
            // random horizontal vector). Shift the visual endpoint by the same
            // landing offset the pulse beam uses when the option is on.
            float endX = end.x;
            float endZ = end.z;
            if (VisualTweaksSettings.beamRandomLanding && !ScreenshotModeGate.Active)
            {
                endX += landingOffset.x;
                endZ += landingOffset.y;
            }

            float dx = endX - start.x;
            float dz = endZ - start.z;
            float length = Mathf.Sqrt(dx * dx + dz * dz);
            if (length < 1e-3f)
            {
                return;
            }

            float dirX = dx / length;
            float dirZ = dz / length;

            float haloW = VisualTweaksSettings.beamHaloWidth * widthScale;
            float muzzle = VisualTweaksSettings.beamMuzzleSize * widthScale;
            float impact = VisualTweaksSettings.beamImpactSize * widthScale;
            float arc = BeamRenderer.ArcSize * widthScale;
            ComputeGeometry(
                haloW,
                BeamRenderer.FlareWidth,
                muzzle,
                impact,
                arc,
                out float quadW,
                out float pad);

            // A virtual map-edge endpoint is extended past the map border and
            // faded out along the beam axis (ComputeEdgeFade). On maps with the
            // vanilla edge cover the extension lies outside the map and the
            // cover hides it, keeping the old clean cutoff; on maps without an
            // edge cover (space / orbit maps) the beam now fades to nothing
            // over the extended tail instead of ending in a floating flare.
            ComputeEdgeFade(
                map,
                start.x,
                start.z,
                dirX,
                dirZ,
                length,
                endOutside,
                inbound,
                EdgeFadeLength(pad, widthScale),
                out float extendStart,
                out float extendEnd,
                out float startEdgeFade,
                out float endEdgeFade);

            float drawLength = length + extendStart + extendEnd;
            float centerX = (start.x + endX) * 0.5f + dirX * (extendEnd - extendStart) * 0.5f;
            float centerZ = (start.z + endZ) * 0.5f + dirZ * (extendEnd - extendStart) * 0.5f;
            float rotation = Mathf.Atan2(dirX, dirZ) * Mathf.Rad2Deg;

            Vector3 position = new Vector3(centerX, BeamRenderer.Altitude, centerZ);
            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 scale = new Vector3(quadW, 1f, drawLength + pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotationQuat, scale);

            float halfLength = (drawLength + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            float radius = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth);

            if (beams.TryGetValue(mote, out BeamInstance existing))
            {
                // VGE links are static, so only the fade envelope needs to follow
                // the Mote every frame.
                existing.Alpha = alpha;
                beams[mote] = existing;
                return;
            }

            if (!endOutside)
            {
                if (VisualTweaksSettings.beamHeatMarkEnabled && GraserBeamBridge.HeatActive)
                {
                    // Scale the ember with the VGE beam's width factor (2 for
                    // the stock def) so the impact attachment matches the beam.
                    heatMarks.AddMark(endX, endZ, widthScale);
                }

                if (VisualTweaksSettings.beamScorchMarkEnabled)
                {
                    FleckDef? burnDef = BeamBridge.BeamBurnFleckDef;
                    if (burnDef != null && map != null)
                    {
                        FleckMaker.Static(
                            new Vector3(endX, 0f, endZ),
                            map,
                            burnDef,
                            widthScale);
                    }
                }
            }

            TickManager? tickManager = Find.TickManager;
            bool useTicks = tickManager != null;
            int nowTick = tickManager?.TicksGame ?? 0;
            float realtime = Time.realtimeSinceStartup;
            // Align the instance clock with the Mote's own age. The target-map
            // beam can have been alive for a while before this map is drawn; it
            // must not replay its full envelope when the player switches over.
            int startTick = nowTick - Mathf.RoundToInt(ageSecs * 60f);
            float startRealtime = realtime - ageSecs;

            beams.Add(mote, new BeamInstance
            {
                CenterX = centerX,
                CenterZ = centerZ,
                Radius = radius,
                Length = drawLength,
                QuadWidth = quadW,
                Pad = pad,
                Life = life,
                InvLife = 1f / life,
                Intensity = VisualTweaksSettings.beamIntensity * intensityScale,
                Seed = Rand.Value,
                DirX = dirX,
                DirZ = dirZ,
                Matrix = matrix,
                Source = BeamSource.Vge,
                WidthScale = widthScale,
                Alpha = alpha,
                Sustain = sustained ? 1f : 0f,
                StartEdgeFade = startEdgeFade,
                EndEdgeFade = endEdgeFade,
                StartTick = startTick,
                StartRealtime = startRealtime,
                UseTicks = useTicks,
            });
        }

        /// <summary>
        /// VEF laser beam (VEF.Weapons.LaserBeamGraphic, used by VWEL). The
        /// graphic is a Thing driven by its own tick clock, so unlike the Mote
        /// beams its age and alpha are supplied by the caller from VEF's state:
        /// age/ticks and life/lifetime share one 60 Hz clock and stay in step
        /// at every game speed. The endpoints are the graphic's resolved a/b
        /// anchors. The core colour comes from the beam def's texture (sampled
        /// once, cached) and rides per instance to the shader; the halo hue is
        /// derived from it there. Sustain=1 holds the procedural pulse at full
        /// strength and lets VEF's own Opacity envelope supply the fade. The
        /// def's beamWidth scales every lateral / radial size exactly as VEF's
        /// native quad does, so a 1.5x sniper beam stays 1.5x wide.
        /// </summary>
        internal void TrackVwel(
            Thing graphic,
            Vector3 start,
            Vector3 end,
            float alpha,
            float ageSeconds,
            float lifespanSeconds,
            float widthScale,
            Color coreColor)
        {
            float life = Mathf.Max(lifespanSeconds, 0.05f);
            if (ageSeconds >= life)
            {
                return;
            }

            float dx = end.x - start.x;
            float dz = end.z - start.z;
            float length = Mathf.Sqrt(dx * dx + dz * dz);
            if (length < 1e-3f)
            {
                return;
            }

            float dirX = dx / length;
            float dirZ = dz / length;
            float centerX = (start.x + end.x) * 0.5f;
            float centerZ = (start.z + end.z) * 0.5f;
            float rotation = Mathf.Atan2(dirX, dirZ) * Mathf.Rad2Deg;

            // Same lateral scaling as TrackVge: the def's beamWidth multiplies
            // every visible radius AND the auto-fitted quad, not just the
            // shader's widthScale, so wide native beams are not clipped.
            float haloW = VisualTweaksSettings.beamHaloWidth * widthScale;
            float muzzle = VisualTweaksSettings.beamMuzzleSize * widthScale;
            float impact = VisualTweaksSettings.beamImpactSize * widthScale;
            float arc = BeamRenderer.ArcSize * widthScale;
            ComputeGeometry(
                haloW,
                BeamRenderer.FlareWidth,
                muzzle,
                impact,
                arc,
                out float quadW,
                out float pad);

            Vector3 position = new Vector3(centerX, BeamRenderer.Altitude, centerZ);
            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 scale = new Vector3(quadW, 1f, length + pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotationQuat, scale);

            float halfLength = (length + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            float radius = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth);

            if (beams.TryGetValue(graphic, out BeamInstance existing))
            {
                // Endpoints are resolved once for the short flash; only the
                // VEF envelope changes frame to frame.
                existing.Alpha = alpha;
                beams[graphic] = existing;
                return;
            }

            float impactX = centerX + dirX * length * 0.5f;
            float impactZ = centerZ + dirZ * length * 0.5f;
            if (VisualTweaksSettings.beamHeatMarkEnabled && GraserBeamBridge.HeatActive)
            {
                heatMarks.AddMark(impactX, impactZ, widthScale);
            }
            if (VisualTweaksSettings.beamScorchMarkEnabled)
            {
                FleckDef? burnDef = BeamBridge.BeamBurnFleckDef;
                if (burnDef != null && graphic.Map != null)
                {
                    FleckMaker.Static(
                        new Vector3(impactX, 0f, impactZ),
                        graphic.Map,
                        burnDef,
                        widthScale);
                }
            }

            beams.Add(graphic, new BeamInstance
            {
                CenterX = centerX,
                CenterZ = centerZ,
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
                Source = BeamSource.Vwel,
                WidthScale = widthScale,
                Alpha = alpha,
                Sustain = 1f,
                CoreR = Mathf.Clamp01(coreColor.r),
                CoreG = Mathf.Clamp01(coreColor.g),
                CoreB = Mathf.Clamp01(coreColor.b),
                UseCoreColor = 1f,
                // Reuse the pulse's normalised spike clock instead of the
                // seconds-based one sustain beams use: VEF's 0.5-2 s lifetime
                // would otherwise stretch the ignition swell (coreW x1.25 and
                // bodyEnergy x1.9) into a visibly fat beam.
                SpikeByT = 1f,
                // VEF ticks the graphic on the game clock, which freezes on
                // pause. Align this entry to the same clock so a paused beam
                // holds instead of expiring on wall time.
                StartTick = (Find.TickManager?.TicksGame ?? 0)
                            - Mathf.RoundToInt(ageSeconds * 60f),
                StartRealtime = Time.realtimeSinceStartup - ageSeconds,
                UseTicks = Find.TickManager != null,
            });
        }

        // Minimum fade-out (and extension) distance at a virtual map-edge end,
        // in cells. A short ~1.5x pad tail looked abrupt once the space maps had
        // no edge cover to hide it; 10 cells gives the beam a long, gradual
        // dissolve past the border. The pad multiple is kept as a floor for
        // beams whose geometry is wider than this.
        private const float EdgeFadeScale = 1.5f;
        private const float EdgeFadeCells = 10f;

        internal static float EdgeFadeLength(float pad, float widthScale)
        {
            float width = widthScale > 0f ? widthScale : 1f;
            return Mathf.Max(Mathf.Max(pad * EdgeFadeScale, width), EdgeFadeCells);
        }

        /// <summary>
        /// Geometry for a virtual map-edge endpoint (cross-map VGE beams):
        /// extends the beam past the map border and reports the length of the
        /// along-axis fade on that side.
        ///   outbound (endOutside): end anchor is outside the map. The beam is
        ///     extended so the tip sits at least fadeLen beyond the border;
        ///     endFade runs from full at the border to zero at the tip.
        ///   inbound: start anchor is an in-bounds edge cell. The beam is
        ///     extended backwards so the tip sits fadeLen beyond the border;
        ///     startFade runs from zero at the tip to full at the border.
        /// The shader suppresses the endpoint flare (muzzle or impact / arc) on
        /// the faded side, because that endpoint is not a real emitter / hit.
        /// A fade of 0 means no virtual edge on that side.
        /// </summary>
        internal static void ComputeEdgeFade(
            Map? map,
            float startX,
            float startZ,
            float dirX,
            float dirZ,
            float length,
            bool endOutside,
            bool inbound,
            float fadeLen,
            out float extendStart,
            out float extendEnd,
            out float startFade,
            out float endFade)
        {
            extendStart = 0f;
            extendEnd = 0f;
            startFade = 0f;
            endFade = 0f;
            if (map == null || map.Size.x <= 0 || map.Size.z <= 0)
            {
                return;
            }

            float mapW = map.Size.x;
            float mapH = map.Size.z;
            float fade = Mathf.Max(fadeLen, 0.01f);
            if (endOutside)
            {
                float border = RayExitDistance(
                    startX, startZ, dirX, dirZ, 0f, mapW, 0f, mapH);
                if (border <= 1e-4f || border >= length)
                {
                    return;
                }

                float tip = border + fade;
                if (tip > length)
                {
                    extendEnd = tip - length;
                }

                endFade = length + extendEnd - border;
            }
            else if (inbound)
            {
                float back = RayExitDistance(
                    startX, startZ, -dirX, -dirZ, 0f, mapW, 0f, mapH);
                if (back <= 1e-4f)
                {
                    return;
                }

                extendStart = back + fade;
                startFade = extendStart - back;
            }
        }

        /// <summary>
        /// Distance along a unit direction from a point to leave an axis-aligned
        /// rectangle. Returns 0 when the point is already outside; directions
        /// parallel to both axes return infinity (caller drops the extension).
        /// </summary>
        internal static float RayExitDistance(
            float px,
            float pz,
            float dx,
            float dz,
            float minX,
            float maxX,
            float minZ,
            float maxZ)
        {
            if (px < minX || px > maxX || pz < minZ || pz > maxZ)
            {
                return 0f;
            }

            float tx = float.PositiveInfinity;
            float tz = float.PositiveInfinity;
            if (dx > 1e-6f)
            {
                tx = (maxX - px) / dx;
            }
            else if (dx < -1e-6f)
            {
                tx = (minX - px) / dx;
            }

            if (dz > 1e-6f)
            {
                tz = (maxZ - pz) / dz;
            }
            else if (dz < -1e-6f)
            {
                tz = (minZ - pz) / dz;
            }

            float t = Mathf.Min(tx, tz);
            if (float.IsInfinity(t) || t < 0f)
            {
                return 0f;
            }

            return t;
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
            bool pulseActive = BeamBridge.Active;
            bool vgeActive = VgeBeamBridge.Active;
            bool vwelActive = VwelBeamBridge.Active;
            if (!pulseActive && !vgeActive && !vwelActive)
            {
                // Every source switched off (or screenshot mode): drop everything
                // so no stale beam reappears when one is switched back on. The
                // driving Things are drawing vanilla again.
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

            foreach (KeyValuePair<Thing, BeamInstance> pair in beams)
            {
                Thing mote = pair.Key;
                BeamInstance beam = pair.Value;
                bool sourceActive = beam.Source switch
                {
                    BeamSource.Vge => vgeActive,
                    BeamSource.Vwel => vwelActive,
                    _ => pulseActive
                };
                if (!sourceActive)
                {
                    // This source was switched off while the other stays on. Drop
                    // the entry so the Mote falls back to native drawing.
                    removeList.Add(mote);
                    continue;
                }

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
                // renderer alive. Disable the active sources for this session instead.
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Beam draw failed: " + ex);
                }

                if (pulseActive)
                {
                    BeamBridge.DisableRuntime(ex.Message);
                }
                if (vgeActive)
                {
                    VgeBeamBridge.DisableRuntime(ex.Message);
                }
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

        // Which def / switch family this entry belongs to (pulse vs VGE).
        public BeamSource Source;

        // Lateral width multiplier (1 for pulse, def drawSize factor for VGE).
        public float WidthScale;

        // Per-instance fade envelope passed to the shader (_BeamC.w). 1 for the
        // pulse beam; Mote.Alpha for VGE so its def fade times are respected.
        public float Alpha;

        // 1 for any sustained / long-hold beam, 0 for a pulse / short flash.
        // Used by the sustained-beam fallback (VGE anticraft when the sweep
        // shader is unavailable) and by third-party lasers (VWEL). Passed to
        // the shader via _BeamD.z so the beam holds at full strength and fades
        // through Alpha instead of the pulse envelope.
        public float Sustain;

        // Per-instance core colour for third-party beams that carry their own
        // hue (VEF/VWEL lasers sample it from their def's texture). The shader
        // uses it when UseCoreColor > 0 and derives the halo hue from it; all
        // native pulse/VGE entries leave UseCoreColor at 0 and keep using the
        // material-level palette, so their look is unchanged.
        public float CoreR;
        public float CoreG;
        public float CoreB;
        public float UseCoreColor;

        // Along-axis fade lengths at virtual map-edge ends (0 = none). Passed
        // to the shader via _BeamE.xy: a positive start fade fades in from the
        // start anchor and suppresses the muzzle flare; a positive end fade
        // fades out to the end anchor and suppresses the impact flare / cross.
        public float StartEdgeFade;
        public float EndEdgeFade;

        // When 1, the shader clocks the ignition spike on the normalised t
        // (like a short pulse) instead of on absolute seconds. Set by VEF
        // lasers so their long lifetime does not stretch the core swell into
        // a fat, permanently-lit beam. _BeamE.z.
        public float SpikeByT;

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
