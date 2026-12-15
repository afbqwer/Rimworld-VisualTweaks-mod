using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Replaces every Mote_BeamRepeaterLaser and Mote_GraserBeamBase native draw
    /// with a procedural beam layer, while keeping the Mote itself alive as the
    /// attachment driver. The two defs stay fully independent: each has its own
    /// bridge (shader, switch, settings), its own layer and its own renderer;
    /// this prefix only dispatches on the cached ThingDef.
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
    /// </summary>
    internal static class BeamPatches
    {
        // MoteDualAttached.link2 is protected. A ref accessor reads it in place
        // instead of copying the struct through slow reflection on every draw.
        private static readonly AccessTools.FieldRef<MoteDualAttached, MoteAttachLink> Link2Ref =
            AccessTools.FieldRefAccess<MoteDualAttached, MoteAttachLink>("link2");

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
                harmony.Patch(drawMote, prefix: new HarmonyMethod(prefix));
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
            // Fast path for every mote in the game: at most two reference compares
            // on cached defs. Either def is null when its DLC is not loaded.
            ThingDef? beamDef = BeamBridge.BeamRepeaterMoteDef;
            bool isPulse = beamDef != null
                && __instance.def == beamDef
                && BeamBridge.Active;

            ThingDef? graserDef = GraserBeamBridge.GraserMoteDef;
            bool isGraser = !isPulse
                && graserDef != null
                && __instance.def == graserDef
                && GraserBeamBridge.Active;

            if (!isPulse && !isGraser)
            {
                return true;
            }

            // Only a dual-linked MoteDualAttached is a beam between two points.
            // A static or single-attached use has no beam geometry: draw vanilla.
            if (!(__instance is MoteDualAttached dual)
                || !dual.link1.Linked
                || !Link2Ref(dual).Linked)
            {
                return true;
            }

            // Vanilla skips the draw while paused or during a cutscene that hides
            // motes; mirror that so a hidden Mote never leaves a live beam behind.
            if (__instance.paused || Find.UIRoot.HideMotes)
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

            if (isPulse)
            {
                component.NotifyBeamMote(
                    __instance,
                    __instance.exactPosition,
                    __instance.exactRotation,
                    __instance.ExactScale.z);
            }
            else
            {
                // The sweep needs the Mote's own envelope (fade-in, plateau,
                // post-burst fade-out), age for its noise/strike decay, and
                // instance colour as its core colour.
                component.NotifyGraserBeamMote(
                    __instance,
                    __instance.exactPosition,
                    __instance.exactRotation,
                    __instance.ExactScale.z,
                    __instance.Alpha,
                    __instance.AgeSecs,
                    __instance.instanceColor);
            }

            // Suppress the native Graphic_MoteWithAgeSecs draw (the MoteBeam quad).
            return false;
        }
    }
}
