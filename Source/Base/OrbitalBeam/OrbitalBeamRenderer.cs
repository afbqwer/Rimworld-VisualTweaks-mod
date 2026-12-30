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
    /// Draws the active procedural orbital beams as world-space quads. Same
    /// two-path structure as <see cref="GraserBeamRenderer"/>: above a small
    /// threshold all visible beams go into one instanced draw (per-beam matrix
    /// + storage buffer), below it one cheap DrawMesh per beam.
    ///
    /// Geometry: one plane10 stretched by the instance matrix to
    /// (quad width, 1, beam length + 2 * pad), local +Z along the beam from the
    /// sky entry toward the impact. The fragment shader derives along/lateral
    /// from vUv, so the auto-fitted quad is the clip. This renderer owns its
    /// own material and shader; nothing here references the pulse beam or the
    /// Graser beam renderer.
    /// </summary>
    internal sealed class OrbitalBeamRenderer : IDisposable
    {
        // Same late queue as the other additive light band (3179): above
        // vanilla's multiply sun shadows, fog of war and the 3177 refraction
        // band, below darkness.
        private const int RenderQueue = 3179;

        private const int InstancedThreshold = 8;

        // Graphics.DrawMeshInstanced accepts at most 1023 instances per call.
        private const int MaxInstancesPerBatch = 1023;

        // Vanilla CompOrbitalBeam places both its quads at
        // AltitudeLayer.MetaOverlays.AltitudeFor(); keep the replacement at
        // that same altitude so the beam layers over the map like the stock one.
        internal static readonly float Altitude =
            AltitudeLayer.MetaOverlays.AltitudeFor();

        private static readonly int BeamBId = Shader.PropertyToID("_BeamB");
        private static readonly int BeamCId = Shader.PropertyToID("_BeamC");
        private static readonly int BeamDId = Shader.PropertyToID("_BeamD");
        private static readonly int BeamEId = Shader.PropertyToID("_BeamE");
        private static readonly int BeamFId = Shader.PropertyToID("_BeamF");
        private static readonly int BeamGId = Shader.PropertyToID("_BeamG");
        private static readonly int BeamParamsId = Shader.PropertyToID("_BeamParams");

        private readonly List<Matrix4x4> instanceMatrices = new List<Matrix4x4>();

        // Six vec4 per beam, matching the shader:
        //   p0 (drawLength, seed, ageSec, alpha)
        //   p1 (intensity, quadWidth, pad, original beam length)
        //   p2 (head along, Props.width, landing flash, flow speed)
        //   p3 (core colour rgb, 1)
        //   p4 (halo colour rgb, 1)
        //   p5 (sky-side extension, start-edge fade length, 0, 0)
        private NVector4[] instanceParams = Array.Empty<NVector4>();

        private readonly MaterialPropertyBlock instancedProperties =
            new MaterialPropertyBlock();

        private readonly DrawProperty[] drawProperties = new DrawProperty[6];

        private Material? material;
        private ComputeBuffer? paramsBuffer;
        private int paramsBufferCapacity;
        private bool loggedDraw;
        private bool loggedInstanced;

        internal void Draw(CellRect view, List<OrbitalBeamInstance> beams)
        {
            EnsureMaterial();

            instanceMatrices.Clear();
            int count = 0;

            for (int i = beams.Count - 1; i >= 0; i--)
            {
                OrbitalBeamInstance beam = beams[i];
                if (beam.Alpha <= 0f || OutsideView(view, beam))
                {
                    continue;
                }

                instanceMatrices.Add(beam.Matrix);
                int p = count * 6;
                EnsureParamsCapacity(p + 6);
                instanceParams[p] = new NVector4(
                    beam.Length,
                    beam.Seed,
                    beam.AgeSec,
                    beam.Alpha);
                instanceParams[p + 1] = new NVector4(
                    beam.Intensity,
                    beam.QuadWidth,
                    beam.Pad,
                    beam.OrigLength);
                instanceParams[p + 2] = new NVector4(
                    beam.Head,
                    beam.Width,
                    beam.Flash,
                    beam.FlowSpeed);
                instanceParams[p + 3] = new NVector4(
                    beam.CoreR,
                    beam.CoreG,
                    beam.CoreB,
                    1f);
                instanceParams[p + 4] = new NVector4(
                    beam.HaloR,
                    beam.HaloG,
                    beam.HaloB,
                    1f);
                instanceParams[p + 5] = new NVector4(
                    beam.ExtendStart,
                    beam.StartFade,
                    0f,
                    0f);
                count++;
            }

            if (count == 0)
            {
                return;
            }

            if (count <= InstancedThreshold)
            {
                DrawIndividually(count, material);
            }
            else
            {
                DrawInstanced(count, material);
            }

            VisualTweaksLog.TraceOnce(ref loggedDraw, "Procedural orbital beams drawing.");
        }

        private void DrawIndividually(int count, Material material)
        {
            for (int i = 0; i < count; i++)
            {
                int p = i * 6;
                drawProperties[0] = DrawProperty.Vector(BeamBId, instanceParams[p]);
                drawProperties[1] = DrawProperty.Vector(BeamCId, instanceParams[p + 1]);
                drawProperties[2] = DrawProperty.Vector(BeamDId, instanceParams[p + 2]);
                drawProperties[3] = DrawProperty.Vector(BeamEId, instanceParams[p + 3]);
                drawProperties[4] = DrawProperty.Vector(BeamFId, instanceParams[p + 4]);
                drawProperties[5] = DrawProperty.Vector(BeamGId, instanceParams[p + 5]);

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
            int needed = count * 6;
            if (paramsBuffer == null || paramsBufferCapacity < needed)
            {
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
                    paramsBuffer.SetData(instanceParams, offset * 6, 0, batch * 6);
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
                "Procedural orbital beams instanced batch active (" + count + ").");
        }

        private static bool OutsideView(CellRect view, OrbitalBeamInstance beam)
        {
            float radius = beam.Radius;
            return beam.CenterX + radius < view.minX
                || beam.CenterX - radius > view.maxX
                || beam.CenterZ + radius < view.minZ
                || beam.CenterZ - radius > view.maxZ;
        }

        [MemberNotNull(nameof(material))]
        private void EnsureMaterial()
        {
            if (material != null)
            {
                return;
            }

            ShaderDef? def = OrbitalBeamBridge.BeamShaderDef;
            if (def == null)
            {
                throw new InvalidOperationException(
                    "Orbital beam shader def is not available.");
            }

            Shader shader = (Shader)def;
            if (shader == null)
            {
                throw new InvalidOperationException(
                    "Orbital beam shader is not compiled.");
            }

            material = new Material(shader)
            {
                name = "VisualTweaksOrbitalBeamMat",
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
