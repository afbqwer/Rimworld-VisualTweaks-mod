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
    /// Draws the live ground heat marks (from both the sweeping beam and the
    /// pulse beam) as small additive quads. Each mark is one plane10 stretched
    /// to a square of 2.4 * heat radius centred on the mark; the fragment shader
    /// computes the cooling ember from the per-mark age and seed, so no texture
    /// is sampled.
    ///
    /// Same late queue as the beams (3179). By default the marks sit just above
    /// the low-plant layer (grass, bushes) so low vegetation does not hide the
    /// embers (see heatMarkAbovePlants); switched off, they fall back to the
    /// floor slot below filth / plants / pawns. The map mesh writes depth, so
    /// trees, walls, pawns and other Building-layer things still occlude the
    /// marks while shadows and fog of war stay below them.
    /// </summary>
    internal sealed class HeatMarkRenderer : IDisposable
    {
        private const int RenderQueue = 3179;
        private const int InstancedThreshold = 8;

        // The shader's visible mark ends at r <= 1.10 * size (its outline term
        // tops out at 1.10), and it returns zero past r = 1.2 * size before any
        // noise is evaluated. The quad side is therefore 2.4 * size: any larger
        // would only add fully transparent fragments and overdraw.
        private const float QuadSizeFactor = 2.4f;
        // Floor slot: below filth, buildings, plants and pawns.
        internal static readonly float GroundAltitude =
            Altitudes.AltitudeFor(AltitudeLayer.FloorEmplacement) + Altitudes.AltInc;

        // Above low-plant slot: lifted several AltInc over LowPlant (grass,
        // bushes, most farm crops). A single AltInc was enough to pass the depth
        // test but visually indistinguishable; 4 keeps the embers clearly on top
        // of low plants while staying well under MoteLow / Building, so trees
        // (TreeBase also uses Building), walls and pawns still occlude by depth.
        private const float AbovePlantsLiftIncs = 4f;
        internal static readonly float AbovePlantsAltitude =
            Altitudes.AltitudeFor(AltitudeLayer.LowPlant)
            + Altitudes.AltInc * AbovePlantsLiftIncs;

        private static readonly int HeatAId = Shader.PropertyToID("_HeatA");
        private static readonly int HeatKId = Shader.PropertyToID("_HeatK");
        private static readonly int HeatParamsId = Shader.PropertyToID("_HeatParams");

        // Reused every frame. The layer caps the live mark count (see
        // HeatMarkLayer.MaxHeatMarks) so one instanced draw always covers them.
        private readonly List<Matrix4x4> instanceMatrices = new List<Matrix4x4>();

        // One vec4 per mark: age (seconds), seed, size scale, unused.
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
            List<HeatMark> marks,
            int nowTick,
            float realtime)
        {
            EnsureMaterial();

            float size = Math.Max(VisualTweaksSettings.heatMarkSize, 0.02f);
            float cool = Math.Max(VisualTweaksSettings.heatMarkCool, 0.05f);
            float gain = VisualTweaksSettings.heatMarkGain;

            float altitude = VisualTweaksSettings.heatMarkAbovePlants
                ? AbovePlantsAltitude
                : GroundAltitude;

            instanceMatrices.Clear();
            int count = 0;

            for (int i = 0; i < marks.Count; i++)
            {
                HeatMark mark = marks[i];
                float age = mark.AgeSeconds(nowTick, realtime);
                if (age >= cool)
                {
                    continue;
                }

                float sizeScale = mark.SizeScale > 0f ? mark.SizeScale : 1f;
                float markSize = size * sizeScale;
                float quadSize = markSize * QuadSizeFactor;
                float radius = markSize * 1.2f;
                if (mark.X + radius < view.minX
                    || mark.X - radius > view.maxX
                    || mark.Z + radius < view.minZ
                    || mark.Z - radius > view.maxZ)
                {
                    continue;
                }

                // Under IsoRim the ember lies on its floor at a real height over
                // it (a few centimetres on bare ground, a little higher when it
                // should read through low plants), instead of the 2D altitude.
                if (IsoRimAdapter.Active)
                {
                    float trueHeight = VisualTweaksSettings.heatMarkAbovePlants
                        ? IsoRimAdapter.HeatPlantLift
                        : IsoRimAdapter.HeatGroundLift;
                    instanceMatrices.Add(IsoRimAdapter.FlatMatrix(
                        mark.X,
                        mark.Z,
                        trueHeight,
                        Quaternion.identity,
                        new Vector3(quadSize, 1f, quadSize)));
                }
                else
                {
                    instanceMatrices.Add(Matrix4x4.TRS(
                        new Vector3(mark.X, altitude, mark.Z),
                        Quaternion.identity,
                        new Vector3(quadSize, 1f, quadSize)));
                }

                EnsureParamsCapacity(count + 1);
                instanceParams[count] = new NVector4(age, mark.Seed, sizeScale, 0f);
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

            VisualTweaksLog.TraceOnce(ref loggedDraw, "Heat marks drawing.");
        }

        private void DrawIndividually(int count, Material material)
        {
            for (int i = 0; i < count; i++)
            {
                drawProperties[0] = DrawProperty.Vector(HeatAId, instanceParams[i]);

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
                "Heat marks instanced batch active (" + count + " marks).");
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
                    "Heat mark shader def is not available.");
            }

            material = new Material((Shader)def)
            {
                name = "VisualTweaksHeatMarkMat",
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
