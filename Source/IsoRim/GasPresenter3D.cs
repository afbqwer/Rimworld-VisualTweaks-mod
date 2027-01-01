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
    /// a camera-aligned integration stack (GasVolumeMath.BuildViewSliceMesh):
    /// 24 planes perpendicular to the camera forward axis, near -> far, each
    /// sized to the gas box cross-section at its depth and depth-tested on its
    /// own so walls / pawns clip the volume at the depth where they stand. The
    /// fragment stage evaluates animated 3D billows at true-space (x, height, z)
    /// from a 4x4 slice noise atlas (tri-linear 3D fbm in 4 texture taps per
    /// slice instead of 40 hashes), with Beer-Lambert integration per slice.
    /// The box is narrowed to the tight non-empty gas footprint recorded at
    /// upload time, so the empty rest of the window pays no slice fragments.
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
        private static readonly int NoiseTexId = Shader.PropertyToID("_NoiseTex");

        private readonly DrawProperty[] props = new DrawProperty[PropCount];
        private readonly float[] volumeMatrix = new float[16];
        private readonly float[] viewVerts = new float[Gas3DLooks.SliceCount * 12];
        private readonly List<Vector3> meshVerts = new List<Vector3>(Gas3DLooks.SliceCount * 4);
        private readonly List<IsoRimFloors3D.FloorSlice> slices = new List<IsoRimFloors3D.FloorSlice>();

        private Material? material;
        private readonly List<Mesh> meshes = new List<Mesh>();
        private Texture2D? noiseTexture;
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

            GasVolumeMath.GasViewCamera viewCam;
            if (!TryGetViewCamera(out viewCam))
            {
                viewCam = BuildFallbackCamera();
            }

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
            mat.SetTexture(NoiseTexId, noiseTexture ??= CreateNoiseTexture());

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
                1.1f / scale, 0.35f, Mathf.Clamp01(model.Detail), drawMinX));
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
                float sliceStep = GasVolumeMath.BuildViewSliceMesh(
                    drawMinX,
                    placedZ,
                    drawW,
                    s.Rows,
                    s.Height,
                    topHeight * Gas3DLooks.ViewTopHeadroom,
                    Gas3DLooks.SliceCount,
                    viewCam,
                    viewVerts);
                Mesh slab = EnsureViewMesh(i);
                UpdateViewMesh(slab);

                // True-space vertices are mapped to IsoRim drawn space by a pure
                // Y squash; x/z and storey height are already in the vertices.
                GasVolumeMath.BuildSquashMatrix(squash, volumeMatrix);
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
                props[13] = DrawProperty.Vector(GasVolumeId, new NVector4(
                    topHeight, sliceStep, s.Height, viewCam.Fy * sliceStep));
                props[12] = DrawProperty.Vector(Params11Id, new NVector4(
                    model.AmbientDx, model.AmbientDz, drawMinX + drawW, placedZ + s.Rows));
                props[14] = DrawProperty.Vector(GasLookAId, new NVector4(
                    look.DensityGain, look.Extinction, look.ThinTop, placedZ));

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

        private Mesh EnsureViewMesh(int index)
        {
            if (meshVerts.Count == 0)
            {
                for (int i = 0; i < Gas3DLooks.SliceCount * 4; i++)
                {
                    meshVerts.Add(Vector3.zero);
                }
            }

            while (meshes.Count <= index)
            {
                GasVolumeMath.BuildViewSliceIndices(Gas3DLooks.SliceCount, out ushort[] indices);
                int[] tris = new int[indices.Length];
                for (int i = 0; i < indices.Length; i++)
                {
                    tris[i] = indices[i];
                }

                Mesh built = new Mesh { name = "VisualTweaks3DGasViewSlices" };
                built.SetVertices(meshVerts);
                built.SetTriangles(tris, 0);
                built.bounds = new Bounds(new Vector3(0f, 0f, 0f), new Vector3(1f, 1f, 1f));
                meshes.Add(built);
            }

            return meshes[index];
        }

        private void UpdateViewMesh(Mesh mesh)
        {
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            int count = Gas3DLooks.SliceCount * 4;
            for (int i = 0; i < count; i++)
            {
                float x = viewVerts[i * 3];
                float y = viewVerts[i * 3 + 1];
                float z = viewVerts[i * 3 + 2];
                meshVerts[i] = new Vector3(x, y, z);
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                if (z < minZ) minZ = z;
                if (z > maxZ) maxZ = z;
            }

            mesh.SetVertices(meshVerts);
            if (minX > maxX)
            {
                minX = minY = minZ = 0f;
                maxX = 1f; maxY = 1f; maxZ = 1f;
            }
            mesh.bounds = new Bounds(
                new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f),
                new Vector3(Mathf.Max(maxX - minX, 0.01f), Mathf.Max(maxY - minY, 0.01f), Mathf.Max(maxZ - minZ, 0.01f)));
        }

        private static Texture2D CreateNoiseTexture()
        {
            byte[] pixels = Gas3DNoise.BuildPixels();
            Color32[] colors = new Color32[pixels.Length / 4];
            for (int i = 0; i < colors.Length; i++)
            {
                int p = i * 4;
                colors[i] = new Color32(pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]);
            }

            Texture2D tex = new Texture2D(Gas3DNoise.Size, Gas3DNoise.Size, TextureFormat.RGBA32, true, true)
            {
                name = "VisualTweaks3DGasNoise",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
            };
            tex.SetPixels32(colors);
            tex.Apply(true, false);
            return tex;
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

        // ---- camera ------------------------------------------------------------

        /// <summary>
        /// True-space camera frame for view-aligned slicing, built from IsoRim's
        /// public view API (same construction as the other 3D presenters).
        /// </summary>
        private static bool TryGetViewCamera(out GasVolumeMath.GasViewCamera cam)
        {
            cam = default;
            float w = Screen.width;
            float h = Screen.height;
            if (!(w > 1f) || !(h > 1f))
            {
                return false;
            }

            float yaw = IsoRimApi.ViewYaw * Mathf.Deg2Rad;
            float pitch = IsoRimApi.ViewPitch * Mathf.Deg2Rad;
            float sy = Mathf.Sin(yaw), cy = Mathf.Cos(yaw);
            float sp = Mathf.Sin(pitch), cp = Mathf.Cos(pitch);

            cam.Fx = sy * cp;
            cam.Fy = -sp;
            cam.Fz = cy * cp;
            cam.Rx = cy; cam.Ry = 0f; cam.Rz = -sy;
            cam.Ux = sy * sp; cam.Uy = cp; cam.Uz = cy * sp;
            cam.Aspect = w / h;
            cam.Perspective = IsoRimApi.ViewPerspective;

            if (!cam.Perspective)
            {
                cam.TanHalf = 0f;
                return true;
            }

            float fov = IsoRimApi.FieldOfView;
            if (!(fov > 1f) || fov > 170f)
            {
                fov = 60f;
            }
            cam.TanHalf = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);

            if (TryResolveEye(cam.Fx, cam.Fy, cam.Fz, w, h, cam.Aspect, cam.TanHalf, out Vector3 eye))
            {
                cam.Ex = eye.x;
                cam.Ey = eye.y;
                cam.Ez = eye.z;
                return true;
            }

            // Degenerate ground rays (e.g. looking at the horizon): place the
            // eye far back along the view axis through the centre ground point.
            Vector3 focus = IsoRimApi.ScreenToHeight(new Vector2(w * 0.5f, h * 0.5f), 0f);
            if (float.IsNaN(focus.x) || float.IsNaN(focus.y) || float.IsNaN(focus.z))
            {
                focus = Vector3.zero;
            }
            const float FallbackDist = 40f;
            cam.Ex = focus.x - cam.Fx * FallbackDist;
            cam.Ey = focus.y - cam.Fy * FallbackDist;
            cam.Ez = focus.z - cam.Fz * FallbackDist;
            return true;
        }

        private static GasVolumeMath.GasViewCamera BuildFallbackCamera()
        {
            return new GasVolumeMath.GasViewCamera
            {
                Fx = 0.5f, Fy = -0.5f, Fz = 0.5f,
                Rx = 0.70710678f, Ry = 0f, Rz = -0.70710678f,
                Ux = 0.25f, Uy = 0.70710678f, Uz = 0.25f,
                Perspective = false,
                TanHalf = 0f,
                Aspect = 1.6f,
            };
        }

        /// <summary>
        /// Resolves the perspective camera eye in TRUE space from two ground hits
        /// under two screen pixels (intersection of their camera rays), the same
        /// public-API construction used by <see cref="ShieldPresenter3D"/>.
        /// </summary>
        private static bool TryResolveEye(
            float fx, float fy, float fz, float w, float h, float aspect, float tanHalf, out Vector3 eye)
        {
            eye = default;
            float yaw = IsoRimApi.ViewYaw * Mathf.Deg2Rad;
            float pitch = IsoRimApi.ViewPitch * Mathf.Deg2Rad;
            float sy = Mathf.Sin(yaw), cy = Mathf.Cos(yaw);
            float sp = Mathf.Sin(pitch), cp = Mathf.Cos(pitch);

            Vector2 c = new Vector2(w * 0.5f, h * 0.5f);
            Vector2 d = new Vector2(w * 0.5f + w * 0.16f, h * 0.5f);
            Vector3 p1 = IsoRimApi.ScreenToHeight(c, 0f);
            Vector3 p2 = IsoRimApi.ScreenToHeight(d, 0f);
            if (float.IsNaN(p1.x) || float.IsNaN(p1.y) || float.IsNaN(p1.z)
                || float.IsNaN(p2.x) || float.IsNaN(p2.y) || float.IsNaN(p2.z))
            {
                return false;
            }

            Vector3 r1 = RayDir(c.x, c.y, w, h, aspect, tanHalf, sy, cy, sp, cp);
            Vector3 r2 = RayDir(d.x, d.y, w, h, aspect, tanHalf, sy, cy, sp, cp);

            Vector3 b = p1 - p2;
            float a11 = Vector3.Dot(r1, r1);
            float a12 = -Vector3.Dot(r1, r2);
            float a22 = Vector3.Dot(r2, r2);
            float b1 = Vector3.Dot(r1, b);
            float b2 = -Vector3.Dot(r2, b);
            float det = a11 * a22 - a12 * a12;
            if (Mathf.Abs(det) < 1e-6f)
            {
                return false;
            }

            float t1 = (b1 * a22 - b2 * a12) / det;
            float t2 = (a11 * b2 - a12 * b1) / det;
            if (!(t1 > 1f) || !(t2 > 1f) || t1 > 400f || t2 > 400f)
            {
                return false;
            }

            Vector3 e = p1 - r1 * t1;
            if (float.IsNaN(e.x) || float.IsNaN(e.y) || float.IsNaN(e.z) || e.y < -50f)
            {
                return false;
            }

            Vector3 toP1 = p1 - e;
            if (toP1.x * fx + toP1.y * fy + toP1.z * fz <= 0f)
            {
                return false;
            }

            eye = e;
            return true;
        }

        private static Vector3 RayDir(
            float px, float py, float w, float h, float aspect, float tanHalf,
            float sy, float cy, float sp, float cp)
        {
            float nx = px / w * 2f - 1f;
            float ny = py / h * 2f - 1f;
            Vector3 fwd = new Vector3(sy * cp, -sp, cy * cp);
            Vector3 right = new Vector3(cy, 0f, -sy);
            Vector3 up = new Vector3(sy * sp, cp, cy * sp);
            return (fwd + right * (nx * tanHalf * aspect) + up * (ny * tanHalf)).normalized;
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

            for (int i = 0; i < meshes.Count; i++)
            {
                if (meshes[i] != null)
                {
                    UnityEngine.Object.Destroy(meshes[i]);
                }
            }
            meshes.Clear();

            if (noiseTexture != null)
            {
                UnityEngine.Object.Destroy(noiseTexture);
                noiseTexture = null;
            }

            if (mistDraw != null)
            {
                mistDraw.Dispose();
                mistDraw = null;
            }
        }
    }
}