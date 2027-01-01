using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;
using VisualTweaks.Shield3D;
using VisualTweaks.ShieldRipple3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using IsoRimApi = global::IsoRim.Api;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// 3D presenter for shield hit ripples, used while IsoRim's 3D view is on.
    /// One process-wide instance (registered through <see cref="ShieldRipple3DSeam"/>).
    ///
    /// Reads only the pure <see cref="ShieldRippleModel"/> snapshots the Base
    /// shield ripple layer already aged for this frame and draws one shell mesh
    /// per ripple (dome hemisphere or personal bubble, the same meshes and
    /// matrices as the shield shell) with VisualTweaks3DShieldRipple:
    ///   * the crest is a geodesic ring: front angle grows from the hit point
    ///     across the real shell surface (true 3D distance, no screen decal);
    ///   * refraction is a scene-grab lens driven by the shell's true surface
    ///     normal: the grab already contains the shield's own additive glow
    ///     (queue 3151), so the ripple visibly bends the shell it runs over;
    ///   * a compact tinted crest glow keeps the ring readable at night;
    ///   * the camera-inside flip is the shell's own facing rule, so a first
    ///     person camera inside a large dome still sees the ripple on the wall.
    ///
    /// Queue: material renderQueue 3152, scene grab "VisualTweaksShock" taken by
    /// Waylith at 3151 — the same copy the explosion shockwave uses, so shield
    /// hits add no second full-frame grab. Alpha blend, depth tested, no depth
    /// write, no culling (near side is kept in the shader).
    /// A failure throws to ShieldRipple3DRuntime, which latches 3D off and the
    /// base layer falls back to the 2D ripple shader.
    /// </summary>
    internal sealed class ShieldRipplePresenter3D : IShieldRipple3DPresenter
    {
        private const string ShaderDefName = "VisualTweaks3DShieldRipple";
        private const string MaterialName = "VisualTweaks3DShieldRippleMat";

        /// <summary>3D shock/ripple queue; kept in sync with IsoRim/Defs/VisualTweaks3DShaders.xml.</summary>
        private const int RenderQueue = 3152;

        private const int PropCount = 13;

        private static readonly int RipAId = Shader.PropertyToID("_RipA");
        private static readonly int RipBId = Shader.PropertyToID("_RipB");
        private static readonly int RipCId = Shader.PropertyToID("_RipC");
        private static readonly int RipDId = Shader.PropertyToID("_RipD");
        private static readonly int RipEId = Shader.PropertyToID("_RipE");
        private static readonly int RipViewId = Shader.PropertyToID("_RipView");
        private static readonly int RipEyeId = Shader.PropertyToID("_RipEye");
        private static readonly int RipCamRightId = Shader.PropertyToID("_RipCamRight");
        private static readonly int RipCamUpId = Shader.PropertyToID("_RipCamUp");
        private static readonly int RipLensId = Shader.PropertyToID("_RipLens");
        private static readonly int RipHotId = Shader.PropertyToID("_RipHot");
        private static readonly int RipShapeId = Shader.PropertyToID("_RipShape");
        private static readonly int RipStartId = Shader.PropertyToID("_RipStart");

        private readonly DrawProperty[] props = new DrawProperty[PropCount];
        private readonly float[] rippleMatrix = new float[16];

        private Material? material;
        private Mesh? domeMesh;
        private Mesh? bubbleMesh;
        private bool loggedDraw;

        public bool Available => IsoRimApi.ViewReady;

        public void Draw(Map map, IReadOnlyList<ShieldRippleModel> models)
        {
            if (models == null || models.Count == 0)
            {
                return;
            }

            material ??= CreateMaterial();
            Mesh dome = EnsureDomeMesh();
            Mesh bubble = EnsureBubbleMesh();
            Material mat = material;

            float squash = Squash();
            float fx, fy, fz;
            BeamRibbonMath.CameraForward(IsoRimApi.ViewPitch, IsoRimApi.ViewYaw, out fx, out fy, out fz);
            float persp = IsoRimApi.ViewPerspective ? 1f : 0f;

            float p = IsoRimApi.ViewPitch * Mathf.Deg2Rad;
            float y = IsoRimApi.ViewYaw * Mathf.Deg2Rad;
            float sy = Mathf.Sin(y), cy = Mathf.Cos(y);
            float sp = Mathf.Sin(p), cp = Mathf.Cos(p);
            // True-space camera basis, same convention as BeamRibbonMath.CameraForward.
            float rx = cy, ry = 0f, rz = -sy;
            float ux = sy * sp, uy = cp, uz = cy * sp;

            float eyeValid = 0f;
            float ex = 0f, ey = 0f, ez = 0f;
            if (persp > 0.5f && TryResolveEye(fx, fy, fz, out Vector3 eye))
            {
                ex = eye.x;
                ey = eye.y;
                ez = eye.z;
                eyeValid = 1f;
            }

            ShieldRipple3DLook look = ShieldRipple3DLooks.Resolve();
            bool drewAny = false;
            for (int i = 0; i < models.Count; i++)
            {
                ShieldRippleModel m = models[i];
                if (m == null)
                {
                    continue;
                }

                float t = m.NormalizedAge();
                float strength = Mathf.Max(0f, m.Intensity) * ShieldRipple3DMath.Envelope(t);
                if (strength <= 0.0005f)
                {
                    continue;
                }

                float radius = Mathf.Max(m.Radius, 0.05f);
                float aspectY = m.Bubble ? Mathf.Max(m.AspectY, 0.25f) : 1f;
                float centerY = m.Bubble ? m.CenterY : 0f;
                float maxAngle = ShieldRipple3DMath.MaxAngle(m.ArcRadius, radius);

                // Stacked floors: raw centre row -> storey; hidden storeys are
                // skipped, peeked storeys dimmed by their kept share, shown ones
                // placed into drawn space (row down by the shift, height up by
                // the storey height, plus the host's layout lift).
                Vector3 rawCenter = new Vector3(m.CenterX, centerY, m.CenterZ);
                int floor = IsoRimFloors3D.FloorOfZ(rawCenter.z);
                if (!IsoRimFloors3D.Shown(floor))
                {
                    continue;
                }

                strength *= IsoRimFloors3D.FadeAlpha(floor);
                if (strength <= 0.0005f)
                {
                    continue;
                }

                Vector3 placed = IsoRimFloors3D.Place(rawCenter);
                float placedY = placed.y + m.LiftY;
                float placedZ = placed.z;

                // Already in IsoRim drawn space: no second DrawnMatrix wrap.
                ShieldRipple3DMath.BuildRippleMatrix(
                    m.CenterX, placedZ, placedY, radius, aspectY, squash, rippleMatrix);
                Matrix4x4 drawn = ToUnityMatrix(rippleMatrix);

                // Projected shell radius in pixels (true cells along camera right):
                // the lens displacement is a fraction of this, so it scales with
                // zoom and perspective distance instead of a fixed pixel count.
                // WorldToScreen takes drawn-space true coordinates (placed here).
                Vector3 centerTrue = new Vector3(m.CenterX, placedY, placedZ);
                Vector2 s0 = IsoRimApi.WorldToScreen(centerTrue);
                Vector2 s1 = IsoRimApi.WorldToScreen(centerTrue + new Vector3(rx, ry, rz) * radius);
                float radiusPx = (s1 - s0).magnitude;
                // Mathf.Max lets NaN through (every comparison with NaN is false),
                // and one NaN uniform would poison the whole lens displacement:
                // fall back to the 1 px floor for non-finite results.
                if (float.IsNaN(radiusPx) || float.IsInfinity(radiusPx) || radiusPx < 1f)
                {
                    radiusPx = 1f;
                }

                float hotMix = Mathf.Clamp01(look.HotMix);
                float hotR = Mathf.Lerp(m.TintR, 1f, hotMix);
                float hotG = Mathf.Lerp(m.TintG, 1f, hotMix);
                float hotB = Mathf.Lerp(m.TintB, 1f, hotMix);

                props[0] = DrawProperty.Vector(RipAId, new NVector4(m.CenterX, placedZ, placedY, radius));
                props[1] = DrawProperty.Vector(RipBId, new NVector4(aspectY, m.Bubble ? 1f : 0f, m.DirX, m.DirY));
                props[2] = DrawProperty.Vector(RipCId, new NVector4(m.DirZ, t, strength, m.Seed));
                props[3] = DrawProperty.Vector(RipDId, new NVector4(maxAngle, look.BandWidth, look.WarpAmp, look.TailLength));
                props[4] = DrawProperty.Vector(RipEId, new NVector4(m.TintR, m.TintG, m.TintB, 1f));
                props[5] = DrawProperty.Vector(RipViewId, new NVector4(fx, fy, fz, persp));
                props[6] = DrawProperty.Vector(RipEyeId, new NVector4(ex, ey, ez, eyeValid));
                props[7] = DrawProperty.Vector(RipCamRightId, new NVector4(rx, ry, rz, radiusPx));
                props[8] = DrawProperty.Vector(RipCamUpId, new NVector4(ux, uy, uz, 0f));
                props[9] = DrawProperty.Vector(RipLensId, new NVector4(look.RefractGain, look.Dispersion, look.LiftGain, look.GlintGain));
                props[10] = DrawProperty.Vector(RipHotId, new NVector4(hotR, hotG, hotB, look.RidgePow));
                props[11] = DrawProperty.Vector(RipShapeId, new NVector4(look.WakeDim,
                    ShieldRipple3DMath.CollapseInnerStart,
                    ShieldRipple3DMath.CollapseOuterStart,
                    ShieldRipple3DMath.FadeStart));
                props[12] = DrawProperty.Vector(RipStartId, new NVector4(ShieldRipple3DMath.StartFraction, 0f, 0f, 0f));

                Graphics.DrawMesh(
                    m.Bubble ? bubble : dome,
                    drawn,
                    mat,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(props.AsSpan()));
                drewAny = true;
            }

            if (drewAny)
            {
                VisualTweaksLog.TraceOnce(ref loggedDraw, "Shield ripple 3D presenter drawing (VisualTweaks3DShieldRipple).");
            }
        }

        // ---- camera eye for the perspective view --------------------------------

        /// <summary>
        /// Resolves the perspective camera eye in TRUE space from IsoRim's public
        /// API only (same least-squares ray intersection as ShieldPresenter3D /
        /// ShockwavePresenter3D): two ground hits under two screen pixels give two
        /// camera rays, and the eye is their intersection. Falls back to the
        /// parallel view direction on any degenerate result.
        /// </summary>
        private static bool TryResolveEye(float fx, float fy, float fz, out Vector3 eye)
        {
            eye = default;
            float w = Screen.width;
            float h = Screen.height;
            float fov = IsoRimApi.FieldOfView;
            if (!(w > 1f) || !(h > 1f) || !(fov > 1f) || fov > 170f)
            {
                return false;
            }

            float yaw = IsoRimApi.ViewYaw * Mathf.Deg2Rad;
            float pitch = IsoRimApi.ViewPitch * Mathf.Deg2Rad;
            float sy = Mathf.Sin(yaw), cy = Mathf.Cos(yaw);
            float sp = Mathf.Sin(pitch), cp = Mathf.Cos(pitch);

            float aspect = w / h;
            float tanHalf = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);

            Vector2 c = new Vector2(w * 0.5f, h * 0.5f);
            Vector2 d = new Vector2(w * 0.5f + w * 0.16f, h * 0.5f);
            Vector3 p1 = IsoRimApi.ScreenToHeight(c, 0f);
            Vector3 p2 = IsoRimApi.ScreenToHeight(d, 0f);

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

        // ---- mesh & material ------------------------------------------------------

        private Mesh EnsureDomeMesh()
        {
            if (domeMesh == null)
            {
                Shield3DMath.BuildDomeMesh(
                    28, 56,
                    out float[] positions,
                    out float[] normals,
                    out float[] uvs,
                    out ushort[] indices);
                domeMesh = ToMesh("VisualTweaks3DShieldRippleDome", positions, normals, uvs, indices,
                    new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(2.04f, 1.04f, 2.04f)));
            }

            return domeMesh;
        }

        private Mesh EnsureBubbleMesh()
        {
            if (bubbleMesh == null)
            {
                Shield3DMath.BuildBubbleMesh(
                    24, 48,
                    out float[] positions,
                    out float[] normals,
                    out float[] uvs,
                    out ushort[] indices);
                bubbleMesh = ToMesh("VisualTweaks3DShieldRippleBubble", positions, normals, uvs, indices,
                    new Bounds(Vector3.zero, new Vector3(2.04f, 2.04f, 2.04f)));
            }

            return bubbleMesh;
        }

        private static Mesh ToMesh(
            string name,
            float[] positions,
            float[] normals,
            float[] uvs,
            ushort[] indices,
            Bounds bounds)
        {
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

            Mesh mesh = new Mesh { name = name };
            if (vertCount > 65000)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }

            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs2);
            mesh.SetTriangles(tris, 0);
            mesh.bounds = bounds;
            return mesh;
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

            // The pass replaces pixels with a refracted sample of the scene grab.
            // Without the grab that sample is black and the streak would punch a
            // hole in the frame; refuse to run instead.
            if (engineShader.SceneGrab == null)
            {
                throw new InvalidOperationException(
                    "Shader '" + ShaderDefName + "' has no scene grab (missing <sceneGrab> in its ShaderDef).");
            }

            return new Material((Shader)def)
            {
                name = MaterialName,
                renderQueue = RenderQueue,
            };
        }

        // ---- helpers ---------------------------------------------------------------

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

            if (domeMesh != null)
            {
                UnityEngine.Object.Destroy(domeMesh);
                domeMesh = null;
            }

            if (bubbleMesh != null)
            {
                UnityEngine.Object.Destroy(bubbleMesh);
                bubbleMesh = null;
            }
        }
    }
}
