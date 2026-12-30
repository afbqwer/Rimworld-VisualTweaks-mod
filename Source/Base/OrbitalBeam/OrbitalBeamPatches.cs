using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Replaces the vanilla <see cref="CompOrbitalBeam"/> PostDraw visual
    /// (two textured quads: the wide column and the impact end block) with the
    /// procedural orbital beam layer.
    ///
    /// Interception point: <see cref="CompOrbitalBeam.PostDraw"/>. The prefix
    /// reads the vanilla private startTick / totalDuration / fadeOutDuration /
    /// angle fields, reproduces the vanilla geometry exactly, hands the
    /// resolved parameters to the map's orbital beam layer, and returns false
    /// so the native two Graphics.DrawMesh calls are skipped.
    ///
    /// Only the visual is touched: CompTick sustainer maintenance, the
    /// OrbitalStrike.Tick destruction, PowerBeam damage and Bombardment
    /// projectiles keep running on their own paths. The prefix never patches
    /// CompTick, PostSpawnSetup or StartAnimation.
    ///
    /// Fallbacks return true (vanilla draws) when the bridge is unavailable,
    /// there is no tick manager / map / overlay component, or any other
    /// precondition is missing.
    /// </summary>
    internal static class OrbitalBeamPatches
    {
        // Resolved in Apply() rather than in static initializers: FieldRefAccess
        // throws when a field is missing, and a type-initialization failure here
        // would skip every bridge/patch registered after this one.
        private static AccessTools.FieldRef<CompOrbitalBeam, int>? StartTickRef;
        private static AccessTools.FieldRef<CompOrbitalBeam, int>? TotalDurationRef;
        private static AccessTools.FieldRef<CompOrbitalBeam, int>? FadeOutDurationRef;
        private static AccessTools.FieldRef<CompOrbitalBeam, float>? AngleRef;

        // Vanilla slide-in length in ticks (CompOrbitalBeam.PostDraw:
        // Mathf.Min(TicksPassed / 10f, 1f)).
        private const float SlideTicks = 10f;

        internal static void Apply(Harmony harmony)
        {
            MethodInfo? postDraw = AccessTools.Method(
                typeof(CompOrbitalBeam),
                "PostDraw");
            MethodInfo? prefix = AccessTools.Method(
                typeof(OrbitalBeamPatches),
                nameof(PostDrawPrefix));

            if (postDraw == null || prefix == null)
            {
                Log.Warning("[Visual Tweaks] Cannot patch CompOrbitalBeam.PostDraw for orbital beam replacement.");
                return;
            }

            try
            {
                StartTickRef = AccessTools.FieldRefAccess<CompOrbitalBeam, int>("startTick");
                TotalDurationRef = AccessTools.FieldRefAccess<CompOrbitalBeam, int>("totalDuration");
                FadeOutDurationRef = AccessTools.FieldRefAccess<CompOrbitalBeam, int>("fadeOutDuration");
                AngleRef = AccessTools.FieldRefAccess<CompOrbitalBeam, float>("angle");
            }
            catch (Exception ex)
            {
                StartTickRef = null;
                TotalDurationRef = null;
                FadeOutDurationRef = null;
                AngleRef = null;
                Log.Warning("[Visual Tweaks] CompOrbitalBeam fields are not accessible; "
                    + "procedural orbital beam disabled, vanilla drawing kept: " + ex.Message);
                return;
            }

            if (StartTickRef == null || TotalDurationRef == null
                || FadeOutDurationRef == null || AngleRef == null)
            {
                Log.Warning("[Visual Tweaks] CompOrbitalBeam fields are missing; "
                    + "procedural orbital beam disabled, vanilla drawing kept.");
                return;
            }

            try
            {
                // High priority (Harmony runs higher numbers first: First = 800,
                // Normal = 400) so VT's prefix runs before IsoRim's own sky-strike
                // prefix on CompOrbitalBeam.PostDraw. VT then draws the beam itself
                // as a vertical 3D column (IsoRimAdapter.OrbitalColumn) and returns
                // false, so neither vanilla nor IsoRim draws a second beam. When
                // VT's orbital beam is switched off it returns true and IsoRim
                // draws its own 3D sky column.
                harmony.Patch(
                    postDraw,
                    prefix: new HarmonyMethod(prefix) { priority = Priority.High });
                VisualTweaksLog.Info(
                    "Patched CompOrbitalBeam.PostDraw for procedural orbital beams.");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Failed to patch CompOrbitalBeam.PostDraw: " + ex);
            }
        }

        private static bool PostDrawPrefix(CompOrbitalBeam __instance)
        {
            try
            {
                return PostDrawPrefixCore(__instance);
            }
            catch (Exception ex)
            {
                // Never let a failure escape into the vanilla draw loop; the
                // native quads were not suppressed yet, so return true.
                Log.ErrorOnce(
                    "[Visual Tweaks] Orbital beam draw hook failed; falling back to native drawing: " + ex,
                    0x6E2A13);
                return true;
            }
        }

        private static bool PostDrawPrefixCore(CompOrbitalBeam __instance)
        {
            // Gate first: a missing shader or the setting disabled falls back to
            // the vanilla textured beam.
            if (!OrbitalBeamBridge.Active)
            {
                return true;
            }

            TickManager? tickManager = Find.TickManager;
            if (tickManager == null)
            {
                return true;
            }

            ThingWithComps? parent = __instance.parent;
            if (parent == null)
            {
                return true;
            }

            Map? map = parent.Map;
            if (map == null)
            {
                return true;
            }

            OverlayMapComponent? component = map.GetComponent<OverlayMapComponent>();
            if (component == null)
            {
                return true;
            }

            AccessTools.FieldRef<CompOrbitalBeam, int>? startTickRef = StartTickRef;
            AccessTools.FieldRef<CompOrbitalBeam, int>? totalDurationRef = TotalDurationRef;
            AccessTools.FieldRef<CompOrbitalBeam, int>? fadeOutDurationRef = FadeOutDurationRef;
            AccessTools.FieldRef<CompOrbitalBeam, float>? angleRef = AngleRef;
            if (startTickRef == null
                || totalDurationRef == null
                || fadeOutDurationRef == null
                || angleRef == null)
            {
                return true;
            }

            int startTick = startTickRef(__instance);
            int totalDuration = totalDurationRef(__instance);
            int fadeOutDuration = fadeOutDurationRef(__instance);
            float angle = angleRef(__instance);

            int ticksPassed = tickManager.TicksGame - startTick;
            int ticksLeft = totalDuration - ticksPassed;
            // Vanilla only draws while TicksLeft > 0.
            if (ticksLeft <= 0)
            {
                return true;
            }

            CompProperties_OrbitalBeam props = __instance.Props;
            Vector3 drawPos = parent.DrawPos;

            // Vanilla world length: distance from the impact to the map's top
            // edge along the beam axis (CompOrbitalBeam.PostDraw).
            float num = (map.Size.z - drawPos.z) * 1.4142135f;

            // Vanilla vector points impact -> sky entry. The procedural shader
            // works in sky-entry -> impact coordinates (along 0 at the entry,
            // along L at the impact), so hand the layer the downward axis.
            Vector3 vanillaVector = Vector3Utility.FromAngleFlat(angle - 90f);
            Vector3 dir = -vanillaVector;

            // Vanilla slide-in: over the first 10 ticks the column offsets one
            // beam length back along the axis, settling to zero.
            float slideProgress = Mathf.Min(ticksPassed / SlideTicks, 1f);

            // Vanilla breathing envelope, times the linear fade-out over
            // fadeOutDuration ticks.
            float envelope = 0.975f + Mathf.Sin(ticksPassed * 0.3f) * 0.025f;
            if (ticksLeft < fadeOutDuration)
            {
                envelope *= ticksLeft / (float)fadeOutDuration;
            }

            Color color = props.color;
            color.a *= envelope;

            // Preview timeline: head descends from the sky entry to the impact
            // over the slide-in; the landing ignition flash starts only after
            // the head has landed. Age is tick-derived (seconds), so pausing
            // freezes the beam instead of letting it churn on real time.
            float ageSec = ticksPassed / 60f;
            float slideSec = SlideTicks / 60f;
            float head = slideProgress * num;
            float flash = ageSec >= slideSec
                ? Mathf.Exp(-(ageSec - slideSec) * 7.0f)
                : 0f;

            // Stable per-comp seed derived from the host thing id: identical
            // every frame, so the noise does not flicker or jump between frames.
            int thingId = parent.thingIDNumber;
            float seed = (thingId & 0xFFFF) / 65535f;

            component.NotifyOrbitalBeam(
                __instance,
                map,
                drawPos,
                dir,
                num,
                props.width,
                color,
                ageSec,
                envelope,
                head,
                flash,
                seed,
                angle);

            // Skip the vanilla two textured quads.
            return false;
        }
    }
}
