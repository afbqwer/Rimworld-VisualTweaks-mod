using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Brings VEF's pawn shield bubbles into the personal-shield replacement.
    ///
    /// <c>VEF.Apparels.CompShieldBubble</c> is a third shield implementation,
    /// separate from both vanilla's <see cref="CompShield"/> and VEF's
    /// <c>CompShieldField</c>. It is used by apparel (VFE Pirates warcaskets, for
    /// example) and by creatures whose shield is built in, and it draws a single
    /// pawn-centred billboard (<c>Other/ShieldBubble</c>) from its own
    /// <c>PostDraw</c>/<c>CompDrawWornExtras</c>. None of the existing patches can
    /// see that comp, so without this file those shields keep their stock bubble.
    ///
    /// Everything is bound by reflection: VEF is not a compile reference of this
    /// assembly and a missing VEF must cost nothing. When the type is absent the
    /// class does nothing.
    ///
    /// What the framework's draw does, and what therefore has to be carried over:
    ///
    ///   * it only shows an Active bubble with charge left, and then only when one
    ///     of the def's <c>show*</c> situations applies (drafted, hostile, neutral
    ///     in combat, or always);
    ///   * the drawn diameter is <c>Lerp(minShieldSize, maxShieldSize, Energy)</c>,
    ///     using the raw absolute energy exactly as VEF does;
    ///   * the tint comes from the def's <c>shieldColor</c>, and the texture may be
    ///     overridden by <c>shieldTexPath</c>.
    ///
    /// The texture override is the one case deliberately left alone: a mod that
    /// replaces the stock bubble art made an art choice, and painting the shader
    /// dome over it would erase that. Only the stock texture (or none) is replaced.
    ///
    /// The comp's own damage effects (sound, flash, dust, RESET bolt) are untouched.
    /// </summary>
    internal static class VefShieldBubbleCompat
    {
        private const string CompTypeName = "VEF.Apparels.CompShieldBubble";
        private const string PropsTypeName = "VEF.Apparels.CompProperties_ShieldBubble";

        /// <summary>VEF's own fallback when <c>shieldTexPath</c> is empty.</summary>
        private const string StockBubbleTexPath = "Other/ShieldBubble";

        private static Type? compType;
        private static PropertyInfo? shieldState;
        private static PropertyInfo? energy;
        private static PropertyInfo? energyMax;
        private static PropertyInfo? pawnProperty;
        private static MethodInfo? inCombat;
        private static FieldInfo? shieldColor;
        private static FieldInfo? minShieldSize;
        private static FieldInfo? maxShieldSize;
        private static FieldInfo? shieldTexPath;
        private static FieldInfo? showAlways;
        private static FieldInfo? showWhenDrafted;
        private static FieldInfo? showOnHostiles;
        private static FieldInfo? showOnNeutralInCombat;

        // The same members as compiled readers. These are what every visible bubble
        // goes through per frame; the FieldInfo/PropertyInfo above are kept only for
        // binding and type checking. See <see cref="VefMemberAccess"/>.
        private static Func<object, ShieldState>? shieldStateOf;
        private static Func<object, float>? energyOf;
        private static Func<object, float>? energyMaxOf;
        private static Func<object, Pawn>? pawnOf;
        private static Func<object, Color>? shieldColorOf;
        private static Func<object, float>? minShieldSizeOf;
        private static Func<object, float>? maxShieldSizeOf;
        private static Func<object, string>? shieldTexPathOf;
        private static Func<object, bool>? showAlwaysOf;
        private static Func<object, bool>? showWhenDraftedOf;
        private static Func<object, bool>? showOnHostilesOf;
        private static Func<object, bool>? showOnNeutralInCombatOf;

        private static bool fatal;
        private static bool signalsBroken;
        private static bool inCombatBroken;
        private static bool capacityBroken;
        private static bool patched;

        // Reused across frames: MethodInfo.Invoke needs an object[] for the single
        // Pawn argument, and this runs on the main thread only.
        private static readonly object[] InCombatArgs = new object[1];

        /// <summary>
        /// True when VEF is loaded, the shield-bubble members were bound and at least
        /// one draw entry point is patched. The settings window and the hex prewarm
        /// both read this.
        /// </summary>
        internal static bool Available => patched;

        /// <summary>True when this comp is VEF's personal shield bubble.</summary>
        internal static bool IsBubble(ThingComp? comp) =>
            comp != null && compType != null && compType.IsInstanceOfType(comp);

        /// <summary>
        /// True when this comp carries a shield, as opposed to merely being an
        /// instance of the bubble class.
        ///
        /// The distinction exists because VEF's <c>CompAbilities</c> derives from
        /// <c>CompShieldBubble</c> to reuse its charge and break machinery for
        /// ability-granted barriers, and keeps its capacity at zero whenever no
        /// barrier is running. A plain type check therefore reports a shield on
        /// every pawn that has learned an ability -- which is what made the
        /// per-shield style gizmo sit on pawns with no shield at all, and what put
        /// a bogus "personal shield" row in the style window's type list.
        ///
        /// Capacity is what separates the two: a real bubble's capacity comes from
        /// its def or the host's stats and is never zero, while the ability carrier
        /// only raises its own for as long as its barrier lasts. When VEF's capacity
        /// member cannot be bound the type check stands alone, so a framework update
        /// can never silently remove the gizmo from a real bubble.
        /// </summary>
        internal static bool IsShieldBubble(ThingComp? comp) =>
            IsBubble(comp) && HasCapacity(comp!);

        private static bool HasCapacity(ThingComp comp)
        {
            Func<object, float>? readCapacity = energyMaxOf;
            if (readCapacity == null || capacityBroken)
            {
                return true;
            }

            // Same rule as the neutral-in-combat arm below: a failing read must not
            // hide a real shield, so the capacity test goes dark rather than the
            // family.
            try
            {
                return readCapacity(comp) > 0f;
            }
            catch (Exception ex)
            {
                capacityBroken = true;
                Log.ErrorOnce(
                    "[Visual Tweaks] VEF bubble capacity read failed; the shield check"
                        + " falls back to the comp type: " + ex,
                    typeof(VefShieldBubbleCompat).GetHashCode() ^ 0x5A3);
                return true;
            }
        }

        /// <summary>
        /// Per-shield opt-out. The host is resolved exactly as the renderer resolves
        /// it — a worn bubble belongs to its wearer, a built-in one to the thing that
        /// carries the comp — so the record the style window wrote is the one read
        /// here. A comp whose host cannot be named keeps the family switch's answer.
        /// </summary>
        private static bool AllowReplacement(ThingComp? comp)
        {
            if (comp?.parent == null)
            {
                return false;
            }

            Thing host = comp.parent;
            if (host is Apparel && pawnOf != null)
            {
                Pawn? pawn = pawnOf(comp);
                if (pawn != null)
                {
                    host = pawn;
                }
            }

            return ShieldStyle.ReplacementAllowed(
                ShieldHexTarget.Personal,
                host,
                comp.parent.def);
        }

        /// <summary>
        /// Whether this comp's bubble is one this mod is drawing right now. The hit
        /// flecks and the flash gate both ask this, so hiding a fleck always agrees
        /// with whether the surface above it is ours.
        /// </summary>
        internal static bool ShouldReplace(ThingComp? comp) =>
            !fatal
            && patched
            && IsShieldBubble(comp)
            && ShieldDomeBridge.VefBubbleActive
            && AllowReplacement(comp);

        internal static void Apply(Harmony harmony)
        {
            try
            {
                compType = AccessTools.TypeByName(CompTypeName);
                if (compType == null)
                {
                    // VEF absent is the normal case, not a warning.
                    return;
                }

                if (!BindMembers())
                {
                    compType = null;
                    return;
                }

                PatchDrawEntry(
                    harmony,
                    "PostDraw",
                    nameof(PostDrawPrefix),
                    "built-in shield bubble");
                PatchDrawEntry(
                    harmony,
                    "CompDrawWornExtras",
                    nameof(CompDrawWornExtrasPrefix),
                    "worn shield bubble");
                PatchAbsorbDamage(harmony);
                PatchAbsorbedDamageFlecks(harmony);
            }
            catch (Exception ex)
            {
                // A framework with an unexpected shape must not abort the rest of
                // the mod's startup; this family simply keeps the stock drawing.
                compType = null;
                patched = false;
                Log.Error("[Visual Tweaks] Bubble shield compat setup failed; stock"
                    + " drawing kept: " + ex);
            }
        }

        /// <summary>
        /// Binds the state the draw needs. If any member is missing the whole file
        /// backs off, because a dome with a guessed size, visibility or colour is
        /// worse than the stock billboard.
        ///
        /// Every member is also compiled into a box-free reader here. The plain
        /// <c>GetValue</c> reads used to run per frame and allocate one object per
        /// read; the compiled readers are the same values without that cost. If any
        /// of them cannot be compiled the file backs off like a missing member.
        /// </summary>
        private static bool BindMembers()
        {
            Type? type = compType;
            Type? propsType = AccessTools.TypeByName(PropsTypeName);
            if (type == null || propsType == null)
            {
                Log.Warning("[Visual Tweaks] VEF shield bubble types not found;"
                    + " bubble shields keep the stock drawing.");
                return false;
            }

            shieldState = AccessTools.Property(type, "ShieldState");
            energy = AccessTools.Property(type, "Energy");
            energyMax = AccessTools.Property(type, "EnergyMax");
            pawnProperty = AccessTools.Property(type, "Pawn");
            inCombat = AccessTools.Method(type, "InCombat", new[] { typeof(Pawn) });
            shieldColor = AccessTools.Field(propsType, "shieldColor");
            minShieldSize = AccessTools.Field(propsType, "minShieldSize");
            maxShieldSize = AccessTools.Field(propsType, "maxShieldSize");
            shieldTexPath = AccessTools.Field(propsType, "shieldTexPath");
            showAlways = AccessTools.Field(propsType, "showAlways");
            showWhenDrafted = AccessTools.Field(propsType, "showWhenDrafted");
            showOnHostiles = AccessTools.Field(propsType, "showOnHostiles");
            showOnNeutralInCombat =
                AccessTools.Field(propsType, "showOnNeutralInCombat");

            bool complete = shieldState != null
                && energy != null
                && pawnProperty != null
                && inCombat != null
                && shieldColor != null
                && minShieldSize != null
                && maxShieldSize != null
                && shieldTexPath != null
                && showAlways != null
                && showWhenDrafted != null
                && showOnHostiles != null
                && showOnNeutralInCombat != null;

            if (!complete)
            {
                Log.Warning("[Visual Tweaks] VEF CompShieldBubble is missing members"
                    + " this mod draws with; bubble shields keep the stock drawing.");
                return false;
            }

            if (shieldState!.PropertyType != typeof(ShieldState)
                || energy!.PropertyType != typeof(float)
                || pawnProperty!.PropertyType != typeof(Pawn)
                || shieldColor!.FieldType != typeof(Color)
                || minShieldSize!.FieldType != typeof(float)
                || maxShieldSize!.FieldType != typeof(float)
                || shieldTexPath!.FieldType != typeof(string)
                || showAlways!.FieldType != typeof(bool)
                || showWhenDrafted!.FieldType != typeof(bool)
                || showOnHostiles!.FieldType != typeof(bool)
                || showOnNeutralInCombat!.FieldType != typeof(bool)
                || inCombat!.ReturnType != typeof(bool))
            {
                Log.Warning("[Visual Tweaks] VEF CompShieldBubble members have"
                    + " unexpected types; bubble shields keep the stock drawing.");
                return false;
            }

            shieldStateOf = VefMemberAccess.CompileProperty<ShieldState>(shieldState);
            energyOf = VefMemberAccess.CompileProperty<float>(energy);
            pawnOf = VefMemberAccess.CompileProperty<Pawn>(pawnProperty);
            shieldColorOf = VefMemberAccess.CompileField<Color>(shieldColor);
            minShieldSizeOf = VefMemberAccess.CompileField<float>(minShieldSize);
            maxShieldSizeOf = VefMemberAccess.CompileField<float>(maxShieldSize);
            shieldTexPathOf = VefMemberAccess.CompileField<string>(shieldTexPath);
            showAlwaysOf = VefMemberAccess.CompileField<bool>(showAlways);
            showWhenDraftedOf = VefMemberAccess.CompileField<bool>(showWhenDrafted);
            showOnHostilesOf = VefMemberAccess.CompileField<bool>(showOnHostiles);
            showOnNeutralInCombatOf =
                VefMemberAccess.CompileField<bool>(showOnNeutralInCombat);

            if (shieldStateOf == null
                || energyOf == null
                || pawnOf == null
                || shieldColorOf == null
                || minShieldSizeOf == null
                || maxShieldSizeOf == null
                || shieldTexPathOf == null
                || showAlwaysOf == null
                || showWhenDraftedOf == null
                || showOnHostilesOf == null
                || showOnNeutralInCombatOf == null)
            {
                Log.Warning("[Visual Tweaks] VEF CompShieldBubble members could not be"
                    + " compiled; bubble shields keep the stock drawing.");
                return false;
            }

            // Capacity is optional on purpose: it only sharpens the "is this comp a
            // shield" answer used by the gizmo and the type list, and losing it must
            // not cost the whole family its replacement drawing. It is not silent
            // either -- without it the shield check is back to a plain type test, so
            // the gizmo returns to VEF's ability carrier and nothing else would
            // explain why.
            if (energyMax != null && energyMax.PropertyType == typeof(float))
            {
                energyMaxOf = VefMemberAccess.CompileProperty<float>(energyMax);
            }

            if (energyMaxOf == null)
            {
                Log.Warning("[Visual Tweaks] VEF CompShieldBubble.EnergyMax is not"
                    + " readable; the per-shield gizmo falls back to a type check and"
                    + " will also appear on pawns that only carry VEF abilities.");
            }

            return true;
        }

        private static void PatchDrawEntry(
            Harmony harmony,
            string targetName,
            string prefixName,
            string label)
        {
            Type? type = compType;
            if (type == null)
            {
                return;
            }

            MethodInfo? target = AccessTools.Method(type, targetName);
            MethodInfo? prefix = AccessTools.Method(
                typeof(VefShieldBubbleCompat),
                prefixName);

            if (target == null || prefix == null)
            {
                Log.Warning("[Visual Tweaks] Cannot patch VEF CompShieldBubble."
                    + targetName + "; " + label + " keeps the stock drawing.");
                return;
            }

            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                patched = true;
                VisualTweaksLog.Info("Patched VEF CompShieldBubble." + targetName
                    + " (" + label + ").");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Failed to patch CompShieldBubble."
                    + targetName + ": " + ex);
            }
        }

        /// <summary>
        /// <c>AbsorbingDamage</c> is the public method every absorb path ends in. Its
        /// postfix uses the return value to tell an absorbed hit from a deflected one,
        /// and the state to tell a break from a surviving hit. EMP is the case that
        /// needs both: it returns false (the damage is not absorbed) yet empties the
        /// bubble and moves it to Resetting.
        /// </summary>
        private static void PatchAbsorbDamage(Harmony harmony)
        {
            Type? type = compType;
            if (type == null)
            {
                return;
            }

            MethodInfo? target = AccessTools.Method(
                type,
                "AbsorbingDamage",
                new[] { typeof(DamageInfo), typeof(bool).MakeByRefType() });
            MethodInfo? prefix = AccessTools.Method(
                typeof(VefShieldBubbleCompat),
                nameof(AbsorbingDamagePrefix));
            MethodInfo? postfix = AccessTools.Method(
                typeof(VefShieldBubbleCompat),
                nameof(AbsorbingDamagePostfix));

            if (target == null || prefix == null || postfix == null)
            {
                Log.Warning("[Visual Tweaks] Cannot patch VEF CompShieldBubble."
                    + "AbsorbingDamage; bubble hits and breaks will not animate.");
                return;
            }

            try
            {
                harmony.Patch(
                    target,
                    prefix: new HarmonyMethod(prefix),
                    postfix: new HarmonyMethod(postfix));
                VisualTweaksLog.Info("Patched VEF CompShieldBubble.AbsorbingDamage"
                    + " (bubble hit and break signals).");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Failed to patch bubble AbsorbingDamage: "
                    + ex);
            }
        }

        /// <summary>
        /// The stock bubble's hit dust and flash live in the private
        /// <c>AbsorbedDamage</c>, the same shape vanilla's belt uses: only an absorbed,
        /// non-breaking hit reaches it, so scoping on it leaves the break burst and
        /// every other fleck in the game alone.
        ///
        /// The dust is a prefix and a finalizer around the call, read by the shared
        /// <c>ThrowDustPuff</c> gate. The flash is not a prefix — it is redirected at
        /// the call site inside this method, because <c>FleckMaker.Static</c> is the
        /// game's general fleck entry point and must not carry a prefix.
        /// </summary>
        private static void PatchAbsorbedDamageFlecks(Harmony harmony)
        {
            Type? type = compType;
            if (type == null)
            {
                return;
            }

            MethodInfo? target = AccessTools.Method(
                type,
                "AbsorbedDamage",
                new[] { typeof(DamageInfo) });
            MethodInfo? prefix = AccessTools.Method(
                typeof(VefShieldBubbleCompat),
                nameof(AbsorbedDamageDustPrefix));
            MethodInfo? finalizer = AccessTools.Method(
                typeof(VefShieldBubbleCompat),
                nameof(AbsorbedDamageDustFinalizer));

            if (target == null || prefix == null || finalizer == null)
            {
                Log.Warning("[Visual Tweaks] Cannot patch VEF CompShieldBubble."
                    + "AbsorbedDamage; its hit dust cannot be switched off.");
            }
            else
            {
                try
                {
                    harmony.Patch(
                        target,
                        prefix: new HarmonyMethod(prefix),
                        finalizer: new HarmonyMethod(finalizer));
                    VisualTweaksLog.Info("Patched VEF CompShieldBubble.AbsorbedDamage"
                        + " (hit dust).");
                }
                catch (Exception ex)
                {
                    Log.Error("[Visual Tweaks] Failed to patch bubble AbsorbedDamage: "
                        + ex);
                }
            }

            ShieldHitFleckPatches.PatchFlash(
                harmony,
                target,
                "VEF CompShieldBubble.AbsorbedDamage");
        }

        private static void AbsorbedDamageDustPrefix(
            ThingComp __instance,
            out bool __state)
        {
            __state = VisualTweaksSettings.personalShieldDisableHitDust
                && ShouldReplace(__instance);

            if (__state)
            {
                PersonalShieldPatches.BeginAbsorbedDustScope();
            }
        }

        private static Exception? AbsorbedDamageDustFinalizer(
            Exception? __exception,
            bool __state)
        {
            if (__state)
            {
                PersonalShieldPatches.EndAbsorbedDustScope();
            }

            return __exception;
        }

        private struct DamageSnapshot
        {
            public bool WasActive;
            public float EnergyBefore;
            public float Angle;

            /// <summary>What the blocked hit was going to deal; feeds the ripple.</summary>
            public float Amount;

            /// <summary>
            /// True for a shot rather than a melee swing. A bubble can block both, but
            /// the ripple reads as "a projectile stopped", the same event the projector
            /// domes report, so a blade on the barrier does not get one.
            /// </summary>
            public bool Shot;
        }

        /// <summary>
        /// Captured before the original runs: the state, the charge and the bearing.
        /// After it, a state that fell out of Active is a break, and a smaller charge
        /// with the state unchanged is an absorb.
        /// </summary>
        private static void AbsorbingDamagePrefix(
            ThingComp __instance,
            DamageInfo dinfo,
            out DamageSnapshot __state)
        {
            __state = default;
            if (__instance == null
                || fatal
                || signalsBroken
                || !ShieldDomeBridge.VefBubbleActive
                || !AllowReplacement(__instance))
            {
                return;
            }

            try
            {
                if (ReadState(__instance) != ShieldState.Active)
                {
                    return;
                }

                __state.WasActive = true;
                __state.EnergyBefore = energyOf!(__instance);
                __state.Angle = dinfo.Angle;
                __state.Amount = dinfo.Amount;
                __state.Shot = dinfo.Def != null
                    && (dinfo.Def.isRanged || dinfo.Def.isExplosive);
            }
            catch (Exception ex)
            {
                signalsBroken = true;
                Log.ErrorOnce(
                    "[Visual Tweaks] Bubble hit snapshot failed; hit and break"
                        + " effects disabled for this session: " + ex,
                    typeof(VefShieldBubbleCompat).GetHashCode());
            }
        }

        private static void AbsorbingDamagePostfix(
            ThingComp __instance,
            DamageSnapshot __state,
            bool __result)
        {
            if (!__state.WasActive
                || __instance == null
                || fatal
                || signalsBroken
                || !ShieldDomeBridge.VefBubbleActive
                || !AllowReplacement(__instance))
            {
                return;
            }

            try
            {
                if (ReadState(__instance) != ShieldState.Active)
                {
                    // The bubble burst. Start the tear from the side that was hit,
                    // unless the player chose the stock one-frame disappearance.
                    Pawn? pawn = pawnOf!(__instance);
                    Thing? host = pawn ?? __instance.parent;
                    if (host is Apparel apparel && apparel.Wearer != null)
                    {
                        host = apparel.Wearer;
                    }

                    if (ShieldStyle.For(
                            ShieldHexTarget.Personal,
                            host,
                            __instance.parent.def).Break
                        != ShieldBreakStyle.Vanilla)
                    {
                        PersonalShieldDissolveLog.Begin(
                            __instance,
                            __instance.parent,
                            __state.Angle);
                    }

                    return;
                }

                // Still standing: record the absorbed hit. The return value also
                // covers deflection (a melee hit on a ranged-only bubble returns
                // false), while the charge comparison keeps a deflected hit whose
                // energy happened to change from being drawn as a reaction.
                bool absorbed = __result
                    || energyOf!(__instance) < __state.EnergyBefore - 0.0001f;
                if (absorbed)
                {
                    PersonalShieldHitLog.Notify(__instance, __state.Angle);
                    NotifyBubbleRipple(__instance, __state);
                }
            }
            catch (Exception ex)
            {
                // One ErrorOnce rather than one per hit; the dome keeps drawing.
                signalsBroken = true;
                Log.ErrorOnce(
                    "[Visual Tweaks] Bubble hit bookkeeping failed; hit and break"
                        + " effects disabled for this session: " + ex,
                    typeof(VefShieldBubbleCompat).GetHashCode() ^ 0x2B9);
            }
        }

        /// <summary>
        /// Ring on the bubble's own surface, for players who want it. The radius is the
        /// one that was on screen a frame ago: VEF grows the bubble from
        /// <c>minShieldSize</c> to <c>maxShieldSize</c> with charge, so a fixed radius
        /// would float the ring off a nearly empty shield.
        /// </summary>
        private static void NotifyBubbleRipple(ThingComp comp, in DamageSnapshot state)
        {
            if (!state.Shot
                || !ShieldRippleLayer.Active
                || !VisualTweaksSettings.shieldRippleOnBigPersonal)
            {
                return;
            }

            try
            {
                Thing? host = pawnOf?.Invoke(comp);
                if (host is null && comp.parent is Apparel apparel)
                {
                    host = apparel.Wearer;
                }

                if (host is null)
                {
                    host = comp.parent;
                }

                object? propsObject = comp.props;
                if (host == null
                    || !host.Spawned
                    || propsObject == null
                    || !IsStockBubble(propsObject))
                {
                    return;
                }

                float radius = Mathf.Lerp(
                    minShieldSizeOf!(propsObject),
                    maxShieldSizeOf!(propsObject),
                    state.EnergyBefore) * 0.5f;
                if (radius <= 0.05f)
                {
                    return;
                }

                // Same convention the ripple uses everywhere: the hit point sits on the
                // surface the shot came in through, i.e. back along its flight.
                Vector3 center = host.DrawPos;
                Vector3 flight = Vector3Utility.HorizontalVectorFromAngle(state.Angle);
                Vector3 hitPos = new Vector3(
                    center.x - (flight.x * radius),
                    0f,
                    center.z - (flight.z * radius));

                // 3D ripple crest colour: the same tint the bubble draws with.
                Color rippleTint = shieldColorOf!(propsObject);
                rippleTint = ShieldStyle.For(ShieldHexTarget.Personal, host, comp.parent.def).Tint ?? rippleTint;

                host.Map?.GetComponent<OverlayMapComponent>()
                    ?.NotifyShieldHit(host, radius, hitPos, state.Amount, bubble: true, tint: rippleTint);
            }
            catch (Exception ex)
            {
                // Drawing already works without this, so a failure just loses ripples.
                Log.ErrorOnce(
                    "[Visual Tweaks] Bubble ripple failed and is disabled for this"
                        + " session: " + ex,
                    typeof(VefShieldBubbleCompat).GetHashCode() ^ 0x2BA);
            }
        }

        /// <summary>
        /// Priority.First for the same reason as the other replacements: Harmony stops
        /// at the first prefix returning false, so this must run before another
        /// replacement could skip the original and leave neither drawing.
        /// </summary>
        [HarmonyPriority(Priority.First)]
        private static bool PostDrawPrefix(ThingComp __instance)
        {
            return DrawFor(__instance, wornExtras: false);
        }

        [HarmonyPriority(Priority.First)]
        private static bool CompDrawWornExtrasPrefix(ThingComp __instance)
        {
            return DrawFor(__instance, wornExtras: true);
        }

        /// <summary>
        /// Mirrors VEF's own split: a built-in shield draws from <c>PostDraw</c>, an
        /// apparel shield from <c>CompDrawWornExtras</c>. Checking it here too means
        /// a comp that somehow reaches both paths cannot paint two domes in one frame.
        /// </summary>
        private static bool DrawFor(ThingComp comp, bool wornExtras)
        {
            // Returning true means "run VEF", which is the correct answer whenever
            // this replacement is unavailable or has nothing to draw.
            if (fatal
                || comp == null
                || !ShieldDomeBridge.VefBubbleActive
                || comp.parent == null
                || !AllowReplacement(comp))
            {
                return true;
            }

            bool apparel = comp.parent is Apparel;
            if (apparel != wornExtras)
            {
                return true;
            }

            try
            {
                Pawn? pawn = pawnOf!(comp);
                if (pawn == null
                    || !pawn.Spawned
                    || pawn.Dead
                    || pawn.Drawer == null)
                {
                    return true;
                }

                object? propsObject = comp.props;
                if (propsObject == null || !IsStockBubble(propsObject))
                {
                    return true;
                }

                // VEF's own gate: Active and charge left make the bubble "up"; one of
                // the def's show situations decides whether it is painted. Keeping
                // the two separate lets a dissolve end the moment the shield
                // recharges, even while the stock rule still hides it.
                float energyNow = energyOf!(comp);
                bool active = ReadState(comp) == ShieldState.Active
                    && energyNow > 0f;
                bool visible = active
                    && ShouldDisplay(comp, pawn, propsObject);

                float size = Mathf.Lerp(
                    minShieldSizeOf!(propsObject),
                    maxShieldSizeOf!(propsObject),
                    energyNow);

                Color color = shieldColorOf!(propsObject);

                if (PersonalShieldRenderer.Draw(
                        comp,
                        pawn,
                        size,
                        active,
                        visible,
                        color))
                {
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                // A throwing prefix would be retried every frame by every bubble.
                fatal = true;
                Log.Error("[Visual Tweaks] Bubble shield draw failed, stock drawing"
                    + " restored: " + ex);
                return true;
            }
        }

        /// <summary>
        /// VEF's visibility rule, reproduced because it lives in the draw method
        /// itself. <paramref name="propsObject"/> is the comp's properties instance.
        /// </summary>
        private static bool ShouldDisplay(
            ThingComp comp,
            Pawn pawn,
            object propsObject)
        {
            if (showAlwaysOf!(propsObject))
            {
                return true;
            }

            if (showWhenDraftedOf!(propsObject) && pawn.Drafted)
            {
                return true;
            }

            if (pawn.Faction == Faction.OfPlayer)
            {
                return false;
            }

            if (showOnHostilesOf!(propsObject)
                && GenHostility.HostileTo(pawn, Faction.OfPlayer))
            {
                return true;
            }

            // The neutral clause in VEF explicitly excludes hostiles, so a hostile
            // pawn whose def only enables the neutral rule is not shown there. Falling
            // through to it here without that check would paint a bubble VEF hides.
            if (GenHostility.HostileTo(pawn, Faction.OfPlayer)
                || inCombatBroken
                || !showOnNeutralInCombatOf!(propsObject)
                || inCombat == null)
            {
                return false;
            }

            // A failure here only loses the neutral-in-combat arm of the visibility
            // rule; it must not disable the whole bubble replacement. One log line,
            // then the branch stays dark for the session.
            try
            {
                InCombatArgs[0] = pawn;
                return inCombat.Invoke(comp, InCombatArgs) is bool fighting
                    && fighting;
            }
            catch (Exception ex)
            {
                inCombatBroken = true;
                Log.ErrorOnce(
                    "[Visual Tweaks] VEF bubble InCombat check failed; neutral pawns"
                        + " keep their bubbles hidden: " + ex,
                    typeof(VefShieldBubbleCompat).GetHashCode() ^ 0x71C);
                return false;
            }
        }

        /// <summary>
        /// A def that points the bubble at its own texture keeps that texture. Only
        /// the stock path (or VEF's empty fallback to it) is replaced; painting the
        /// dome over deliberate custom art is not this mod's call.
        /// </summary>
        private static bool IsStockBubble(object propsObject)
        {
            string? path = shieldTexPathOf!(propsObject);
            return path.NullOrEmpty()
                || string.Equals(path, StockBubbleTexPath, StringComparison.Ordinal);
        }

        private static ShieldState ReadState(ThingComp comp) => shieldStateOf!(comp);
    }
}
