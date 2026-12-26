using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;

namespace VisualTweaks
{
    /// <summary>Which def / switch family an entry belongs to.</summary>
    internal enum BeamSource
    {
        Pulse = 0,
        Vge = 1,
        Vwel = 2,
        PulseCompat = 3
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

        // M1: pulse beam driver output. One EffectModel per tracked
        // Mote_BeamRepeaterLaser; the model is pure data and is drawn either by
        // the 2D presenter (default / no IsoRim) or the IsoRim 3D presenter.
        private readonly Dictionary<Thing, PulseBeamModel> pulseBeams =
            new Dictionary<Thing, PulseBeamModel>();

        private readonly List<PulseBeamModel> pulseDrawList = new List<PulseBeamModel>();

        // Reused every frame: entries to draw and expired keys to drop.
        private readonly List<BeamInstance> drawList = new List<BeamInstance>();
        private readonly List<Thing> removeList = new List<Thing>();
        private readonly List<Thing> pulseRemoveList = new List<Thing>();

        private BeamRenderer? renderer;
        private PulseBeamPresenter2D? pulsePresenter2D;
        private IPulseBeamPresenter3D? pulsePresenter3D;
        private bool pulse3DFactoryTried;
        private bool pulse3DFailed;
        private bool pulse3DErrorLogged;
        private bool loggedPulseCapture;
        private bool loggedPulse3D;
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
        /// <paramref name="weaponOverride"/> is the firing weapon's PulseBeamCompatDef
        /// weapon override (null for the shared pulse look). Its widthScale
        /// multiplies every lateral / radial radius and the auto-fitted quad —
        /// same shape as the per-def width scaling of TrackPulseCompat /
        /// TrackVge — and rides the shader as WidthScale so the core, halo and
        /// endpoint flares widen with the quad instead of being clipped or left
        /// thin; intensityScale dims/brightens just this weapon's shots, groundMarks
        /// gates its impact marks, and animationTimeScale stretches the whole
        /// pulse animation (lifetime, decay, flashes, noise / pulse drift) by that
        /// factor — 3 turns the burst-tuned 0.16 s pulse into a 0.48 s pulse.
        /// </summary>
        internal void Track(
            Mote mote,
            Map map,
            Vector3 center,
            float rotation,
            float length,
            PulseBeamProfile? weaponOverride)
        {
            if (!(length >= 1e-3f) || float.IsInfinity(length))
            {
                return;
            }

            float widthScale = weaponOverride != null ? weaponOverride.WidthScale : 1f;
            float intensityScale = weaponOverride != null ? weaponOverride.IntensityScale : 1f;
            bool groundMarks = weaponOverride == null || weaponOverride.GroundMarks;
            float animationTimeScale = weaponOverride != null
                ? weaponOverride.AnimationTimeScale
                : 1f;
            if (!(widthScale > 0f) || float.IsInfinity(widthScale))
            {
                widthScale = 1f;
            }

            if (!(animationTimeScale > 0f) || float.IsInfinity(animationTimeScale))
            {
                animationTimeScale = 1f;
            }

            // Auto-fit is cheap arithmetic and follows the current settings, so a
            // live slider change widens the quad together with the glow. The
            // weapon width override scales every visible radius AND the quad, so
            // a wider shot is not clipped by its own auto-fit rectangle.
            // The exact same math now lives in BeamRibbonMath so the lab and the
            // 3D presenter consume the same numbers.
            PulseBeamLook look = PulseBeamLooks.Read();
            ComputeGeometry2D(look, widthScale, out float quadW, out float pad);

            // Same transform MoteDualAttached + Graphic_Mote would have built for
            // the native quad (local +Z from muzzle to target, local X across),
            // except the width is our auto-fitted quadW instead of drawSize 1 and
            // the length carries a pad at each end for the muzzle/impact glow.
            // The 2D matrix is built by PulseBeamPresenter2D from these fields.
            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 forward = rotationQuat * Vector3.forward;
            float dirX = forward.x;
            float dirZ = forward.z;

            if (pulseBeams.TryGetValue(mote, out PulseBeamModel? existing))
            {
                // Existing entry: only follow the Mote's live transform when the
                // tracking option is on. Off (default) keeps the transform from
                // the frame the shot was fired, so a beam mid-flash does not
                // swing around when its launcher or target moves.
                if (!VisualTweaksSettings.beamTrackTargets)
                {
                    return;
                }

                existing.CenterX = center.x;
                existing.CenterZ = center.z;
                existing.RotationDeg = rotation;
                existing.Length = length;
                existing.DirX = dirX;
                existing.DirZ = dirZ;
                existing.Intensity = VisualTweaksSettings.beamIntensity * intensityScale;
                existing.WidthScale = widthScale;
                BeamRibbonMath.ApplyGeometry(existing, look);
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
                VisualTweaksSettings.MaxBeamDuration)
                * animationTimeScale;

            // One heat mark at the impact point per pulse shot (default on). It
            // is dropped only on the first frame this Mote is tracked, so the
            // mark lands where the shot hit even when the beam itself follows a
            // moving target afterwards.
            float impactX = center.x + dirX * length * 0.5f;
            float impactZ = center.z + dirZ * length * 0.5f;
            if (groundMarks && VisualTweaksSettings.beamHeatMarkEnabled && GraserBeamBridge.HeatActive)
            {
                heatMarks.AddMark(impactX, impactZ, widthScale);
            }

            // Optional vanilla scorch mark at the impact point (default on): the
            // same Fleck_BeamBurn the vanilla Graser drops on the ground under
            // its sweep head, spawned once per pulse shot where the shot hit.
            // It is independent from the procedural heat mark above — that one
            // is a short-lived glowing ember, this one is the vanilla dark burn
            // texture that lingers for about 10 seconds. No-op without Biotech
            // (the def is null).
            if (groundMarks && VisualTweaksSettings.beamScorchMarkEnabled)
            {
                FleckDef? burnDef = BeamBridge.BeamBurnFleckDef;
                if (burnDef != null && map != null)
                {
                    // Altitude is set by the Fleck's own layer when drawn, so y
                    // is irrelevant; 0 matches vanilla's own spawn vector.
                    FleckMaker.Static(
                        new Vector3(impactX, 0f, impactZ),
                        map,
                        burnDef,
                        widthScale);
                }
            }

            // M1 driver output: a pure PulseBeamModel snapshot. The presenter (2D or the
            // IsoRim 3D one) reads only this model. Externally visible behaviour is
            // unchanged: the same per-shot seed draw order, lifetime, clock and marks.
            PulseBeamModel created = new PulseBeamModel
            {
                CenterX = center.x,
                CenterZ = center.z,
                RotationDeg = rotation,
                Length = length,
                DirX = dirX,
                DirZ = dirZ,
                WidthScale = widthScale,
                Intensity = VisualTweaksSettings.beamIntensity * intensityScale,
                TimeScale = animationTimeScale,
                Alpha = 1f,
                Sustain = 0f,
                Life = life,
                InvLife = 1f / life,
                Seed = Rand.Value,
                StartTick = startTick,
                StartRealtime = Time.realtimeSinceStartup,
                UseTicks = useTicks,
            };
            BeamRibbonMath.ApplyGeometry(created, look);
            PulseBeam3D.FillHeights(
                created,
                mote is MoteDualAttached dual && dual.link1.Linked
                    ? dual.link1.Target.Thing
                    : null);
            pulseBeams.Add(mote, created);

            VisualTweaksLog.TraceOnce(
                ref loggedPulseCapture,
                PulseBeam3D.Registered
                    ? "Pulse beam capture point fired (Mote.DrawMote) - 3D presenter registered."
                    : "Pulse beam capture point fired (Mote.DrawMote) - 2D presenter.");
        }

