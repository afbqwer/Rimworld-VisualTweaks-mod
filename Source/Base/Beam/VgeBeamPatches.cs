using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Tags VGE beam Motes with the launch context the renderer cannot recover
    /// from coordinates alone:
    ///
    ///   Inbound     The Mote is the map-edge-to-target beam spawned on the
    ///               target map of a cross-map strike. Its start is an in-bounds
    ///               edge cell that looks just like a local turret built next to
    ///               the border, so it is captured at spawn time: either the
    ///               Launch ran on the target map while its launcher is on the
    ///               source map (Chapter 1 arrival, Projectile_ArtilleryBeam),
    ///               or the Mote was spawned on a different map than its
    ///               projectile (Chapter 2's Projectile_AnticraftBeam overrides
    ///               SpawnWorldProjectile and creates the target-map beam with
    ///               the three-argument MakeInteractionOverlay overload while
    ///               the projectile is still on the firing map).
    ///
    ///   LandingOffset  The offset from the beam's cell endpoint to the
    ///               projectile's real landing point, for the "natural landing"
    ///               option. Only the five-argument overload carries the target
    ///               cell and offset B; the three-argument calls from Chapter 2
    ///               end on the strike's own target cell and keep zero offset.
    ///
    /// VGE projectile types are resolved by name; no VGE assembly reference is
    /// needed and every step degrades to native drawing if a type or method is
    /// missing.
    /// </summary>
    internal static class VgeBeamPatches
    {
        private const string ProjectileTypeName = "VanillaGravshipExpanded.Projectile_ArtilleryBeam";

        private static readonly ConditionalWeakTable<Mote, MoteTag> MoteTags =
            new ConditionalWeakTable<Mote, MoteTag>();

        private sealed class MoteTag
        {
            public bool Inbound;

            // Horizontal offset from the cell centre to the projectile's real
            // landing point (destination). Zero for thing targets, and only
            // honoured while the "natural landing" option is on.
            public Vector2 LandingOffset;
        }

        // Context of the VGE Launch currently on the stack. Saved in __state so
        // a nested Launch cannot leak its projectile / inbound flag outward.
        private sealed class LaunchContext
        {
            public Projectile? Projectile;
            public bool Inbound;
        }

        [ThreadStatic]
        private static LaunchContext? currentLaunch;

        internal static bool IsInbound(Mote mote)
        {
            return MoteTags.TryGetValue(mote, out MoteTag? tag) && tag.Inbound;
        }

        internal static Vector2 GetLandingOffset(Mote mote)
        {
            return MoteTags.TryGetValue(mote, out MoteTag? tag)
                ? tag.LandingOffset
                : Vector2.zero;
        }

        internal static void Apply(Harmony harmony)
        {
            if (!VgeBeamBridge.Available)
            {
                return;
            }

            Type? projectileType = AccessTools.TypeByName(ProjectileTypeName);
            if (projectileType == null)
            {
                return;
            }

            MethodInfo? launch = null;
            MethodInfo[] declared = projectileType.GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            for (int i = 0; i < declared.Length; i++)
            {
                if (declared[i].Name == "Launch")
                {
                    launch = declared[i];
                    break;
                }
            }

            MethodInfo? launchPrefix = AccessTools.Method(typeof(VgeBeamPatches), nameof(LaunchPrefix));
            MethodInfo? launchPostfix = AccessTools.Method(typeof(VgeBeamPatches), nameof(LaunchPostfix));
            if (launch == null || launchPrefix == null || launchPostfix == null)
            {
                Log.Warning("[Visual Tweaks] Cannot patch VGE Projectile_ArtilleryBeam.Launch;"
                    + " incoming VGE beams will not be extended past the map edge.");
            }
            else
            {
                try
                {
                    harmony.Patch(
                        launch,
                        prefix: new HarmonyMethod(launchPrefix),
                        postfix: new HarmonyMethod(launchPostfix));
                }
                catch (Exception ex)
                {
                    Log.Warning("[Visual Tweaks] Failed to patch VGE Projectile_ArtilleryBeam.Launch: " + ex);
                }
            }

            MethodInfo? overlay5 = null;
            MethodInfo? overlay3 = null;
            foreach (MethodInfo method in typeof(MoteMaker).GetMethods(
                BindingFlags.Public | BindingFlags.Static))
            {
                if (method.Name != "MakeInteractionOverlay")
                {
                    continue;
                }

                int parameterCount = method.GetParameters().Length;
                if (parameterCount == 5)
                {
                    overlay5 = method;
                }
                else if (parameterCount == 3)
                {
                    overlay3 = method;
                }
            }

            MethodInfo? overlayPostfix = AccessTools.Method(
                typeof(VgeBeamPatches),
                nameof(MakeInteractionOverlayPostfix));
            if (overlay5 == null || overlayPostfix == null)
            {
                Log.Warning("[Visual Tweaks] Cannot find MoteMaker.MakeInteractionOverlay(5);"
                    + " incoming VGE beams will not be extended past the map edge.");
            }
            else
            {
                try
                {
                    harmony.Patch(overlay5, postfix: new HarmonyMethod(overlayPostfix));
                    VisualTweaksLog.Info("Patched VGE cross-map launch tagging for incoming ship beams.");
                }
                catch (Exception ex)
                {
                    Log.Warning("[Visual Tweaks] Failed to patch MoteMaker.MakeInteractionOverlay(5): " + ex);
                }
            }

            // Chapter 2's Projectile_AnticraftBeam spawns its target-map beam
            // through the three-argument overload; without this patch that
            // beam's Mote is never tagged as inbound.
            MethodInfo? overlay3Postfix = AccessTools.Method(
                typeof(VgeBeamPatches),
                nameof(MakeInteractionOverlay3Postfix));
            if (overlay3 != null && overlay3Postfix != null)
            {
                try
                {
                    harmony.Patch(overlay3, postfix: new HarmonyMethod(overlay3Postfix));
                }
                catch (Exception ex)
                {
                    Log.Warning("[Visual Tweaks] Failed to patch MoteMaker.MakeInteractionOverlay(3): " + ex);
                }
            }
        }

        private static void LaunchPrefix(
            Projectile __instance,
            Thing launcher,
            ref LaunchContext? __state)
        {
            __state = currentLaunch;

            bool inbound = false;
            try
            {
                if (__instance != null && launcher != null)
                {
                    Map? map = __instance.Map;
                    Map? launcherMap = launcher.MapHeld;
                    inbound = map != null && launcherMap != null && launcherMap != map;
                }
            }
            catch
            {
                inbound = false;
            }

            currentLaunch = new LaunchContext
            {
                Projectile = __instance,
                Inbound = inbound,
            };
        }

        private static void LaunchPostfix(LaunchContext? __state)
        {
            currentLaunch = __state;
        }

        // Five-argument overload: used by Projectile_ArtilleryBeam.SpawnMote for
        // both its outbound and arrival beams (Chapter 1 and Chapter 2).
        private static void MakeInteractionOverlayPostfix(
            MoteDualAttached __result,
            ThingDef moteDef,
            TargetInfo B,
            Vector3 offsetB)
        {
            if (__result == null || !VgeBeamBridge.TryMatch(moteDef, out _, out _))
            {
                return;
            }

            MoteTag tag = new MoteTag();
            LaunchContext? context = currentLaunch;
            if (context != null)
            {
                tag.Inbound = context.Inbound || IsOtherMapMote(__result, context.Projectile);

                // Same rule as the pulse beam's "natural landing": a cell
                // target's vanilla beam endpoint is the cell centre while the
                // projectile actually lands at destination (cell centre + a
                // small horizontal random vector). Capture that offset here;
                // Thing targets keep the vanilla endpoint on the thing.
                if (!B.HasThing
                    && B.IsValid
                    && context.Projectile != null)
                {
                    try
                    {
                        Vector3 landing = context.Projectile.ExactPosition.Yto0();
                        Vector3 centre = B.Cell.ToVector3Shifted() + offsetB;
                        float ox = landing.x - centre.x;
                        float oz = landing.z - centre.z;
                        if (ox * ox + oz * oz <= 0.25f)
                        {
                            tag.LandingOffset = new Vector2(ox, oz);
                        }
                    }
                    catch
                    {
                        tag.LandingOffset = Vector2.zero;
                    }
                }
            }

            AddTag(__result, tag);
        }

        // Three-argument overload: Chapter 2's Projectile_AnticraftBeam calls it
        // from SpawnWorldProjectile to create the sustained target-map beam
        // (edge spawn cell -> strike target cell) while its projectile is still
        // on the firing map. The beam ends on the strike's own target cell, so
        // the "natural landing" offset stays zero.
        private static void MakeInteractionOverlay3Postfix(
            MoteDualAttached __result,
            ThingDef moteDef)
        {
            if (__result == null || !VgeBeamBridge.TryMatch(moteDef, out _, out _))
            {
                return;
            }

            LaunchContext? context = currentLaunch;
            if (context == null)
            {
                return;
            }

            AddTag(__result, new MoteTag
            {
                Inbound = context.Inbound || IsOtherMapMote(__result, context.Projectile),
            });
        }

        private static bool IsOtherMapMote(MoteDualAttached mote, Projectile? projectile)
        {
            if (projectile == null)
            {
                return false;
            }

            Map? moteMap = mote.Map;
            Map? projectileMap = projectile.Map;
            return moteMap != null && projectileMap != null && moteMap != projectileMap;
        }

        private static void AddTag(MoteDualAttached mote, MoteTag tag)
        {
            try
            {
                MoteTags.Add(mote, tag);
            }
            catch (ArgumentException)
            {
                // Already tagged; keep the first tag (the spawn-time context).
            }
        }
    }
}
