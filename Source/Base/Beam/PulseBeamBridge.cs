using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Generic compatibility for third-party pulse beam defs configured through
    /// <see cref="PulseBeamCompatDef"/> entries in XML. Each entry names a
    /// MoteDualAttached beam ThingDef; this bridge validates the same transform
    /// contract the vanilla/VGE pulse paths rely on, derives width / hue / timing
    /// from the def, and lets BeamPatches route that Mote into the procedural
    /// pulse layer. Unlisted defs (including the vanilla Beam Repeater) are
    /// never affected and keep their original drawing / two-layer look.
    /// </summary>
    internal static class PulseBeamBridge
    {
        private const float MinWidthScale = 0.1f;
        private const float MaxWidthScale = 8f;
        private const float MinIntensityScale = 0.05f;
        private const float MaxIntensityScale = 5f;

        private static bool initialized;
        private static bool runtimeDisabled;
        private static PulseBeamProfile[] profiles = Array.Empty<PulseBeamProfile>();

        /// <summary>True when at least one configured pulse beam def resolved.</summary>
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
                UseDefClock = config.useDefClock,
                GroundMarks = config.groundMarks,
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

    /// <summary>One validated XML-configured pulse beam def.</summary>
    internal sealed class PulseBeamProfile
    {
        public ThingDef Def = null!;
        public float WidthScale = 1f;
        public float IntensityScale = 1f;
        public Color Hue = Color.white;
        public bool UseHue;
        public bool Sandwich;
        public bool UseDefClock = true;
        public bool GroundMarks = true;
    }
}