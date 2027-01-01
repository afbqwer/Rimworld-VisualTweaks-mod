using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;

namespace VisualTweaks
{
    /// <summary>
    /// Procedural sweeping-beam layer, one tracked entry per
    /// Mote_GraserBeamBase. The vanilla Mote stays alive and is driven by
    /// Verb_ShootBeam exactly as before (it moves the sweep head every tick and
    /// owns the fade-in / fade-out through Mote.Alpha); every frame its
    /// DrawMote prefix hands us the resolved transform, Alpha, AgeSecs and
    /// instance colour. We rebuild the auto-fitted quad from the live transform
    /// and deposit ground heat marks (through the shared HeatMarkLayer) along
    /// the head's path.
    ///
    /// Unlike the pulse beam there is no separate lifetime: the sweep lasts as
    /// long as the Mote lives and fades with Mote.Alpha.
    ///
    /// Vanilla Gravship Expanded Chapter 2's sustained anticraft beam
    /// (VGE_Mote_AnticraftBeam, a 10 s static two-link beam) is rendered by
    /// this same layer and shader (see TrackVge), so the big beam reads as the
    /// Graser's sustained cutting beam instead of a held pulse flash. Entries
    /// carry their own source flag so either switch can be turned off without
    /// dropping the other's live beams.
    ///
    /// Vanilla Furniture Expanded - Security's graser cannon uses the same
    /// Verb_ShootBeam sweep path with a wider def (VFES_Mote_WideGraserBeamBase,
    /// 2-cell drawSize). It is rendered by Track with its def's width / intensity
    /// factors, gated by the vanilla Graser switch; no separate entry flag is
    /// needed because it shares that switch and the native sweep lifecycle.
    /// Alpha Mechs' graser cannon is rendered by Track too: wider lateral scale,
    /// red core hue sampled from its beam sprite, and a per-instance cloud flag
    /// that enables the secondary-noise white mist layer in the shader.
    ///
    /// M2: the driver outputs a pure <see cref="GraserBeamModel"/> per tracked
    /// Mote; the 2D presenter (no IsoRim / 3D off) rebuilds the exact original
    /// quad and the IsoRim 3D presenter draws a volumetric ribbon plus a
    /// camera-facing welding-arc billboard from the same snapshot.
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

        // A jump larger than this between two drawn frames is not sweep motion:
        // it is the verb's initial link2 placement (beam-width start edge to
        // the first sweep cell) or a teleport. Resync the origin silently
        // instead of laying a straight line of marks across the gap. VFES's
        // wide graser steps about one cell per burst tick, so 3 cells is well
        // above normal motion yet below its ~8-cell setup jump.
        private const float MaxHeadJump = 3f;

        private readonly HeatMarkLayer heatMarks;

        private readonly Dictionary<Mote, GraserBeamModel> beams =
            new Dictionary<Mote, GraserBeamModel>();

        // Reused every frame.
        private readonly List<GraserBeamModel> drawBeams = new List<GraserBeamModel>();
        private readonly List<Mote> removeList = new List<Mote>();

        private GraserBeamPresenter2D? presenter2D;
        private IBeam3DPresenter? presenter3D;
        private bool presenter3DFactoryTried;
        private bool presenter3DFailed;
        private bool presenter3DErrorLogged;
        private bool loggedGraser3D;
        private bool errorLogged;

