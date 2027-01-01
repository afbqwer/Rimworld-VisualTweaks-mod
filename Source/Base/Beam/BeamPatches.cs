using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Replaces every Mote_BeamRepeaterLaser, Mote_GraserBeamBase and VGE's beam
    /// defs (VGE_Mote_BeamRepeaterLaser from Chapter 1 and VGE_Mote_AnticraftBeam
    /// from Chapter 2) native draw with a procedural beam layer, while keeping
    /// the Mote itself alive as the attachment driver. Vanilla Furniture
    /// Expanded - Security's VFES_Mote_WideGraserBeamBase joins the sweep
    /// family through the same bridge as the vanilla Graser. The defs stay
    /// independent: each has its own bridge (shader, switch, settings), and the
    /// layer tracks which switch family each entry belongs to; this prefix only
    /// dispatches on the cached ThingDef.
    ///
    /// Interception point: Mote.DrawMote(float), the last step of a Mote's draw.
    /// MoteDualAttached.DrawAt runs UpdatePositionAndRotation first and then calls
    /// base.DrawAt -> Mote.DrawMote. By the time our prefix runs, the Mote has
    /// already resolved both attach links for this frame and written the result
    /// into exactPosition (midpoint), exactRotation (angle + 90) and ExactScale.z
    /// (distance). We hand that live transform to the map's layer and return
    /// false so the vanilla MoteBeam quad is never drawn.
    ///
    /// Why here instead of the factory methods: every vanilla or modded path that
    /// spawns one of these defs — the five-argument and three-argument
    /// MakeInteractionOverlay, MakeAttachedOverlay, a directly spawned Mote, etc. —
    /// ends up in Mote.DrawMote. Only motes with both links valid are beams; a
    /// static or single-link use of the def has no beam geometry and falls back to
    /// the native draw.
    ///
    /// The Mote stays spawned, keeps ticking and despawning on the vanilla
    /// lifespan, and its owner keeps updating its links through UpdateTargets,
    /// so callers that hold the returned Mote see no behavioural change. Because
    /// UpdatePositionAndRotation runs before the prefix on every frame, the live
    /// transform is available every frame.
    ///
    /// The pulse beam (Beam Repeater) is a hitscan with its own configured
    /// lifetime; it only follows the live transform when the "track positions"
    /// option is on and freezes the fired-moment transform otherwise. The sweep
    /// beam (Graser) is driven by Verb_ShootBeam and always follows the live
    /// transform; its envelope is Mote.Alpha and it deposits ground heat marks.
    /// VGE's ship artillery beam (0.3 s) is a static two-link Mote clocked by
    /// its own def lifespan and Alpha, drawn by the pulse layer with the def's
    /// width/intensity factors. Chapter 2's sustained anticraft beam (10 s)
    /// uses the Graser sweep layer/shader when available so it reads as this
    /// mod's sustained cutting beam; its pulse-shader fallback holds instead of
    /// decaying like a pulse. Both VGE paths read the resolved links directly
    /// so cross-map outbound and inbound beams can be told apart and their
    /// virtual map-edge ends extended.
    ///
    /// XML-configured third-party pulse defs (PulseBeamCompatDef, e.g. Fray of
    /// the Fog) use the same two-link transform as the vanilla pulse path, with
    /// per-def width / hue / timing / sandwich opt-in. Unlisted defs return true
    /// and draw natively; the vanilla pulse beam itself never takes this path.
    /// </summary>
    internal static class BeamPatches
    {
        // MoteDualAttached.link2 is protected. A ref accessor reads it in place
        // instead of copying the struct through slow reflection on every draw.
        // Resolved in Apply() rather than in a static initializer: FieldRefAccess
        // throws when the field is missing, and a type-initialization failure here
        // would take every patch registered after this one down with it.
        private static AccessTools.FieldRef<MoteDualAttached, MoteAttachLink>? Link2Ref;

        internal static void Apply(Harmony harmony)
        {
            MethodInfo? drawMote = AccessTools.Method(
                typeof(Mote),
                "DrawMote",
                new[] { typeof(float) });
            MethodInfo? prefix = AccessTools.Method(
                typeof(BeamPatches),
                nameof(DrawMotePrefix));

            if (drawMote == null || prefix == null)
            {
                Log.Warning("[Visual Tweaks] Cannot patch Mote.DrawMote for beam replacement.");
                return;
            }

            try
            {
                Link2Ref = AccessTools.FieldRefAccess<MoteDualAttached, MoteAttachLink>("link2");
            }
            catch (Exception ex)
            {
                Log.Warning("[Visual Tweaks] MoteDualAttached.link2 is not accessible; "
                    + "procedural beam replacement disabled: " + ex.Message);
                return;
            }

            if (Link2Ref == null)
            {
                Log.Warning("[Visual Tweaks] MoteDualAttached.link2 is null; "
                    + "procedural beam replacement disabled.");
                return;
            }

            try
            {
                harmony.Patch(drawMote, prefix: new HarmonyMethod(prefix)
                {
                    // M1 hook audit (IsoRim): IsoRim patches the same Mote.DrawMote
                    // (FloorSprays.DrawMote_Prefix) and its prefix returns false for
                    // beam-like motes listed in its beamMotes config, which would
                    // skip every later prefix and starve our EffectModel driver.
                    // Running at High priority makes this prefix the first one: when
                    // it claims a def (returns false) IsoRim's prefix is skipped and
                    // we captured the transform ourselves; for every other mote we
                    // return true and IsoRim's prefix still runs normally.
                    priority = Priority.High,
                });
                VisualTweaksLog.Info(
                    "Patched Mote.DrawMote for procedural Mote_BeamRepeaterLaser beams.");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Failed to patch Mote.DrawMote: " + ex);
            }
        }

        private static bool DrawMotePrefix(Mote __instance)
        {
            try
            {
                return DrawMotePrefixCore(__instance);
            }
            catch (Exception ex)
            {
                // A failure here must never escape into the vanilla draw loop, and
                // the native draw was not suppressed yet, so returning true simply
                // leaves this Mote to vanilla.
                Log.ErrorOnce(
                    "[Visual Tweaks] Beam draw hook failed; falling back to native drawing: " + ex,
                    0x6E2A11);
                return true;
            }
        }

        private static bool DrawMotePrefixCore(Mote __instance)
        {
            // Fast path for every mote in the game: at most two reference
            // compares for the vanilla defs, then the VGE defs. Each def is
            // null when its source mod/DLC is not loaded.
            ThingDef? beamDef = BeamBridge.BeamRepeaterMoteDef;
            bool isPulse = beamDef != null
                && __instance.def == beamDef
                && BeamBridge.Active;

            // The sweep family covers the vanilla Graser plus third-party
            // defs driven by the same Verb_ShootBeam sweep path (VFES's wide
            // graser, Alpha Mechs' red graser cannon). TryMatch returns the
            // def's width / intensity relative to the vanilla baseline and its
            // core hue: (1, 1, white) for the vanilla Graser itself.
            float graserWidthScale = 1f;
            float graserIntensityScale = 1f;
            Color graserCoreHue = Color.white;
            float graserCloud = 0f;
            bool isGraser = !isPulse
                && GraserBeamBridge.Active
                && GraserBeamBridge.TryMatch(
                    __instance.def,
                    out graserWidthScale,
                    out graserIntensityScale,
                    out graserCoreHue,
                    out graserCloud);

            float vgeWidthScale = 1f;
            float vgeIntensityScale = 1f;
            bool isVge = false;
            bool isVgeSustained = false;
            MoteProperties? vgeMoteProps = null;
            if (!isPulse
                && !isGraser
                && VgeBeamBridge.TryMatch(
                    __instance.def,
                    out vgeWidthScale,
                    out vgeIntensityScale))
            {
                // A def that holds its solid phase for a meaningful duration
                // (Chapter 2's anticraft beam: 9.8 s solid vs Chapter 1's
                // 0.1 s) is a sustained beam. A def without mote properties
                // has no geometry contract for this layer: leave it native.
                MoteProperties? moteProps = __instance.def.mote;
                if (moteProps != null)
                {
                    vgeMoteProps = moteProps;
                    bool vgeSustained = moteProps.solidTime >= 0.5f;
                    if (vgeSustained && VgeBeamBridge.SustainedActive)
                    {
                        // Sustained VGE beam: the Graser sweep shader/layer is the
                        // sustained cutting-beam look (plasma flow, ember halo,
                        // persistent head glow + welding arc).
                        isVge = true;
                        isVgeSustained = true;
                    }
                    else if (VgeBeamBridge.Active)
                    {
                        // Ship artillery pulse beams, and the sustained mode of the
                        // pulse shader when the Graser shader is unavailable.
                        isVge = true;
                    }
                }
            }

            PulseBeamProfile? pulseCompatProfile = null;
            bool isPulseCompat = !isPulse
                && !isGraser
                && !isVge
                && PulseBeamBridge.Active
                && PulseBeamBridge.TryMatch(__instance.def, out pulseCompatProfile);

            if (!isPulse && !isGraser && !isVge && !isPulseCompat)
            {
                return true;
            }

            // Only a dual-linked MoteDualAttached is a beam between two points.
            // A static or single-attached use has no beam geometry: draw vanilla.
            AccessTools.FieldRef<MoteDualAttached, MoteAttachLink>? link2Ref = Link2Ref;
            if (link2Ref == null)
            {
                return true;
            }

            if (!(__instance is MoteDualAttached dual)
                || !dual.link1.Linked
                || !link2Ref(dual).Linked)
            {
                return true;
            }

            // Vanilla skips the draw while paused; mirror that so a paused Mote
            // never leaves a live beam behind.
            if (__instance.paused)
            {
                return true;
            }

            Map? map = __instance.Map;
            if (map == null)
            {
                return true;
            }

            OverlayMapComponent? component = map.GetComponent<OverlayMapComponent>();
            if (component == null)
            {
                return true;
            }

            // The second attach link carries the shot's endpoint target: a Thing
            // when the shot ended on a pawn / building / other thing, or a cell
            // when it ended on the ground. Ground heat marks only belong on real
            // ground impacts, so this flag rides along with the Mote-based
            // notifies below (and the VGE branch reuses the link for its end
            // position anyway).
            MoteAttachLink targetLink = link2Ref(dual);
            bool targetHasThing = targetLink.Target.HasThing;

            // Raw true-space attach link positions. IsoRim's FloorSprays
            // Dual_Postfix rewrites exactPosition / exactRotation / linearScale
            // for cross-floor beams but leaves MoteAttachLink.LastDrawPos alone,
            // so these x/z are the real map-row coordinates the stacked-floor
            // placement needs. VGE already reads these directly; the pulse,
            // graser and pulseCompat branches forward them through the model.
            Vector3 rawStart = dual.link1.LastDrawPos;
            Vector3 rawEnd = targetLink.LastDrawPos;
            Thing? targetThing = targetLink.Target.Thing;

            if (isPulse)
            {
                // Per-weapon override (PulseBeamCompatDef with weaponDef): the
                // vanilla pulse Mote is shared by the stock Beam Repeater and
                // modded beam guns, so the firing weapon decides whether this
                // shot uses a modified width / intensity / ground marks. Null =
                // the shared vanilla pulse look.
                PulseBeamBridge.TryMatchWeapon(
                    dual.link1.Target.Thing,
                    out PulseBeamProfile? pulseWeaponOverride);
                component.NotifyBeamMote(
                    __instance,
                    __instance.exactPosition,
                    __instance.exactRotation,
                    __instance.ExactScale.z,
                    pulseWeaponOverride,
                    targetHasThing,
                    rawStart.x,
                    rawStart.z,
                    rawEnd.x,
                    rawEnd.z,
                    targetThing);
            }
            else if (isGraser)
            {
                // The sweep needs the Mote's own envelope (fade-in, plateau,
                // post-burst fade-out), age for its noise/strike decay, and
                // the core colour (instance colour tinted by the def's
                // sampled sprite hue; white for the stock Graser).
                component.NotifyGraserBeamMote(
                    __instance,
                    __instance.exactPosition,
                    __instance.exactRotation,
                    __instance.ExactScale.z,
                    __instance.Alpha,
                    __instance.AgeSecs,
                    graserWidthScale,
                    graserIntensityScale,
                    __instance.instanceColor * graserCoreHue,
                    graserCloud,
                    rawStart.x,
                    rawStart.z,
                    rawEnd.x,
                    rawEnd.z,
                    targetThing);
            }
            else if (isVge)
            {
                // VGE beams: take the resolved link positions directly (true
                // length, independent of drawSize.y), plus the Mote's own
                // envelope / age / lifespan from the def. The second link being
                // an out-of-bounds cell marks the source-map outbound beam; the
                // target-map inbound beam was tagged at spawn.
                MoteAttachLink link2 = targetLink;
                Vector3 start = dual.link1.LastDrawPos;
                Vector3 end = link2.LastDrawPos;
                bool endOutside = !link2.Target.HasThing
                    && !link2.Target.Cell.InBounds(map);

                if (isVgeSustained)
                {
                    // Chapter 2's anticraft beam uses the Graser sustained
                    // sweeping-beam layer/shader; the def's width and
                    // intensity factors and the cross-map endpoint context
                    // travel with the call.
                    component.NotifyVgeGraserBeamMote(
                        __instance,
                        start,
                        end,
                        __instance.Alpha,
                        __instance.AgeSecs,
                        vgeMoteProps!.Lifespan,
                        VgeBeamPatches.GetLandingOffset(__instance),
                        endOutside,
                        VgeBeamPatches.IsInbound(__instance),
                        vgeWidthScale,
                        vgeIntensityScale,
                        __instance.instanceColor,
                        targetHasThing);
                }
                else
                {
                    // Pulse shader path: Chapter 1's 0.3 s ship beams, and the
                    // sustained fallback when the Graser shader is unavailable.
                    component.NotifyVgeBeamMote(
                        __instance,
                        start,
                        end,
                        __instance.Alpha,
                        __instance.AgeSecs,
                        vgeMoteProps!.Lifespan,
                        VgeBeamPatches.GetLandingOffset(__instance),
                        endOutside,
                        VgeBeamPatches.IsInbound(__instance),
                        vgeWidthScale,
                        vgeIntensityScale,
                        vgeMoteProps!.solidTime >= 0.5f,
                        targetHasThing);
                }
            }
            else
            {
                // XML-configured third-party pulse beam: same live transform as
                // the vanilla pulse path, plus the Mote's own clock and the
                // def's resolved profile (width / hue / sandwich / marks).
                component.NotifyPulseCompatMote(
                    __instance,
                    __instance.exactPosition,
                    __instance.exactRotation,
                    __instance.ExactScale.z,
                    __instance.Alpha,
                    __instance.AgeSecs,
                    pulseCompatProfile!.Def.mote!.Lifespan,
                    pulseCompatProfile,
                    targetHasThing,
                    rawStart.x,
                    rawStart.z,
                    rawEnd.x,
                    rawEnd.z,
                    targetThing);
            }

            // Suppress the native Graphic_MoteWithAgeSecs draw (the MoteBeam quad).
            return false;
        }
    }
}
