using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Dedicated compatibility with Vanilla Gravship Expanded's own beam defs:
    ///
    ///   VGE_Mote_BeamRepeaterLaser  ship-mounted artillery beam (Chapter 1 and
    ///                               reused by Chapter 2's anticraft emitter /
    ///                               enemy anticraft caster projectiles).
    ///   VGE_Mote_AnticraftBeam      Chapter 2's enemy orbital anticraft beam:
    ///                               a 10 s sustained strike spawned on the
    ///                               target map by Projectile_AnticraftBeam.
    ///
    /// VGE spawns these MoteDualAttached defs itself, so the vanilla pulse-beam
    /// def match never catches them. Both defs share the (2, 1) drawSize, which
    /// makes the native beam twice as wide as the vanilla Beam Repeater's beam,
    /// and the MoteBeam _Intensity of 2. Shader parameters are read the same
    /// way GraserBeamBridge reads the Graser's: _Intensity is normalised against
    /// the stock value 2 so the procedural tuning stays the baseline and a
    /// modified def still scales it proportionally. All values are resolved per
    /// def; nothing is assumed to be shared even though the stock defs match.
    ///
    /// VGE is optional: each def is looked up by name and no VGE assembly is
    /// referenced. When a def is missing or does not carry the transform
    /// contract BeamLayer relies on, that def falls back to the native Mote
    /// while the other keeps working.
    ///
    /// Rendering split: pulse beams use BeamLayer / the pulse shader; the
    /// sustained anticraft beam uses GraserBeamLayer / the Graser sweep shader
    /// when it is available (see SustainedActive), and falls back to the pulse
    /// shader's sustained mode otherwise.
    /// </summary>
    internal static class VgeBeamBridge
    {
        private const string ShipMoteDefName = "VGE_Mote_BeamRepeaterLaser";
        private const string AnticraftMoteDefName = "VGE_Mote_AnticraftBeam";

        // Stock _Intensity of the vanilla beam / Graser MoteBeam defs. The
        // procedural look is tuned for this value, so the def value is applied
        // as a ratio against it.
        private const float StockIntensity = 2f;

        private const float MinWidthScale = 0.1f;
        private const float MaxWidthScale = 8f;

        private static readonly FieldInfo? ShaderParamNameField =
            typeof(ShaderParameter).GetField("name", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? ShaderParamValueField =
            typeof(ShaderParameter).GetField("value", BindingFlags.Instance | BindingFlags.NonPublic);

        private static bool initialized;
        private static bool runtimeDisabled;
        private static VgeBeamProfile? shipBeam;
        private static VgeBeamProfile? anticraftBeam;

        // One validated VGE beam def with the two values that differ per def.
        private sealed class VgeBeamProfile
        {
            public ThingDef Def = null!;

            // MoteDualAttached sets linearScale.x = drawSize.y and Graphic_Mote
            // then multiplies x by drawSize.x, so the native quad width is
            // drawSize.x * drawSize.y (2 for both stock VGE beam defs).
            public float WidthScale = 1f;

            // Def _Intensity divided by the stock value 2.
            public float IntensityScale = 1f;
        }

        internal static ThingDef? MoteDef => shipBeam?.Def;

        internal static ThingDef? AnticraftMoteDef => anticraftBeam?.Def;

        /// <summary>True when at least one VGE beam def passed validation.</summary>
        internal static bool Available => initialized && (shipBeam != null || anticraftBeam != null);

        /// <summary>
        /// True when VGE beams should replace the native Mote graphic through the
        /// pulse-beam shader. Requires the shared pulse-beam shader; independent
        /// from the pulse-beam switch (beamEnabled) and from the sweeping-beam
        /// switch. Sustained VGE beams are routed through the Graser shader by
        /// <see cref="SustainedActive"/> instead when that shader is available.
        /// </summary>
        public static bool Active =>
            initialized
            && (shipBeam != null || anticraftBeam != null)
            && !runtimeDisabled
            && VisualTweaksSettings.vgeBeamEnabled
            && BeamBridge.ShaderReady;

        /// <summary>
        /// True when a sustained VGE beam (Chapter 2's anticraft beam) should be
        /// replaced with the Graser sustained sweeping-beam shader. It borrows
        /// the Graser shader and look sliders but follows the VGE switch and the
        /// VGE def validation; the Graser's own switch does not gate it. Falls
        /// back to <see cref="Active"/> (pulse shader held) when the Graser
        /// shader is unavailable.
        /// </summary>
        internal static bool SustainedActive =>
            initialized
            && anticraftBeam != null
            && !runtimeDisabled
            && VisualTweaksSettings.vgeBeamEnabled
            && GraserBeamBridge.BeamRuntimeAvailable;

        /// <summary>
        /// True when <paramref name="def"/> is one of the cached VGE beam defs,
        /// with its per-def lateral width and intensity scales. Hot path for
        /// every Mote in the game: at most two reference compares.
        /// </summary>
        internal static bool TryMatch(ThingDef? def, out float widthScale, out float intensityScale)
        {
            if (def != null)
            {
                if (shipBeam != null && def == shipBeam.Def)
                {
                    widthScale = shipBeam.WidthScale;
                    intensityScale = shipBeam.IntensityScale;
                    return true;
                }

                if (anticraftBeam != null && def == anticraftBeam.Def)
                {
                    widthScale = anticraftBeam.WidthScale;
                    intensityScale = anticraftBeam.IntensityScale;
                    return true;
                }
            }

            widthScale = 1f;
            intensityScale = 1f;
            return false;
        }

        internal static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;

            if (ShaderParamNameField == null || ShaderParamValueField == null)
            {
                Log.Warning("[Visual Tweaks] ShaderParameter.name/value fields were not found; "
                    + "VGE beam _Intensity falls back to 2.0.");
            }

            shipBeam = Resolve(ShipMoteDefName);
            anticraftBeam = Resolve(AnticraftMoteDefName);
        }

        private static VgeBeamProfile? Resolve(string defName)
        {
            ThingDef? def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                return null;
            }

            if (def.thingClass == null
                || !typeof(MoteDualAttached).IsAssignableFrom(def.thingClass))
            {
                Log.Warning("[Visual Tweaks] VGE beam def '" + defName
                    + "' is not a MoteDualAttached; this VGE beam falls back to native drawing.");
                return null;
            }

            MoteProperties? mote = def.mote;
            if (mote == null || !mote.rotateTowardsTarget || !mote.scaleToConnectTargets)
            {
                Log.Warning("[Visual Tweaks] VGE beam def '" + defName
                    + "' no longer carries rotateTowardsTarget + scaleToConnectTargets;"
                    + " this VGE beam falls back to native drawing.");
                return null;
            }

            Vector2 drawSize = def.graphicData?.drawSize ?? Vector2.one;
            float w = drawSize.x > 0f ? drawSize.x : 1f;
            float h = drawSize.y > 0f ? drawSize.y : 1f;
            VgeBeamProfile profile = new VgeBeamProfile
            {
                Def = def,
                WidthScale = Mathf.Clamp(w * h, MinWidthScale, MaxWidthScale),
                IntensityScale = Mathf.Clamp(ReadMoteIntensity(def) / StockIntensity, 0.05f, 5f),
            };

            VisualTweaksLog.Info("VGE beam compatibility resolved '" + defName
                + "' (width x" + profile.WidthScale.ToString("0.###")
                + ", intensity x" + profile.IntensityScale.ToString("0.###") + ").");
            return profile;
        }

        private static float ReadMoteIntensity(ThingDef def)
        {
            float result = StockIntensity;
            List<ShaderParameter>? parameters = def.graphicData?.shaderParameters;
            if (parameters == null || ShaderParamNameField == null || ShaderParamValueField == null)
            {
                return result;
            }

            try
            {
                for (int i = 0; i < parameters.Count; i++)
                {
                    ShaderParameter parameter = parameters[i];
                    if (parameter == null)
                    {
                        continue;
                    }

                    if (!(ShaderParamNameField.GetValue(parameter) is string name)
                        || name != "_Intensity")
                    {
                        continue;
                    }

                    if (ShaderParamValueField.GetValue(parameter) is Vector4 value
                        && !float.IsNaN(value.x)
                        && value.x > 0f)
                    {
                        result = value.x;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[Visual Tweaks] Could not read VGE beam _Intensity; using 2.0: " + ex.Message);
            }

            return result;
        }

        internal static void DisableRuntime(string reason)
        {
            if (runtimeDisabled)
            {
                return;
            }

            runtimeDisabled = true;
            Log.Error("[Visual Tweaks] Procedural VGE beam disabled at runtime: " + reason);
        }
    }
}