        internal GraserBeamLayer(HeatMarkLayer heatMarks)
        {
            this.heatMarks = heatMarks;
        }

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
            float widthScale,
            float intensityScale,
            Color instanceColor,
            float cloudAmount,
            float startX,
            float startZ,
            float endX,
            float endZ,
            Thing? targetThing)
        {
            if (!(length >= 1e-3f) || float.IsInfinity(length))
            {
                return;
            }

            float ws = widthScale > 0f ? widthScale : 1f;
            float iscale = intensityScale > 0f ? intensityScale : 1f;
            GraserBeamLook look = GraserBeamLooks.Read();

            Quaternion rotationQuat = Quaternion.AngleAxis(rotation, Vector3.up);
            Vector3 forward = rotationQuat * Vector3.forward;
            float dirX = forward.x;
            float dirZ = forward.z;

            // Sweep head = the second attach link, half a beam length ahead of
            // the exact midpoint along local +Z.
            float headX = center.x + dirX * length * 0.5f;
            float headZ = center.z + dirZ * length * 0.5f;

            Color core = ResolveCoreColor(instanceColor, mote.def);

            TickManager? tickManager = Find.TickManager;
            bool useTicks = tickManager != null;
            int nowTick = tickManager?.TicksGame ?? 0;
            float realtime = Time.realtimeSinceStartup;

            if (beams.TryGetValue(mote, out GraserBeamModel? beam))
            {
                if (alpha > 0f && GraserBeamBridge.HeatActive)
                {
                    // The sweep head is a cell target; a mark is only deposited
                    // where that cell is open ground (not a pawn / building).
                    DepositHeatFromTracking(
                        ref beam.MarkX,
                        ref beam.MarkZ,
                        ref beam.HeatPrimed,
                        headX,
                        headZ,
                        nowTick,
                        realtime,
                        useTicks,
                        ws,
                        mote.Map);
                }

                beam.CenterX = center.x;
                beam.CenterZ = center.z;
                beam.RotationDeg = rotation;
                beam.Length = length;
                beam.AgeSecs = ageSecs;
                beam.Alpha = alpha;
                beam.Intensity = VisualTweaksSettings.graserIntensity * iscale;
                beam.DirX = dirX;
                beam.DirZ = dirZ;
                beam.CoreR = core.r;
                beam.CoreG = core.g;
                beam.CoreB = core.b;
                beam.WidthScale = ws;
                beam.Cloud = cloudAmount;
                beam.RawEnds = 1f;
                beam.StartX = startX;
                beam.StartZ = startZ;
                beam.EndX = endX;
                beam.EndZ = endZ;
                beam.EndLift = Floor3DSeam.Lift(targetThing);
                GraserBeamMath.ApplyGeometry(beam, look);
                return;
            }

            // Do NOT lay a mark on the first frame. Verb_ShootBeam spawns the
            // Mote with link2 on path[0] (the beam's starting edge) and only on
            // its first TickInterval moves link2 to the interpolated sweep
            // head. That initial jump is setup, not sweep motion; marking it
            // (or interpolating from it on the next frame) draws a straight
            // line of marks across the beam width before the sweep begins —
            // very visible on VFES's 8-wide beam. HeatPrimed=false makes the
            // first DepositHeat resync the baseline to the real head instead.
            GraserBeamModel created = new GraserBeamModel
            {
                CenterX = center.x,
                CenterZ = center.z,
                RotationDeg = rotation,
                Length = length,
                AgeSecs = ageSecs,
                Alpha = alpha,
                Intensity = VisualTweaksSettings.graserIntensity * iscale,
                Seed = Rand.Value,
                DirX = dirX,
                DirZ = dirZ,
                CoreR = core.r,
                CoreG = core.g,
                CoreB = core.b,
                WidthScale = ws,
                Cloud = cloudAmount,
                IsVge = false,
                StartEdgeFade = 0f,
                EndEdgeFade = 0f,
                MarkX = headX,
                MarkZ = headZ,
                HeatPrimed = false,
                RawEnds = 1f,
                StartX = startX,
                StartZ = startZ,
                EndX = endX,
                EndZ = endZ,
            };
            GraserBeamMath.ApplyGeometry(created, look);
            Beam3DSeam.FillGraserHeights(
                created,
                mote is MoteDualAttached dual && dual.link1.Linked
                    ? dual.link1.Target.Thing
                    : null,
                targetThing);
            beams.Add(mote, created);
        }

        /// <summary>
        /// VGE Chapter 2's sustained anticraft beam (VGE_Mote_AnticraftBeam): a
        /// static two-link Mote alive for 10 s. Unlike the Graser sweep it has
        /// no moving head, but it is the same kind of beam — a long-lived,
        /// alpha-enveloped cutting beam — so it uses this sweep shader and its
        /// look sliders: flowing plasma, ember-haloed core, persistent head
        /// glow and a flickering welding arc at the cut point. Per-instance
        /// parameters carry the def's width and intensity factors; the Mote's
        /// own Alpha / AgeSecs drive fade and animation. Cross-map endpoints
        /// are extended past the map edge like the pulse VGE beam, and the
        /// "natural landing" and scaled in-map mark rules match it too.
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
            Color instanceColor,
            bool targetHasThing)
        {
            float life = Mathf.Max(lifespan, 0.05f);
            if (ageSecs >= life)
            {
                return;
            }

            float ws = widthScale > 0f ? widthScale : 1f;
            float iscale = intensityScale > 0f ? intensityScale : 1f;
            GraserBeamLook look = GraserBeamLooks.Read();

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

            // Pad first: the map-edge fade length is derived from the auto-fit.
            GraserBeamMath.ComputeGeometry(
                look.HaloWidth * ws,
                look.FlareWidth,
                look.MuzzleSize * ws,
                look.ImpactSize * ws,
                look.ArcSize * ws,
                out _,
                out float pad);

            // Virtual map-edge endpoint: extend past the border and fade out
            // along the beam axis via the shared beam-edge rule (same as
            // BeamLayer.TrackVge). Without an edge cover (space / orbit maps)
            // the fade + suppressed end flare make the beam dissolve past the
            // border instead of showing a floating muzzle / welding arc in open
            // space.
            BeamEdgeFade.ComputeEdgeFade(
                map,
                start.x,
                start.z,
                dirX,
                dirZ,
                length,
                endOutside,
                inbound,
                BeamEdgeFade.EdgeFadeLength(pad, ws),
                out float extendStart,
                out float extendEnd,
                out float startEdgeFade,
                out float endEdgeFade);

            float drawLength = length + extendStart + extendEnd;
            float centerX = (start.x + endX) * 0.5f + dirX * (extendEnd - extendStart) * 0.5f;
            float centerZ = (start.z + endZ) * 0.5f + dirZ * (extendEnd - extendStart) * 0.5f;
            float rotation = Mathf.Atan2(dirX, dirZ) * Mathf.Rad2Deg;

            Color core = ResolveCoreColor(instanceColor, mote.def);

            if (beams.TryGetValue(mote, out GraserBeamModel? existing))
            {
                // Static links: only follow live settings / the Mote envelope.
                existing.CenterX = centerX;
                existing.CenterZ = centerZ;
                existing.RotationDeg = rotation;
                existing.Length = drawLength;
                existing.AgeSecs = ageSecs;
                existing.Alpha = alpha;
                existing.Intensity = VisualTweaksSettings.graserIntensity * iscale;
                existing.DirX = dirX;
                existing.DirZ = dirZ;
                existing.CoreR = core.r;
                existing.CoreG = core.g;
                existing.CoreB = core.b;
                existing.WidthScale = ws;
                existing.StartEdgeFade = startEdgeFade;
                existing.EndEdgeFade = endEdgeFade;
                GraserBeamMath.ApplyGeometry(existing, look);
                return;
            }

            // One attachment per real in-map endpoint; outbound beams end at
            // the virtual out-of-bounds edge cell and get none. Both marks
            // scale with the def's width factor (2 for the stock anticraft def)
            // so the ember / scorch match the wider beam.
            if (!endOutside)
            {
                TickManager? tickManager = Find.TickManager;
                bool useTicks = tickManager != null;
                int nowTick = tickManager?.TicksGame ?? 0;
                float realtime = Time.realtimeSinceStartup;
                if (!targetHasThing
                    && VisualTweaksSettings.beamHeatMarkEnabled
                    && GraserBeamBridge.HeatActive)
                {
                    heatMarks.AddMark(endX, endZ, nowTick, realtime, useTicks, ws);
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
                            ws);
                    }
                }
            }

            GraserBeamModel created = new GraserBeamModel
            {
                CenterX = centerX,
                CenterZ = centerZ,
                RotationDeg = rotation,
                Length = drawLength,
                AgeSecs = ageSecs,
                Alpha = alpha,
                Intensity = VisualTweaksSettings.graserIntensity * iscale,
                Seed = Rand.Value,
                DirX = dirX,
                DirZ = dirZ,
                CoreR = core.r,
                CoreG = core.g,
                CoreB = core.b,
                WidthScale = ws,
                IsVge = true,
                StartEdgeFade = startEdgeFade,
                EndEdgeFade = endEdgeFade,
                MarkX = endX,
                MarkZ = endZ,
            };
            GraserBeamMath.ApplyGeometry(created, look);
            Beam3DSeam.FillGraserHeights(
                created,
                mote is MoteDualAttached dual && dual.link1.Linked
                    ? dual.link1.Target.Thing
                    : null);
            beams.Add(mote, created);
        }

        private static Color ResolveCoreColor(Color instanceColor, ThingDef? def)
        {
            // The beam's real colour: the same product the native Graphic_Mote
            // would tint its texture with (graphicData.color * instanceColor).
            // Vanilla Graser and the VGE beam defs leave both white, so their
            // core is white and the warm ember halo is derived in the shader.
            Color core = instanceColor * (def?.graphicData?.color ?? Color.white);
            core.a = 1f;
            return core;
        }

        private void DepositHeatFromTracking(
            ref float markX,
            ref float markZ,
            ref bool primed,
            float headX,
            float headZ,
            int nowTick,
            float realtime,
            bool useTicks,
            float sizeScale,
            Map? map)
        {
            if (!primed)
            {
                markX = headX;
                markZ = headZ;
                primed = true;
                return;
            }

            DepositHeat(ref markX, ref markZ, headX, headZ, nowTick, realtime, useTicks, sizeScale, map);
        }

        private void DepositHeat(
            ref float markX,
            ref float markZ,
            float headX,
            float headZ,
            int nowTick,
            float realtime,
            bool useTicks,
            float sizeScale = 1f,
            Map? map = null)
        {
            // Guard against non-sweep jumps at any point in the beam's life,
            // not just the primed startup: the verb's initial placement or a
            // modded verb teleporting the head must never paint a line across
            // the gap. Normal sweep steps are far shorter than the threshold.
            float jumpX = headX - markX;
            float jumpZ = headZ - markZ;
            if (jumpX * jumpX + jumpZ * jumpZ > MaxHeadJump * MaxHeadJump)
            {
                markX = headX;
                markZ = headZ;
                return;
            }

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
                // The mark is a ground decal: deposit only where the head is over
                // open ground, not over a pawn or a building passing under the beam.
                if (HeatMarkLayer.IsOpenGround(map, markX, markZ))
                {
                    heatMarks.AddMark(markX, markZ, nowTick, realtime, useTicks, sizeScale);
                }
            }

            // The head moved an implausible distance in one frame: resync rather
            // than leaving a long straight chain of marks across the map.
            markX = headX;
            markZ = headZ;
        }

        public void Draw(Map map, in OverlayFrame frame)
        {
            bool graserActive = GraserBeamBridge.Active;
            bool vgeActive = VgeBeamBridge.SustainedActive;
            if (!graserActive && !vgeActive)
            {
                // Both features switched off: drop every tracked beam so no stale sweep
                // reappears when one is switched back on. Live heat marks are
                // owned by HeatMarkLayer and fade naturally.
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

            foreach (KeyValuePair<Mote, GraserBeamModel> pair in beams)
            {
                Mote mote = pair.Key;
                GraserBeamModel beam = pair.Value;
                bool sourceActive = beam.IsVge ? vgeActive : graserActive;
                if (!sourceActive || mote.Destroyed || !mote.Spawned)
                {
                    // Drop entries whose source was switched off so the Mote
                    // falls back to native drawing on its next frame.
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

            if (drawBeams.Count == 0)
            {
                return;
            }

            // Presenter selection: IsoRim 3D presenter when available, otherwise
            // the original 2D renderer. One failing frame degrades to 2D for the
            // rest of the session instead of losing the effect.
            IBeam3DPresenter? presenter = GetPresenter3D();
            if (presenter != null)
            {
                bool available;
                try
                {
                    available = presenter.Available;
                }
                catch (Exception)
                {
                    available = false;
                    DisablePresenter3D();
                }

                if (presenter != null && available)
                {
                    try
                    {
                        for (int i = 0; i < drawBeams.Count; i++)
                        {
                            presenter.DrawGraser(map, in frame, drawBeams[i]);
                        }

                        VisualTweaksLog.TraceOnce(ref loggedGraser3D, "Graser-family beam 3D presenter drawing.");
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (!presenter3DErrorLogged)
                        {
                            presenter3DErrorLogged = true;
                            Log.Error("[Visual Tweaks] Graser beam 3D presenter failed, falling back to 2D: " + ex);
                        }

                        DisablePresenter3D();
                        // Part of this frame's beams may already be submitted in
                        // 3D: skip the 2D pass for this frame instead of drawing
                        // every beam twice. The 2D presenter takes over next frame.
                        return;
                    }
                }
            }

            if (presenter2D == null)
            {
                presenter2D = new GraserBeamPresenter2D();
            }

            try
            {
                presenter2D.Draw(frame.View, drawBeams);
            }
            catch (Exception ex)
            {
                // A persistent draw failure must not spam the log or leave a broken
                // renderer alive. Disable the sweep for this session instead.
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Graser beam draw failed: " + ex);
                }

                GraserBeamBridge.DisableRuntime(ex.Message);
                presenter2D?.Dispose();
                presenter2D = null;
                beams.Clear();
                drawBeams.Clear();
            }
        }

        private IBeam3DPresenter? GetPresenter3D()
        {
            if (presenter3DFailed)
            {
                return null;
            }

            if (!presenter3DFactoryTried)
            {
                presenter3DFactoryTried = true;
                Func<IBeam3DPresenter?>? factory = Beam3DSeam.CreatePresenter;
                if (factory == null)
                {
                    return null;
                }

                try
                {
                    presenter3D = factory();
                }
                catch (Exception ex)
                {
                    presenter3DFailed = true;
                    Log.Error("[Visual Tweaks] Graser beam 3D presenter creation failed, keeping 2D: " + ex);
                    return null;
                }
            }

            return presenter3D;
        }

        private void DisablePresenter3D()
        {
            presenter3DFailed = true;
            try
            {
                presenter3D?.Dispose();
            }
            catch (Exception)
            {
                // Already in a failure path: disposing must not throw further.
            }
            presenter3D = null;
        }

        public void Dispose()
        {
            presenter2D?.Dispose();
            presenter2D = null;
            DisablePresenter3D();
            beams.Clear();
            drawBeams.Clear();
            removeList.Clear();
            errorLogged = false;
        }

        /// <summary>
        /// Auto-fit of the beam quad from the visible radii, identical to
        /// computeGeometry() in Tools/GraserBeamPreview.html; kept as the
        /// legacy entry point (GraserBeamMath.ComputeGeometry is the shared
        /// implementation).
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
            GraserBeamMath.ComputeGeometry(
                haloW,
                flareWidth,
                muzzleSize,
                impactSize,
                arcSize,
                out quadW,
                out pad);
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
        // (white for the vanilla Graser and the VGE beam defs).
        public float CoreR;
        public float CoreG;
        public float CoreB;

        // Lateral width factor: 1 for the vanilla Graser sweep, the def's
        // drawSize factor (2) for VGE's 2-cell-wide anticraft beam. The shader
        // widens every lateral / radial size by it; the auto-fit already used
        // the scaled radii when building this instance's quad.
        public float WidthScale;

        // 1 enables the secondary-noise mist layer (vBeamC.w): Alpha Mechs'
        // graser cannon draws a white translucent cloud over its red beam via
        // the two vanilla MoteBeam noise sprites; every other sweep leaves 0.
        public float Cloud;

        // True for VGE's sustained anticraft beam: gated by the VGE switch
        // instead of the Graser switch.
        public bool IsVge;

        // Along-axis fade lengths at virtual map-edge ends (0 = none), passed
        // to the shader via _BeamF.xy. Same semantics as BeamInstance: a
        // positive fade also suppresses the flare on that side (muzzle or the
        // sweep-head impact / welding arc).
        public float StartEdgeFade;
        public float EndEdgeFade;

        public Matrix4x4 Matrix;
    }
}