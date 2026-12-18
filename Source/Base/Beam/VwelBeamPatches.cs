using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Replaces VEF's laser beam quad with the procedural pulse-beam layer.
    ///
    /// Interception point: LaserBeamGraphic.DrawAt(Vector3, bool). This is the
    /// only place where the live geometry (the graphic's private a/b anchors)
    /// and the envelope (its own ticks + Opacity) are both available. The
    /// graphic is a Thing, not a Mote, so the Mote.DrawMote hook used for the
    /// vanilla pulse beam never sees it.
    ///
    /// The prefix hands the resolved endpoints, VEF's clock and the def's
    /// sampled colour to the map's beam layer, then returns false so VEF's
    /// Graphics.DrawMesh quad is never drawn. The graphic stays spawned and
    /// keeps ticking to its own lifetime; only its visual is replaced.
    /// </summary>
    internal static class VwelBeamPatches
    {
        internal static void Apply(Harmony harmony)
        {
            if (!VwelBeamBridge.Available)
            {
                return;
            }

            MethodInfo? prefix = AccessTools.Method(
                typeof(VwelBeamPatches), nameof(DrawAtPrefix));
            MethodInfo? target = VwelBeamBridge.DrawAtMethod;
            if (prefix == null || target == null)
            {
                return;
            }

            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                VisualTweaksLog.Info(
                    "Patched VEF LaserBeamGraphic.DrawAt for procedural laser beams.");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Failed to patch VEF laser beam draw: " + ex);
            }
        }

        private static bool DrawAtPrefix(Thing __instance)
        {
            try
            {
                return DrawAtPrefixCore(__instance);
            }
            catch (Exception ex)
            {
                // Never let a failure escape into VEF's draw path; the native
                // LaserBeamGraphic quad was not suppressed yet, so return true.
                Log.ErrorOnce(
                    "[Visual Tweaks] VEF laser draw hook failed; falling back to native drawing: " + ex,
                    0x6E2A12);
                return true;
            }
        }

        private static bool DrawAtPrefixCore(Thing __instance)
        {
            if (!VwelBeamBridge.Active)
            {
                return true;
            }

            if (__instance.Destroyed || !__instance.Spawned)
            {
                return true;
            }

            Map? map = __instance.Map;
            if (map == null)
            {
                return true;
            }

            // Multi-frame flicker beams (VWEL's Tesla EMP lightning) are not
            // lasers; leave them to VEF's native flicker drawing.
            if (!VwelBeamBridge.IsEligible(__instance))
            {
                return true;
            }

            if (!VwelBeamBridge.TryReadGeometry(
                    __instance, out Vector3 start, out Vector3 end))
            {
                return true;
            }

            if (!VwelBeamBridge.TryReadClock(
                    __instance,
                    out int ticks,
                    out float alpha,
                    out float lifespanSeconds,
                    out float widthScale))
            {
                return true;
            }

            float dx = end.x - start.x;
            float dz = end.z - start.z;
            float length = Mathf.Sqrt(dx * dx + dz * dz);
            if (!(length >= 1e-3f) || float.IsInfinity(length))
            {
                return true;
            }

            OverlayMapComponent? component =
                map.GetComponent<OverlayMapComponent>();
            if (component == null)
            {
                return true;
            }

            // VEF ticks the graphic at 60 Hz and destroys it past lifetime, so
            // age/ticks and life/lifetime share one clock. Letting the layer use
            // its own tick-derived age would drift once the game speed changes;
            // pass the graphic's own age instead.
            float ageSeconds = ticks / 60f;
            Color core = VwelBeamBridge.GetCoreColor(__instance);

            component.NotifyVwelBeam(
                __instance,
                start,
                end,
                alpha,
                ageSeconds,
                lifespanSeconds,
                widthScale,
                core);

            // Suppress LaserBeamGraphic.DrawAt (the VEF FadedMaterialPool quad).
            return false;
        }
    }
}
