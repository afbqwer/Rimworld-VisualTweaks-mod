using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Randomizes the visual endpoint of a Beam Repeater shot that missed.
    ///
    /// The problem: Beam.Launch draws its mote with
    ///   MakeInteractionOverlay(beamMoteDef, launcher, usedTarget.ToTargetInfo(Map), offsetA, Vector3.zero)
    /// and MoteAttachLink resolves a cell target's draw position as
    ///   cell.ToVector3Shifted() + offset
    /// so the zero offsetB pins every beam end to the exact centre of the target cell.
    ///
    /// The fix: Projectile.Launch already computed the projectile's real landing point as
    ///   destination = usedTarget.Cell.ToVector3Shifted() + Gen.RandomHorizontalVector(0.3f)
    /// but Beam's visual never used it. We transpile the single get_zero() call into a
    /// helper that returns destination - cellCentre for cell targets, so the beam ends
    /// exactly where the projectile landed - the same behaviour as an ordinary Bullet.
    /// No new Rand call is made, so the save's RNG stream is untouched.
    ///
    /// Thing targets (direct hits, cover misses) keep offsetB = zero: those beams still
    /// terminate on the pawn or object itself, which already looks correct.
    /// </summary>
    internal static class BeamLandingPatches
    {
        private const string MakeOverlayName = "MakeInteractionOverlay";
        private const string ZeroGetterName = "get_zero";

        private static bool patched;

        internal static void Apply(Harmony harmony)
        {
            if (patched)
            {
                return;
            }

            // Beam inherits several Launch overloads (the 4-arg convenience form and
            // the full 8-arg form). A plain name lookup is ambiguous, so select the
            // full overload by the two stable parameter types: LocalTargetInfo at
            // index 2 and ProjectileHitFlags at index 4. Vector3 is deliberately not
            // compared - UnityStubs vs the game's UnityEngine assembly type identity
            // can differ, while these two types always come from Assembly-CSharp.
            MethodInfo? launch = FindFullLaunch();
            MethodInfo? transpiler = AccessTools.Method(
                typeof(BeamLandingPatches), nameof(RandomizeLandingPoint));

            if (launch == null || transpiler == null)
            {
                Log.Warning("[Visual Tweaks] Cannot patch Beam.Launch for randomized landing"
                    + " (method or transpiler not found); beams keep vanilla cell-centre ends.");
                return;
            }

            try
            {
                harmony.Patch(launch, transpiler: new HarmonyMethod(transpiler));
                patched = true;
                VisualTweaksLog.Info("patched Beam.Launch for randomized missed-shot landing.");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Failed to patch Beam.Launch for randomized landing: " + ex);
            }
        }

        /// <summary>
        /// Picks the 8-parameter Launch overload without a name-only lookup, which
        /// throws AmbiguousMatchException because the base class declares a shorter
        /// convenience overload. Matching on argument count plus two Assembly-CSharp
        /// types makes the choice stable and avoids any UnityEngine type identity.
        /// </summary>
        private static MethodInfo? FindFullLaunch()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            foreach (MethodInfo m in typeof(Beam).GetMethods(flags))
            {
                if (m.Name != "Launch" || m.DeclaringType != typeof(Beam))
                {
                    continue;
                }

                ParameterInfo[] p = m.GetParameters();
                if (p.Length != 8
                    || p[2].ParameterType != typeof(LocalTargetInfo)
                    || p[4].ParameterType != typeof(ProjectileHitFlags))
                {
                    continue;
                }

                return m;
            }

            return null;
        }

        /// <summary>
        /// Replaces only the offsetB argument of the five-argument MakeInteractionOverlay
        /// call in Beam.Launch. Instructions are matched by declaring type, method name
        /// and parameter count rather than MethodInfo identity, because Harmony may hand
        /// back a different instance for the same call. If the sequence is not found the
        /// method is returned untouched, so a game update changing the IL fails safe.
        /// </summary>
        private static IEnumerable<CodeInstruction> RandomizeLandingPoint(
            IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> codes = new List<CodeInstruction>(instructions);

            try
            {
                int overlay = -1;
                for (int i = 0; i < codes.Count; i++)
                {
                    CodeInstruction c = codes[i];
                    if (c.opcode == OpCodes.Call
                        && c.operand is MethodInfo m
                        && m.Name == MakeOverlayName
                        && m.GetParameters().Length == 5)
                    {
                        overlay = i;
                        break;
                    }
                }

                if (overlay < 0)
                {
                    Log.Warning("[Visual Tweaks] Beam.Launch: MakeInteractionOverlay(5) not found;"
                        + " beam landing left vanilla.");
                    return codes;
                }

                // offsetB is the last argument, so its get_zero() call is the nearest
                // non-Nop instruction before the overlay call. Skip Nops defensively.
                int zero = overlay - 1;
                while (zero >= 0 && codes[zero].opcode == OpCodes.Nop)
                {
                    zero--;
                }

                // Do not compare DeclaringType: the editor compiles against UnityStubs
                // while the game loads the real UnityEngine assembly, so type identity
                // can differ. Beam.Launch has a single get_zero() and it is exactly this
                // offsetB argument, so name + position is unambiguous here.
                if (zero < 0
                    || codes[zero].opcode != OpCodes.Call
                    || !(codes[zero].operand is MethodInfo getter)
                    || getter.Name != ZeroGetterName)
                {
                    Log.Warning("[Visual Tweaks] Beam.Launch: offsetB zero source not recognised;"
                        + " beam landing left vanilla.");
                    return codes;
                }

                MethodInfo? helper = AccessTools.Method(
                    typeof(BeamLandingPatches), nameof(BeamEndOffset));
                if (helper == null)
                {
                    Log.Warning("[Visual Tweaks] Beam.Launch: landing helper not found;"
                        + " beam landing left vanilla.");
                    return codes;
                }

                // Stack before: [.., offsetA]. Original: call get_zero -> [.., offsetA, zero].
                // Replacement: ldarg.0 (this Beam); call helper -> [.., offsetA, offsetB].
                // Net effect is one Vector3, identical to the original call.
                // Build the result in a copy so a failure below returns the
                // original instruction list untouched.
                List<CodeInstruction> patched = new List<CodeInstruction>(codes);
                patched[zero] = new CodeInstruction(OpCodes.Ldarg_0);
                patched.Insert(zero + 1, new CodeInstruction(OpCodes.Call, helper));

                return patched;
            }
            catch (Exception ex)
            {
                Log.Warning("[Visual Tweaks] Beam.Launch transpiler failed;"
                    + " beam landing left vanilla: " + ex);
                return codes;
            }
        }

        /// <summary>
        /// Offset applied to link2's TargetInfo (the used target cell). For a cell target
        /// MoteAttachLink uses cell.ToVector3Shifted() + offset, so returning
        /// landing - cellCentre puts the beam end exactly on the projectile's real impact.
        /// </summary>
        private static Vector3 BeamEndOffset(Beam beam)
        {
            // The switch is read every shot so toggling it in settings takes effect
            // immediately and the patch never has to be re-applied.
            if (!VisualTweaksSettings.beamRandomLanding)
            {
                return Vector3.zero;
            }

            try
            {
                // Hits and cover misses pass a Thing; keep the vanilla endpoint on it.
                if (beam == null || beam.usedTarget.HasThing || !beam.usedTarget.IsValid)
                {
                    return Vector3.zero;
                }

                // ExactPosition is destination + up * Altitude (Beam override); Yto0
                // drops the altitude and leaves the projectile's horizontal landing.
                Vector3 landing = beam.ExactPosition.Yto0();
                Vector3 cellCentre = beam.usedTarget.Cell.ToVector3Shifted();
                Vector3 offset = landing - cellCentre;
                offset.y = 0f;

                // destination is cellCentre + RandomHorizontalVector(0.3), so a larger
                // offset means unexpected game data: fall back instead of flinging the
                // beam end across the map.
                if (offset.x * offset.x + offset.z * offset.z > 0.25f)
                {
                    return Vector3.zero;
                }

                return offset;
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(
                    "[Visual Tweaks] Beam landing offset failed; using vanilla: " + ex,
                    typeof(BeamLandingPatches).GetHashCode() ^ 0x6E1);
                return Vector3.zero;
            }
        }
    }
}
