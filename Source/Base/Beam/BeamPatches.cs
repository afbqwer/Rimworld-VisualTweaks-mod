using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Replaces every Mote_BeamRepeaterLaser's native draw with the procedural
    /// beam layer, while keeping the Mote itself alive as the attachment driver.
    ///
    /// Interception point: Mote.DrawMote(float), the last step of a Mote's draw.
    /// MoteDualAttached.DrawAt runs UpdatePositionAndRotation first and then calls
    /// base.DrawAt -> Mote.DrawMote. By the time our prefix runs, the Mote has
    /// already resolved both attach links for this frame and written the result
    /// into exactPosition (midpoint), exactRotation (angle + 90) and ExactScale.z
    /// (distance). We hand that live transform to the map's BeamLayer and return
    /// false so the vanilla MoteBeam quad is never drawn.
    ///
    /// Why here instead of the factory methods: every vanilla or modded path that
    /// spawns this def — the five-argument and three-argument
    /// MakeInteractionOverlay, MakeAttachedOverlay, a directly spawned Mote, etc. —
    /// ends up in Mote.DrawMote. Only motes with both links valid are beams; a
    /// static or single-link use of the def has no beam geometry and falls back to
    /// the native draw.
    ///
    /// The Mote stays spawned, keeps ticking and despawning on the vanilla 0.3 s
    /// lifespan, and its owner keeps updating its links through UpdateTargets,
    /// so callers that hold the returned Mote see no behavioural change. Because
    /// UpdatePositionAndRotation runs before the prefix on every frame, the live
    /// transform is available every frame; the BeamLayer uses it to follow moving
    /// launchers and targets exactly like MoteDualAttached when the "track
    /// positions" option is on, and freezes the fired-moment transform when it is
    /// off (the default: a 0.16 s hitscan pulse tracks better frozen). Our own
    /// configured lifetime is independent of the Mote: it holds the last used
    /// transform if the Mote ends before it (only possible with the duration
    /// slider above about 0.3 s).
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
            // Fast path for every mote in the game: one reference compare on the
            // cached def. Null when Odyssey (which owns the def) is not loaded.
            ThingDef? beamDef = BeamBridge.BeamRepeaterMoteDef;
            if (beamDef == null || __instance.def != beamDef || !BeamBridge.Active)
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

            component.NotifyBeamMote(
                __instance,
                __instance.exactPosition,
                __instance.exactRotation,
                __instance.ExactScale.z);

            // Suppress the native Graphic_MoteWithAgeSecs draw (the MoteBeam quad).
            return false;
        }
    }
}
