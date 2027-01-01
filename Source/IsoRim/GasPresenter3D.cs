using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.Gas3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using IsoRimApi = global::IsoRim.Api;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// M4 3D presenter for the volumetric gas field, used while IsoRim's 3D
    /// view is on. One process-wide instance (registered through
    /// <see cref="Gas3DSeam"/>).
    ///
    /// Reads the pure <see cref="GasVolumeModel"/> snapshot plus the density
    /// textures the Base gas renderer already baked for its 2D path, and draws
    /// the shared integration slab mesh (GasVolumeMath.BuildSliceMesh, 96
    /// horizontal slices top-to-bottom). The shader turns the per-cell column
    /// density into a true 3D cloud with height, billows and lighting in TRUE
    /// space; each slice is depth-tested on its own. The slab quad is narrowed
    /// to the tight non-empty gas footprint recorded at upload time, so the
    /// empty rest of the window pays no slice fragments.
    ///
    /// Alpha blend, depth tested, no depth write, queue 3000 (below IsoRim's
    /// lighting overlay 3099/3100 so night/indoor shading still applies).
    /// A failure throws to Gas3DRuntime, which latches 3D off and the Base
    /// renderer falls back to the 2D gas quad.
    /// </summary>
    internal sealed class GasPresenter3D : IGas3DPresenter
    {
        private const string ShaderDefName = "VisualTweaks3DGas";
        private const string MaterialName = "VisualTweaks3DGasMat";

        /// <summary>Gas layer queue: above terrain/objects, below IsoRim's 3099/3100 light pass and fog.</summary>
        private const int RenderQueue = 3000;

        private const int PropCount = 16;

        private static readonly int SmokeColorId = Shader.PropertyToID("_SmokeColor");
        private static readonly int ToxColorId = Shader.PropertyToID("_ToxColor");
        private static readonly int RotColorId = Shader.PropertyToID("_RotColor");
        private static readonly int DustColorId = Shader.PropertyToID("_DustColor");
        private static readonly int ParamsId = Shader.PropertyToID("_Params");
        private static readonly int Params2Id = Shader.PropertyToID("_Params2");
        private static readonly int Params3Id = Shader.PropertyToID("_Params3");
        private static readonly int Params4Id = Shader.PropertyToID("_Params4");
        private static readonly int Params6Id = Shader.PropertyToID("_Params6");
        private static readonly int Params7Id = Shader.PropertyToID("_Params7");
        private static readonly int Params9Id = Shader.PropertyToID("_Params9");
        private static readonly int Params10Id = Shader.PropertyToID("_Params10");
        private static readonly int Params11Id = Shader.PropertyToID("_Params11");
        private static readonly int GasVolumeId = Shader.PropertyToID("_GasVolume");
        private static readonly int GasLookAId = Shader.PropertyToID("_GasLookA");
        private static readonly int GasLookBId = Shader.PropertyToID("_GasLookB");

        private static readonly int GasTexCurId = Shader.PropertyToID("_GasTexCur");
        private static readonly int GasTexPrevId = Shader.PropertyToID("_GasTexPrev");
        private static readonly int GasTexWideCurId = Shader.PropertyToID("_GasTexWideCur");
        private static readonly int GasTexWidePrevId = Shader.PropertyToID("_GasTexWidePrev");
        private static readonly int WindTexId = Shader.PropertyToID("_WindTex");

        private readonly DrawProperty[] props = new DrawProperty[PropCount];
        private readonly float[] volumeMatrix = new float[16];
        private readonly List<IsoRimFloors3D.FloorSlice> slices = new List<IsoRimFloors3D.FloorSlice>();

        private Material? material;
        private Mesh? mesh;
        private ColdMistVolumeDraw? mistDraw;
        private bool loggedDraw;

        public bool Available => IsoRimApi.ViewReady;

        public bool Draw(Map map, GasVolumeModel model, GasVolumeTextures textures)
        {
            if (model == null || textures == null)
            {
                return false;
            }

            // No gas in the window: AO water mist may still be present on its
            // own; draw just its shallow cold mist slab (if any).
            if (model.ContentW <= 0 || model.ContentH <= 0 || textures.GasCur == null)
            {
                return DrawMistOnly(map, model, textures);
            }

            material ??= CreateMaterial();
            Mesh slab = mesh ??= BuildMesh();
            Material mat = material;

            Gas3DLook look = Gas3DLooks.Default;
            float topHeight = GasVolumeMath.EffectiveTopHeight(model, IsoRimApi.WallHeight, look);
            float squash = Squash();

            // Reused buffer: BuildVolumeMatrix overwrites all 16 entries and the
            // result is copied into the value-type matrix right below.
            int drawMinX = model.OriginX + Math.Max(0, model.ContentMinX);
            int drawMinZ = model.OriginZ + Math.Max(0, model.ContentMinZ);
            int drawW = Math.Max(1, Math.Min(model.ContentW, model.Width - model.ContentMinX));
            int drawH = Math.Max(1, Math.Min(model.ContentH, model.Height - model.ContentMinZ));

            // Stacked floors (IsoRim.Floors / IsoRimZ FloorLayout): the baked gas
            // window spans raw map rows, which on a floor map includes the row
            // bands of every storey. The slab is therefore split into one piece
            // per SHOWN storey it overlaps: each piece rises from that storey's
            // floor (y = storey height + height01 * ceiling), sits on that
            // storey's drawn rows (z - shift), and re-maps the texture lookup
            // from drawn rows back to raw rows through the uv offset uniform
            // (params6/7 .z += shift / texH) so the density field is read at the
            // same raw cell it was baked from. Hidden storeys are skipped and
            // peeked storeys dim by their kept share (folded into the opacity).
            // The uv offset lives in the .w components (params6/7 .w += shift / texH).
            // Without floors this is one piece identical to the original draw.
            int sliceCount = IsoRimFloors3D.SliceByFloor(map, drawMinZ, drawH, slices);
            bool drewGas = false;

            float texW = Mathf.Max(model.TexW, 1);
            float texH = Mathf.Max(model.TexH, 1);
            float scale = Mathf.Max(model.Scale, 0.05f);
            float flowX = Mathf.Max(model.FlowSpanX, 1f);
            float flowZ = Mathf.Max(model.FlowSpanZ, 1f);

            // Current / previous density textures. Missing previous or wide
            // textures fall back to the current one, matching the 2D path.
            Texture2D gasPrev = textures.GasPrev ?? textures.GasCur;
            Texture2D wideCur = textures.WideCur ?? textures.GasCur;
            Texture2D widePrev = textures.WidePrev ?? wideCur;
            Texture2D wind = textures.Wind ?? textures.GasCur;

            mat.SetTexture(GasTexCurId, textures.GasCur);
            mat.SetTexture(GasTexPrevId, gasPrev);
            mat.SetTexture(GasTexWideCurId, wideCur);
            mat.SetTexture(GasTexWidePrevId, widePrev);
            mat.SetTexture(WindTexId, wind);

            props[0] = DrawProperty.Vector(SmokeColorId, new NVector4(
                Gas3DLooks.SmokeR, Gas3DLooks.SmokeG, Gas3DLooks.SmokeB, 1f));
            props[1] = DrawProperty.Vector(ToxColorId, new NVector4(
                Gas3DLooks.ToxR, Gas3DLooks.ToxG, Gas3DLooks.ToxB, 1f));
            props[2] = DrawProperty.Vector(RotColorId, new NVector4(
                Gas3DLooks.RotR, Gas3DLooks.RotG, Gas3DLooks.RotB, 1f));
            props[3] = DrawProperty.Vector(DustColorId, new NVector4(
                Gas3DLooks.DustR, Gas3DLooks.DustG, Gas3DLooks.DustB, 1f));
            props[4] = DrawProperty.Vector(ParamsId, new NVector4(
                Mathf.Clamp01(model.Fade), 2.6f, Mathf.Max(model.Opacity, 0f), model.Time));
            props[5] = DrawProperty.Vector(Params2Id, new NVector4(
                texW, texH, model.AmbientVelX, model.AmbientVelZ));
            props[6] = DrawProperty.Vector(Params3Id, new NVector4(
                1.1f / scale, 0.35f, Mathf.Clamp01(model.Detail), 0f));
            props[7] = DrawProperty.Vector(Params4Id, new NVector4(
                Mathf.Clamp01(model.Blur), Mathf.Max(model.Faint, 0f), model.Cloudy ? 1f : 0f,
                Mathf.Clamp01(model.Sharpen)));
            props[8] = DrawProperty.Vector(Params6Id, new NVector4(
                1f / texW, 1f / texH, -model.OriginX / texW, -model.OriginZ / texH));
            props[9] = DrawProperty.Vector(Params7Id, new NVector4(
                1f / texW, 1f / texH, -model.PrevOriginX / texW, -model.PrevOriginZ / texH));
            props[10] = DrawProperty.Vector(Params9Id, new NVector4(
                model.NoiseMode, model.Animation, model.SincePublish, model.DrawDust ? 1f : 0f));
            props[11] = DrawProperty.Vector(Params10Id, new NVector4(1f / flowX, 1f / flowZ, 0f, 0f));
            props[12] = DrawProperty.Vector(Params11Id, new NVector4(
                model.AmbientDx, model.AmbientDz, 0f, 0f));
            props[13] = DrawProperty.Vector(GasVolumeId, new NVector4(
                topHeight, topHeight / Gas3DLooks.SliceCount, 0f, 0f));
            props[14] = DrawProperty.Vector(GasLookAId, new NVector4(
                look.DensityGain, look.Extinction, look.ThinTop, 0f));
            props[15] = DrawProperty.Vector(GasLookBId, new NVector4(
                look.NoiseFreqY, look.EvolveSpeed, look.LightGain, look.ScatterGain));

            float fade01 = Mathf.Clamp01(model.Fade);
            float opacity = Mathf.Max(model.Opacity, 0f);
            float shiftUvH = 1f / texH;
            for (int i = 0; i < sliceCount; i++)
            {
                IsoRimFloors3D.FloorSlice s = slices[i];
                float placedZ = s.RawZ - s.Shift;
                GasVolumeMath.BuildVolumeMatrix(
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

                // Raw cell = drawn row + storey shift: fold that into the world->uv
                // offset of both the current and previous baked windows.
                // Peek keep scales the gas opacity (Params.z drives extinction /
                // column energy in VisualTweaks3DGas.frag); Params.x is the plain
                // publish crossfade and must stay unscaled (same split as ColdMist).
                float uvShift = s.Shift * shiftUvH;
                props[4] = DrawProperty.Vector(ParamsId, new NVector4(
                    fade01, 2.6f, opacity * s.Fade, model.Time));
                props[8] = DrawProperty.Vector(Params6Id, new NVector4(
                    1f / texW, shiftUvH, -model.OriginX / texW, -model.OriginZ / texH + uvShift));
                props[9] = DrawProperty.Vector(Params7Id, new NVector4(
                    1f / texW, shiftUvH, -model.PrevOriginX / texW, -model.PrevOriginZ / texH + uvShift));

                Graphics.DrawMesh(
                    slab,
                    drawn,
                    mat,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(props.AsSpan()));
                drewGas = true;
            }

            // AO water mist rides along as a separate shallow, ground-hugging
            // cold mist slab (cold mist shader, density mode). Drawn after the
            // gas volume; its queue 3005 keeps the same order in-game.
            if (model.Mist != null
                && textures.MistCur != null
                && model.Mist.ContentW > 0
                && model.Mist.ContentH > 0)
            {
                mistDraw ??= new ColdMistVolumeDraw();
                mistDraw.Submit(map, model.Mist, textures.MistCur, textures.MistPrev ?? textures.MistCur);
            }

            if (drewGas)
            {
                VisualTweaksLog.TraceOnce(ref loggedDraw, "Gas 3D presenter drawing (VisualTweaks3DGas).");
            }

            return drewGas || (model.Mist != null && textures.MistCur != null);
        }

        private bool DrawMistOnly(Map map, GasVolumeModel model, GasVolumeTextures textures)
        {
            if (model.Mist == null
                || textures.MistCur == null
                || model.Mist.ContentW <= 0
                || model.Mist.ContentH <= 0)
            {
                return false;
            }

            mistDraw ??= new ColdMistVolumeDraw();
            return mistDraw.Submit(map, model.Mist, textures.MistCur, textures.MistPrev ?? textures.MistCur);
        }

        // ---- mesh & material ---------------------------------------------------

        private static Mesh BuildMesh()
        {
            GasVolumeMath.BuildSliceMesh(
                Gas3DLooks.SliceCount,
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

            Mesh built = new Mesh { name = "VisualTweaks3DGasSlab" };
            built.SetVertices(verts);
            built.SetTriangles(tris, 0);
            built.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), new Vector3(1.04f, 1.04f, 1.04f));
            return built;
        }

        private static Material CreateMaterial()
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

        // ---- helpers ------------------------------------------------------------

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

            if (mistDraw != null)
            {
                mistDraw.Dispose();
                mistDraw = null;
            }
        }
    }
}