        /// <summary>Auto-fit of the 2D quad from the look + per-shot width scale.</summary>
        private static void ComputeGeometry2D(PulseBeamLook look, float widthScale, out float quadW, out float pad)
        {
            ComputeGeometry(
                look.HaloWidth * widthScale,
                look.FlareWidth,
                look.MuzzleSize * widthScale,
                look.ImpactSize * widthScale,
                look.ArcSize * widthScale,
                out quadW,
                out pad);
        }

        /// <summary>
        /// XML-configured third-party pulse beam (PulseBeamCompatDef): same
        /// dual-link transform and auto-fit as the vanilla pulse beam, but with
        /// the def's own width / colour / timing and an optional per-def
        /// sandwich cross-section. The vanilla pulse path is untouched and stays
        /// no-sandwich. When the def's clock is enabled, the lifetime and fade
        /// envelope come from the Mote (lifespan + Mote.Alpha) and the shader
        /// holds its body, letting the def's fade-in / solid / fade-out drive
        /// the pulse; otherwise it uses the shared pulse duration setting.
        /// Ground marks are per-def configurable (off for stacked bursts).
        /// </summary>
        internal void TrackPulseCompat(
            Map map,
            Mote mote,
            Vector3 center,
            float rotation,
            float length,
            float alpha,
            float ageSecs,
            float lifespan,
            PulseBeamProfile profile)
        {
            if (!(length >= 1e-3f) || float.IsInfinity(length))
            {
                return;
            }

            bool useDefClock = profile.UseDefClock;
            float life = useDefClock
                ? Mathf.Max(lifespan, 0.05f)
                : Mathf.Clamp(
                    VisualTweaksSettings.beamDuration,
                    VisualTweaksSettings.MinBeamDuration,
                    VisualTweaksSettings.MaxBeamDuration);
            if (useDefClock && ageSecs >= life)
            {
                return;
            }

            float widthScale = profile.WidthScale;

            // Same lateral scaling as TrackVge: the def's width multiplies every
            // visible radius AND the auto-fitted quad, not just the shader's
            // widthScale, so wider native beams are not clipped.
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

            // The Mote's already-resolved transform: midpoint, rotation with
            // local +Z toward the target, and true length in ExactScale.z.
            Vector3 position = new Vector3(center.x, BeamRenderer.Altitude, center.z);
            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 forward = rotationQuat * Vector3.forward;
            float dirX = forward.x;
            float dirZ = forward.z;
            Vector3 scale = new Vector3(quadW, 1f, length + pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotationQuat, scale);

            float halfLength = (length + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            float radius = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth);

            if (beams.TryGetValue(mote, out BeamInstance existing))
            {
                // The def clock's fade envelope can change even when the
                // transform is frozen; always carry the live alpha.
                existing.Alpha = useDefClock ? Mathf.Clamp01(alpha) : 1f;
                if (VisualTweaksSettings.beamTrackTargets)
                {
                    existing.CenterX = center.x;
                    existing.CenterZ = center.z;
                    existing.Radius = radius;
                    existing.Length = length;
                    existing.QuadWidth = quadW;
                    existing.Pad = pad;
                    existing.Intensity = VisualTweaksSettings.beamIntensity
                        * profile.IntensityScale;
                    existing.DirX = dirX;
                    existing.DirZ = dirZ;
                    existing.Matrix = matrix;
                }
                beams[mote] = existing;
                return;
            }

            float impactX = center.x + dirX * length * 0.5f;
            float impactZ = center.z + dirZ * length * 0.5f;
            if (profile.GroundMarks)
            {
                if (VisualTweaksSettings.beamHeatMarkEnabled && GraserBeamBridge.HeatActive)
                {
                    heatMarks.AddMark(impactX, impactZ, widthScale);
                }

                if (VisualTweaksSettings.beamScorchMarkEnabled)
                {
                    FleckDef? burnDef = BeamBridge.BeamBurnFleckDef;
                    if (burnDef != null && map != null)
                    {
                        FleckMaker.Static(
                            new Vector3(impactX, 0f, impactZ),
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
            // With the def clock, align the instance clock with the Mote's own
            // age so a beam first seen slightly late never replays its envelope.
            int startTick = useDefClock
                ? nowTick - Mathf.RoundToInt(ageSecs * 60f)
                : nowTick;
            float startRealtime = useDefClock
                ? realtime - ageSecs
                : realtime;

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
                Intensity = VisualTweaksSettings.beamIntensity * profile.IntensityScale,
                Seed = Rand.Value,
                DirX = dirX,
                DirZ = dirZ,
                Matrix = matrix,
                Source = BeamSource.PulseCompat,
                WidthScale = widthScale,
                Alpha = useDefClock ? Mathf.Clamp01(alpha) : 1f,
                // Def-clock beams hold their body and let Mote.Alpha supply the
                // def's fade-in / solid / fade-out (same approach as VEF lasers);
                // SpikeByT keeps the ignition spike a short normalised-t pop.
                Sustain = useDefClock ? 1f : 0f,
                SpikeByT = useDefClock ? 1f : 0f,
                CoreR = Mathf.Clamp01(profile.Hue.r),
                CoreG = Mathf.Clamp01(profile.Hue.g),
                CoreB = Mathf.Clamp01(profile.Hue.b),
                UseCoreColor = profile.UseHue ? 1f : 0f,
                Sandwich = profile.HollowCore ? 0f : (profile.Sandwich ? 1f : 0f),
                HollowCore = profile.HollowCore ? 1f : 0f,
                StartTick = startTick,
                StartRealtime = startRealtime,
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
            if (VisualTweaksSettings.beamRandomLanding)
            {
                endX += landingOffset.x;
                endZ += landingOffset.y;
            }

            float dx = endX - start.x;
            float dz = endZ - start.z;
            float length = Mathf.Sqrt(dx * dx + dz * dz);
            if (!(length >= 1e-3f) || float.IsInfinity(length))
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
            BeamEdgeFade.ComputeEdgeFade(
                map,
                start.x,
                start.z,
                dirX,
                dirZ,
                length,
                endOutside,
                inbound,
                BeamEdgeFade.EdgeFadeLength(pad, widthScale),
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

            // Converge on VEF's thin sprite: narrow the lateral scale before
            // it feeds geometry, the shader's widthScale and the ground marks.
            // The per-weapon beamWidth ratio is preserved (just scaled down),
            // and no shader code changes — native/VGE/Graser beams are untouched.
            widthScale *= VwelBeamBridge.VisualWidthFactor;

            float dx = end.x - start.x;
            float dz = end.z - start.z;
            float length = Mathf.Sqrt(dx * dx + dz * dz);
            if (!(length >= 1e-3f) || float.IsInfinity(length))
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
                // Additive glow overreads a VEF laser; dim just this source.
                Intensity = VisualTweaksSettings.beamIntensity
                            * VwelBeamBridge.VisualIntensityFactor,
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
            bool pulseCompatActive = PulseBeamBridge.Active;
            bool vgeActive = VgeBeamBridge.Active;
            bool vwelActive = VwelBeamBridge.Active;
            if (!pulseActive && !pulseCompatActive && !vgeActive && !vwelActive)
            {
                // Every source switched off: drop everything
                // so no stale beam reappears when one is switched back on. The
                // driving Things are drawing vanilla again.
                if (beams.Count > 0)
                {
                    beams.Clear();
                }
                if (pulseBeams.Count > 0)
                {
                    pulseBeams.Clear();
                }
                return;
            }

            // M1: the pulse beam runs through its EffectModel + presenter pair.
            // Its 2D presenter is pixel-identical to the original shared renderer.
            if (pulseActive && pulseBeams.Count > 0)
            {
                DrawPulseBeams(map, in frame, pulseCompatActive, vgeActive, vwelActive);
            }
            else if (!pulseActive && pulseBeams.Count > 0)
            {
                // Pulse switched off while other sources stay on: drop the pulse
                // entries so their Motes fall back to native drawing.
                pulseBeams.Clear();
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
                    BeamSource.PulseCompat => pulseCompatActive,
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
                if (pulseCompatActive)
                {
                    PulseBeamBridge.DisableRuntime(ex.Message);
                }
                if (vgeActive)
                {
                    VgeBeamBridge.DisableRuntime(ex.Message);
                }
                if (vwelActive)
                {
                    VwelBeamBridge.DisableRuntime(ex.Message);
                }
                renderer?.Dispose();
                renderer = null;
                beams.Clear();
            }
        }

        /// <summary>The layer owns expiry; expired entries stay while their Mote lives.</summary>
        private static bool PulseOutsideView(CellRect view, PulseBeamModel beam)
        {
            float radius = beam.Radius;
            return beam.CenterX + radius < view.minX
                || beam.CenterX - radius > view.maxX
                || beam.CenterZ + radius < view.minZ
                || beam.CenterZ - radius > view.maxZ;
        }

        private IPulseBeamPresenter3D? GetPulsePresenter3D()
        {
            if (pulse3DFailed)
            {
                return null;
            }

            if (!pulse3DFactoryTried)
            {
                pulse3DFactoryTried = true;
                Func<IPulseBeamPresenter3D?>? factory = PulseBeam3D.CreatePresenter;
                if (factory == null)
                {
                    return null;
                }

                try
                {
                    pulsePresenter3D = factory();
                }
                catch (Exception ex)
                {
                    pulse3DFailed = true;
                    Log.Error("[Visual Tweaks] Pulse beam 3D presenter creation failed, keeping 2D: " + ex);
                    return null;
                }
            }

            return pulsePresenter3D;
        }

        private void DrawPulseBeams(
            Map map,
            in OverlayFrame frame,
            bool pulseCompatActive,
            bool vgeActive,
            bool vwelActive)
        {
            pulseDrawList.Clear();
            pulseRemoveList.Clear();

            float realtimeNow = Time.realtimeSinceStartup;
            int nowTick = frame.Tick;

            foreach (KeyValuePair<Thing, PulseBeamModel> pair in pulseBeams)
            {
                Thing mote = pair.Key;
                PulseBeamModel beam = pair.Value;
                float age = beam.AgeSeconds(nowTick, realtimeNow);
                if (age >= beam.Life)
                {
                    // Expired. Keep the entry while the driving Mote is alive so
                    // its next DrawMote call does not start a fresh beam; drop it
                    // once the Mote is gone and the visual has finished.
                    if (mote.Destroyed || !mote.Spawned)
                    {
                        pulseRemoveList.Add(mote);
                    }
                    continue;
                }

                if (PulseOutsideView(frame.View, beam))
                {
                    continue;
                }

                beam.UpdateFrame(nowTick, realtimeNow);
                pulseDrawList.Add(beam);
            }

            for (int i = 0; i < pulseRemoveList.Count; i++)
            {
                pulseBeams.Remove(pulseRemoveList[i]);
            }

            if (pulseBeams.Count == 0)
            {
                pulseBeams.TrimExcess();
            }

            if (pulseDrawList.Count == 0)
            {
                return;
            }

            // Presenter selection: the IsoRim 3D presenter when the optional
            // assembly registered one and its 3D view is actually drawing;
            // otherwise the original 2D presenter. One failing frame degrades to
            // 2D for the rest of the session instead of losing the effect.
            IPulseBeamPresenter3D? presenter3D = GetPulsePresenter3D();
            if (presenter3D != null)
            {
                bool available;
                try
                {
                    available = presenter3D.Available;
                }
                catch (Exception)
                {
                    available = false;
                    DisablePulse3D();
                }

                if (presenter3D != null && available)
                {
                    try
                    {
                        for (int i = 0; i < pulseDrawList.Count; i++)
                        {
                            presenter3D.Draw(map, in frame, pulseDrawList[i]);
                        }

                        VisualTweaksLog.TraceOnce(ref loggedPulse3D, "Pulse beam 3D presenter drawing.");
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (!pulse3DErrorLogged)
                        {
                            pulse3DErrorLogged = true;
                            Log.Error("[Visual Tweaks] Pulse beam 3D presenter failed, falling back to 2D: " + ex);
                        }

                        DisablePulse3D();
                    }
                }
            }

            if (pulsePresenter2D == null)
            {
                pulsePresenter2D = new PulseBeamPresenter2D();
            }

            try
            {
                pulsePresenter2D.Draw(frame.View, pulseDrawList, nowTick);
            }
            catch (Exception ex)
            {
                HandleDrawFailure(ex, pulseActive: true, pulseCompatActive, vgeActive, vwelActive);
            }
        }

        private void DisablePulse3D()
        {
            pulse3DFailed = true;
            try
            {
                pulsePresenter3D?.Dispose();
            }
            catch (Exception)
            {
                // Already in a failure path: disposing must not throw further.
            }
            pulsePresenter3D = null;
        }

        private void HandleDrawFailure(
            Exception ex,
            bool pulseActive,
            bool pulseCompatActive,
            bool vgeActive,
            bool vwelActive)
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
            if (pulseCompatActive)
            {
                PulseBeamBridge.DisableRuntime(ex.Message);
            }
            if (vgeActive)
            {
                VgeBeamBridge.DisableRuntime(ex.Message);
            }
            if (vwelActive)
            {
                VwelBeamBridge.DisableRuntime(ex.Message);
            }
            renderer?.Dispose();
            renderer = null;
            pulsePresenter2D?.Dispose();
            pulsePresenter2D = null;
            beams.Clear();
            pulseBeams.Clear();
            pulseDrawList.Clear();
        }

        public void Dispose()
        {
            renderer?.Dispose();
            renderer = null;
            pulsePresenter2D?.Dispose();
            pulsePresenter2D = null;
            DisablePulse3D();
            beams.Clear();
            pulseBeams.Clear();
            pulseDrawList.Clear();
            drawList.Clear();
            removeList.Clear();
            pulseRemoveList.Clear();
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

        // Lateral width multiplier (1 for the stock pulse, the firing weapon's
        // PulseBeamCompatDef weapon override factor for an overridden pulse shot,
        // def drawSize factor for VGE / configured external pulse defs).
        public float WidthScale;

        // Animation clock multiplier: the fragment shader receives age / TimeScale
        // (while t stays normalised over Life = base duration * TimeScale), so a
        // value of 3 plays the entire pulse animation over 3x the time. 1 for
        // every source except a weapon override with animationTimeScale set.
        public float TimeScale;

        // Per-instance fade envelope passed to the shader (_BeamC.w). 1 for the
        // pulse beam; Mote.Alpha for VGE so its def fade times are respected.
        public float Alpha;

        // 1 for any sustained / long-hold beam, 0 for a pulse / short flash.
        // Used by the sustained-beam fallback (VGE anticraft when the sweep
        // shader is unavailable) and by third-party lasers (VWEL). Passed to
        // the shader via _BeamD.z so the beam holds at full strength and fades
        // through Alpha instead of the pulse envelope.
        public float Sustain;

        // Per-instance colour for third-party beams that carry their own hue
        // (VEF/VWEL lasers sample the saturated fringe of their def texture).
        // For the pulse-layer shader this is the beam hue: when UseCoreColor > 0
        // the halo glows with it directly and the core is a brightened version.
        // Native pulse/VGE entries leave UseCoreColor at 0 and keep the
        // material-level palette, so their look is unchanged. (Other layers
        // reuse these fields with their own shaders.)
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
        // lasers and def-clock external pulse beams so their long lifetime does
        // not stretch the core swell into a fat, permanently-lit beam. _BeamE.z.
        public float SpikeByT;

        // When 1, the shader adds the optional sheath + dark same-hue rim
        // cross-section for this instance (_BeamE.w = 1). Only XML-configured
        // external pulse defs opt in; vanilla / VGE / VEF beams stay 0 and keep
        // the original two-layer look.
        public float Sandwich;

        // When 1, the shader uses the hollow dark-core cross-section instead of
        // the white-core profile (_BeamE.w = 2): dark axis, two bright rails
        // and a coloured outer halo. Only XML-configured external pulse defs
        // with hollowCore set opt in.
        public float HollowCore;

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
