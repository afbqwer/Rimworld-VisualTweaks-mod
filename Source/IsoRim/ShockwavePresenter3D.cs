using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;
using VisualTweaks.Shield3D;
using VisualTweaks.Shockwave3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using IsoRimApi = global::IsoRim.Api;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// 3D presenter for explosion shockwaves, used while IsoRim's 3D view is on.
    /// One process-wide instance (registered through <see cref="Shockwave3DSeam"/>).
    ///
    /// Reads only the pure <see cref="ShockwaveModel"/> snapshots the Base
    /// explosion layer already aged for this frame, expands each wave to its
    /// current front radius (Shockwave3DMath.FrontRadius) and draws one dome
    /// hemisphere per wave with VisualTweaks3DShockwave:
    ///   * a real expanding compression shell whose silhouette, normal and
    ///     depth test are 3D, so a wall in front hides the part behind it and
    ///     the dome reads as a volume from every orbit angle;
    ///   * a scene-grab refraction lens driven by the true shell normal, with
    ///     per-channel dispersion (the M5 screen-space feasibility pilot);
    ///   * vapour sheath / condensation streaks / dust skirt / limb filament
    ///     emission, hot at first and cooling to pale condensation.
    ///
    /// Queue: material renderQueue 3152, scene grab "VisualTweaksShock" taken by
    /// Waylith at 3151 (after IsoRimAdd, before IsoRimFog 3175), Alpha blend
    /// with alpha = 1 (opaque replacement of refracted scene + emission).
    /// Depth tested, no depth write, no culling (near side is kept in the shader).
    /// A failure throws to Shockwave3DRuntime, which latches 3D off and the base
    /// layer falls back to the 2D ripple shader.
    /// </summary>
    internal sealed class ShockwavePresenter3D : IShockwave3DPresenter
    {
        private const string ShaderDefName = "VisualTweaks3DShockwave";
        private const string MaterialName = "VisualTweaks3DShockwaveMat";

        /// <summary>3D shock queue; kept in sync with IsoRim/Defs/VisualTweaks3DShaders.xml.</summary>
        private const int RenderQueue = 3152;

        private const int PropCount = 13;

        private static readonly int ShockAId = Shader.PropertyToID("_ShockA");
        private static readonly int ShockBId = Shader.PropertyToID("_ShockB");
        private static readonly int ShockCId = Shader.PropertyToID("_ShockC");
        private static readonly int ShockDId = Shader.PropertyToID("_ShockD");
        private static readonly int ShockEId = Shader.PropertyToID("_ShockE");
        private static readonly int ShockFId = Shader.PropertyToID("_ShockF");
        private static readonly int ShockViewId = Shader.PropertyToID("_ShockView");
        private static readonly int ShockEyeId = Shader.PropertyToID("_ShockEye");
        private static readonly int ShockCamRightId = Shader.PropertyToID("_ShockCamRight");
        private static readonly int ShockCamUpId = Shader.PropertyToID("_ShockCamUp");
        private static readonly int ShockHotId = Shader.PropertyToID("_ShockHot");
        private static readonly int ShockCoolId = Shader.PropertyToID("_ShockCool");
        private static readonly int ShockDustId = Shader.PropertyToID("_ShockDust");

        private readonly DrawProperty[] props = new DrawProperty[PropCount];
        private readonly float[] shockMatrix = new float[16];

        private Material? material;
        private Mesh? domeMesh;
        private bool loggedDraw;

        public bool Available => IsoRimApi.ViewReady;

        public void Draw(Map map, IReadOnlyList<ShockwaveModel> models)
        {
            if (models == null || models.Count == 0)
            {
                return;
            }

            material ??= CreateMaterial();
            Mesh mesh = EnsureDomeMesh();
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

            bool drewAny = false;
            for (int i = 0; i < models.Count; i++)
            {
                ShockwaveModel m = models[i];
                if (m == null)
                {
                    continue;
                }

                float t = m.NormalizedAge();
                float strength = Mathf.Max(0f, m.Intensity) * Shockwave3DMath.Envelope(t);
                if (strength <= 0.0005f)
                {
                    continue;
                }

                float radius = Mathf.Max(m.Radius, 0.01f);
                float front = Shockwave3DMath.FrontRadius(radius, t);
                Shockwave3DLook look = Shockwave3DLooks.Resolve(radius, m.Intensity);

                // Stacked floors: the blast cell's raw row decides its storey.
                // Hidden storeys are dropped, peeked storeys dimmed by the kept
                // share, shown ones placed onto drawn rows; the shell then expands
                // above that storey's floor (never through the slab below it).
                int floor = IsoRimFloors3D.FloorOfZ(m.CenterZ);
                if (!IsoRimFloors3D.Shown(floor))
                {
                    continue;
                }

                // Peek keep must reach the shader: it recomputes its own strength
                // from ShockB.y * envelope (VisualTweaks3DShockwave.frag), so the
                // kept share is folded into the uploaded intensity below instead of
                // only into the CPU-side `strength` used for the early-out.
                float keep = IsoRimFloors3D.FadeAlpha(floor);
                strength *= keep;
                if (strength <= 0.0005f)
                {
                    continue;
                }

                Vector3 rawCenter = new Vector3(m.CenterX, 0f, m.CenterZ);
                Vector3 placed = IsoRimFloors3D.Place(rawCenter);
                float placedY = placed.y + m.LiftY;
                float placedZ = placed.z;

                // BuildShockMatrix puts the base at height 0; shift it up by the
                // storey height (plus layout lift) after the pure math, in drawn
                // space (y / squash), and move the row down by the shift.
                Shockwave3DMath.BuildShockMatrix(m.CenterX, m.CenterZ, front, look.HeightRatio, squash, shockMatrix);
                Matrix4x4 drawn = ToUnityMatrix(shockMatrix);
                if (IsoRimFloors3D.On)
                {
                    drawn.m13 += placedY / squash;
                    drawn.m23 = placedZ;
                }

                // Projected shell radius in pixels (true cells along camera right):
                // the lens displacement is a fraction of this, so it scales with
                // zoom and perspective distance instead of a fixed pixel count.
                // WorldToScreen takes drawn-space true coordinates (placed here).
                Vector3 centerTrue = new Vector3(m.CenterX, placedY, placedZ);
                Vector2 s0 = IsoRimApi.WorldToScreen(centerTrue);
                Vector2 s1 = IsoRimApi.WorldToScreen(centerTrue + new Vector3(rx, ry, rz) * front);
                float radiusPx = (s1 - s0).magnitude;
                // Mathf.Max lets NaN through (every comparison with NaN is false),
                // and one NaN uniform would poison the whole lens displacement:
                // fall back to the 1 px floor for non-finite results.
                if (float.IsNaN(radiusPx) || float.IsInfinity(radiusPx) || radiusPx < 1f)
                {
                    radiusPx = 1f;
                }

                props[0] = DrawProperty.Vector(ShockAId, new NVector4(m.CenterX, placedZ, front, t));
                props[1] = DrawProperty.Vector(ShockBId, new NVector4(m.Seed, m.Intensity * keep, look.HeightRatio, look.RimPow));
                props[2] = DrawProperty.Vector(ShockCId, new NVector4(m.Age, m.Life, m.AngleMinDeg, m.AngleMaxDeg));
                props[3] = DrawProperty.Vector(ShockDId, new NVector4(look.RimGlow, look.SheathGain, look.StreakGain, look.DustGain));
                props[4] = DrawProperty.Vector(ShockEId, new NVector4(look.RefractBody, look.RefractRim, look.RimLensPow, look.Dispersion));
                props[5] = DrawProperty.Vector(ShockFId, new NVector4(look.TintGain, look.FlashGain, look.BaseRingGain, 1f));
                props[6] = DrawProperty.Vector(ShockViewId, new NVector4(fx, fy, fz, persp));
                props[7] = DrawProperty.Vector(ShockEyeId, new NVector4(ex, ey, ez, eyeValid));
                props[8] = DrawProperty.Vector(ShockCamRightId, new NVector4(rx, ry, rz, radiusPx));
                props[9] = DrawProperty.Vector(ShockCamUpId, new NVector4(ux, uy, uz, 0f));
                props[10] = DrawProperty.Vector(ShockHotId, new NVector4(look.HotR, look.HotG, look.HotB, 1f));
                props[11] = DrawProperty.Vector(ShockCoolId, new NVector4(look.CoolR, look.CoolG, look.CoolB, 1f));
                props[12] = DrawProperty.Vector(ShockDustId, new NVector4(look.DustR, look.DustG, look.DustB, 1f));

                Graphics.DrawMesh(
                    mesh,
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
                VisualTweaksLog.TraceOnce(ref loggedDraw, "Shockwave 3D presenter drawing (VisualTweaks3DShockwave).");
            }
        }

        // ---- camera eye for the perspective view --------------------------------

        /// <summary>
        /// Resolves the perspective camera eye in TRUE space from IsoRim's public
        /// API only (same least-squares ray intersection as ShieldPresenter3D):
        /// two ground hits under two screen pixels give two camera rays, and the
        /// eye is their intersection. Falls back to the parallel view direction on
        /// any degenerate result.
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

                Mesh mesh = new Mesh { name = "VisualTweaks3DShockwaveDome" };
                if (vertCount > 65000)
                {
                    mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                }

                mesh.SetVertices(verts);
                mesh.SetNormals(norms);
                mesh.SetUVs(0, uvs2);
                mesh.SetTriangles(tris, 0);
                mesh.bounds = new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(2.04f, 1.04f, 2.04f));
                domeMesh = mesh;
            }

            return domeMesh;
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
            // Without the grab that sample is black and the dome would punch a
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
        }
    }
}