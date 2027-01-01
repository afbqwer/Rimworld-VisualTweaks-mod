using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.ColdMist3D;
using VisualTweaks.Gas3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using IsoRimApi = global::IsoRim.Api;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// Shared draw for one M4 ground-hugging cold mist volume
    /// (VisualTweaks3DColdMist). Owns the material, the noise atlas texture and
    /// the dynamic view-slice meshes; consumed by <see cref="ColdMistPresenter3D"/>
    /// for the room temperature mask and by <see cref="GasPresenter3D"/> for the
    /// AO water mist channel that rides with the 3D gas field.
    ///
    /// Geometry is a shallow stack of GROUND-PARALLEL integration slices
    /// (GasVolumeMath.BuildSliceMesh, 8 slices over the ~0.55-cell mist box):
    /// the box is thin vertically and wide in x/z, so vertical is the axis worth
    /// sampling — every ray entering the top face crosses all 8 planes. Each
    /// slice is depth-tested on its own so walls clip the haze at their real
    /// position, and the fill cost is far below the 32-slice gas volume. The
    /// noise field is the mist's own gradient-noise atlas (ColdMistNoise, 6
    /// bilinear taps per fragment) reproducing the 2D cold mist vapour:
    /// domain-warped curled edges, in-place churn with no global drift, one
    /// silhouette across all slices.
    /// </summary>
    internal sealed class ColdMistVolumeDraw
    {
        private const string ShaderDefName = "VisualTweaks3DColdMist";
        private const string MaterialName = "VisualTweaks3DColdMistMat";

        /// <summary>
        /// Shared with the gas volume (one translucent-volume slot, no extra key):
        /// above terrain/objects, below IsoRim's Blend (3050), lighting overlay
        /// (3099/3100) and fog. Same-queue draws sort by camera depth.
        /// </summary>
        private const int RenderQueue = 2991;

        private const int PropCount = 13;

        private static readonly int ParamsId = Shader.PropertyToID("_Params");
        private static readonly int Params2Id = Shader.PropertyToID("_Params2");
        private static readonly int Params3Id = Shader.PropertyToID("_Params3");
        private static readonly int Params4Id = Shader.PropertyToID("_Params4");
        private static readonly int Params5Id = Shader.PropertyToID("_Params5");
        private static readonly int Params6Id = Shader.PropertyToID("_Params6");
        private static readonly int ColdVolumeId = Shader.PropertyToID("_ColdVolume");
        private static readonly int ColdLookAId = Shader.PropertyToID("_ColdLookA");
        private static readonly int ColdLookBId = Shader.PropertyToID("_ColdLookB");
        private static readonly int ColdLookCId = Shader.PropertyToID("_ColdLookC");
        private static readonly int ColdThinId = Shader.PropertyToID("_ColdThin");
        private static readonly int ColdThickId = Shader.PropertyToID("_ColdThick");
        private static readonly int ColdBoxId = Shader.PropertyToID("_ColdBox");

        private static readonly int ColdMaskId = Shader.PropertyToID("_ColdMask");
        private static readonly int ColdMaskPrevId = Shader.PropertyToID("_ColdMaskPrev");
        private static readonly int NoiseTexId = Shader.PropertyToID("_NoiseTex");

        private readonly DrawProperty[] props = new DrawProperty[PropCount];
        private readonly float[] volumeMatrix = new float[16];
        private readonly List<IsoRimFloors3D.FloorSlice> slices = new List<IsoRimFloors3D.FloorSlice>();

        private Material? material;
        private Mesh? mesh;
        private Texture2D? noiseTexture;
        private bool loggedDraw;

        /// <summary>
        /// Submits one cold mist volume. Returns false when the model has no mist
        /// content inside its window (or the mask texture is missing).
        /// Stacked floors: the baked mask window spans raw map rows, so the stack
        /// is drawn as one piece per SHOWN storey it overlaps. Each piece rises
        /// from that storey's floor (true base = storey height), sits on that
        /// storey's drawn rows (z - shift), and folds the shift back into the
        /// mask uv offset so the mask is read at the raw cell it was baked from.
        /// Hidden storeys are skipped; peeked storeys dim by their kept share.
        /// Without floors (or a null map) this is one piece identical to the
        /// original draw.
        /// </summary>
        public bool Submit(Map? map, ColdMistVolumeModel model, Texture? maskCur, Texture? maskPrev)
        {
            if (model == null || maskCur == null)
            {
                return false;
            }

            if (model.ContentW <= 0 || model.ContentH <= 0)
            {
                return false;
            }

            material ??= CreateMaterial();
            mesh ??= BuildMesh();
            Material mat = material;

            ColdMist3DLook look = ColdMist3DLooks.Default;
            float topHeight = ColdMistVolumeMath.EffectiveTopHeight(model, IsoRimApi.WallHeight, look);
            float squash = Squash();

            int drawMinX = model.OriginX + Math.Max(0, model.ContentMinX);
            int drawMinZ = model.OriginZ + Math.Max(0, model.ContentMinZ);
            int drawW = Math.Max(1, Math.Min(model.ContentW, model.Width - Math.Max(0, model.ContentMinX)));
            int drawH = Math.Max(1, Math.Min(model.ContentH, model.Height - Math.Max(0, model.ContentMinZ)));

            int sliceCount = IsoRimFloors3D.SliceByFloor(map, drawMinZ, drawH, slices);
            if (sliceCount <= 0)
            {
                return false;
            }

            float texW = Mathf.Max(model.TexW, 1);
            float texH = Mathf.Max(model.TexH, 1);
            float invW = 1f / texW;
            float invH = 1f / texH;

            // World -> uv offset of the mask texel origin. The AO density texture
            // covers its Origin window, so the window origin is subtracted; the
            // room temperature mask is full-map sized (one texel per map cell) and
            // maps world cell (x, z) to texel (x, z) directly.
            float uvOriginX = model.FullMapMask ? 0f : model.OriginX;
            float uvOriginZ = model.FullMapMask ? 0f : model.OriginZ;
            float uvPrevX = model.FullMapMask ? 0f : model.PrevOriginX;
            float uvPrevZ = model.FullMapMask ? 0f : model.PrevOriginZ;

            mat.SetTexture(ColdMaskId, maskCur);
            mat.SetTexture(ColdMaskPrevId, maskPrev ?? maskCur);
            mat.SetTexture(NoiseTexId, noiseTexture ??= CreateNoiseTexture());

            float opacity = Mathf.Max(model.Opacity, 0f);
            float scale = Mathf.Max(model.Scale, 0.05f);
            float speed = Mathf.Max(model.Speed, 0f);

            // Base (once per frame): the look / drift / coverage slots are slice-independent.
            props[1] = DrawProperty.Vector(Params2Id, new NVector4(
                model.StartNorm,
                model.FullNorm,
                Mathf.Clamp01(model.Coverage),
                model.Mode));
            props[4] = DrawProperty.Vector(Params5Id, new NVector4(
                Mathf.Clamp01(model.Fade), model.DriftX, model.DriftZ, 0f));
            props[5] = DrawProperty.Vector(Params6Id, new NVector4(
                model.DriftVelX, model.DriftVelZ, model.SincePublish, 0f));
            props[7] = DrawProperty.Vector(ColdLookAId, new NVector4(
                look.DensityGain, look.Extinction, look.FallExp, look.ThinReach));
            props[8] = DrawProperty.Vector(ColdLookBId, new NVector4(
                look.NoiseFreq, look.ShearPerHeight, look.EvolveSpeed, look.WarpAmount));
            props[9] = DrawProperty.Vector(ColdLookCId, new NVector4(
                look.TopCarve, look.EdgeFadeCells, 0f, 0f));
            props[10] = DrawProperty.Vector(ColdThinId, new NVector4(
                look.ThinR, look.ThinG, look.ThinB, 1f));
            props[11] = DrawProperty.Vector(ColdThickId, new NVector4(
                look.ThickR, look.ThickG, look.ThickB, 1f));

            bool drew = false;
            for (int i = 0; i < sliceCount; i++)
            {
                IsoRimFloors3D.FloorSlice s = slices[i];
                Mesh slab = mesh!;
                float placedZ = s.RawZ - s.Shift;
                ColdMistVolumeMath.BuildVolumeMatrix(
                    drawMinX,
                    placedZ,
                    drawW,
                    s.Rows,
                    topHeight,
                    squash,
                    volumeMatrix);
                volumeMatrix[13] = s.Height / squash;

                // Already in IsoRim drawn space (placed rows, base at storey height).
                Matrix4x4 drawn = ToUnityMatrix(volumeMatrix);

                float uvShift = s.Shift * invH;
                props[0] = DrawProperty.Vector(ParamsId, new NVector4(
                    model.Time, opacity * s.Fade, scale, speed));
                props[2] = DrawProperty.Vector(Params3Id, new NVector4(
                    invW, invH, -uvOriginX * invW, -uvOriginZ * invH + uvShift));
                props[3] = DrawProperty.Vector(Params4Id, new NVector4(
                    invW, invH, -uvPrevX * invW, -uvPrevZ * invH + uvShift));
                props[6] = DrawProperty.Vector(ColdVolumeId, new NVector4(
                    topHeight, topHeight / ColdMist3DLooks.SliceCount, 0f, 0f));
                props[12] = DrawProperty.Vector(ColdBoxId, new NVector4(
                    drawMinX, drawMinX + drawW, placedZ, placedZ + s.Rows));

                Graphics.DrawMesh(
                    slab,
                    drawn,
                    mat,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(props.AsSpan()));
                drew = true;
            }

            if (drew)
            {
                VisualTweaksLog.TraceOnce(ref loggedDraw, "Cold mist 3D volume drawing (VisualTweaks3DColdMist).");
            }

            return drew;
        }

        // ---- mesh & material ---------------------------------------------------

        private Material CreateMaterial()
        {
            ShaderDef? def = DefDatabase<ShaderDef>.GetNamedSilentFail(ShaderDefName);
            if (def == null)
            {
                throw new InvalidOperationException(
                    "Shader def '" + ShaderDefName + "' is not available (IsoRim/Defs not mounted?).");
            }

            if (!Waylith.Rendering.ShaderRegistry.TryResolve(ShaderDefName, out Waylith.Rendering.Shader? engineShader)
                || engineShader == null
                || engineShader.HasErrors)
            {
                throw new InvalidOperationException(
                    "Shader '" + ShaderDefName + "' failed to compile or parse.");
            }

            return new Material((Shader)def)
            {
                name = MaterialName,
                renderQueue = RenderQueue,
            };
        }

        private static Mesh BuildMesh()
        {
            GasVolumeMath.BuildSliceMesh(
                ColdMist3DLooks.SliceCount,
                out float[] positions,
                out ushort[] indices);

            int vertCount = positions.Length / 3;
            List<Vector3> verts = new List<Vector3>(vertCount);
            for (int i = 0; i < vertCount; i++)
            {
                verts.Add(new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]));
            }

            int[] tris = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                tris[i] = indices[i];
            }

            Mesh built = new Mesh { name = "VisualTweaks3DColdMistSlab" };
            built.SetVertices(verts);
            built.SetTriangles(tris, 0);
            built.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), new Vector3(1.04f, 1.04f, 1.04f));
            return built;
        }

        private static Texture2D CreateNoiseTexture()
        {
            byte[] pixels = ColdMistNoise.BuildPixels();
            Color32[] colors = new Color32[pixels.Length / 4];
            for (int i = 0; i < colors.Length; i++)
            {
                int p = i * 4;
                colors[i] = new Color32(pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]);
            }

            Texture2D tex = new Texture2D(ColdMistNoise.Size, ColdMistNoise.Size, TextureFormat.RGBA32, true, true)
            {
                name = "VisualTweaks3DColdMistNoise",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
            };
            tex.SetPixels32(colors);
            tex.Apply(true, false);
            return tex;
        }

        private static float Squash()
        {
            float squash = IsoRimApi.HeightSquash;
            return squash > 1e-6f ? squash : 0.003f;
        }

        private static Matrix4x4 ToUnityMatrix(float[] c)
        {
            Matrix4x4 m = default;
            m.m00 = c[0]; m.m10 = c[1]; m.m20 = c[2]; m.m30 = c[3];
            m.m01 = c[4]; m.m11 = c[5]; m.m21 = c[6]; m.m31 = c[7];
            m.m02 = c[8]; m.m12 = c[9]; m.m22 = c[10]; m.m32 = c[11];
            m.m03 = c[12]; m.m13 = c[13]; m.m23 = c[14]; m.m33 = c[15];
            return m;
        }

        public void Dispose()
        {
            if (material != null)
            {
                UnityEngine.Object.Destroy(material);
                material = null;
            }

            if (mesh != null)
            {
                UnityEngine.Object.Destroy(mesh);
                mesh = null;
            }

            if (noiseTexture != null)
            {
                UnityEngine.Object.Destroy(noiseTexture);
                noiseTexture = null;
            }
        }
    }

    /// <summary>
    /// M4 3D presenter for the low-temperature room cold mist, used while
    /// IsoRim's 3D view is on. One process-wide instance (registered through
    /// <see cref="ColdMist3DSeam"/>). It turns the flat 2D room-temperature
    /// sheet into a thin, ground-hugging 3D mist volume
    /// (VisualTweaks3DColdMist, mode 0) built from camera-aligned slices with a
    /// real height, a noise-carved top and per-slice depth testing.
    ///
    /// A failure throws to ColdMist3DRuntime, which latches 3D off and the Base
    /// renderer falls back to the original 2D quad.
    /// </summary>
    internal sealed class ColdMistPresenter3D : IColdMist3DPresenter
    {
        private readonly ColdMistVolumeDraw volumeDraw = new ColdMistVolumeDraw();

        public bool Available => IsoRimApi.ViewReady;

        public bool Draw(Map map, ColdMistVolumeModel model, ColdMist3DTextures textures)
        {
            if (model == null || textures == null)
            {
                return false;
            }

            return volumeDraw.Submit(map, model, textures.MaskCur, textures.MaskPrev);
        }

        public void Dispose()
        {
            volumeDraw.Dispose();
        }
    }
}
