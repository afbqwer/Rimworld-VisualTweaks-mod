using RimWorld;
using Verse;
using Waylith.Rendering;

namespace VisualTweaks
{
    /// <summary>
    /// Resolves and validates the procedural orbital-strike beam shader for
    /// vanilla <see cref="CompOrbitalBeam"/> (PowerBeam / Bombardment orbital
    /// strikes). Kept completely separate from the pulse beam family: there is
    /// no shared BeamSource enum, no shared beam layer or renderer, and no
    /// shared setting such as <c>beamEnabled</c>. A missing or failing shader
    /// only disables this replacement and falls back to the vanilla textured
    /// beam.
    ///
    /// Same resolution shape as <see cref="BeamBridge"/> /
    /// <see cref="GraserBeamBridge"/>: ShaderDef lookup, GLSL source path check,
    /// ShaderRegistry compile check, plus a runtime-disable flag that one draw
    /// failure sets for the rest of the session.
    /// </summary>
    public static class OrbitalBeamBridge
    {
        private const string ShaderDefName = "VisualTweaksOrbitalBeam";
        private const string VertexShaderFile = "VisualTweaksOrbitalBeam.vert.glsl";
        private const string FragmentShaderFile = "VisualTweaksOrbitalBeam.frag.glsl";

        private static bool initialized;
        private static bool shaderReady;
        private static bool runtimeDisabled;
        private static ShaderDef? shaderDef;

        internal static ShaderDef? BeamShaderDef => shaderDef;

        public static bool ShaderReady => shaderReady;

        /// <summary>
        /// True when the orbital beam should replace the vanilla
        /// CompOrbitalBeam visual. Screenshot mode is excluded like every
        /// other overlay: clean screenshots keep the stock visuals.
        /// </summary>
        public static bool Active =>
            initialized
            && shaderReady
            && !runtimeDisabled
            && VisualTweaksSettings.orbitalBeamEnabled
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
                    + "' not found; orbital beam disabled.");
                return;
            }

            if (!ShaderSourceLoader.TryResolveShaderPath(VertexShaderFile, out _)
                || !ShaderSourceLoader.TryResolveShaderPath(FragmentShaderFile, out _))
            {
                Log.Warning("[Visual Tweaks] Orbital beam shader sources not found; beam disabled.");
                return;
            }

            if (!ShaderRegistry.TryResolve(ShaderDefName, out Shader? engineShader)
                || engineShader == null
                || engineShader.HasErrors)
            {
                Log.Warning("[Visual Tweaks] Orbital beam shader '" + ShaderDefName
                    + "' failed to compile or parse; beam disabled.");
                return;
            }

            shaderReady = true;
        }

        internal static void DisableRuntime(string reason)
        {
            if (runtimeDisabled)
            {
                return;
            }

            runtimeDisabled = true;
            Log.Error("[Visual Tweaks] Procedural orbital beam disabled at runtime: " + reason);
        }
    }
}
