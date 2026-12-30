using System.Diagnostics.CodeAnalysis;
using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks
{
    /// <summary>
    /// Draws the active procedural beams as world-space quads. Above a small
    /// threshold all visible beams go into one instanced draw: the per-beam quad
    /// transform (rebuilt every frame from the driving Mote's live transform)
    /// rides in the instance matrix and the animated values travel through a
    /// per-instance storage buffer. Below the threshold the renderer keeps one
    /// cheap DrawMesh per beam. Same two-path structure as the spark renderer,
    /// with four vec4 per instance.
    ///
    /// Geometry: one 1x1 plane10 stretched by the instance matrix to
    /// (quad width, 1, beam length + 2 * pad), local +Z along the beam. The
    /// fragment shader derives the beam-local coordinates from vUv, so the quad
    /// itself is the clip: pixels outside the auto-fitted rectangle never run.
    /// </summary>
    internal sealed class BeamRenderer : IDisposable
    {
        // Queue 3179: above vanilla's multiply-blended sun shadows (SunShadow 3170
        // and the object drop shadows SunShadowFade 3175), so a shadow band never
        // darkens the beam — it is emitted light, not a surface. This also clears
        // fog of war / terrain curtain (3175), gravship shadow (3176), distortion
        // (3178) and the opaque frame composites at 3177 (vacuum leak, shockwave,
        // shield ripple), and stays below darkness (3180). Running after 3177 is
        // why a shockwave can never erase a band of the beam: the refraction
        // replaces pixels with a pre-beam grab, so additive light must come last.
        // Additive blend comes from the ShaderDef.
        private const int RenderQueue = 3179;

        // Same break-even as the sparks: the instanced setup has a fixed cost in
        // the low microsecond range, a single beam is cheaper with DrawMesh.
        private const int InstancedThreshold = 8;

        // Graphics.DrawMeshInstanced accepts at most 1023 instances per call.
        private const int MaxInstancesPerBatch = 1023;

        // One AltInc above the vanilla overhead motes keeps the beam on top of any
        // fleck the hit itself spawned. Waylith orders transparent draws inside a
        // queue by camera depth, so altitude is the only ordering knob.
        internal static readonly float Altitude =
            Altitudes.AltitudeFor(AltitudeLayer.MoteOverhead) + Altitudes.AltInc;

        // Look constants shared by every shot, taken verbatim from the preview
        // defaults (Tools/BeamPreview.html). The knobs a player tunes from the
        // settings page — core/halo width, endpoint radii, brightness, lifetime,
        // palette — are read from VisualTweaksSettings in UpdateMaterialParameters.
        private const float Modulation = 0.35f;
        private const float EnergyFreq = 0.9f;
        private const float EnergySpeed = 5f;
        private const float PulseSpacing = 3f;
        private const float PulseSpeed = 2.5f;
        private const float PulseAmt = 0.35f;
        private const float DecayPow = 1.8f;
        private const float FlashBoost = 0.9f;
        private const float CoreGain = 1.6f;
        private const float HaloGain = 1f;
        // Sandwich cross-section shared with Tools/BeamPreview.html: the
        // coloured sheath and low-luminance outer rim around the white core.
        private const float SheathWidth = 0.105f;
        private const float SheathGain = 1f;
        private const float OuterWidth = 0.20f;
        private const float OuterGain = 1f;
        private const float MuzzleGain = 1f;
        private const float ImpactGain = 1f;
        private const float FlareLen = 0.65f;
        internal const float FlareWidth = 1.1f;

        // White world-axis-aligned cross flash at the impact point (preview
        // defaults from Tools/BeamPreview.html). The cross arms follow the map
        // axes, not the beam; ArcSize also feeds the quad auto-fit.
        internal const float ArcSize = 0.42f;
        internal const float ArcWidth = 0.032f;
        internal const float ArcFlicker = 0.25f;
        internal const float ArcGain = 1.2f;

        private static readonly int BeamBId = Shader.PropertyToID("_BeamB");
        private static readonly int BeamCId = Shader.PropertyToID("_BeamC");
        private static readonly int BeamDId = Shader.PropertyToID("_BeamD");
        private static readonly int BeamEId = Shader.PropertyToID("_BeamE");
        private static readonly int BeamFId = Shader.PropertyToID("_BeamF");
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
        private static readonly int BeamParamsId = Shader.PropertyToID("_BeamParams");

        // Reused every frame. No fixed cap: the draw count is bounded by the live
        // driving Motes, so the buffers grow on demand and keep their high-water
        // capacity (no per-frame allocation once warmed up).
        private readonly List<Matrix4x4> instanceMatrices = new List<Matrix4x4>();

        // Five vec4 per beam, matching _BeamParams in the shaders:
        //   (length, seed, t, age), (intensity, quadW, pad, alpha),
        //   (dir.x, dir.z, sustain, widthScale), (startEdgeFade, endEdgeFade,
        //   spikeByT, sandwich), (core.r, core.g, core.b, useCore) -- world
        //   direction for the world-axis cross, the sustained flag (1 holds
        //   instead of decaying), the lateral scale (1 for the pulse beam, 2 for
        //   VGE's 2-cell-wide ship beams), virtual map-edge fade lengths in xy,
        //   a spike-clock flag in z (1 = normalised t, VEF lasers / configurable
        //   pulse defs) and the per-instance cross-section style code in w
        //   (0 = default two-layer, 1 = sandwich sheath + dark rim, 2 = hollow
        //   dark core with bright edge rails + halo), and
        //   a per-instance core colour with its enable flag (third-party lasers).
        private NVector4[] instanceParams = Array.Empty<NVector4>();

        private readonly MaterialPropertyBlock instancedProperties =
            new MaterialPropertyBlock();

        // Small-count path. The engine copies this span straight into its
        // property arena, with no MaterialPropertyBlock dictionary in between.
        private readonly DrawProperty[] drawProperties = new DrawProperty[5];

        private Material? material;
        private ComputeBuffer? paramsBuffer;
        private int paramsBufferCapacity;
        private bool loggedDraw;
        private bool loggedInstanced;

        internal void Draw(
            CellRect view,
            List<BeamInstance> beams,
            int nowTick)
        {
            EnsureMaterial();

            instanceMatrices.Clear();
            int count = 0;

            for (int i = beams.Count - 1; i >= 0; i--)
            {
                BeamInstance beam = beams[i];
                float age = beam.AgeSeconds(nowTick);
                if (age >= beam.Life)
                {
                    // The layer owns expiry; an entry still here is either kept
                    // alive by its driving Mote or about to be pruned there.
                    continue;
                }

                if (OutsideView(view, beam))
                {
                    continue;
                }

                float t = Mathf.Clamp01(age * beam.InvLife);

                // Animation clock passed to the shader. Normally the real age;
                // a weapon override's TimeScale slows it (3 = the whole pulse
                // animation plays over 3x the wall time) while t stays the
                // normalised lifetime progress driving the decay envelope.
                float timeScale = beam.TimeScale > 0f ? beam.TimeScale : 1f;
                float animAge = age / timeScale;

                instanceMatrices.Add(beam.Matrix);
                int p = count * 5;
                EnsureParamsCapacity(p + 5);
                instanceParams[p] = new NVector4(
                    beam.Length,
                    beam.Seed,
                    t,
                    animAge);
                instanceParams[p + 1] = new NVector4(
                    beam.Intensity,
                    beam.QuadWidth,
                    beam.Pad,
                    beam.Alpha);
                instanceParams[p + 2] = new NVector4(
                    beam.DirX,
                    beam.DirZ,
                    beam.Sustain,
                    beam.WidthScale);
                // _BeamE.w is the cross-section style code: 0 = default two-layer
                // pulse, 1 = sandwich sheath/rim, 2 = hollow dark core with edge
                // rails and halo (hollow takes precedence over sandwich).
                float crossStyle = beam.HollowCore > 0.5f
                    ? 2f
                    : (beam.Sandwich > 0.5f ? 1f : 0f);
                instanceParams[p + 3] = new NVector4(
                    beam.StartEdgeFade,
                    beam.EndEdgeFade,
                    beam.SpikeByT,
                    crossStyle);
                instanceParams[p + 4] = new NVector4(
                    beam.CoreR,
                    beam.CoreG,
                    beam.CoreB,
                    beam.UseCoreColor);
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

            VisualTweaksLog.TraceOnce(ref loggedDraw, "Procedural beams drawing.");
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
                "Procedural beams instanced batch active (" + count + " beams).");
        }

        private static bool OutsideView(CellRect view, BeamInstance beam)
        {
            float radius = beam.Radius;
            return beam.CenterX + radius < view.minX
                || beam.CenterX - radius > view.maxX
                || beam.CenterZ + radius < view.minZ
                || beam.CenterZ - radius > view.maxZ;
        }

        private static void UpdateMaterialParameters(Material material)
        {
            float coreW = VisualTweaksSettings.beamCoreWidth;
            float haloW = VisualTweaksSettings.beamHaloWidth;
            float muzzle = VisualTweaksSettings.beamMuzzleSize;
            float impact = VisualTweaksSettings.beamImpactSize;

            material.SetVector(ShapeId, new Vector4(coreW, haloW, Modulation, EnergyFreq));
            material.SetVector(FlowId, new Vector4(EnergySpeed, PulseSpacing, PulseSpeed, PulseAmt));
            material.SetVector(TimeKId, new Vector4(DecayPow, FlashBoost, 0f, 0f));
            material.SetVector(GainId, new Vector4(CoreGain, HaloGain, MuzzleGain, ImpactGain));
            material.SetVector(EndsId, new Vector4(muzzle, impact, FlareLen, FlareWidth));
            material.SetVector(ArcId, new Vector4(ArcSize, ArcWidth, ArcFlicker, ArcGain));
            material.SetVector(SheathId, new Vector4(SheathWidth, SheathGain, OuterWidth, OuterGain));

            Palette(VisualTweaksSettings.beamPalette, out Color core, out Color sheath, out Color outer, out Color halo);
            material.SetVector(CoreColorId, new Vector4(core.r, core.g, core.b, 1f));
            material.SetVector(SheathColorId, new Vector4(sheath.r, sheath.g, sheath.b, 1f));
            material.SetVector(OuterColorId, new Vector4(outer.r, outer.g, outer.b, 1f));
            material.SetVector(HaloColorId, new Vector4(halo.r, halo.g, halo.b, 1f));
        }

        /// <summary>
        /// Palette table from Tools/BeamPreview.html: core, coloured sheath,
        /// darker same-hue outer rim and halo. Cyan is the default: a white core
        /// with a cool blue sheath/halo. Gold reproduces the warm cream / amber
        /// / deep ember rim seen in the Fray dvd_LaserFlareA / dvd_SniperFlareA
        /// sprites (the grey-black FastBulletBeamA casing is intentionally not
        /// used, since additive light turns it muddy).
        /// </summary>
        internal static void Palette(
            BeamPalette palette,
            out Color core,
            out Color sheath,
            out Color outer,
            out Color halo)
        {
            switch (palette)
            {
                case BeamPalette.Gamma:
                    core = new Color(0.98f, 1.00f, 0.86f, 1f);
                    sheath = new Color(0.46f, 0.95f, 0.42f, 1f);
                    outer = new Color(0.09f, 0.25f, 0.08f, 1f);
                    halo = new Color(0.30f, 0.90f, 0.36f, 1f);
                    break;
                case BeamPalette.Violet:
                    core = new Color(0.96f, 0.88f, 1.00f, 1f);
                    sheath = new Color(0.68f, 0.38f, 1.00f, 1f);
                    outer = new Color(0.20f, 0.08f, 0.36f, 1f);
                    halo = new Color(0.52f, 0.24f, 1.00f, 1f);
                    break;
                case BeamPalette.Gold:
                    core = new Color(1.00f, 0.97f, 0.88f, 1f);
                    sheath = new Color(0.985f, 0.69f, 0.46f, 1f);
                    outer = new Color(0.34f, 0.13f, 0.08f, 1f);
                    halo = new Color(1.00f, 0.55f, 0.28f, 1f);
                    break;
                default:
                    core = new Color(0.90f, 0.98f, 1.00f, 1f);
                    sheath = new Color(0.20f, 0.72f, 1.00f, 1f);
                    outer = new Color(0.035f, 0.14f, 0.34f, 1f);
                    halo = new Color(0.14f, 0.55f, 1.00f, 1f);
                    break;
            }
        }

        [MemberNotNull(nameof(material))]
        private void EnsureMaterial()
        {
            if (material != null)
            {
                return;
            }

            ShaderDef? def = BeamBridge.BeamShaderDef;
            if (def == null)
            {
                throw new InvalidOperationException(
                    "Beam shader def is not available.");
            }

            Shader shader = (Shader)def;
            if (shader == null)
            {
                throw new InvalidOperationException(
                    "Beam shader is not compiled.");
            }

            material = new Material(shader)
            {
                name = "VisualTweaksBeamMat",
                renderQueue = RenderQueue,
            };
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
