using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;
using VisualTweaks.Shield3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using IsoRimApi = global::IsoRim.Api;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// M3 3D presenter for shield shells, used while IsoRim's 3D view is on. One
    /// process-wide instance (registered through <see cref="Shield3DSeam"/>).
    ///
    /// Reads only the pure <see cref="ShieldShellModel"/> snapshot the Base shield
    /// renderers already computed for their 2D path:
    ///   * dome hemisphere (projector / interceptor shields, VEF repulsors): the
    ///     Shield3DMath.BuildDomeMesh mesh, sitting on the ground at radius R;
    ///   * personal bubble (shield belts, VEF bubbles / hediff shields): the
    ///     Shield3DMath.BuildBubbleMesh sphere, lifted and stretched to enclose a
    ///     standing pawn (Shield3DMath.PersonalBubbleGeometry);
    ///   * break (tear / hex dissipate) and hits (flare / brighten / hex wave /
    ///     pulse) ride in the same 16-vec4 material block, one extra draw per live
    ///     impact on the same mesh (VisualTweaks3DShield: near side only).
    ///
    /// Lighting is evaluated in TRUE space inside the fragment shader from the
    /// shell-local direction; only the vertex matrix is squashed, and it is built
    /// directly in IsoRim drawn space by this presenter (storey placed via
    /// IsoRimFloors3D, true height / squash in m13) — it is NOT wrapped in
    /// Api.DrawnMatrix, exactly like the M1/M2 effects.
    /// Additive, depth tested, no depth write, queue 3151 (IsoRimAdd bucket).
    /// A failure throws to Shield3DRuntime, which latches 3D off and the base
    /// renderers fall back to the 2D shield shader.
    /// </summary>
    internal sealed class ShieldPresenter3D : IShield3DPresenter
    {
        private const string ShaderDefName = "VisualTweaks3DShield";
        private const string MaterialName = "VisualTweaks3DShieldMat";

        /// <summary>IsoRim additive glow bucket; kept in sync with IsoRim/Defs/VisualTweaks3DShaders.xml.</summary>
        private const int RenderQueue = 3151;

        private const int PropCount = 14;

        private static readonly int ShieldAId = Shader.PropertyToID("_ShieldA");
        private static readonly int ShieldBId = Shader.PropertyToID("_ShieldB");
        private static readonly int ShieldCId = Shader.PropertyToID("_ShieldC");
        private static readonly int ShieldDId = Shader.PropertyToID("_ShieldD");
        private static readonly int ShieldEId = Shader.PropertyToID("_ShieldE");
        private static readonly int ShieldViewId = Shader.PropertyToID("_ShieldView");
        private static readonly int ShieldEyeId = Shader.PropertyToID("_ShieldEye");
        private static readonly int ShieldLookId = Shader.PropertyToID("_ShieldLook");
        private static readonly int ShieldLatticeId = Shader.PropertyToID("_ShieldLattice");
        private static readonly int ShieldFlowId = Shader.PropertyToID("_ShieldFlow");
        private static readonly int ShieldTrimId = Shader.PropertyToID("_ShieldTrim");
        private static readonly int ShieldImpactAId = Shader.PropertyToID("_ShieldImpactA");
        private static readonly int ShieldImpactBId = Shader.PropertyToID("_ShieldImpactB");
        private static readonly int ShieldExtraId = Shader.PropertyToID("_ShieldExtra");

        private readonly DrawProperty[] props = new DrawProperty[PropCount];
        private readonly float[] shellMatrix = new float[16];

        private Material? material;
        private Mesh? domeMesh;
        private Mesh? bubbleMesh;
        private bool loggedDraw;

        public bool Available => IsoRimApi.ViewReady;

        public void Draw(Map map, ShieldShellModel model)
        {
            if (model == null)
            {
                return;
            }

            material ??= CreateMaterial();
            Mesh mesh = model.Bubble ? EnsureBubbleMesh() : EnsureDomeMesh();
            Material mat = material;

            float squash = Squash();
            float radius = Mathf.Max(model.Radius, 0.01f);
            float aspectY = model.Bubble ? Mathf.Max(model.AspectY, 0.25f) : 1f;

            // Stacked floors (IsoRim.Floors / IsoRimZ FloorLayout): the model's
            // centre is in raw map space — its row decides the storey. A hidden
            // storey is not drawn at all; a peeked one is drawn at its kept-share
            // energy; a shown one is placed onto drawn rows (row down by the
            // storey shift, height up by the storey height), plus the host's
            // layout lift (stair step / bridge deck).
            Vector3 rawCenter = new Vector3(model.CenterX, model.Bubble ? model.CenterY : 0f, model.CenterZ);
            int floor = IsoRimFloors3D.FloorOfZ(rawCenter.z);
            if (!IsoRimFloors3D.Shown(floor))
            {
                return;
            }

            float alpha = model.Alpha * IsoRimFloors3D.FadeAlpha(floor);
            if (alpha <= 1e-4f)
            {
                return;
            }

            Vector3 placed = IsoRimFloors3D.Place(rawCenter);
            float placedY = placed.y + model.LiftY;
            float placedZ = placed.z;

            // The shell matrix is built directly in IsoRim's drawn space (true
            // heights / squash, placed rows < groundRows), so it must NOT be
            // wrapped in Api.DrawnMatrix again: Drawn() would leave it alone, but
            // DrawHook.floor would lift it a second time for the host's stair.
            // Reused buffer: BuildShellMatrix clears and fills all 16 entries and
            // the result is copied into the value-type matrix right below.
            Shield3DMath.BuildShellMatrix(
                model.CenterX,
                placedZ,
                placedY,
                radius,
                aspectY,
                squash,
                shellMatrix);
            Matrix4x4 drawn = ToUnityMatrix(shellMatrix);

            BeamRibbonMath.CameraForward(
                IsoRimApi.ViewPitch,
                IsoRimApi.ViewYaw,
                out float fx,
                out float fy,
                out float fz);
            float persp = IsoRimApi.ViewPerspective ? 1f : 0f;
            float eyeValid = 0f;
            float ex = 0f, ey = 0f, ez = 0f;
            if (persp > 0.5f && TryResolveEye(fx, fy, fz, out Vector3 eye))
            {
                ex = eye.x;
                ey = eye.y;
                ez = eye.z;
                eyeValid = 1f;
            }

            Shield3DLook look = Shield3DLooks.Resolve(model.Surface, model.Bubble);
            float cellsAcross = radius / Mathf.Max(look.CellSize, 0.05f);

            float breakMode = 0f;
            if (model.Breaking)
            {
                breakMode = model.BreakHex ? 2f : 1f;
            }

            props[0] = DrawProperty.Vector(ShieldAId, new NVector4(
                model.CenterX, placedZ, placedY, radius));
            props[1] = DrawProperty.Vector(ShieldBId, new NVector4(
                aspectY, model.Bubble ? 1f : 0f, model.Surface, alpha));
            props[2] = DrawProperty.Vector(ShieldCId, new NVector4(
                model.Time, model.Seed, breakMode, model.BreakProgress));
            props[3] = DrawProperty.Vector(ShieldDId, new NVector4(
                model.BreakOriginX, model.BreakOriginY, model.BreakOriginZ, model.BreakBrightness));
            props[4] = DrawProperty.Vector(ShieldEId, new NVector4(
                model.TintR, model.TintG, model.TintB, 1f));
            props[5] = DrawProperty.Vector(ShieldViewId, new NVector4(fx, fy, fz, persp));
            props[6] = DrawProperty.Vector(ShieldEyeId, new NVector4(ex, ey, ez, eyeValid));
            props[7] = DrawProperty.Vector(ShieldLookId, new NVector4(
                look.FresnelPow, look.RimGain, look.BodyGain, look.BaseRing));
            props[8] = DrawProperty.Vector(ShieldLatticeId, new NVector4(
                cellsAcross, look.LineWidth, look.HexGain, look.FacetGain));
            props[9] = DrawProperty.Vector(ShieldFlowId, new NVector4(
                look.FlowSpeed, look.SweepSpeed, look.SweepWidth, look.SheenGain));
            props[10] = DrawProperty.Vector(ShieldTrimId, new NVector4(
                look.ScanGain, 0f, 0f, 0f));
            props[11] = DrawProperty.Vector(ShieldImpactAId, new NVector4(0f, 1f, 0f, 0f));
            props[12] = DrawProperty.Vector(ShieldImpactBId, new NVector4(0f, 0f, 1f, 2f));
            props[13] = DrawProperty.Vector(ShieldExtraId, new NVector4(
                model.BreakSeed, 0f, 0f, 0f));

            Graphics.DrawMesh(
                mesh,
                drawn,
                mat,
                0,
                null,
                0,
                new DrawPropertyBlock(props.AsSpan()));

            // One additive pass per live impact, same mesh / matrix, the base slots
            // untouched: the shader only evaluates the impact term for them.
            for (int i = 0; i < model.ImpactCount; i++)
            {
                ShieldImpact3D imp = model.Impacts[i];
                if (imp.Strength < 0.004f)
                {
                    continue;
                }

                props[11] = DrawProperty.Vector(ShieldImpactAId, new NVector4(
                    imp.DirX, imp.DirY, imp.DirZ, Mathf.Clamp01(imp.Progress)));
                props[12] = DrawProperty.Vector(ShieldImpactBId, new NVector4(
                    imp.Strength, imp.Style + 1f, imp.Param, imp.FadePow));
                Graphics.DrawMesh(
                    mesh,
                    drawn,
                    mat,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(props.AsSpan()));

                // Restore the base slots for the next impact / frame.
                props[11] = DrawProperty.Vector(ShieldImpactAId, new NVector4(0f, 1f, 0f, 0f));
                props[12] = DrawProperty.Vector(ShieldImpactBId, new NVector4(0f, 0f, 1f, 2f));
            }

            VisualTweaksLog.TraceOnce(ref loggedDraw, "Shield 3D presenter drawing (VisualTweaks3DShield).");
        }

        // ---- camera eye for the perspective view --------------------------------

        /// <summary>
        /// Resolves the perspective camera eye in TRUE space from IsoRim's public
        /// API only: two ground hits under two screen pixels give two points on their
        /// camera rays, and the eye is the intersection of those rays. Returns false
        /// on any degenerate result; the shader then falls back to the parallel view
        /// direction (visually close for a distant perspective camera).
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

            // Least-squares solve of  p1 - t1 r1 = p2 - t2 r2  for (t1, t2).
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

            // Keep the direction consistent with the API's own view forward.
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

        // ---- meshes & material ---------------------------------------------------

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
                domeMesh = BuildMesh("VisualTweaks3DShieldDome", positions, normals, uvs, indices,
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
                bubbleMesh = BuildMesh("VisualTweaks3DShieldBubble", positions, normals, uvs, indices,
                    new Bounds(Vector3.zero, new Vector3(2.04f, 2.04f, 2.04f)));
            }

            return bubbleMesh;
        }

        private static Mesh BuildMesh(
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

            return new Material((Shader)def)
            {
                name = MaterialName,
                renderQueue = RenderQueue,
            };
        }

        // ---- helpers -------------------------------------------------------------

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