using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using UnityEngine;
using Verse;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks
{
    /// <summary>
    /// Draws the active procedural Graser sweep beams as world-space quads. Same
    /// two-path structure as the pulse beam renderer: above a small threshold
    /// all visible sweeps go into one instanced draw (per-beam matrix + storage
    /// buffer), below it one cheap DrawMesh per beam.
    ///
    /// Geometry: one plane10 stretched by the instance matrix to
    /// (quad width, 1, beam length + 2 * pad), local +Z along the beam from the
    /// muzzle to the sweep head. The fragment shader derives along/lateral from
    /// vUv, so the auto-fitted quad is the clip. The ground heat marks are drawn
    /// by HeatMarkRenderer with its own material and altitude, never here.
    /// </summary>
    internal sealed class GraserBeamRenderer : IDisposable
    {
        // Same late queue as the pulse beam (3179): above vanilla's multiply
        // sun shadows, fog of war and the 3177 refraction band (vacuum leak /
        // shockwave), below darkness — no new queue slot is occupied.
        private const int RenderQueue = 3179;

        private const int InstancedThreshold = 8;

        // Graphics.DrawMeshInstanced accepts at most 1023 instances per call.
        private const int MaxInstancesPerBatch = 1023;

        // One AltInc above the vanilla overhead motes keeps the beam on top of
        // any fleck the hit itself spawned.
        internal static readonly float Altitude =
            Altitudes.AltitudeFor(AltitudeLayer.MoteOverhead) + Altitudes.AltInc;

        // Look constants shared by every sweep, taken verbatim from the preview
        // defaults (Tools/GraserBeamPreview.html). The knobs a player tunes from
        // the Graser section — intensity, core/sheath/halo width, muzzle/head
        // radius, arc size/gain — are read from VisualTweaksSettings in
        // UpdateMaterialParameters. The core colour is not a material constant:
        // it rides per instance in vBeamE (Mote graphicData.color * instanceColor).
        private const float EnergyFreq = 0.8f;
        private const float EnergySpeed = 8f;
        private const float PulseSpacing = 2.6f;
        private const float PulseSpeed = 2.6f;
        private const float PulseAmt = 0.5f;
        private const float Modulation = 0.30f;
        private const float ShimmerAmt = 0.10f;
        private const float ShimmerSpeed = 3f;
        private const float StrikeBoost = 0.8f;
        private const float StrikeDecay = 8f;
        private const float EnvPow = 0.75f;
        private const float CoreGain = 0.90f;
        private const float HaloGain = 0.50f;
        private const float FlareLen = 0.65f;
        internal const float FlareWidth = 1.0f;
        private const float ArcWidth = 0.035f;
        private const float ArcFlicker = 0.35f;

        // Warm ember halo reference for near-neutral cores (white / cream).
        // Saturated cores derive their own hue in the shader (haloFromCore).
        private static readonly Color HaloWarm = new Color(1.00f, 0.36f, 0.18f, 1f);

        // Secondary-noise mist layer (AM graser cannon style). Textures are the
        // vanilla MoteBeam noise sprites the def references by path; the scroll
        // speeds come from the def's _ScrollSpeedA/_ScrollSpeedB via the bridge.
        private const string NoiseTextureA = "Things/Mote/BeamSecondaryNoise_A";
        private const string NoiseTextureB = "Things/Mote/BeamSecondaryNoise_B";
        private const float CloudGain = 0.35f;
        private const float CloudUvScale = 0.25f;

        // AM style widens the red core / sheath relative to the stock sweep:
        // the stock procedural core is a thin line, while the native Graser
        // Cannon's red sprite fills most of the one-cell quad. Only the AM
        // (cloud-flagged) instances get this boost; the halo and every other
        // sweep stay on the stock proportions.
        private const float AmCoreScale = 2.4f;

        private static readonly int BeamBId = Shader.PropertyToID("_BeamB");
        private static readonly int BeamCId = Shader.PropertyToID("_BeamC");
        private static readonly int BeamDId = Shader.PropertyToID("_BeamD");
        private static readonly int BeamEId = Shader.PropertyToID("_BeamE");
        private static readonly int BeamFId = Shader.PropertyToID("_BeamF");
        private static readonly int ShapeId = Shader.PropertyToID("_Shape");
        private static readonly int FlowId = Shader.PropertyToID("_Flow");
        private static readonly int SustainId = Shader.PropertyToID("_Sustain");
        private static readonly int TimeKId = Shader.PropertyToID("_TimeK");
        private static readonly int GainId = Shader.PropertyToID("_Gain");
        private static readonly int EndsId = Shader.PropertyToID("_Ends");
        private static readonly int ArcId = Shader.PropertyToID("_Arc");
        private static readonly int HaloColorId = Shader.PropertyToID("_HaloColor");
        private static readonly int CloudId = Shader.PropertyToID("_Cloud");
        private static readonly int BeamNoiseAId = Shader.PropertyToID("_BeamNoiseA");
        private static readonly int BeamNoiseBId = Shader.PropertyToID("_BeamNoiseB");
        private static readonly int BeamParamsId = Shader.PropertyToID("_BeamParams");

        // Reused every frame. No fixed cap: the draw count is bounded by the live
        // driving Motes, so the buffers grow on demand and keep their high-water
        // capacity (no per-frame allocation once warmed up).
        private readonly List<Matrix4x4> instanceMatrices = new List<Matrix4x4>();

        // Five vec4 per sweep, matching _BeamParams in the shaders:
        //   (length, seed, age, alpha),
        //   (intensity, quadW, pad, cloud) -- cloud = 1 enables the secondary-
        //       noise mist layer (AM graser cannon), 0 for every other sweep
        //   (dir.x, dir.z, 0, widthScale) -- world direction for the world-axis
        //       arc cross, and the lateral width factor (1 for the Graser sweep,
        //       2 for VGE's 2-cell-wide anticraft beam)
        //   (core.r, core.g, core.b, 1) -- effective beam colour of this Mote
        //   (startEdgeFade, endEdgeFade, coreBoost, 0) -- virtual map-edge
        //       fade lengths (0 for every in-map sweep); coreBoost > 0
        //       multiplies core/sheath width for the AM red-beam style
        private NVector4[] instanceParams = Array.Empty<NVector4>();

        private readonly MaterialPropertyBlock instancedProperties =
            new MaterialPropertyBlock();

        private readonly DrawProperty[] drawProperties = new DrawProperty[5];

        private Material? material;
        private ComputeBuffer? paramsBuffer;
        private int paramsBufferCapacity;
        private bool loggedDraw;
        private bool loggedInstanced;

        internal void Draw(CellRect view, List<GraserBeamInstance> beams)
        {
            EnsureMaterial();

            instanceMatrices.Clear();
            int count = 0;

            for (int i = beams.Count - 1; i >= 0; i--)
            {
                GraserBeamInstance beam = beams[i];
                if (beam.Alpha <= 0f || OutsideView(view, beam))
                {
                    continue;
                }

                instanceMatrices.Add(beam.Matrix);
                int p = count * 5;
                EnsureParamsCapacity(p + 5);
                instanceParams[p] = new NVector4(
                    beam.Length,
                    beam.Seed,
                    beam.AgeSecs,
                    beam.Alpha);
                instanceParams[p + 1] = new NVector4(
                    beam.Intensity,
                    beam.QuadWidth,
                    beam.Pad,
                    beam.Cloud);
                instanceParams[p + 2] = new NVector4(
                    beam.DirX,
                    beam.DirZ,
                    0f,
                    beam.WidthScale);
                instanceParams[p + 3] = new NVector4(
                    beam.CoreR,
                    beam.CoreG,
                    beam.CoreB,
                    1f);
                instanceParams[p + 4] = new NVector4(
                    beam.StartEdgeFade,
                    beam.EndEdgeFade,
                    beam.Cloud > 0.5f ? AmCoreScale : 0f,
                    0f);
                count++;
            }

            if (count == 0)
            {
                return;
            }

            UpdateMaterialParameters(material);

            if (count <= InstancedThreshold)
            {
                DrawIndividually(count, material);
            }
            else
            {
                DrawInstanced(count, material);
            }

            VisualTweaksLog.TraceOnce(ref loggedDraw, "Procedural Graser beams drawing.");
        }

        private void DrawIndividually(int count, Material material)
        {
            for (int i = 0; i < count; i++)
            {
                int p = i * 5;
                drawProperties[0] = DrawProperty.Vector(BeamBId, instanceParams[p]);
                drawProperties[1] = DrawProperty.Vector(BeamCId, instanceParams[p + 1]);
                drawProperties[2] = DrawProperty.Vector(BeamDId, instanceParams[p + 2]);
                drawProperties[3] = DrawProperty.Vector(BeamEId, instanceParams[p + 3]);
                drawProperties[4] = DrawProperty.Vector(BeamFId, instanceParams[p + 4]);

                IsoRimAdapter.DrawSingleMesh(
                    MeshPool.plane10,
                    instanceMatrices[i],
                    material,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(drawProperties));
            }
        }

        private void EnsureParamsCapacity(int needed)
        {
            if (instanceParams.Length >= needed)
            {
                return;
            }

            int size = Math.Max(16, instanceParams.Length);
            while (size < needed)
            {
                size *= 2;
            }

            instanceParams = new NVector4[size];
        }

        private void DrawInstanced(int count, Material material)
        {
            int needed = count * 5;
            if (paramsBuffer == null || paramsBufferCapacity < needed)
            {
                // Grow on demand; only the used prefix is written each frame.
                // 16-byte stride = one vec4.
                paramsBuffer?.Dispose();
                int capacity = Math.Max(64, paramsBufferCapacity);
                while (capacity < needed)
                {
                    capacity *= 2;
                }

                paramsBuffer = new ComputeBuffer(capacity, 16);
                paramsBufferCapacity = capacity;
                instancedProperties.SetBuffer(BeamParamsId, paramsBuffer);
            }

            if (count <= MaxInstancesPerBatch)
            {
                paramsBuffer.SetData(instanceParams, 0, 0, needed);

                Graphics.DrawMeshInstanced(
                    MeshPool.plane10,
                    0,
                    material,
                    instanceMatrices,
                    instancedProperties);
            }
            else
            {
                // Split oversized batches; each chunk's parameter slice is uploaded
                // at buffer offset 0 so instance index 0 matches chunk row 0.
                for (int offset = 0; offset < count; offset += MaxInstancesPerBatch)
                {
                    int batch = Math.Min(MaxInstancesPerBatch, count - offset);
                    paramsBuffer.SetData(instanceParams, offset * 5, 0, batch * 5);
                    List<Matrix4x4> chunk = instanceMatrices.GetRange(offset, batch);
                    Graphics.DrawMeshInstanced(
                        MeshPool.plane10,
                        0,
                        material,
                        chunk,
                        instancedProperties);
                }
            }

            VisualTweaksLog.TraceOnce(
                ref loggedInstanced,
                "Procedural Graser beams instanced batch active (" + count + " sweeps).");
        }

        private static bool OutsideView(CellRect view, GraserBeamInstance beam)
        {
            float radius = beam.Radius;
            return beam.CenterX + radius < view.minX
                || beam.CenterX - radius > view.maxX
                || beam.CenterZ + radius < view.minZ
                || beam.CenterZ - radius > view.maxZ;
        }

        private static void UpdateMaterialParameters(Material material)
        {
            float coreW = VisualTweaksSettings.graserCoreWidth;
            float sheathW = VisualTweaksSettings.graserSheathWidth;
            float haloW = VisualTweaksSettings.graserHaloWidth;
            float muzzle = VisualTweaksSettings.graserMuzzleSize;
            float impact = VisualTweaksSettings.graserImpactSize;

            // Vanilla Mote_GraserBeamBase carries _Intensity = 2 in its shader
            // parameters; scale every gain relative to that stock value.
            float gainScale = GraserBeamBridge.MoteIntensity * 0.5f;

            material.SetVector(ShapeId, new Vector4(coreW, sheathW, haloW, EnergyFreq));
            material.SetVector(FlowId, new Vector4(EnergySpeed, PulseSpacing, PulseSpeed, PulseAmt));
            material.SetVector(SustainId, new Vector4(Modulation, ShimmerAmt, ShimmerSpeed, StrikeBoost));
            material.SetVector(TimeKId, new Vector4(StrikeDecay, EnvPow, 0f, 0f));
            material.SetVector(GainId, new Vector4(
                CoreGain * gainScale,
                HaloGain * gainScale,
                gainScale,
                gainScale));
            material.SetVector(EndsId, new Vector4(muzzle, impact, FlareLen, FlareWidth));
            material.SetVector(ArcId, new Vector4(
                VisualTweaksSettings.graserArcSize,
                ArcWidth,
                ArcFlicker,
                VisualTweaksSettings.graserArcGain));
            material.SetVector(HaloColorId, new Vector4(HaloWarm.r, HaloWarm.g, HaloWarm.b, 1f));
            material.SetVector(CloudId, new Vector4(
                CloudGain,
                CloudUvScale,
                GraserBeamBridge.AmCloudScrollA,
                GraserBeamBridge.AmCloudScrollB));
        }

        [MemberNotNull(nameof(material))]
        private void EnsureMaterial()
        {
            if (material != null)
            {
                return;
            }

            ShaderDef? def = GraserBeamBridge.BeamShaderDef;
            if (def == null)
            {
                throw new InvalidOperationException(
                    "Graser beam shader def is not available.");
            }

            Shader shader = (Shader)def;
            if (shader == null)
            {
                throw new InvalidOperationException(
                    "Graser beam shader is not compiled.");
            }

            material = new Material(shader)
            {
                name = "VisualTweaksGraserBeamMat",
                renderQueue = RenderQueue,
            };

            // Vanilla MoteBeam secondary-noise sprites, bound once. They are
            // only sampled for sweeps whose per-instance cloud flag is set
            // (AM graser cannon); other sweeps ignore them. Missing textures
            // leave the shader's black default (no cloud) instead of failing.
            try
            {
                Texture2D? noiseA = ContentFinder<Texture2D>.Get(NoiseTextureA, false);
                Texture2D? noiseB = ContentFinder<Texture2D>.Get(NoiseTextureB, false);
                if (noiseA != null)
                {
                    material.SetTexture(BeamNoiseAId, noiseA);
                }

                if (noiseB != null)
                {
                    material.SetTexture(BeamNoiseBId, noiseB);
                }
            }
            catch (Exception ex)
            {
                Log.WarningOnce(
                    "[Visual Tweaks] Graser secondary-noise textures unavailable; "
                        + "cloud layer disabled: " + ex.Message,
                    0x5A19);
            }
        }

        public void Dispose()
        {
            if (paramsBuffer != null)
            {
                paramsBuffer.Dispose();
                paramsBuffer = null;
                paramsBufferCapacity = 0;
            }

            if (material != null)
            {
                UnityEngine.Object.Destroy(material);
                material = null;
            }
        }
    }
}
