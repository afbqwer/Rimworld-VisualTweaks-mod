using System;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using IsoRimApi = global::IsoRim.Api;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// M1 3D presenter for the pulse beam, used while IsoRim's 3D view is on.
    ///
    /// Reads only the pure <see cref="PulseBeamModel"/> EffectModel (the same
    /// values the lab fixtures feed their renderer) and draws one camera-facing
    /// ribbon via VisualTweaks3DBeam (IsoRim/Shaders, IsoRim/Defs):
    ///   * the ribbon spans the true 3D axis from the muzzle height
    ///     (Api.MuzzleHeight of the launcher) down to the impact height, with the
    ///     same auto-fit width and end padding as the 2D quad;
    ///   * its width direction is perpendicular to both the beam axis and the
    ///     camera's line of sight (IsoRim Api.ViewPitch / Api.ViewYaw), so it is
    ///     never seen edge-on at any orbit angle;
    ///   * true heights are divided by Api.HeightSquash before
    ///     Api.DrawnMatrix, exactly like IsoRim's own true-space models, so the
    ///     beam stands upright and follows stacked floors;
    ///   * depth testing against IsoRim's solid geometry occludes the ribbon
    ///     behind walls; no depth write keeps it from blinding later effects.
    ///
    /// Draw count is bounded by the live Motes (a Beam Repeater has at most a
    /// couple in flight), so M1 uses the cheap per-beam DrawMesh path (7 draw
    /// properties) instead of instancing. A failure throws to the base layer,
    /// which logs once and falls back to the 2D presenter for the session.
    /// </summary>
    internal sealed class PulseBeamPresenter3D : IPulseBeamPresenter3D
    {
        private const string ShaderDefName = "VisualTweaks3DBeam";
        private const string ImpactShaderDefName = "VisualTweaks3DImpact";

        /// <summary>
        /// IsoRim's additive glow bucket (IsoRimAdd / IsoRimAddTex). Above solid
        /// 3D geometry and the 3099 light overlay, below IsoRimFog (3175).
        /// Kept in sync with IsoRim/Defs/VisualTweaks3DShaders.xml.
        /// </summary>
        private const int RenderQueue = 3151;

        private static readonly int BeamBId = Shader.PropertyToID("_BeamB");
        private static readonly int BeamCId = Shader.PropertyToID("_BeamC");
        private static readonly int BeamDId = Shader.PropertyToID("_BeamD");
        private static readonly int BeamEId = Shader.PropertyToID("_BeamE");
        private static readonly int BeamFId = Shader.PropertyToID("_BeamF");
        private static readonly int BeamAxisId = Shader.PropertyToID("_BeamAxis");
        private static readonly int BeamSideId = Shader.PropertyToID("_BeamSide");
        private static readonly int ShapeId = Shader.PropertyToID("_Shape");
        private static readonly int FlowId = Shader.PropertyToID("_Flow");
        private static readonly int TimeKId = Shader.PropertyToID("_TimeK");
        private static readonly int GainId = Shader.PropertyToID("_Gain");
        private static readonly int EndsId = Shader.PropertyToID("_Ends");
        private static readonly int ArcId = Shader.PropertyToID("_Arc");
        private static readonly int CoreColorId = Shader.PropertyToID("_CoreColor");
        private static readonly int SheathColorId = Shader.PropertyToID("_SheathColor");
        private static readonly int OuterColorId = Shader.PropertyToID("_OuterColor");
        private static readonly int HaloColorId = Shader.PropertyToID("_HaloColor");
        private static readonly int SheathId = Shader.PropertyToID("_Sheath");

        private readonly DrawProperty[] drawProperties = new DrawProperty[7];
        private readonly DrawProperty[] impactDrawProperties = new DrawProperty[7];
        private Material? material;
        private Material? impactMaterial;
        private bool loggedDraw;
        private bool loggedImpactDraw;

        public bool Available => IsoRimApi.ViewReady;

        public void Draw(Map map, in OverlayFrame frame, PulseBeamModel model)
        {
            EnsureMaterial();
            Material mat = material!;

            PulseBeamLook look = PulseBeamLooks.Read();
            UpdateMaterialParameters(mat, look);

            float squash = IsoRimApi.HeightSquash;
            if (!(squash > 1e-6f))
            {
                squash = 0.003f;
            }

            BeamRibbonMath.CameraForward(
                IsoRimApi.ViewPitch,
                IsoRimApi.ViewYaw,
                out float fx,
                out float fy,
                out float fz);

            if (!BeamRibbonMath.BuildRibbon(model, fx, fy, fz, squash, out BeamRibbon ribbon))
            {
                return;
            }

            // Column-major ribbon matrix -> Unity, then IsoRim's drawn space for
            // the floor the camera is looking at.
            Matrix4x4 drawn = ToUnityMatrix(ribbon.Matrix);
            drawn = IsoRimApi.DrawnMatrix(drawn);

            // Same five per-beam vec4 as the 2D shader (BeamRenderer); _BeamB.x is
            // the 3D axis length here so the ribbon's along/length math matches
            // its geometry, and the 3D axis/side travel in the two extra vec4s.
            float crossStyle = model.HollowCore > 0.5f
                ? 2f
                : (model.Sandwich > 0.5f ? 1f : 0f);

            drawProperties[0] = DrawProperty.Vector(BeamBId, new NVector4(
                ribbon.Length3D, model.Seed, model.T, model.AnimAge));
            drawProperties[1] = DrawProperty.Vector(BeamCId, new NVector4(
                model.Intensity, model.QuadWidth, model.Pad, model.Alpha));
            drawProperties[2] = DrawProperty.Vector(BeamDId, new NVector4(
                model.DirX, model.DirZ, model.Sustain, model.WidthScale));
            drawProperties[3] = DrawProperty.Vector(BeamEId, new NVector4(
                model.StartEdgeFade, model.EndEdgeFade, model.SpikeByT, crossStyle));
            drawProperties[4] = DrawProperty.Vector(BeamFId, new NVector4(
                model.CoreR, model.CoreG, model.CoreB, model.UseCoreColor));
            drawProperties[5] = DrawProperty.Vector(BeamAxisId, new NVector4(
                ribbon.AxisX, ribbon.AxisY, ribbon.AxisZ, ribbon.Length3D));
            drawProperties[6] = DrawProperty.Vector(BeamSideId, new NVector4(
                ribbon.SideX, ribbon.SideY, ribbon.SideZ, model.QuadWidth));

            Graphics.DrawMesh(
                MeshPool.plane10,
                drawn,
                mat,
                0,
                null,
                0,
                new DrawPropertyBlock(drawProperties));

            VisualTweaksLog.TraceOnce(ref loggedDraw, "Pulse beam 3D presenter drawing (VisualTweaks3DBeam).");

            DrawImpactFlare(ribbon, model, look, fx, fy, fz, squash);
        }

        /// <summary>
        /// Second mesh per beam: the impact-flare billboard at the TRUE-space
        /// impact point (the beam's end). A single ribbon plane only spans the
        /// beam axis and the camera side vector, so it cannot carry a world-
        /// aligned cross star; the vertical camera-facing billboard can, with
        /// the same 7-property packing scheme as the ribbon.
        /// </summary>
        private void DrawImpactFlare(
            in BeamRibbon ribbon,
            PulseBeamModel model,
            PulseBeamLook look,
            float fx,
            float fy,
            float fz,
            float squash)
        {
            float half = BeamRibbonMath.ImpactFlareHalfSize(look.ArcSize, look.ImpactSize, model.WidthScale);
            if (!BeamRibbonMath.BuildImpactFlare(
                    ribbon.EndX, ribbon.EndY, ribbon.EndZ, fx, fy, fz, squash, half, out float[] flare))
            {
                return;
            }

            EnsureImpactMaterial();
            Material im = impactMaterial!;
            UpdateMaterialParameters(im, look);
            Matrix4x4 drawnFlare = IsoRimApi.DrawnMatrix(ToUnityMatrix(flare));

            impactDrawProperties[0] = DrawProperty.Vector(BeamBId, new NVector4(
                0f, model.Seed, model.T, model.AnimAge));
            impactDrawProperties[1] = DrawProperty.Vector(BeamCId, new NVector4(
                model.Intensity, half, 0f, model.Alpha));
            impactDrawProperties[2] = DrawProperty.Vector(BeamDId, new NVector4(
                model.Sustain, 0f, 0f, model.WidthScale > 0f ? model.WidthScale : 1f));
            impactDrawProperties[3] = DrawProperty.Vector(BeamEId, new NVector4(
                0f, 0f, model.SpikeByT, 0f));
            impactDrawProperties[4] = DrawProperty.Vector(BeamFId, new NVector4(
                model.CoreR, model.CoreG, model.CoreB, model.UseCoreColor));
            // Unused by the flare fragment stage; kept so both shaders share the
            // exact same material block layout and parameter packing.
            impactDrawProperties[5] = DrawProperty.Vector(BeamAxisId, new NVector4(0f, 0f, 1f, 1f));
            impactDrawProperties[6] = DrawProperty.Vector(BeamSideId, new NVector4(1f, 0f, 0f, 1f));

            Graphics.DrawMesh(
                MeshPool.plane10,
                drawnFlare,
                im,
                0,
                null,
                0,
                new DrawPropertyBlock(impactDrawProperties));

            VisualTweaksLog.TraceOnce(ref loggedImpactDraw, "Pulse beam 3D impact flare drawing (VisualTweaks3DImpact).");
        }

        private static Matrix4x4 ToUnityMatrix(float[] c)
        {
            // c is column-major: element [col * 4 + row]; Unity names rows first.
            Matrix4x4 m = default;
            m.m00 = c[0]; m.m10 = c[1]; m.m20 = c[2]; m.m30 = c[3];
            m.m01 = c[4]; m.m11 = c[5]; m.m21 = c[6]; m.m31 = c[7];
            m.m02 = c[8]; m.m12 = c[9]; m.m22 = c[10]; m.m32 = c[11];
            m.m03 = c[12]; m.m13 = c[13]; m.m23 = c[14]; m.m33 = c[15];
            return m;
        }

        private static void UpdateMaterialParameters(Material mat, PulseBeamLook look)
        {
            mat.SetVector(ShapeId, new Vector4(look.CoreWidth, look.HaloWidth, look.Modulation, look.EnergyFreq));
            mat.SetVector(FlowId, new Vector4(look.EnergySpeed, look.PulseSpacing, look.PulseSpeed, look.PulseAmt));
            mat.SetVector(TimeKId, new Vector4(look.DecayPow, look.FlashBoost, 0f, 0f));
            mat.SetVector(GainId, new Vector4(look.CoreGain, look.HaloGain, look.MuzzleGain, look.ImpactGain));
            mat.SetVector(EndsId, new Vector4(look.MuzzleSize, look.ImpactSize, look.FlareLen, look.FlareWidth));
            mat.SetVector(ArcId, new Vector4(look.ArcSize, look.ArcWidth, look.ArcFlicker, look.ArcGain));
            mat.SetVector(SheathId, new Vector4(look.SheathWidth, look.SheathGain, look.OuterWidth, look.OuterGain));
            mat.SetVector(CoreColorId, new Vector4(look.CoreR, look.CoreG, look.CoreB, 1f));
            mat.SetVector(SheathColorId, new Vector4(look.SheathR, look.SheathG, look.SheathB, 1f));
            mat.SetVector(OuterColorId, new Vector4(look.OuterR, look.OuterG, look.OuterB, 1f));
            mat.SetVector(HaloColorId, new Vector4(look.HaloR, look.HaloG, look.HaloB, 1f));
        }

        private void EnsureMaterial()
        {
            material ??= CreateMaterial(ShaderDefName, "VisualTweaks3DBeamMat");
        }

        private void EnsureImpactMaterial()
        {
            impactMaterial ??= CreateMaterial(ImpactShaderDefName, "VisualTweaks3DImpactMat");
        }

        private static Material CreateMaterial(string defName, string materialName)
        {
            ShaderDef? def = DefDatabase<ShaderDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                throw new InvalidOperationException(
                    "Shader def '" + defName + "' is not available (IsoRim/Defs not mounted?).");
            }

            if (!Waylith.Rendering.ShaderRegistry.TryResolve(defName, out Waylith.Rendering.Shader? engineShader)
                || engineShader == null
                || engineShader.HasErrors)
            {
                throw new InvalidOperationException(
                    "Shader '" + defName + "' failed to compile or parse.");
            }

            return new Material((Shader)def)
            {
                name = materialName,
                renderQueue = RenderQueue,
            };
        }

        public void Dispose()
        {
            if (material != null)
            {
                UnityEngine.Object.Destroy(material);
                material = null;
            }
            if (impactMaterial != null)
            {
                UnityEngine.Object.Destroy(impactMaterial);
                impactMaterial = null;
            }
        }
    }
}