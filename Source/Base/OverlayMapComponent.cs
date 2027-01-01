using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// The mod's only map component.
    ///
    /// Every effect used to own a MapComponent of its own. Map.GetComponent does a linear,
    /// type-checked scan over map.components, so five extra entries made every component
    /// lookup on the map — including the ones other mods do every frame — measurably more
    /// expensive, and none of those five had any state worth scribing. The layers are plain
    /// objects now (<see cref="IOverlayLayer"/>) and this component is the single hook the
    /// game has to know about.
    ///
    /// Because vanilla only calls MapComponentDraw for Find.CurrentMap, this is also the one
    /// place that checks "am I the visible map" and resolves the camera and the clock.
    /// </summary>
    public sealed class OverlayMapComponent : MapComponent, IDisposable
    {
        private readonly GasFieldLayer gasField;
        private readonly DeadlifeDustLayer deadlifeDust;
        private readonly ColdMistLayer coldMist;
        private readonly HeatHazeLayer heatHaze;
        private readonly ExplosionRippleLayer explosions;
        private readonly ShieldRippleLayer shieldRipples;
        private readonly ShieldBreakLayer shieldBreaks;
        private readonly VacuumLeakLayer vacuumLeak;
        private readonly MechSparkLayer mechSparks;
        private readonly BuildingImpactLayer buildingImpacts;
        private readonly BeamLayer beams;
        private readonly GraserBeamLayer graserBeams;
        private readonly HeatMarkLayer heatMarks;
        private readonly OrbitalBeamLayer orbitalBeams;

        // Structural events that refresh the port table early. Doors go through the
        // per-cell path, everything else through the throttled full scan. Stored as
        // fields so they can be unsubscribed; subscribed lazily on the first draw
        // because the biome is not reliably set while the component is being
        // constructed during a load.
        private readonly Action structureChangedHandler;
        private readonly Action<Building_Door> doorChangedHandler;
        private readonly Action<IntVec3> terrainOrRoofChangedHandler;
        private bool leakEventsSubscribed;
        private bool cleanedUp;

        /// <summary>
        /// The wind layer lives in the AO compatibility assembly, which the base assembly
        /// cannot reference. Null without AO, so the stack simply has one layer less.
        /// Deliberately not latched: the factory is read until it exists, which costs one
        /// null check per frame and removes any startup-order assumption.
        /// </summary>
        private IOverlayLayer? wind;
        private bool windFactoryFailed;

        public OverlayMapComponent(Map map) : base(map)
        {
            gasField = new GasFieldLayer();
            deadlifeDust = new DeadlifeDustLayer();
            coldMist = new ColdMistLayer();
            heatHaze = new HeatHazeLayer();
            explosions = new ExplosionRippleLayer();
            shieldRipples = new ShieldRippleLayer();
            shieldBreaks = new ShieldBreakLayer();
            vacuumLeak = new VacuumLeakLayer();
            mechSparks = new MechSparkLayer();
            buildingImpacts = new BuildingImpactLayer();
            heatMarks = new HeatMarkLayer();
            beams = new BeamLayer(heatMarks);
            graserBeams = new GraserBeamLayer(heatMarks);
            orbitalBeams = new OrbitalBeamLayer(heatHaze);

            structureChangedHandler = vacuumLeak.MarkStructureDirty;
            doorChangedHandler = OnDoorChanged;
            terrainOrRoofChangedHandler = OnTerrainOrRoofChanged;
        }

        private void OnDoorChanged(Building_Door door)
        {
            // A door toggling changes nothing but that gap's own ExchangeVacuum: the
            // two end rooms keep their vacuum until vanilla's 250-tick exchange. So
            // recompute the gap cells instead of rescanning every room on the map —
            // doors are by far the most frequent structural event, and they were
            // dragging a full scan along with them on every open and close.
            foreach (IntVec3 cell in door.OccupiedRect())
            {
                vacuumLeak.MarkCellDirty(cell);
            }
        }

        private void OnTerrainOrRoofChanged(IntVec3 cell)
        {
            // The cell itself may be a gap cell; more importantly a roof or terrain
            // change can re-partition rooms, which only a full scan can see. Mark both
            // and let the scan's own throttle decide when that runs.
            vacuumLeak.MarkCellDirty(cell);
            vacuumLeak.MarkStructureDirty();
        }

        /// <summary>
        /// Same dirty sources vanilla's VacuumComponent subscribes to, so a door
        /// opening or a wall losing its roof is picked up on the next frame instead of
        /// waiting out the 250-tick interval. Doors resolve to a single gap cell, roof
        /// and terrain changes also mark the whole table. Subscribed once, on the first
        /// draw of a vacuum map, when the biome is guaranteed to exist.
        /// </summary>
        private void EnsureLeakEventSubscriptions()
        {
            if (leakEventsSubscribed || map.Biome == null || !map.Biome.inVacuum)
            {
                return;
            }

            leakEventsSubscribed = true;
            map.events.RegionsRoomsChanged += structureChangedHandler;
            map.events.DoorOpened += doorChangedHandler;
            map.events.DoorClosed += doorChangedHandler;
            map.events.TerrainChanged += terrainOrRoofChangedHandler;
            map.events.RoofChanged += terrainOrRoofChangedHandler;
        }

        /// <summary>
        /// Called by the explosion patch, which reaches the component through
        /// <c>map.GetComponent&lt;OverlayMapComponent&gt;()</c>.
        /// </summary>
        internal void NotifyExplosion(Explosion explosion)
        {
            explosions.Spawn(explosion);
        }

        /// <summary>
        /// Called by the interceptor patch, once per stopped projectile. The shield is
        /// not a map component of its own, so the hit arrives here through the map it
        /// was standing on.
        /// </summary>
        internal void NotifyShieldHit(
            CompProjectileInterceptor interceptor,
            Vector3 hitPos,
            float damage)
        {
            Thing? host = interceptor?.parent;
            if (host == null)
            {
                return;
            }

            // Shell colour for the 3D ripple crest glow: the same one the dome
            // renderer draws with (style override tint, else the comp's colour).
            Color tint = interceptor!.Props.color;
            try
            {
                tint = ShieldStyle.For(ShieldHexTarget.Large, host, host.def).Tint ?? tint;
            }
            catch
            {
                // Colour lookup is cosmetic here; keep the drawn colour on failure.
            }

            shieldRipples.Spawn(
                host,
                interceptor.Props.radius,
                hitPos,
                damage,
                bubble: false,
                tint: tint);
        }

        /// <summary>
        /// The same event from a shield whose comp is not a vanilla interceptor —
        /// today the VEF repulsor and the VEF bubbles. The caller supplies the
        /// silhouette it actually draws, because the comp types do not share a
        /// radius member, plus whether that silhouette is a personal bubble and
        /// which tint the 3D ripple crest should use.
        /// </summary>
        internal void NotifyShieldHit(
            Thing host,
            float shieldRadius,
            Vector3 hitPos,
            float damage,
            bool bubble = false,
            Color? tint = null)
        {
            shieldRipples.Spawn(host, shieldRadius, hitPos, damage, bubble, tint);
        }

        /// <summary>
        /// Called by the ArmorUtility patch, once per damage event that struck metal
        /// (metal apparel or a mechanoid body). The position is the pawn's draw
        /// position; travelDir is the shader's fan axis (zero when no instigator was
        /// available, giving an isotropic burst); impactDir points from the pawn
        /// toward the attack source so the burst starts on the hit side of the body;
        /// the bias is graded by the armor outcome and the damage drives the spark
        /// count; bodySize scales the burst so a huge pawn does not get a
        /// human-sized spray.
        /// </summary>
        internal void NotifyMechSpark(
            Vector3 position,
            Vector3 travelDir,
            Vector3 impactDir,
            float bias,
            float damage,
            float bodySize)
        {
            mechSparks.Spawn(position, travelDir, impactDir, bias, damage, bodySize);
        }

        /// <summary>
        /// Called by the Thing.TakeDamage patch, once per damage event that landed
        /// on a building. For full-cell solids the position is on the struck face
        /// (closest footprint point to the attacker, pushed onto the face plane)
        /// and the normal is that face's outward direction, which the shader uses
        /// to keep debris outside the wall and to clip anything crossing it.
        /// Furniture passes a zero normal and the actual hit point instead (exact
        /// bullet position or the footprint point facing the attacker): its
        /// graphic does not match the footprint, so the burst must not be clipped
        /// to an invisible cell edge, but it must still appear where the hit
        /// landed rather than at a distant centre. The travel direction follows
        /// the spark contract (debris fans toward its negation); the colour is
        /// the building's material tint and destruction scales the burst up.
        /// </summary>
        internal void NotifyBuildingImpact(
            Vector3 position,
            Vector3 faceNormal,
            Vector3 travelDir,
            float bias,
            float damage,
            Color materialColor,
            bool destroyed)
        {
            buildingImpacts.Spawn(
                position, faceNormal, travelDir, bias, damage, materialColor, destroyed);
        }

        /// <summary>
        /// Called by the Mote.DrawMote prefix once per frame while a
        /// Mote_BeamRepeaterLaser is drawn, after its MoteDualAttached has
        /// resolved both links for that frame. center/rotation/length are the
        /// live transform the native quad would have used; the layer rebuilds
        /// the auto-fitted procedural quad from them and the native Mote graphic
        /// is skipped. weaponOverride is the firing weapon's PulseBeamCompatDef
        /// override (null = the shared vanilla pulse look).
        /// </summary>
        internal void NotifyBeamMote(
            Mote mote,
            Vector3 center,
            float rotation,
            float length,
            PulseBeamProfile? weaponOverride,
            bool targetHasThing,
            float startX,
            float startZ,
            float endX,
            float endZ,
            Thing? targetThing)
        {
            beams.Track(
                mote, map, center, rotation, length, weaponOverride, targetHasThing,
                startX, startZ, endX, endZ, targetThing);
        }

        /// <summary>
        /// Called by the same Mote.DrawMote prefix once per frame while an
        /// XML-configured third-party pulse beam Mote is drawn. Receives the
        /// live transform plus the Mote's own envelope / age / lifespan and the
        /// resolved profile (width, brightness, sampled hue, sandwich flag,
        /// clock choice and ground-mark policy). The vanilla pulse path above
        /// is untouched and keeps its no-sandwich look.
        /// </summary>
        internal void NotifyPulseCompatMote(
            Mote mote,
            Vector3 center,
            float rotation,
            float length,
            float alpha,
            float ageSecs,
            float lifespan,
            PulseBeamProfile profile,
            bool targetHasThing,
            float startX,
            float startZ,
            float endX,
            float endZ,
            Thing? targetThing)
        {
            beams.TrackPulseCompat(
                map,
                mote,
                center,
                rotation,
                length,
                alpha,
                ageSecs,
                lifespan,
                profile,
                targetHasThing,
                startX,
                startZ,
                endX,
                endZ,
                targetThing);
        }

        /// <summary>
        /// Called by the same Mote.DrawMote prefix once per frame while one of
        /// VGE's beam Motes (VGE_Mote_BeamRepeaterLaser, VGE_Mote_AnticraftBeam)
        /// is drawn. Unlike the pulse beam the layer receives the two resolved
        /// link positions and the Mote's own clock/envelope, because VGE's defs
        /// own the fade times and lifespan and cross-map strikes spawn
        /// independent beams on the source and target maps. Per-def parameters
        /// (width/intensity scales) and whether the beam is sustained (long
        /// solid hold) travel with the call.
        /// </summary>
        internal void NotifyVgeBeamMote(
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
            bool sustained,
            bool targetHasThing)
        {
            beams.TrackVge(
                map,
                mote,
                start,
                end,
                alpha,
                ageSecs,
                lifespan,
                landingOffset,
                endOutside,
                inbound,
                widthScale,
                intensityScale,
                sustained,
                targetHasThing);
        }

        /// <summary>
        /// Called by the Mote.DrawMote prefix once per frame while VGE Chapter
        /// 2's sustained anticraft beam (VGE_Mote_AnticraftBeam) is drawn.
        /// Routed to the Graser sweep layer so the big 10 s beam uses the same
        /// sustained cutting-beam shader; supplies the resolved link positions,
        /// the def's width/intensity factors and the cross-map endpoint context.
        /// </summary>
        internal void NotifyVgeGraserBeamMote(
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
            graserBeams.TrackVge(
                map,
                mote,
                start,
                end,
                alpha,
                ageSecs,
                lifespan,
                landingOffset,
                endOutside,
                inbound,
                widthScale,
                intensityScale,
                instanceColor,
                targetHasThing);
        }

        /// <summary>
        /// Called by the same Mote.DrawMote prefix once per frame while a
        /// Mote_GraserBeamBase is drawn, after its MoteDualAttached has resolved
        /// both links. Handed the live transform plus the Mote's own envelope
        /// (Alpha), age and instance colour; the layer tracks the sweep and
        /// deposits ground heat marks along its head path.
        /// </summary>
        internal void NotifyGraserBeamMote(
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
            graserBeams.Track(
                mote,
                center,
                rotation,
                length,
                alpha,
                ageSecs,
                widthScale,
                intensityScale,
                instanceColor,
                cloudAmount,
                startX,
                startZ,
                endX,
                endZ,
                targetThing);
        }

        /// <summary>
        /// Called by the CompOrbitalBeam.PostDraw prefix once per frame while
        /// a vanilla orbital strike beam is drawn. Handed the impact position,
        /// beam axis, vanilla world length, def width/colour and the tick-derived
        /// envelope; the layer tracks the strike and draws the procedural beam.
        /// </summary>
        internal void NotifyOrbitalBeam(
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
            orbitalBeams.Track(
                comp,
                map,
                impact,
                dir,
                length,
                width,
                color,
                ageSec,
                alpha,
                head,
                flash,
                seed);
        }

        /// <summary>
        /// Called by the VEF laser patch once per frame while a
        /// VEF.Weapons.LaserBeamGraphic is drawn. The graphic is a Thing with its
        /// own tick clock, so its age and alpha envelope are supplied by the
        /// caller; the endpoints are its resolved a/b anchors and the core
        /// colour is sampled once from the beam def's texture, and widthScale
        /// is that def's beamWidth lateral factor.
        /// </summary>
        internal void NotifyVwelBeam(
            Thing graphic,
            Vector3 start,
            Vector3 end,
            float alpha,
            float ageSeconds,
            float lifespanSeconds,
            float widthScale,
            Color coreColor)
        {
            beams.TrackVwel(
                graphic,
                start,
                end,
                alpha,
                ageSeconds,
                lifespanSeconds,
                widthScale,
                coreColor);
        }

        /// <summary>
        /// Called by the destruction patch before the host leaves the map. The comp's
        /// PostDraw is about to stop existing, so the break has to be drawn from here.
        /// The state is shared with the live dissolve path, which lets a break that was
        /// already in flight continue without a second animation.
        /// </summary>
        internal void NotifyShieldDestroyed(
            ShieldDissolveLog.State state,
            Vector3 center,
            float radius,
            Color color,
            float mode,
            ShieldDomeStyle surface,
            ShieldBreakStyle breakStyle,
            float colorFlags,
            float liftY = 0f)
        {
            shieldBreaks.Spawn(
                state,
                center,
                radius,
                color,
                mode,
                surface,
                breakStyle,
                colorFlags,
                liftY);
        }

        public override void MapComponentDraw()
        {
            // Begin at the very top of the overlay stack: an early return here means no
            // layer draws at all this frame, which is itself a whole-layer flash.
            GasFieldDiagnostics.BeginFrame(Time.realtimeSinceStartup);
            GasFieldDiagnostics.Put("stack.currentMapIsThisMap", Find.CurrentMap == map);
            GasFieldDiagnostics.Put("stack.currentMapUniqueId", Find.CurrentMap?.uniqueID ?? -1);
            GasFieldDiagnostics.Put("stack.thisMapUniqueId", map.uniqueID);

            // Vanilla calls this for the current map only, but MapComponentUtility is
            // public and other mods do call it for arbitrary maps.
            if (Find.CurrentMap != map)
            {
                if (GasFieldDiagnostics.Enabled) GasFieldDiagnostics.Note("overlay stack skipped: not the current map");
                GasFieldDiagnostics.EndFrame(false, "stack-not-current-map");
                return;
            }

            CameraDriver driver = Find.CameraDriver;
            if (driver == null)
            {
                if (GasFieldDiagnostics.Enabled) GasFieldDiagnostics.Note("overlay stack skipped: no CameraDriver");
                GasFieldDiagnostics.EndFrame(false, "stack-no-camera");
                return;
            }

            // Cheap on almost every frame: the probe only scans on its own slow timer.
            // Kept here rather than in a component of its own so no extra MapComponent
            // entry is added to the map (the same reason the overlay layers are plain
            // objects).
            RenderQueueConflictProbe.Tick();

            TickManager tickManager = Find.TickManager;

            OverlayFrame frame = new OverlayFrame
            {
                View = driver.CurrentViewRect,
                CellPixels = driver.CellSizePixels,
                Realtime = Time.realtimeSinceStartup,
                Tick = tickManager != null ? tickManager.TicksGame : 0,
                Paused = tickManager != null && tickManager.Paused,
                Speed = tickManager != null ? tickManager.CurTimeSpeed : TimeSpeed.Normal,
            };

            // Submission order is for readability only: the shader queue decides the blend
            // order, and inside a shared queue Waylith orders transparent draws by camera
            // depth. Gas and wind share 2991; cold mist and heat haze share 3174; the
            // opaque frame compositing refraction effects (vacuum leak, shockwave, shield
            // ripple) share 3177 and draw before the additive light band at 3179 (heat
            // marks, beams, Graser), so light is never erased by a grabbed frame.
            DrawLayer(gasField, in frame);

            // Same queue band (the dust pass uses vanilla's 3000), so this reads in the order
            // the two passes actually blend: field first, sprites on top.
            DrawLayer(deadlifeDust, in frame);

            if (wind == null && !windFactoryFailed)
            {
                Func<IOverlayLayer>? factory = AOIntegration.CreateWindLayer;
                if (factory != null)
                {
                    try
                    {
                        wind = factory();
                    }
                    catch (Exception ex)
                    {
                        // The factory lives in the optional AO assembly; one failure
                        // must not skip the rest of this frame's overlay stack.
                        windFactoryFailed = true;
                        Log.ErrorOnce(
                            "[Visual Tweaks] Wind overlay layer failed to create; skipped: " + ex,
                            0x5A571D);
                    }
                }
            }

            if (wind != null)
            {
                DrawLayer(wind, in frame);
            }

            DrawLayer(coldMist, in frame);

            EnsureLeakEventSubscriptions();
            DrawLayer(vacuumLeak, in frame);

            // A destroyed shield's break is the dome surface itself, so it draws before
            // the ripples that may still be fading on top of it.
            DrawLayer(shieldBreaks, in frame);

            // Shield ripples share the shockwave queue and scene grab (3177), so a hit
            // never costs a second full-frame copy. They are submitted first; overlapping
            // draws are ordered by depth inside the queue.
            DrawLayer(shieldRipples, in frame);
            DrawLayer(explosions, in frame);

            // Sparks live in the vanilla mote queue (3151), so the queue, not this
            // call order, puts them under the shockwave's refraction band.
            DrawLayer(mechSparks, in frame);

            // Impact debris shares the mote queue but sits one AltInc above the
            // sparks, so chips read on top of any spark flash on the same hit.
            DrawLayer(buildingImpacts, in frame);

            // Ground heat marks share queue 3179 but sit at a floor altitude, so
            // they stay under both beam layers while sharing one instanced draw.
            DrawLayer(heatMarks, in frame);
            DrawLayer(beams, in frame);
            DrawLayer(graserBeams, in frame);
            DrawLayer(orbitalBeams, in frame);

            // Heat haze draws after the orbital beam layer because that layer
            // feeds it the impact hot spots each frame. Blend order is still
            // decided by the shader queue (heat haze 3174 refraction, beams
            // 3179 additive light), not by this submission order.
            DrawLayer(heatHaze, in frame);
        }

        /// <summary>
        /// One failed effect must not cost the frame its other effects. Layers already catch
        /// failures of their own renderer and switch themselves off; this outer guard only
        /// picks up the unexpected, and ErrorOnce keeps a persistent one from flooding the log.
        /// </summary>
        private void DrawLayer(IOverlayLayer layer, in OverlayFrame frame)
        {
            if (layer == null)
            {
                return;
            }

            try
            {
                layer.Draw(map, in frame);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(
                    "[Visual Tweaks] Overlay layer " + layer.GetType().Name + " failed: " + ex,
                    layer.GetType().GetHashCode());
            }
        }

        /// <summary>
        /// The one teardown, reachable from both paths the game offers.
        ///
        /// MapRemoved fires when a map is abandoned or a pocket map is destroyed.
        /// Dispose fires when the Map itself is disposed — which is what happens to
        /// every map on save load, on quit-to-main-menu and on a new game. Those three
        /// never call MapRemoved: GameDataSaveLoader.LoadGame and GenScene.GoToMainMenu
        /// both call Current.Game.Dispose() and then drop the whole Game, so without
        /// this every renderer's GPU buffers from the previous game would be left to
        /// the finalizer, and the static breach table would keep rows keyed to a map
        /// that no longer exists.
        /// </summary>
        private void Cleanup()
        {
            if (cleanedUp)
            {
                return;
            }

            cleanedUp = true;

            if (leakEventsSubscribed)
            {
                map.events.RegionsRoomsChanged -= structureChangedHandler;
                map.events.DoorOpened -= doorChangedHandler;
                map.events.DoorClosed -= doorChangedHandler;
                map.events.TerrainChanged -= terrainOrRoofChangedHandler;
                map.events.RoofChanged -= terrainOrRoofChangedHandler;
                leakEventsSubscribed = false;
            }

            // Per map, so disposing one map cannot delete another map's live visuals.
            VacuumBreaches.ClearFor(map.uniqueID);

            SafeDispose(gasField);
            SafeDispose(deadlifeDust);
            SafeDispose(coldMist);
            SafeDispose(heatHaze);
            SafeDispose(shieldRipples);
            SafeDispose(shieldBreaks);
            SafeDispose(explosions);
            SafeDispose(vacuumLeak);
            SafeDispose(mechSparks);
            SafeDispose(buildingImpacts);
            SafeDispose(beams);
            SafeDispose(graserBeams);
            SafeDispose(orbitalBeams);
            SafeDispose(heatMarks);
            SafeDispose(wind);
            wind = null;
        }

        /// <summary>
        /// One layer failing to release its GPU resources must not stop the
        /// remaining layers from being disposed.
        /// </summary>
        private static void SafeDispose(IOverlayLayer? layer)
        {
            if (layer == null)
            {
                return;
            }

            try
            {
                layer.Dispose();
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(
                    "[Visual Tweaks] Overlay layer " + layer.GetType().Name
                        + " failed to dispose: " + ex,
                    layer.GetType().GetHashCode() ^ 0x5A5A);
            }
        }

        public override void MapRemoved()
        {
            Cleanup();
        }

        public void Dispose()
        {
            Cleanup();
        }
    }
}
