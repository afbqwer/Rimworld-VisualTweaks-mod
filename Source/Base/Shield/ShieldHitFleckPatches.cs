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
    /// The two flecks a shield throws when it eats a hit — dust puffs and an
    /// <c>ExplosionFlash</c> — are the last piece of the stock presentation left on a
    /// shield this mod has already redrawn. The surface, the hit reaction and the break
    /// all belong to the shader now; only these two still belong to the old bubble.
    ///
    /// They are removed by different tools on purpose, and the split is about frequency:
    ///
    ///   * dust goes through a scope flag read by a prefix on
    ///     <c>FleckMaker.ThrowDustPuff</c>. That method exists only to make dust, and
    ///     its callers are occasional events — a shield hit, a collapse, a falling
    ///     pawn. A prefix there costs nothing that is not already dust.
    ///   * the flash does not get the same treatment. <c>FleckMaker.Static</c> is the
    ///     general entry point for almost every fleck in the game, called per muzzle
    ///     flash, impact, spark and puff; a prefix there would be paid by every fleck
    ///     in every raid for a test that only matters on a handful of shield call
    ///     sites. So the call itself is redirected, inside the four shield methods
    ///     that spawn it, and <see cref="Static"/> decides.
    ///
    /// The redirection is a <c>call</c> swapped for a <c>call</c> plus one
    /// <c>ldarg.0</c>; no argument push is ever removed, so an unexpected method body
    /// can cost the match but never the stack. A method that does not match comes back
    /// untouched and keeps its stock flash.
    /// </summary>
    internal static class ShieldHitFleckPatches
    {
        private static readonly MethodInfo? StaticTarget = AccessTools.Method(
            typeof(FleckMaker),
            nameof(FleckMaker.Static),
            new[] { typeof(Vector3), typeof(Map), typeof(FleckDef), typeof(float) });

        private static readonly MethodInfo? StaticGate = AccessTools.Method(
            typeof(ShieldHitFleckPatches),
            nameof(Static),
            new[]
            {
                typeof(Vector3),
                typeof(Map),
                typeof(FleckDef),
                typeof(float),
                typeof(object),
            });

        /// <summary>
        /// Replaces the redirected <c>FleckMaker.Static</c> call. The holder is the last
        /// parameter so the inserted <c>ldarg.0</c> lands on top of the four arguments
        /// the original call already pushed: the stack is then
        /// <c>loc, map, def, scale, holder</c>, which is exactly this signature's order.
        /// No other argument has to be found or reordered.
        /// </summary>
        private static void Static(
            Vector3 loc,
            Map map,
            FleckDef def,
            float scale,
            object? holder)
        {
            bool suppress = false;

            try
            {
                suppress = def != null
                    && def == FleckDefOf.ExplosionFlash
                    && ShouldSuppress(holder);
            }
            catch (Exception ex)
            {
                // A failing test must never cost the fleck: the shield would then lose
                // its flash silently, which is the one outcome nobody could diagnose.
                suppress = false;
                Log.ErrorOnce(
                    "[Visual Tweaks] Shield hit flash test failed; the flash is kept: "
                        + ex,
                    typeof(ShieldHitFleckPatches).GetHashCode() ^ 0x3C1);
            }

            if (!suppress)
            {
                FleckMaker.Static(loc, map, def, scale);
            }
        }

        /// <summary>
        /// Whether this hit's flash belongs to a shield the player asked to keep plain.
        /// Each family answers with the same pair its draw path uses — the family
        /// switch plus that shield's own opt-out — so turning one archoplate back to
        /// stock also gives it its flash back.
        ///
        /// The switch is per family, not global, because the two families read
        /// differently: a belt or a suit is a personal shield, while a projection dome
        /// is not, and a player may well want one without the other.
        /// </summary>
        private static bool ShouldSuppress(object? holder)
        {
            if (holder is CompShield belt)
            {
                return VisualTweaksSettings.personalShieldDisableHitFlash
                    && ShieldDomeBridge.ShouldReplace(belt);
            }

            if (holder is HediffComp hediff)
            {
                return VisualTweaksSettings.personalShieldDisableHitFlash
                    && VefHediffShieldCompat.ShouldReplace(hediff);
            }

            if (holder is ThingComp comp)
            {
                if (VisualTweaksSettings.personalShieldDisableHitFlash
                    && (VefShieldBubbleCompat.ShouldReplace(comp)
                        || VefRepulsorShieldCompat.ShouldReplaceWorn(comp)))
                {
                    return true;
                }

                return VisualTweaksSettings.repulsorDisableHitFlash
                    && VefRepulsorShieldCompat.ShouldReplaceDome(comp);
            }

            return false;
        }

        /// <summary>
        /// Installs the redirect on one shield method. <paramref name="label"/> names
        /// the site in the log, so a framework update that moves the call can be
        /// identified from a player's log instead of by guesswork.
        /// </summary>
        internal static void PatchFlash(Harmony harmony, MethodInfo? target, string label)
        {
            MethodInfo? transpiler = AccessTools.Method(
                typeof(ShieldHitFleckPatches),
                nameof(FlashTranspiler));

            if (target == null || transpiler == null || StaticTarget == null || StaticGate == null)
            {
                Log.Warning("[Visual Tweaks] Cannot redirect the hit flash on " + label
                    + "; it keeps the stock fleck.");
                return;
            }

            try
            {
                harmony.Patch(target, transpiler: new HarmonyMethod(transpiler));
                VisualTweaksLog.Info("Patched " + label + " (hit flash).");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Failed to redirect the hit flash on "
                    + label + ": " + ex);
            }
        }

        /// <summary>
        /// Whether this instruction is the <c>FleckMaker.Static(loc, map, def, scale)</c>
        /// call. The operand is compared by identity first and by token second, because
        /// Harmony can resolve the same call to a fresh <see cref="MethodInfo"/> instance
        /// for a shared or generic declaring type.
        /// </summary>
        private static bool IsTargetCall(CodeInstruction instruction)
        {
            if (instruction.opcode != OpCodes.Call
                || instruction.operand is not MethodInfo called
                || StaticTarget == null)
            {
                return false;
            }

            return called == StaticTarget
                || (called.MetadataToken == StaticTarget.MetadataToken
                    && called.Module == StaticTarget.Module);
        }

        private static IEnumerable<CodeInstruction> FlashTranspiler(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            if (StaticTarget == null || StaticGate == null)
            {
                return instructions;
            }

            // Harmony hands over a list in every version this mod targets; the copy is
            // for the day it hands over something lazily enumerated instead, where
            // matching would otherwise read the body once and get nothing.
            List<CodeInstruction> list = instructions as List<CodeInstruction>
                ?? new List<CodeInstruction>(instructions);

            int sites = 0;

            // A plain walk rather than a CodeMatcher: the rewrite moves the cursor by
            // hand, and a matcher's position bookkeeping is exactly the part that would
            // be worth not trusting here. The match is one opcode plus one operand, and
            // this runs once per method at startup.
            for (int at = 0; at < list.Count; at++)
            {
                CodeInstruction call = list[at];
                if (!IsTargetCall(call))
                {
                    continue;
                }

                // The holder goes on top of the arguments already pushed; the call is
                // then retargeted. Labels and exception blocks move with the call, so a
                // branch that landed on it still lands on it.
                CodeInstruction gate = new CodeInstruction(OpCodes.Call, StaticGate);
                gate.labels.AddRange(call.labels);
                gate.blocks.AddRange(call.blocks);

                list[at] = new CodeInstruction(OpCodes.Ldarg_0);
                list.Insert(at + 1, gate);

                // Skip the two instructions just written: the gate is not a target.
                at++;
                sites++;
            }

            if (sites == 0)
            {
                Log.Warning("[Visual Tweaks] " + __originalMethod.DeclaringType?.Name + "."
                    + __originalMethod.Name + " no longer calls FleckMaker.Static(...);"
                    + " its hit flash keeps the stock fleck.");
            }

            return list;
        }
    }
}