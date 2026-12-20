using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Generic compatibility for pulse beam defs configured through
    /// <see cref="PulseBeamCompatDef"/> entries in XML. Two kinds of entry:
    ///
    ///   Third-party beam (moteDef only): names a MoteDualAttached beam ThingDef;
    ///   this bridge validates the same transform contract the vanilla/VGE pulse
    ///   paths rely on, derives width / hue / timing from the def, and lets
    ///   BeamPatches route that Mote into the procedural pulse layer. Unlisted
    ///   defs (including the vanilla Beam Repeater) are never affected and keep
    ///   their original drawing / two-layer look.
    ///
    ///   Per-weapon vanilla override (weaponDef, moteDef empty or the vanilla
    ///   pulse Mote): several weapons share Mote_BeamRepeaterLaser, so the entry
    ///   is keyed on the launcher's equipped weapon instead of the Mote. Its
    ///   width / intensity / ground-mark settings only apply to shots fired by
    ///   that weapon; the shot stays on the vanilla pulse path and its switch,
    ///   palette and timing (the entry is not part of pulseCompatBeamEnabled).
    /// </summary>
    internal static class PulseBeamBridge
    {
        private const float MinWidthScale = 0.1f;
        private const float MaxWidthScale = 8f;
        private const float MinIntensityScale = 0.05f;
        private const float MaxIntensityScale = 5f;
        private const float MinAnimationTimeScale = 0.25f;
        private const float MaxAnimationTimeScale = 8f;

        private static bool initialized;
        private static bool runtimeDisabled;
        private static PulseBeamProfile[] profiles = Array.Empty<PulseBeamProfile>();

        // Per-weapon overrides for the vanilla pulse beam, keyed by the firing
        // weapon's ThingDef. Not part of 'profiles': TryMatch(def) must never
        // claim Mote_BeamRepeaterLaser for the pulseCompatBeamEnabled switch.
        private static readonly Dictionary<ThingDef, PulseBeamProfile> weaponOverrides =
            new Dictionary<ThingDef, PulseBeamProfile>();

        /// <summary>
        /// True when at least one configured third-party pulse beam def resolved.
        /// Weapon overrides (which belong to the vanilla pulse switch) do not
        /// count, so the pulse compat settings section stays hidden for them.
        /// </summary>
        internal static bool Available => initialized && profiles.Length > 0;

        /// <summary>
        /// True when configured third-party pulse beams should replace their
        /// native MoteMote drawing. Uses its own switch like VGE / VEF lasers so
        /// a player can restore external beams without touching the vanilla one.
        /// </summary>
        public static bool Active =>
            initialized
            && profiles.Length > 0
            && !runtimeDisabled
            && VisualTweaksSettings.pulseCompatBeamEnabled
            && BeamBridge.ShaderReady;

        internal static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;

            List<PulseBeamProfile> resolved = new List<PulseBeamProfile>();
            HashSet<ThingDef> seen = new HashSet<ThingDef>();
            foreach (PulseBeamCompatDef config in DefDatabase<PulseBeamCompatDef>.AllDefsListForReading)
            {
                if (config == null)
                {
                    continue;
                }

                if (!config.weaponDef.NullOrEmpty())
                {
                    PulseBeamProfile? weaponProfile = ResolveWeaponOverride(config);
                    if (weaponProfile == null)
                    {
                        continue;
                    }

                    if (weaponOverrides.ContainsKey(weaponProfile.Def))
                    {
                        Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                            + "' duplicates weapon '" + weaponProfile.Def.defName
                            + "' (already configured); ignored.");
                        continue;
                    }

                    weaponOverrides.Add(weaponProfile.Def, weaponProfile);
                    continue;
                }

                PulseBeamProfile? profile = Resolve(config);
                if (profile == null)
                {
                    continue;
                }

                if (!seen.Add(profile.Def))
                {
                    Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                        + "' duplicates mote def '" + profile.Def.defName
                        + "' (already configured); ignored.");
                    continue;
                }

                resolved.Add(profile);
            }

            profiles = resolved.ToArray();
        }

        /// <summary>
        /// Looks up the per-weapon override for a shot fired by
        /// <paramref name="launcher"/> through the VANILLA pulse beam. Matches on
        /// the launcher's equipped weapon; returns false when the shot should
        /// keep the shared vanilla pulse look (no entry, no equipment, or a
        /// non-pawn launcher such as a turret).
        /// </summary>
        internal static bool TryMatchWeapon(Thing? launcher, out PulseBeamProfile? profile)
        {
            if (weaponOverrides.Count > 0 && launcher is Pawn pawn)
            {
                Thing? weapon = pawn.equipment?.Primary;
                if (weapon != null && weaponOverrides.TryGetValue(weapon.def, out profile))
                {
                    return true;
                }
            }

            profile = null;
            return false;
        }

        /// <summary>
        /// True when <paramref name="def"/> is one of the configured external
        /// pulse beam defs. Hot path: a handful of reference compares.
        /// </summary>
        internal static bool TryMatch(ThingDef? def, out PulseBeamProfile? profile)
        {
            if (def != null)
            {
                for (int i = 0; i < profiles.Length; i++)
                {
                    if (def == profiles[i].Def)
                    {
                        profile = profiles[i];
                        return true;
                    }
                }
            }

            profile = null;
            return false;
        }

        /// <summary>
        /// Resolves a weapon override entry (weaponDef set): a weapon-keyed
        /// styling tweak for shots through the vanilla pulse Mote. Missing
        /// weapons / Odyssey or the shader are dormant; an entry naming a
        /// different Mote, or lacking widthScale, is warned about and dropped.
        /// </summary>
        private static PulseBeamProfile? ResolveWeaponOverride(PulseBeamCompatDef config)
        {
            if (BeamBridge.BeamRepeaterMoteDef == null)
            {
                // No vanilla pulse beam (Odyssey / shader unavailable): nothing
                // for this entry to restyle.
                return null;
            }

            if (!config.moteDef.NullOrEmpty())
            {
                ThingDef? namedMote = DefDatabase<ThingDef>.GetNamedSilentFail(config.moteDef);
                if (namedMote == null)
                {
                    // Source mod not loaded: dormant.
                    return null;
                }

                if (namedMote != BeamBridge.BeamRepeaterMoteDef)
                {
                    Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                        + "' sets weaponDef but points moteDef at '" + namedMote.defName
                        + "', not the vanilla pulse beam; ignored (weaponDef only"
                        + " works for shots through Mote_BeamRepeaterLaser; third-party"
                        + " beams need a moteDef-only entry).");
                    return null;
                }
            }

            ThingDef? weapon = DefDatabase<ThingDef>.GetNamedSilentFail(config.weaponDef);
            if (weapon == null)
            {
                // Source mod not loaded: the entry is simply dormant.
                return null;
            }

            if (!(config.widthScale > 0f) || float.IsNaN(config.widthScale))
            {
                Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                    + "' sets weaponDef but no valid widthScale; ignored.");
                return null;
            }

            PulseBeamProfile profile = new PulseBeamProfile
            {
                // For a weapon override Def is the weapon ThingDef, not a Mote.
                Def = weapon,
                WidthScale = Mathf.Clamp(config.widthScale, MinWidthScale, MaxWidthScale),
                IntensityScale = Mathf.Clamp(
                    config.intensityScale > 0f ? config.intensityScale : 1f,
                    MinIntensityScale,
                    MaxIntensityScale),
                Hue = Color.white,
                UseHue = false,
                Sandwich = false,
                HollowCore = false,
                UseDefClock = false,
                GroundMarks = config.groundMarks,
                AnimationTimeScale = Mathf.Clamp(
                    config.animationTimeScale > 0f ? config.animationTimeScale : 1f,
                    MinAnimationTimeScale,
                    MaxAnimationTimeScale),
            };

            VisualTweaksLog.Info("Pulse beam compat resolved weapon '" + weapon.defName
                + "' via '" + config.defName
                + "' (vanilla pulse width x" + profile.WidthScale.ToString("0.###")
                + ", intensity x" + profile.IntensityScale.ToString("0.###")
                + ", animation time x" + profile.AnimationTimeScale.ToString("0.###")
                + ", ground marks " + (profile.GroundMarks ? "on" : "off") + ").");
            return profile;
        }

        private static PulseBeamProfile? Resolve(PulseBeamCompatDef config)
        {
            if (config.moteDef.NullOrEmpty())
            {
                Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                    + "' has no moteDef; ignored.");
                return null;
            }

            ThingDef? def = DefDatabase<ThingDef>.GetNamedSilentFail(config.moteDef);
            if (def == null)
            {
                // Source mod not loaded: the entry is simply dormant.
                return null;
            }

            if (def == BeamBridge.BeamRepeaterMoteDef)
            {
                Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                    + "' targets the vanilla pulse beam; ignored so the vanilla beam"
                    + " keeps its original no-sandwich look.");
                return null;
            }

            if (def.thingClass == null
                || !typeof(MoteDualAttached).IsAssignableFrom(def.thingClass))
            {
                Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                    + "' points at '" + def.defName
                    + "', which is not a MoteDualAttached; it falls back to native drawing.");
                return null;
            }

            MoteProperties? mote = def.mote;
            if (mote == null || !mote.rotateTowardsTarget || !mote.scaleToConnectTargets)
            {
                Log.Warning("[Visual Tweaks] Pulse beam compat '" + config.defName
                    + "' points at '" + def.defName
                    + "', which lacks rotateTowardsTarget + scaleToConnectTargets;"
                    + " it falls back to native drawing.");
                return null;
            }

            Vector2 drawSize = def.graphicData?.drawSize ?? Vector2.one;
            float w = drawSize.x > 0f ? drawSize.x : 1f;
            float h = drawSize.y > 0f ? drawSize.y : 1f;
            float widthScale = config.widthScale > 0f
                ? config.widthScale
                : w * h;

            bool useHue = false;
            Color hue = Color.white;
            if (config.sampleHue)
            {
                useHue = TryResolveHue(def, out hue);
            }

            PulseBeamProfile profile = new PulseBeamProfile
            {
                Def = def,
                WidthScale = Mathf.Clamp(widthScale, MinWidthScale, MaxWidthScale),
                IntensityScale = Mathf.Clamp(
                    config.intensityScale > 0f ? config.intensityScale : 1f,
                    MinIntensityScale,
                    MaxIntensityScale),
                Hue = hue,
                UseHue = useHue,
                Sandwich = config.sandwich,
                HollowCore = config.hollowCore,
                UseDefClock = config.useDefClock,
                GroundMarks = config.groundMarks,
                AnimationTimeScale = 1f,
            };

            VisualTweaksLog.Info("Pulse beam compatibility resolved '" + def.defName
                + "' via '" + config.defName
                + "' (width x" + profile.WidthScale.ToString("0.###")
                + ", intensity x" + profile.IntensityScale.ToString("0.###")
                + ", " + (profile.UseHue
                    ? "hue (" + hue.r.ToString("0.##") + ", "
                        + hue.g.ToString("0.##") + ", "
                        + hue.b.ToString("0.##") + ")"
                    : "material palette")
                + ", sandwich " + (profile.Sandwich ? "on" : "off")
                + ", hollow core " + (profile.HollowCore ? "on" : "off")
                + ", clock " + (profile.UseDefClock ? "def" : "pulse")
                + ").");
            return profile;
        }

        /// <summary>
        /// Resolves a beam's real colour: the def's graphicData.color when it is
        /// tinted, otherwise the saturated fringe of its beam sprite sampled once
        /// (same approach as VEF lasers / Alpha Mechs graser).
        /// </summary>
        private static bool TryResolveHue(ThingDef def, out Color hue)
        {
            Color defColor = def.graphicData?.color ?? Color.white;
            if (defColor.r != 1f || defColor.g != 1f || defColor.b != 1f)
            {
                hue = defColor;
                return true;
            }

            string? texPath = def.graphicData?.texPath;
            if (texPath.NullOrEmpty())
            {
                hue = Color.white;
                return false;
            }

            try
            {
                Texture2D? texture = ContentFinder<Texture2D>.Get(texPath, false);
                if (texture != null)
                {
                    hue = BeamTextureSampler.AverageOpaque(texture, Color.white);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.WarningOnce(
                    "[Visual Tweaks] Cannot sample pulse beam colour for '"
                        + def.defName + "': " + ex.Message,
                    def.defName.GetHashCode() ^ 0x9E37);
            }

            hue = Color.white;
            return false;
        }

        internal static void DisableRuntime(string reason)
        {
            if (runtimeDisabled)
            {
                return;
            }

            runtimeDisabled = true;
            Log.Error("[Visual Tweaks] Procedural third-party pulse beams disabled at runtime: "
                + reason);
        }
    }

    /// <summary>One validated XML-configured pulse beam def or weapon override.</summary>
    internal sealed class PulseBeamProfile
    {
        // Third-party beam entry: the Mote ThingDef it replaces.
        // Weapon override entry: the weapon ThingDef whose pulse shots it styles.
        public ThingDef Def = null!;
        public float WidthScale = 1f;
        public float IntensityScale = 1f;
        public Color Hue = Color.white;
        public bool UseHue;
        public bool Sandwich;
        public bool HollowCore;
        public bool UseDefClock = true;
        public bool GroundMarks = true;

        // Weapon override: animation time multiplier (1 = shared pulse timing).
        // Ignored by third-party beam entries, whose clock comes from the Mote.
        public float AnimationTimeScale = 1f;
    }
}