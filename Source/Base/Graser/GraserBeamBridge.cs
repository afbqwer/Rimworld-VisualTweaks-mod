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
    /// this replacement respects. Also resolves the optional wide graser def
    /// from Vanilla Furniture Expanded - Security, which is driven by the same
    /// vanilla Verb_ShootBeam sweep path and only differs in def width / intensity.
    /// Kept separate from the pulse beam bridge so a missing Graser shader only
    /// disables this effect; the heat-mark shader is resolved independently
    /// because the pulse beam can also leave single heat marks even when the
    /// sweep replacement is switched off.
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

        // Vanilla Furniture Expanded - Security adds a wider graser cannon whose
        // beam is a separate MoteDualAttached def. It is driven by the vanilla
        // Verb_ShootBeam sweep path (a real, moving head), so it is rendered by
        // this same layer/shader; only its def's width / intensity differ. The
        // def lives in VFESecurity's Biotech submodule, so it is absent without
        // that mod and falls back silently. No assembly reference to VFES.
        private const string VfesGraserMoteDefName = "VFES_Mote_WideGraserBeamBase";

        // Alpha Mechs' graser cannon (AM_BeamGraserCannon) is the stock
        // Verb_ShootBeam sweep path with its own MoteDualAttached def, but its
        // beam sprite is red instead of the stock white/orange. The def has no
        // graphicData.color to carry that hue, so the texture's saturated fringe
        // is sampled once and fed per instance as the core colour.
        //
        // Its native MoteBeam look is also wider than the stock sweep (the red
        // sprite plus two scrolling vanilla secondary-noise sprites fill the
        // quad), so it gets its own style: a larger lateral width factor (the
        // stock procedural widths read far thinner) and the secondary-noise
        // cloud layer (cloudAmount 1). Both are data-side knobs; the widths
        // stay tunable from the Graser section sliders on top of this factor.
        private const string AmGraserMoteDefName = "AM_Mote_GraserBeamBase";
        private const float AmWidthFactor = 2.0f;
        private const float AmFallbackScrollA = -4f;
        private const float AmFallbackScrollB = 3f;

        // ShaderParameter keeps its name and value in private fields. The vanilla
        // def carries _Intensity = 2 in its graphicData.shaderParameters, and other
        // mods may edit or copy the def, so the value is read once from the def
        // instead of being hard-coded.
        private static readonly FieldInfo? ShaderParamNameField =
            typeof(ShaderParameter).GetField("name", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? ShaderParamValueField =
            typeof(ShaderParameter).GetField("value", BindingFlags.Instance | BindingFlags.NonPublic);

        // Stock _Intensity of the vanilla MoteBeam defs. The procedural look is
        // tuned for it, so a modded def's value is applied as a ratio.
        private const float StockIntensity = 2f;
        private const float MinWidthScale = 0.1f;
        private const float MaxWidthScale = 8f;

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

        // Optional third-party sweep defs rendered by this same layer. Each is
        // looked up by name and validated; a missing / malformed def only drops
        // that beam, never the vanilla Graser. The values are def-relative to
        // the stock Graser: width = drawSize.x * drawSize.y (stock is 1),
        // intensity = def _Intensity / 2.
        private static GraserProfile? vfesGraser;
        private static GraserProfile? amGraser;
        private static float amScrollA = AmFallbackScrollA;
        private static float amScrollB = AmFallbackScrollB;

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

        /// <summary>True when the VFES wide graser def resolved and passed validation.</summary>
        internal static bool VfesAvailable => vfesGraser != null;

        /// <summary>
        /// Alpha Mechs graser cannon secondary-noise scroll speeds (def
        /// _ScrollSpeedA/_ScrollSpeedB, in texture UV per second). Read from
        /// the def so a rebalance there carries over; defaults are the shipped
        /// -4 / 3.
        /// </summary>
        internal static float AmCloudScrollA => amScrollA;

        internal static float AmCloudScrollB => amScrollB;

        /// <summary>
        /// True when the sweep should replace the vanilla Mote_GraserBeamBase
        /// visual.
        /// </summary>
        public static bool Active =>
            initialized
            && beamShaderReady
            && !beamRuntimeDisabled
            && VisualTweaksSettings.graserBeamEnabled;

        /// <summary>
        /// True when the ground heat-mark layer may draw. Independent of the
        /// Graser switch: the pulse beam's optional heat mark uses the same
        /// shader.
        /// </summary>
        public static bool HeatActive =>
            initialized
            && heatShaderReady
            && !heatRuntimeDisabled;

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
                    + "Graser beam _Intensity falls back to 2.0.");
            }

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

            vfesGraser = ResolveExtra(VfesGraserMoteDefName, false, 1f, false);
            amGraser = ResolveExtra(AmGraserMoteDefName, true, AmWidthFactor, true);
            if (amGraser != null)
            {
                amScrollA = ReadShaderParamFloat(amGraser.Def, "_ScrollSpeedA", AmFallbackScrollA);
                amScrollB = ReadShaderParamFloat(amGraser.Def, "_ScrollSpeedB", AmFallbackScrollB);
            }
        }

        /// <summary>
        /// Resolves and validates one third-party sweep def. Uses the same
        /// MoteDualAttached / rotateTowardsTarget / scaleToConnectTargets
        /// contract as the vanilla Graser (Check that the layer can read its
        /// two-link transform), and reads its drawSize / _Intensity relative
        /// to the vanilla baseline. When sampleHue is true the def's beam
        /// sprite is sampled once for its tint (defs whose hue lives in the
        /// texture instead of graphicData.color). widthMultiplier scales the
        /// def's lateral width factor up for a def whose native look is wider
        /// than the procedural baseline; cloudStyle enables the secondary-noise
        /// mist layer (vBeamC.w = 1). Returns null when absent or incompatible,
        /// which leaves that beam on its native drawing.
        /// </summary>
        private static GraserProfile? ResolveExtra(
            string defName,
            bool sampleHue,
            float widthMultiplier,
            bool cloudStyle)
        {
            ThingDef? def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                return null;
            }

            if (def.thingClass == null
                || !typeof(MoteDualAttached).IsAssignableFrom(def.thingClass))
            {
                Log.Warning("[Visual Tweaks] Sweep beam def '" + defName
                    + "' is not a MoteDualAttached; it falls back to native drawing.");
                return null;
            }

            MoteProperties? mote = def.mote;
            if (mote == null || !mote.rotateTowardsTarget || !mote.scaleToConnectTargets)
            {
                Log.Warning("[Visual Tweaks] Sweep beam def '" + defName
                    + "' no longer carries rotateTowardsTarget + scaleToConnectTargets;"
                    + " it falls back to native drawing.");
                return null;
            }

            Vector2 drawSize = def.graphicData?.drawSize ?? Vector2.one;
            float w = drawSize.x > 0f ? drawSize.x : 1f;
            float h = drawSize.y > 0f ? drawSize.y : 1f;
            GraserProfile profile = new GraserProfile
            {
                Def = def,
                WidthScale = Mathf.Clamp(
                    w * h * (widthMultiplier > 0f ? widthMultiplier : 1f),
                    MinWidthScale,
                    MaxWidthScale),
                IntensityScale = Mathf.Clamp(ReadMoteIntensity(def) / StockIntensity, 0.05f, 5f),
                CoreHue = sampleHue ? SampleDefHue(def) : Color.white,
                CloudAmount = cloudStyle ? 1f : 0f,
            };

            VisualTweaksLog.Info("Sweep beam compatibility resolved '" + defName
                + "' (width x" + profile.WidthScale.ToString("0.###")
                + ", intensity x" + profile.IntensityScale.ToString("0.###") + ").");
            return profile;
        }

        private sealed class GraserProfile
        {
            public ThingDef Def = null!;
            public float WidthScale = 1f;
            public float IntensityScale = 1f;
            public Color CoreHue = Color.white;
            public float CloudAmount;
        }

        /// <summary>
        /// Samples a sweep def's beam sprite once for its coloured fringe.
        /// Falls back to white (the stock grazer's neutral core, which derives
        /// its ember halo in the shader) when the texture is missing or not
        /// CPU-readable.
        /// </summary>
        private static Color SampleDefHue(ThingDef def)
        {
            try
            {
                string? texPath = def.graphicData?.texPath;
                if (texPath.NullOrEmpty())
                {
                    return Color.white;
                }

                UnityEngine.Texture2D? texture =
                    ContentFinder<UnityEngine.Texture2D>.Get(texPath, false);
                if (texture == null)
                {
                    return Color.white;
                }

                return BeamTextureSampler.AverageOpaque(texture, Color.white);
            }
            catch (Exception ex)
            {
                Log.WarningOnce(
                    "[Visual Tweaks] Cannot sample sweep beam colour for '"
                        + def.defName + "': " + ex.Message,
                    def.defName.GetHashCode() ^ 0x5A17);
                return Color.white;
            }
        }

        /// <summary>
        /// True when <paramref name="def"/> is a sweep beam this layer renders.
        /// The vanilla Graser uses the neutral (1, 1) scales; a third-party
        /// def contributes its own width / intensity relative to the stock
        /// Graser, plus its sampled core hue (white when the def's colour is
        /// neutral). Hot path: at most three reference compares.
        /// </summary>
        internal static bool TryMatch(
            ThingDef? def,
            out float widthScale,
            out float intensityScale,
            out Color coreHue,
            out float cloudAmount)
        {
            if (def != null)
            {
                if (graserMoteDef != null && def == graserMoteDef)
                {
                    widthScale = 1f;
                    intensityScale = 1f;
                    coreHue = Color.white;
                    cloudAmount = 0f;
                    return true;
                }

                if (vfesGraser != null && def == vfesGraser.Def)
                {
                    widthScale = vfesGraser.WidthScale;
                    intensityScale = vfesGraser.IntensityScale;
                    coreHue = vfesGraser.CoreHue;
                    cloudAmount = vfesGraser.CloudAmount;
                    return true;
                }

                if (amGraser != null && def == amGraser.Def)
                {
                    widthScale = amGraser.WidthScale;
                    intensityScale = amGraser.IntensityScale;
                    coreHue = amGraser.CoreHue;
                    cloudAmount = amGraser.CloudAmount;
                    return true;
                }
            }

            widthScale = 1f;
            intensityScale = 1f;
            coreHue = Color.white;
            cloudAmount = 0f;
            return false;
        }

        private static float ReadMoteIntensity(ThingDef def)
        {
            return ReadShaderParamFloat(def, "_Intensity", StockIntensity);
        }

        /// <summary>
        /// Reads one float entry from a def's graphicData.shaderParameters.
        /// ShaderParameter keeps its name and value in private fields; values
        /// are parsed as Vector4 with the scalar in x. Returns fallback when
        /// the parameter is missing or unreadable.
        /// </summary>
        private static float ReadShaderParamFloat(ThingDef def, string paramName, float fallback)
        {
            float result = fallback;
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
                        || name != paramName)
                    {
                        continue;
                    }

                    if (ShaderParamValueField.GetValue(parameter) is Vector4 value
                        && !float.IsNaN(value.x))
                    {
                        result = value.x;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[Visual Tweaks] Could not read Graser mote " + paramName
                    + "; using " + fallback.ToString("0.###") + ": " + ex.Message);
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
