using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;
using Waylith.Rendering;

namespace VisualTweaks
{
    /// <summary>
    /// Resolves and validates the sweeping-beam shaders (the beam body and the
    /// ground heat marks) and reads the vanilla Mote_GraserBeamBase attributes
    /// this replacement respects. Kept separate from the pulse beam bridge so a
    /// missing Graser shader only disables this effect; the heat-mark shader is
    /// resolved independently because the pulse beam can also leave single heat
    /// marks even when the sweep replacement is switched off.
    /// </summary>
    public static class GraserBeamBridge
    {
        private const string BeamShaderDefName = "VisualTweaksGraserBeam";
        private const string HeatShaderDefName = "VisualTweaksGraserHeat";
        private const string BeamVertexFile = "VisualTweaksGraserBeam.vert.glsl";
        private const string BeamFragmentFile = "VisualTweaksGraserBeam.frag.glsl";
        private const string HeatVertexFile = "VisualTweaksGraserHeat.vert.glsl";
        private const string HeatFragmentFile = "VisualTweaksGraserHeat.frag.glsl";

        // The vanilla (Biotech) mote def this feature replaces. Cached by name so
        // the per-mote draw hook compares ThingDef instances instead of strings;
        // null when Biotech is not loaded, in which case nothing is intercepted.
        private const string GraserMoteDefName = "Mote_GraserBeamBase";

        // ShaderParameter keeps its name and value in private fields. The vanilla
        // def carries _Intensity = 2 in its graphicData.shaderParameters, and other
        // mods may edit or copy the def, so the value is read once from the def
        // instead of being hard-coded.
        private static readonly FieldInfo? ShaderParamNameField =
            typeof(ShaderParameter).GetField("name", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? ShaderParamValueField =
            typeof(ShaderParameter).GetField("value", BindingFlags.Instance | BindingFlags.NonPublic);

        private static bool initialized;
        private static bool beamShaderReady;
        private static bool heatShaderReady;
        private static bool beamRuntimeDisabled;
        private static bool heatRuntimeDisabled;
        private static ShaderDef? beamShaderDef;
        private static ShaderDef? heatShaderDef;
        private static ThingDef? graserMoteDef;
        private static float moteIntensity = 2f;
        private static Color moteDefColor = Color.white;

        internal static ShaderDef? BeamShaderDef => beamShaderDef;
        internal static ShaderDef? HeatShaderDef => heatShaderDef;
        internal static ThingDef? GraserMoteDef => graserMoteDef;

        /// <summary>Vanilla graphicData.shaderParameters _Intensity, 2.0 by default.</summary>
        internal static float MoteIntensity => moteIntensity;

        /// <summary>The def's graphicData.color (white in vanilla).</summary>
        internal static Color MoteDefColor => moteDefColor;

        /// <summary>True when both Graser shaders compiled (the sweep can be replaced).</summary>
        public static bool ShaderReady => beamShaderReady && heatShaderReady;

        /// <summary>
        /// True when the sweep body shader is compiled and not disabled at
        /// runtime, ignoring the Graser's own on/off switch. VGE's sustained
        /// anticraft beam borrows this shader and its sliders but is gated by
        /// the VGE switch (vgeBeamEnabled), so turning the Graser replacement
        /// off must not take the anticraft beam down with it.
        /// </summary>
        internal static bool BeamRuntimeAvailable => beamShaderReady && !beamRuntimeDisabled;

        /// <summary>
        /// True when the sweep should replace the vanilla Mote_GraserBeamBase
        /// visual. Screenshot mode is excluded for the same reason as the other
        /// overlays: clean screenshots should show the stock visuals.
        /// </summary>
        public static bool Active =>
            initialized
            && beamShaderReady
            && !beamRuntimeDisabled
            && VisualTweaksSettings.graserBeamEnabled
            && !ScreenshotModeGate.Active;

        /// <summary>
        /// True when the ground heat-mark layer may draw. Independent of the
        /// Graser switch: the pulse beam's optional heat mark uses the same
        /// shader. Screenshot mode is excluded like every other overlay.
        /// </summary>
        public static bool HeatActive =>
            initialized
            && heatShaderReady
            && !heatRuntimeDisabled
            && !ScreenshotModeGate.Active;

        internal static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;

            // Resolve the two shader programs independently so a failure in one
            // never takes the other down (e.g. the sweep body fails to compile
            // but pulse-beam heat marks could still use the heat shader).
            beamShaderDef = DefDatabase<ShaderDef>.GetNamedSilentFail(BeamShaderDefName);
            if (beamShaderDef == null)
            {
                Log.Warning("[Visual Tweaks] Shader def '" + BeamShaderDefName
                    + "' not found; Graser beam disabled.");
            }
            else if (!ShaderSourceLoader.TryResolveShaderPath(BeamVertexFile, out _)
                || !ShaderSourceLoader.TryResolveShaderPath(BeamFragmentFile, out _))
            {
                Log.Warning("[Visual Tweaks] Graser beam shader sources not found; beam disabled.");
            }
            else if (!ShaderRegistry.TryResolve(BeamShaderDefName, out Waylith.Rendering.Shader? beamShader)
                || beamShader == null
                || beamShader.HasErrors)
            {
                Log.Warning("[Visual Tweaks] Graser beam shader '" + BeamShaderDefName
                    + "' failed to compile or parse; beam disabled.");
            }
            else
            {
                beamShaderReady = true;
            }

            heatShaderDef = DefDatabase<ShaderDef>.GetNamedSilentFail(HeatShaderDefName);
            if (heatShaderDef == null)
            {
                Log.Warning("[Visual Tweaks] Shader def '" + HeatShaderDefName
                    + "' not found; procedural heat marks disabled.");
            }
            else if (!ShaderSourceLoader.TryResolveShaderPath(HeatVertexFile, out _)
                || !ShaderSourceLoader.TryResolveShaderPath(HeatFragmentFile, out _))
            {
                Log.Warning("[Visual Tweaks] Heat-mark shader sources not found; heat marks disabled.");
            }
            else if (!ShaderRegistry.TryResolve(HeatShaderDefName, out Waylith.Rendering.Shader? heatShader)
                || heatShader == null
                || heatShader.HasErrors)
            {
                Log.Warning("[Visual Tweaks] Heat-mark shader '" + HeatShaderDefName
                    + "' failed to compile or parse; heat marks disabled.");
            }
            else
            {
                heatShaderReady = true;
            }

            graserMoteDef = DefDatabase<ThingDef>.GetNamedSilentFail(GraserMoteDefName);
            if (graserMoteDef != null)
            {
                moteIntensity = ReadMoteIntensity(graserMoteDef);
                moteDefColor = graserMoteDef.graphicData?.color ?? Color.white;
            }
        }

        private static float ReadMoteIntensity(ThingDef def)
        {
            float result = 2f;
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
                Log.Warning("[Visual Tweaks] Could not read Graser mote _Intensity; using 2.0: " + ex.Message);
            }

            return result;
        }

        internal static void DisableRuntime(string reason)
        {
            if (beamRuntimeDisabled)
            {
                return;
            }

            beamRuntimeDisabled = true;
            Log.Error("[Visual Tweaks] Procedural Graser beam disabled at runtime: " + reason);
        }

        internal static void DisableHeatRuntime(string reason)
        {
            if (heatRuntimeDisabled)
            {
                return;
            }

            heatRuntimeDisabled = true;
            Log.Error("[Visual Tweaks] Procedural heat marks disabled at runtime: " + reason);
        }
    }
}
