using System;
using System.Collections.Generic;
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
    /// M2 unified 3D presenter for the whole beam family, used while IsoRim's 3D
    /// view is on. One instance per map, registered once through
    /// <see cref="Beam3DSeam.CreatePresenter"/> / <see cref="Beam3DSeam.ResolveMuzzleHeight"/>.
    ///
    /// Reads only the pure EffectModels (the same values the lab fixtures feed
    /// their renderer):
    ///   * DrawPulse   (pulse / pulse-compat / VGE pulse / VWEL): one camera-facing
    ///                 ribbon + a separate vertical impact-flare billboard (M1).
    ///   * DrawGraser  (vanilla Graser sweep / VFES wide / AM cloud / VGE
    ///                 sustained anticraft): one volumetric ribbon from the muzzle
    ///                 height to the sweep head + a vertical welding-arc billboard
    ///                 at the head (VisualTweaks3DGraser / VisualTweaks3DGraserFlare).
    ///   * DrawOrbital (orbital strike): a 16-sided vertical column mesh wrapped by
    ///                 the volumetric shader (VisualTweaks3DOrbital) + a horizontal
    ///                 ground decal for the furnace / rings / star burst
    ///                 (VisualTweaks3DOrbitalGround).
    ///
    /// All matrices are built in drawn space by the pure Beam3D math (true
    /// heights divided by IsoRim's HeightSquash); stacked-floor endpoints are
    /// placed directly through IsoRimFloors3D.Place, with no Api.DrawnMatrix
    /// wrap.
    /// Depth tested, no depth write, additive, queue 3151 (IsoRimAdd bucket).
    /// A failure throws to the base layer, which logs once and falls back to the
    /// 2D presenter for that family for the session.
    /// </summary>
    internal sealed class BeamPresenter3D : IBeam3DPresenter
    {
        private const string PulseShaderDefName = "VisualTweaks3DBeam";
        private const string ImpactShaderDefName = "VisualTweaks3DImpact";
        private const string GraserShaderDefName = "VisualTweaks3DGraser";
        private const string GraserFlareShaderDefName = "VisualTweaks3DGraserFlare";
        private const string OrbitalShaderDefName = "VisualTweaks3DOrbital";
        private const string OrbitalGroundShaderDefName = "VisualTweaks3DOrbitalGround";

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
        // Graser 3D layout extras (slots 11, 12).
        private static readonly int SustainId = Shader.PropertyToID("_Sustain");
        private static readonly int CloudId = Shader.PropertyToID("_Cloud");
        // Orbital 3D layout.
        private static readonly int OrbitalBId = Shader.PropertyToID("_OrbitalB");
        private static readonly int OrbitalCId = Shader.PropertyToID("_OrbitalC");
        private static readonly int OrbitalDId = Shader.PropertyToID("_OrbitalD");
        private static readonly int OrbitalEId = Shader.PropertyToID("_OrbitalE");
        private static readonly int OrbitalFId = Shader.PropertyToID("_OrbitalF");
        private static readonly int OrbitalShapeId = Shader.PropertyToID("_OrbitalShape");
        private static readonly int OrbitalViewId = Shader.PropertyToID("_OrbitalView");

        private readonly DrawProperty[] pulseProps = new DrawProperty[7];
        private readonly DrawProperty[] pulseFlareProps = new DrawProperty[7];
        private readonly DrawProperty[] graserProps = new DrawProperty[7];
        private readonly DrawProperty[] graserFlareProps = new DrawProperty[7];
        private readonly DrawProperty[] orbitalColumnProps = new DrawProperty[7];
        private readonly DrawProperty[] orbitalGroundProps = new DrawProperty[7];

        private Material? pulseMaterial;
        private Material? pulseImpactMaterial;
        private Material? graserMaterial;
        private Material? graserFlareMaterial;
        private Material? orbitalMaterial;
        private Material? orbitalGroundMaterial;
        private Mesh? columnMesh;

        private bool loggedPulseDraw;
        private bool loggedPulseImpactDraw;
        private bool loggedGraserDraw;
        private bool loggedGraserFlareDraw;
        private bool loggedOrbitalDraw;
        private bool loggedOrbitalGroundDraw;

        public bool Available => IsoRimApi.ViewReady;

        // ---- pulse (M1, unchanged look) --------------------------------------

        private static bool BuildPlacedRibbon(
            float centerX,
            float centerZ,
            float dirX,
            float dirZ,
            float length,
            float startHeight,
            float endHeight,
            float startLift,
            float endLift,
            float rawEnds,
            float rawStartX,
            float rawStartZ,
            float rawEndX,
            float rawEndZ,
            float quadW,
            float pad,
            float fx,
            float fy,
            float fz,
            float squash,
            out BeamRibbon ribbon,
            out float fadeAlpha)
        {
            fadeAlpha = 1f;
            ribbon = default;
            // Raw true-space link endpoints are only authoritative on stacked
            // floors; elsewhere the legacy Center ± Dir * half derivation keeps
            // the ground path and every 2D / lab golden bit-identical.
            bool useRaw = IsoRimFloors3D.On && rawEnds > 0.5f;
            float sx, sz, ex, ez;
            if (useRaw)
            {
                sx = rawStartX;
                sz = rawStartZ;
                ex = rawEndX;
                ez = rawEndZ;
            }
            else
            {
                float half = length * 0.5f;
                sx = centerX - dirX * half;
                sz = centerZ - dirZ * half;
                ex = centerX + dirX * half;
                ez = centerZ + dirZ * half;
            }
            float sy = startHeight + startLift;
            float ey = endHeight + endLift;
            if (IsoRimFloors3D.On)
            {
                // Stacked floors: each end's raw row decides its storey. A beam
                // between two storeys becomes a real 3D diagonal ribbon between
                // their placed true-space endpoints (the pure ribbon math takes
                // arbitrary endpoints); a beam whose ends are both on hidden
                // storeys is dropped, and a peeked storey dims it by its kept share.
                Vector3 a = IsoRimFloors3D.Place(new Vector3(sx, sy, sz), out int ka);
                Vector3 b = IsoRimFloors3D.Place(new Vector3(ex, ey, ez), out int kb);
                bool shownA = IsoRimFloors3D.Shown(ka);
                bool shownB = IsoRimFloors3D.Shown(kb);
                if (!shownA && !shownB)
                {
                    return false;
                }

                float fadeA = shownA ? IsoRimFloors3D.FadeAlpha(ka) : 0f;
                float fadeB = shownB ? IsoRimFloors3D.FadeAlpha(kb) : 0f;
                fadeAlpha = Mathf.Max(fadeA, fadeB);
                if (fadeAlpha <= 0.001f)
                {
                    return false;
                }

                sx = a.x;
                sy = a.y;
                sz = a.z;
                ex = b.x;
                ey = b.y;
                ez = b.z;
            }

            return BeamRibbonMath.BuildRibbonBetween(
                sx, sy, sz, ex, ey, ez, quadW, pad, fx, fy, fz, squash, out ribbon);
        }

        public void DrawPulse(Map map, in OverlayFrame frame, PulseBeamModel model)
        {
            EnsureMaterial(ref pulseMaterial, PulseShaderDefName, "VisualTweaks3DBeamMat");
            Material mat = pulseMaterial!;

            PulseBeamLook look = PulseBeamLooks.Read();
            UpdatePulseMaterial(mat, look);

            float squash = Squash();
            BeamRibbonMath.CameraForward(
                IsoRimApi.ViewPitch,
                IsoRimApi.ViewYaw,
                out float fx,
                out float fy,
                out float fz);

            if (!BuildPlacedRibbon(
                    model.CenterX,
                    model.CenterZ,
                    model.DirX,
                    model.DirZ,
                    model.Length,
                    model.MuzzleHeight,
                    model.ImpactHeight,
                    model.StartLift,
                    model.EndLift,
                    model.RawEnds,
                    model.StartX,
                    model.StartZ,
                    model.EndX,
                    model.EndZ,
                    model.QuadWidth,
                    model.Pad,
                    fx,
                    fy,
                    fz,
                    squash,
                    out BeamRibbon ribbon,
                    out float fade))
            {
                return;
            }

            // The placed ribbon matrix is already in IsoRim drawn space (placed
            // rows < groundRows, true heights / squash): no DrawnMatrix wrap.
            Matrix4x4 drawn = ToUnityMatrix(ribbon.Matrix);
            float alpha = model.Alpha * fade;

            float crossStyle = model.HollowCore > 0.5f
                ? 2f
                : (model.Sandwich > 0.5f ? 1f : 0f);

            pulseProps[0] = DrawProperty.Vector(BeamBId, new NVector4(
                ribbon.Length3D, model.Seed, model.T, model.AnimAge));
            pulseProps[1] = DrawProperty.Vector(BeamCId, new NVector4(
                model.Intensity, model.QuadWidth, model.Pad, alpha));
            pulseProps[2] = DrawProperty.Vector(BeamDId, new NVector4(
                model.DirX, model.DirZ, model.Sustain, model.WidthScale));
            pulseProps[3] = DrawProperty.Vector(BeamEId, new NVector4(
                model.StartEdgeFade, model.EndEdgeFade, model.SpikeByT, crossStyle));
            pulseProps[4] = DrawProperty.Vector(BeamFId, new NVector4(
                model.CoreR, model.CoreG, model.CoreB, model.UseCoreColor));
            pulseProps[5] = DrawProperty.Vector(BeamAxisId, new NVector4(
                ribbon.AxisX, ribbon.AxisY, ribbon.AxisZ, ribbon.Length3D));
            pulseProps[6] = DrawProperty.Vector(BeamSideId, new NVector4(
                ribbon.SideX, ribbon.SideY, ribbon.SideZ, model.QuadWidth));

            Graphics.DrawMesh(
                MeshPool.plane10,
                drawn,
                mat,
                0,
                null,
                0,
                new DrawPropertyBlock(pulseProps));

            VisualTweaksLog.TraceOnce(ref loggedPulseDraw, "Pulse beam 3D presenter drawing (VisualTweaks3DBeam).");

            DrawPulseImpactFlare(ribbon, model, look, fx, fy, fz, squash, alpha);
        }

        private void DrawPulseImpactFlare(
            in BeamRibbon ribbon,
            PulseBeamModel model,
            PulseBeamLook look,
            float fx,
            float fy,
            float fz,
            float squash,
            float alpha)
        {
            float half = BeamRibbonMath.ImpactFlareHalfSize(look.ArcSize, look.ImpactSize, model.WidthScale);
            if (!BeamRibbonMath.BuildImpactFlare(
                    ribbon.EndX, ribbon.EndY, ribbon.EndZ, fx, fy, fz, squash, half, out float[] flare))
            {
                return;
            }

            EnsureMaterial(ref pulseImpactMaterial, ImpactShaderDefName, "VisualTweaks3DImpactMat");
            Material im = pulseImpactMaterial!;
            UpdatePulseMaterial(im, look);

            // ribbon.End is already placed onto the impact's storey: no wrap.
            Matrix4x4 drawnFlare = ToUnityMatrix(flare);

            pulseFlareProps[0] = DrawProperty.Vector(BeamBId, new NVector4(
                0f, model.Seed, model.T, model.AnimAge));
            pulseFlareProps[1] = DrawProperty.Vector(BeamCId, new NVector4(
                model.Intensity, half, 0f, alpha));
            pulseFlareProps[2] = DrawProperty.Vector(BeamDId, new NVector4(
                model.Sustain, 0f, 0f, model.WidthScale > 0f ? model.WidthScale : 1f));
            pulseFlareProps[3] = DrawProperty.Vector(BeamEId, new NVector4(
                0f, 0f, model.SpikeByT, 0f));
            pulseFlareProps[4] = DrawProperty.Vector(BeamFId, new NVector4(
                model.CoreR, model.CoreG, model.CoreB, model.UseCoreColor));
            pulseFlareProps[5] = DrawProperty.Vector(BeamAxisId, new NVector4(0f, 0f, 1f, 1f));
            pulseFlareProps[6] = DrawProperty.Vector(BeamSideId, new NVector4(1f, 0f, 0f, 1f));

            Graphics.DrawMesh(
                MeshPool.plane10,
                drawnFlare,
                im,
                0,
                null,
                0,
                new DrawPropertyBlock(pulseFlareProps));

            VisualTweaksLog.TraceOnce(ref loggedPulseImpactDraw, "Pulse beam 3D impact flare drawing (VisualTweaks3DImpact).");
        }

        private static void UpdatePulseMaterial(Material mat, PulseBeamLook look)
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

        // ---- graser sweep family ----------------------------------------------

        /// <summary>
        /// Volumetric 3D graser beam: a camera-facing ribbon from the muzzle
        /// height to the sweep head, finished by a vertical welding-arc billboard
        /// at the head. Shares the ribbon math of the pulse beam, but owns its
        /// own 3D fragment shaders (VisualTweaks3DGraser / VisualTweaks3DGraserFlare)
        /// and its own 18-slot material layout (see the shader header).
        /// </summary>
        public void DrawGraser(Map map, in OverlayFrame frame, GraserBeamModel model)
        {
            EnsureMaterial(ref graserMaterial, GraserShaderDefName, "VisualTweaks3DGraserMat");
            Material mat = graserMaterial!;

            GraserBeamLook look = GraserBeamLooks.Read();
            UpdateGraserMaterial(mat, look);

            float squash = Squash();
            BeamRibbonMath.CameraForward(
                IsoRimApi.ViewPitch,
                IsoRimApi.ViewYaw,
                out float fx,
                out float fy,
                out float fz);

            if (!BuildPlacedRibbon(
                    model.CenterX,
                    model.CenterZ,
                    model.DirX,
                    model.DirZ,
                    model.Length,
                    model.MuzzleHeight,
                    model.HeadHeight,
                    model.StartLift,
                    model.EndLift,
                    model.RawEnds,
                    model.StartX,
                    model.StartZ,
                    model.EndX,
                    model.EndZ,
                    model.QuadWidth,
                    model.Pad,
                    fx,
                    fy,
                    fz,
                    squash,
                    out BeamRibbon ribbon,
                    out float fade))
            {
                return;
            }

            // Already in IsoRim drawn space (placed rows): no DrawnMatrix wrap.
            Matrix4x4 drawn = ToUnityMatrix(ribbon.Matrix);
            float ws = model.WidthScale > 0f ? model.WidthScale : 1f;

            graserProps[0] = DrawProperty.Vector(BeamBId, new NVector4(
                ribbon.Length3D, model.Seed, model.AgeSecs, model.Alpha * fade));
            graserProps[1] = DrawProperty.Vector(BeamCId, new NVector4(
                model.Intensity, model.QuadWidth, model.Pad, model.CloudEnabled ? 1f : 0f));
            graserProps[2] = DrawProperty.Vector(BeamDId, new NVector4(
                model.DirX, model.DirZ, ws, 0f));
            graserProps[3] = DrawProperty.Vector(BeamEId, new NVector4(
                model.CoreR, model.CoreG, model.CoreB, 1f));
            graserProps[4] = DrawProperty.Vector(BeamFId, new NVector4(
                model.StartEdgeFade, model.EndEdgeFade, 0f, 0f));
            graserProps[5] = DrawProperty.Vector(BeamAxisId, new NVector4(
                ribbon.AxisX, ribbon.AxisY, ribbon.AxisZ, ribbon.Length3D));
            graserProps[6] = DrawProperty.Vector(BeamSideId, new NVector4(
                ribbon.SideX, ribbon.SideY, ribbon.SideZ, model.QuadWidth));

            Graphics.DrawMesh(
                MeshPool.plane10,
                drawn,
                mat,
                0,
                null,
                0,
                new DrawPropertyBlock(graserProps));

            VisualTweaksLog.TraceOnce(ref loggedGraserDraw, "Graser beam 3D presenter drawing (VisualTweaks3DGraser).");

            DrawGraserHeadFlare(ribbon, model, look, fx, fy, fz, squash, ws, fade);
        }

        private void DrawGraserHeadFlare(
            in BeamRibbon ribbon,
            GraserBeamModel model,
            GraserBeamLook look,
            float fx,
            float fy,
            float fz,
            float squash,
            float ws,
            float fade)
        {
            float half = GraserBeamMath.HeadFlareHalfSize(look, model.WidthScale);
            if (!BeamRibbonMath.BuildImpactFlare(
                    ribbon.EndX, ribbon.EndY, ribbon.EndZ, fx, fy, fz, squash, half, out float[] flare))
            {
                return;
            }

            EnsureMaterial(ref graserFlareMaterial, GraserFlareShaderDefName, "VisualTweaks3DGraserFlareMat");
            Material fm = graserFlareMaterial!;
            UpdateGraserMaterial(fm, look);

            // ribbon.End is already placed onto the head's storey: no wrap.
            Matrix4x4 drawnFlare = ToUnityMatrix(flare);

            // Packing contract of VisualTweaks3DGraserFlare.frag.glsl.
            graserFlareProps[0] = DrawProperty.Vector(BeamBId, new NVector4(
                0f, model.Seed, model.AgeSecs, model.Alpha * fade));
            graserFlareProps[1] = DrawProperty.Vector(BeamCId, new NVector4(
                model.Intensity, half, 0f, 1f));
            graserFlareProps[2] = DrawProperty.Vector(BeamDId, new NVector4(
                0f, 0f, ws, 0f));
            graserFlareProps[3] = DrawProperty.Vector(BeamEId, new NVector4(
                model.CoreR, model.CoreG, model.CoreB, 1f));
            graserFlareProps[4] = DrawProperty.Vector(BeamFId, new NVector4(0f, 0f, 0f, 0f));
            graserFlareProps[5] = DrawProperty.Vector(BeamAxisId, new NVector4(0f, 0f, 1f, 1f));
            graserFlareProps[6] = DrawProperty.Vector(BeamSideId, new NVector4(1f, 0f, 0f, 1f));

            Graphics.DrawMesh(
                MeshPool.plane10,
                drawnFlare,
                fm,
                0,
                null,
                0,
                new DrawPropertyBlock(graserFlareProps));

            VisualTweaksLog.TraceOnce(ref loggedGraserFlareDraw, "Graser beam 3D welding-arc flare drawing (VisualTweaks3DGraserFlare).");
        }

        private static void UpdateGraserMaterial(Material mat, GraserBeamLook look)
        {
            float gs = look.GainScale > 0f ? look.GainScale : 1f;
            mat.SetVector(ShapeId, new Vector4(look.CoreWidth, look.SheathWidth, look.HaloWidth, look.EnergyFreq));
            mat.SetVector(FlowId, new Vector4(look.EnergySpeed, look.PulseSpacing, look.PulseSpeed, look.PulseAmt));
            mat.SetVector(TimeKId, new Vector4(look.StrikeDecay, look.EnvPow, 0f, 0f));
            mat.SetVector(GainId, new Vector4(look.CoreGain * gs, look.HaloGain * gs, gs, gs));
            mat.SetVector(EndsId, new Vector4(look.MuzzleSize, look.ImpactSize, look.FlareLen, look.FlareWidth));
            mat.SetVector(ArcId, new Vector4(look.ArcSize, look.ArcWidth, look.ArcFlicker, look.ArcGain));
            mat.SetVector(SustainId, new Vector4(look.Modulation, look.ShimmerAmt, look.ShimmerSpeed, look.StrikeBoost));
            mat.SetVector(CloudId, new Vector4(look.CloudGain, look.CloudUvScale, look.CloudScrollA, look.CloudScrollB));
            mat.SetVector(HaloColorId, new Vector4(look.HaloR, look.HaloG, look.HaloB, 1f));
        }

        // ---- orbital strike ---------------------------------------------------

        /// <summary>
        /// Orbital strike in 3D: a 16-sided vertical column (the volumetric
        /// VisualTweaks3DOrbital shader wraps the light profile around the
        /// cylinder) plus a flat ground decal for the furnace, rings and star
        /// burst. The column reaches Height true cells above the impact, so the
        /// drawn matrix is divided by HeightSquash exactly like the ribbons.
        /// </summary>
        public void DrawOrbital(Map map, in OverlayFrame frame, OrbitalBeamModel model)
        {
            float squash = Squash();
            OrbitalColumnShape shape = OrbitalBeamMath.ResolveShape(model);

            float w = model.Width > 0.2f ? model.Width : 8f;
            float landed = model.Landed ? 1f : 0f;

            // Stacked floors: the strike's raw impact row decides its storey.
            // Hidden storeys are not drawn, peeked ones dim by their kept share,
            // and a shown strike is placed onto its storey's drawn rows (column
            // and ground decal rise by the storey height, row down by the shift).
            int floor = IsoRimFloors3D.FloorOfZ(model.ImpactZ);
            if (!IsoRimFloors3D.Shown(floor))
            {
                return;
            }

            float fade = IsoRimFloors3D.FadeAlpha(floor);
            if (fade <= 0.001f)
            {
                return;
            }

            Vector3 placedImpact = IsoRimFloors3D.Place(new Vector3(model.ImpactX, 0f, model.ImpactZ));
            // Storey height plus the host thing's layout lift; LiftY = 0 keeps
            // the no-floor / no-lift path bit-identical.
            float liftY = (placedImpact.y + model.LiftY) / squash;
            float alpha = model.Alpha * fade;

            BeamRibbonMath.CameraForward(
                IsoRimApi.ViewPitch,
                IsoRimApi.ViewYaw,
                out float fx,
                out float fy,
                out float fz);

            // Ground decal first (below the column in the additive bucket).
            if (OrbitalBeamMath.BuildGroundMatrix(model, shape, squash, out float[] groundMatrix))
            {
                EnsureMaterial(ref orbitalGroundMaterial, OrbitalGroundShaderDefName, "VisualTweaks3DOrbitalGroundMat");
                Material gm = orbitalGroundMaterial!;
                UpdateOrbitalMaterial(gm, shape, fx, fy, fz);
                Matrix4x4 drawnGround = ToUnityMatrix(groundMatrix);
                if (IsoRimFloors3D.On)
                {
                    drawnGround.m13 += liftY;
                    drawnGround.m23 = placedImpact.z;
                }

                orbitalGroundProps[0] = DrawProperty.Vector(OrbitalBId, new NVector4(
                    shape.GroundHalf, model.Seed, model.AgeSec, alpha));
                orbitalGroundProps[1] = DrawProperty.Vector(OrbitalCId, new NVector4(
                    model.Intensity, w, shape.Height, shape.Progress));
                orbitalGroundProps[2] = DrawProperty.Vector(OrbitalDId, new NVector4(
                    model.Flash, model.FlowSpeed, landed, 0f));
                orbitalGroundProps[3] = DrawProperty.Vector(OrbitalEId, new NVector4(
                    model.CoreR, model.CoreG, model.CoreB, 1f));
                orbitalGroundProps[4] = DrawProperty.Vector(OrbitalFId, new NVector4(
                    model.HaloR, model.HaloG, model.HaloB, 1f));
                orbitalGroundProps[5] = DrawProperty.Vector(OrbitalShapeId, new NVector4(
                    shape.CoreBase, shape.HaloBase, shape.RingMax, shape.ImpactRadius));
                orbitalGroundProps[6] = DrawProperty.Vector(OrbitalViewId, new NVector4(fx, fy, fz, 0f));

                Graphics.DrawMesh(
                    MeshPool.plane10,
                    drawnGround,
                    gm,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(orbitalGroundProps));

                VisualTweaksLog.TraceOnce(ref loggedOrbitalGroundDraw, "Orbital strike 3D ground decal drawing (VisualTweaks3DOrbitalGround).");
            }

            if (!OrbitalBeamMath.BuildColumnMatrix(model, shape, squash, out float[] columnMatrix))
            {
                return;
            }

            EnsureColumnMesh();
            EnsureMaterial(ref orbitalMaterial, OrbitalShaderDefName, "VisualTweaks3DOrbitalMat");
            Material cm = orbitalMaterial!;
            UpdateOrbitalMaterial(cm, shape, fx, fy, fz);
            Matrix4x4 drawnColumn = ToUnityMatrix(columnMatrix);
            if (IsoRimFloors3D.On)
            {
                drawnColumn.m13 += liftY;
                drawnColumn.m23 = placedImpact.z;
            }

            orbitalColumnProps[0] = DrawProperty.Vector(OrbitalBId, new NVector4(
                shape.Radius, model.Seed, model.AgeSec, alpha));
            orbitalColumnProps[1] = DrawProperty.Vector(OrbitalCId, new NVector4(
                model.Intensity, w, shape.Height, shape.Progress));
            orbitalColumnProps[2] = DrawProperty.Vector(OrbitalDId, new NVector4(
                model.Flash, model.FlowSpeed, landed, 0f));
            orbitalColumnProps[3] = DrawProperty.Vector(OrbitalEId, new NVector4(
                model.CoreR, model.CoreG, model.CoreB, 1f));
            orbitalColumnProps[4] = DrawProperty.Vector(OrbitalFId, new NVector4(
                model.HaloR, model.HaloG, model.HaloB, 1f));
            orbitalColumnProps[5] = DrawProperty.Vector(OrbitalShapeId, new NVector4(
                shape.CoreBase, shape.HaloBase, shape.RingMax, shape.ImpactRadius));
            orbitalColumnProps[6] = DrawProperty.Vector(OrbitalViewId, new NVector4(fx, fy, fz, 0f));

            Graphics.DrawMesh(
                columnMesh!,
                drawnColumn,
                cm,
                0,
                null,
                0,
                new DrawPropertyBlock(orbitalColumnProps));

            VisualTweaksLog.TraceOnce(ref loggedOrbitalDraw, "Orbital strike 3D column drawing (VisualTweaks3DOrbital).");
        }

        private static void UpdateOrbitalMaterial(Material mat, OrbitalColumnShape shape, float fx, float fy, float fz)
        {
            mat.SetVector(OrbitalShapeId, new Vector4(
                shape.CoreBase, shape.HaloBase, shape.RingMax, shape.ImpactRadius));
            mat.SetVector(OrbitalViewId, new Vector4(fx, fy, fz, 0f));
        }

        private void EnsureColumnMesh()
        {
            if (columnMesh != null)
            {
                return;
            }

            OrbitalBeamMath.BuildUnitCylinder(
                out float[] positions,
                out float[] normals,
                out float[] uvs,
                out ushort[] indices);

            int vertCount = positions.Length / 3;
            List<Vector3> verts = new List<Vector3>(vertCount);
            List<Vector3> norms = new List<Vector3>(vertCount);
            List<Vector2> uvs2 = new List<Vector2>(vertCount);
            for (int i = 0; i < vertCount; i++)
            {
                verts.Add(new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]));
                norms.Add(new Vector3(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]));
                uvs2.Add(new Vector2(uvs[i * 2], uvs[i * 2 + 1]));
            }
            int[] tris = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                tris[i] = indices[i];
            }

            Mesh mesh = new Mesh { name = "VisualTweaks3DOrbitalColumn" };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs2);
            mesh.SetTriangles(tris, 0);
            mesh.bounds = new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(2f, 1f, 2f));
            columnMesh = mesh;
        }

        // ---- shared helpers ---------------------------------------------------

        private static float Squash()
        {
            float squash = IsoRimApi.HeightSquash;
            return squash > 1e-6f ? squash : 0.003f;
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

        private static void EnsureMaterial(ref Material? slot, string defName, string materialName)
        {
            slot ??= CreateMaterial(defName, materialName);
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
            DestroyMaterial(ref pulseMaterial);
            DestroyMaterial(ref pulseImpactMaterial);
            DestroyMaterial(ref graserMaterial);
            DestroyMaterial(ref graserFlareMaterial);
            DestroyMaterial(ref orbitalMaterial);
            DestroyMaterial(ref orbitalGroundMaterial);
            if (columnMesh != null)
            {
                UnityEngine.Object.Destroy(columnMesh);
                columnMesh = null;
            }
        }

        private static void DestroyMaterial(ref Material? mat)
        {
            if (mat != null)
            {
                UnityEngine.Object.Destroy(mat);
                mat = null;
            }
        }
    }
}