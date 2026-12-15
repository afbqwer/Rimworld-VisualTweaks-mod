using RimWorld;
using Verse;
using Waylith.Rendering;

namespace VisualTweaks
{
    /// <summary>
    /// Resolves and validates the procedural beam shader. Kept separate from the
    /// renderer so a missing shader only disables this feature instead of
    /// breaking the other overlays. Same shape as MechSparkBridge: the beam is
    /// additive light with no scene grab, so validation needs nothing beyond the
    /// shader def and its two source files.
    /// </summary>
    public static class BeamBridge
    {
        private const string ShaderDefName = "VisualTweaksBeam";
        private const string VertexShaderFile = "VisualTweaksBeam.vert.glsl";
        private const string FragmentShaderFile = "VisualTweaksBeam.frag.glsl";

        // The vanilla (Odyssey) mote def this feature replaces. Cached by name so
        // the per-mote draw hook can compare ThingDef instances instead of strings;
        // null when Odyssey is not loaded, in which case nothing is intercepted.
        private const string BeamRepeaterMoteDefName = "Mote_BeamRepeaterLaser";

        // Vanilla's ground scorch Fleck (Biotech). The pulse beam's optional
        // "vanilla scorch mark" spawns this at its impact point, the same Fleck
        // the vanilla Graser deposits under its sweep head. Null without Biotech,
        // in which case that option quietly does nothing.
        private const string BeamBurnFleckDefName = "Fleck_BeamBurn";

        private static bool initialized;
        private static bool shaderReady;
        private static bool runtimeDisabled;
        private static ShaderDef? shaderDef;
        private static ThingDef? beamRepeaterMoteDef;
        private static FleckDef? beamBurnFleckDef;

        internal static ShaderDef? BeamShaderDef => shaderDef;

        internal static ThingDef? BeamRepeaterMoteDef => beamRepeaterMoteDef;

        internal static FleckDef? BeamBurnFleckDef => beamBurnFleckDef;

        public static bool ShaderReady => shaderReady;

        /// <summary>
        /// True when beams should replace the vanilla Mote visual. Screenshot
        /// mode is excluded for the same reason as the other overlays: clean
        /// screenshots should show the stock visuals.
        /// </summary>
        public static bool Active =>
            initialized
            && shaderReady
            && !runtimeDisabled
            && VisualTweaksSettings.beamEnabled
            && !ScreenshotModeGate.Active;

        internal static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;

            shaderDef = DefDatabase<ShaderDef>.GetNamedSilentFail(ShaderDefName);
            if (shaderDef == null)
            {
                Log.Warning("[Visual Tweaks] Shader def '" + ShaderDefName
                    + "' not found; procedural beams disabled.");
                return;
            }

            if (!ShaderSourceLoader.TryResolveShaderPath(VertexShaderFile, out _)
                || !ShaderSourceLoader.TryResolveShaderPath(FragmentShaderFile, out _))
            {
                Log.Warning("[Visual Tweaks] Beam shader sources not found; disabled.");
                return;
            }

            if (!ShaderRegistry.TryResolve(ShaderDefName, out Shader? engineShader)
                || engineShader == null
                || engineShader.HasErrors)
            {
                Log.Warning("[Visual Tweaks] Beam shader '" + ShaderDefName
                    + "' failed to compile or parse; disabled.");
                return;
            }

            beamRepeaterMoteDef =
                DefDatabase<ThingDef>.GetNamedSilentFail(BeamRepeaterMoteDefName);
            beamBurnFleckDef =
                DefDatabase<FleckDef>.GetNamedSilentFail(BeamBurnFleckDefName);
            shaderReady = true;
        }

        internal static void DisableRuntime(string reason)
        {
            if (runtimeDisabled)
            {
                return;
            }

            runtimeDisabled = true;
            Log.Error("[Visual Tweaks] Procedural beams disabled at runtime: " + reason);
        }
    }
}
