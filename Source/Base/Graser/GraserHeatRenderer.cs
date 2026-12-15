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
    /// Draws the residual ground heat marks deposited along a Graser sweep as
    /// small additive quads. Each mark is one plane10 stretched to a square of
    /// 2.4 * heat radius centred on the mark; the fragment shader computes the
    /// cooling ember from the per-mark age and seed, so no texture is sampled.
    ///
    /// Same late queue as the beams (3179) but at a ground altitude below
    /// filth / buildings / pawns: the map mesh writes depth, so pawns and walls
    /// occlude the marks while shadows and fog of war stay below them.
    /// </summary>
    internal sealed class GraserHeatRenderer : IDisposable
    {
        private const int RenderQueue = 3179;
        private const int InstancedThreshold = 8;

        // The shader's visible mark ends at r <= 1.10 * size (its outline term
        // tops out at 1.10), and it returns zero past r = 1.2 * size before any
        // noise is evaluated. The quad side is therefore 2.4 * size: any larger
        // would only add fully transparent fragments and overdraw.
        private const float QuadSizeFactor = 2.4f;
        internal static readonly float Altitude =
            Altitudes.AltitudeFor(AltitudeLayer.FloorEmplacement) + Altitudes.AltInc;

        private static readonly int HeatAId = Shader.PropertyToID("_HeatA");
        private static readonly int HeatKId = Shader.PropertyToID("_HeatK");
        private static readonly int HeatParamsId = Shader.PropertyToID("_HeatParams");

        // Reused every frame. The layer caps the live mark count (see
        // GraserBeamLayer.MaxHeatMarks) so one instanced draw always covers them.
        private readonly List<Matrix4x4> instanceMatrices = new List<Matrix4x4>();

        // One vec4 per mark: age (seconds), seed, unused, unused.
        private NVector4[] instanceParams = Array.Empty<NVector4>();

        private readonly MaterialPropertyBlock instancedProperties =
            new MaterialPropertyBlock();

        private readonly DrawProperty[] drawProperties = new DrawProperty[1];

        private Material? material;
        private ComputeBuffer? paramsBuffer;
        private int paramsBufferCapacity;
        private bool loggedDraw;
        private bool loggedInstanced;

        internal void Draw(
            CellRect view,
            List<GraserHeatMark> marks,
            int nowTick,
            float realtime)
        {
            EnsureMaterial();

            float size = Math.Max(VisualTweaksSettings.graserHeatSize, 0.02f);
            float cool = Math.Max(VisualTweaksSettings.graserHeatCool, 0.05f);
            float gain = VisualTweaksSettings.graserHeatGain;
            float quadSize = size * QuadSizeFactor;
            float radius = size * 1.2f;

            instanceMatrices.Clear();
            int count = 0;

            for (int i = 0; i < marks.Count; i++)
            {
                GraserHeatMark mark = marks[i];
                float age = mark.AgeSeconds(nowTick, realtime);
                if (age >= cool)
                {
                    continue;
                }

                if (mark.X + radius < view.minX
                    || mark.X - radius > view.maxX
                    || mark.Z + radius < view.minZ
                    || mark.Z - radius > view.maxZ)
                {
                    continue;
                }

                instanceMatrices.Add(Matrix4x4.TRS(
                    new Vector3(mark.X, Altitude, mark.Z),
                    Quaternion.identity,
                    new Vector3(quadSize, 1f, quadSize)));

                EnsureParamsCapacity(count + 1);
                instanceParams[count] = new NVector4(age, mark.Seed, 0f, 0f);
                count++;
            }

            if (count == 0)
            {
                return;
            }

            material.SetVector(HeatKId, new Vector4(size, cool, gain, 0f));

            if (count <= InstancedThreshold)
            {
                DrawIndividually(count, material);
            }
            else
            {
                DrawInstanced(count, material);
            }

            VisualTweaksLog.TraceOnce(ref loggedDraw, "Graser heat marks drawing.");
        }

        private void DrawIndividually(int count, Material material)
        {
            for (int i = 0; i < count; i++)
            {
                drawProperties[0] = DrawProperty.Vector(HeatAId, instanceParams[i]);

                Graphics.DrawMesh(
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
            if (paramsBuffer == null || paramsBufferCapacity < count)
            {
                paramsBuffer?.Dispose();
                int capacity = Math.Max(64, paramsBufferCapacity);
                while (capacity < count)
                {
                    capacity *= 2;
                }

                paramsBuffer = new ComputeBuffer(capacity, 16);
                paramsBufferCapacity = capacity;
                instancedProperties.SetBuffer(HeatParamsId, paramsBuffer);
            }

            paramsBuffer.SetData(instanceParams, 0, 0, count);

            Graphics.DrawMeshInstanced(
                MeshPool.plane10,
                0,
                material,
                instanceMatrices,
                instancedProperties);

            VisualTweaksLog.TraceOnce(
                ref loggedInstanced,
                "Graser heat marks instanced batch active (" + count + " marks).");
        }

        [MemberNotNull(nameof(material))]
        private void EnsureMaterial()
        {
            if (material != null)
            {
                return;
            }

            ShaderDef? def = GraserBeamBridge.HeatShaderDef;
            if (def == null)
            {
                throw new InvalidOperationException(
                    "Graser heat shader def is not available.");
            }

            material = new Material((Shader)def)
            {
                name = "VisualTweaksGraserHeatMat",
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
