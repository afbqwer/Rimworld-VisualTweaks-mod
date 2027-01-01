using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Verse;
using VisualTweaks.HeatHaze3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using IsoRimApi = global::IsoRim.Api;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// 3D presenter for the high-temperature air shimmer while IsoRim's 3D view
    /// is on. One process-wide instance registered through
    /// <see cref="HeatHaze3DSeam"/>.
    ///
    /// Full-screen refraction pass (VertexTweaks3DHeatHaze): every pixel casts
    /// its real view ray in TRUE space through a 6-sample vertical plume over
    /// the baked heat mask, clips each sample against IsoRim's reverse-Z scene
    /// depth copy, and bends the scene grab by the camera-plane turbulence
    /// gradient at the plume's optical centroid.
    ///
    /// Depth availability is probed through IsoRim's DepthGrab counters (not a
    /// public API): the pass draws once a fresh depth copy has been observed and
    /// falls back to the Base renderer's original 2D heat-haze quad whenever the
    /// copy is missing this frame. Copies pause whenever the passes that request
    /// them are off (ambient occlusion and sun shadows both off), which is
    /// transient: the probe simply reports "no depth" and resumes on its own when
    /// copies come back. Only a structural problem — IsoRim.DepthGrab gone, its
    /// fields renamed, or IsoRim flagging Broken — throws on purpose, which makes
    /// the runtime log once and latch 3D off for the session.
    /// </summary>
    internal sealed class HeatHazePresenter3D : IHeatHaze3DPresenter
    {
        private const string ShaderDefName = "VisualTweaks3DHeatHaze";
        private const string MaterialName = "VisualTweaks3DHeatHazeMat";
        private const int RenderQueue = 3154;
        private const int PropCount = 14;

        // Depth probe: the presented frame is confirmed while IsoRim's copy
        // counter advances. A confirmed depth that stops advancing for longer
        // than DepthStaleFrames is treated as transient (the passes that request
        // the copy are off right now): the probe returns false so the Base
        // renderer draws its 2D quad, and 3D resumes by itself when copies return.
        private const int DepthStaleFrames = 6;

        private static readonly int HeatAId = Shader.PropertyToID("_HeatA");
        private static readonly int HeatBId = Shader.PropertyToID("_HeatB");
        private static readonly int HeatCId = Shader.PropertyToID("_HeatC");
        private static readonly int HeatWindowId = Shader.PropertyToID("_HeatWindow");
        private static readonly int HeatCamAId = Shader.PropertyToID("_HeatCamA");
        private static readonly int HeatCamBId = Shader.PropertyToID("_HeatCamB");
        private static readonly int HeatCamCId = Shader.PropertyToID("_HeatCamC");
        private static readonly int HeatCamDId = Shader.PropertyToID("_HeatCamD");
        private static readonly int HeatOrthoId = Shader.PropertyToID("_HeatOrtho");
        private static readonly int HeatClipId = Shader.PropertyToID("_HeatClip");
        private static readonly int HeatLookAId = Shader.PropertyToID("_HeatLookA");
        private static readonly int HeatLookBId = Shader.PropertyToID("_HeatLookB");
        private static readonly int HeatLookCId = Shader.PropertyToID("_HeatLookC");
        private static readonly int HeatFloorId = Shader.PropertyToID("_HeatFloor");
        private static readonly int HeatMaskId = Shader.PropertyToID("_HeatMask");

        private readonly DrawProperty[] props = new DrawProperty[PropCount];
        private readonly List<IsoRimFloors3D.FloorSlice> slices = new List<IsoRimFloors3D.FloorSlice>();
        private readonly HeatHaze3DLook look = HeatHaze3DLooks.Default;

        private Material? material;
        private Mesh? quadMesh;
        private bool loggedDraw;

        // DepthGrab reflection (resolved lazily on the first draw).
        private bool probeResolved;
        private FieldInfo? copiesField;
        private FieldInfo? brokenField;
        private int lastCopies = -1;
        private int staleFrames;
        private bool depthConfirmed;

        public bool Available => IsoRimApi.ViewReady;

        public bool Draw(Map map, HeatHazeVolumeModel model, Texture2D mask)
        {
            if (map == null || model == null || mask == null || !model.HasContent)
            {
                return false;
            }

            if (!IsoRimApi.ViewReady || IsPhotoOrFirstPersonBlocked())
            {
                return false;
            }

            // Scene depth is mandatory for strict occlusion. Probe first; do not
            // draw (Base keeps its 2D quad) until at least one fresh depth copy
            // has been observed.
            if (!ProbeDepth())
            {
                return false;
            }

            if (!TryGetCamera(out CameraFrame cam))
            {
                return false;
            }

            material ??= CreateMaterial();
            Mesh mesh = EnsureQuadMesh();
            Material mat = material;
            mat.SetTexture(HeatMaskId, mask);

            float invCapW = 1f / Mathf.Max(model.CapacityW, 1);
            float invCapH = 1f / Mathf.Max(model.CapacityH, 1);
            float wallHeight = IsoRimApi.WallHeight > 0.05f ? IsoRimApi.WallHeight : 2.5f;
            float firstPerson = IsoRimApi.FirstPersonPawn != null ? 1f : 0f;

            props[0] = DrawProperty.Vector(HeatAId, new NVector4(
                model.Time, model.Intensity, model.Scale, model.Speed));
            props[1] = DrawProperty.Vector(HeatBId, new NVector4(
                model.StartNorm, model.FullNorm, model.FireBoost, model.Amplitude));
            props[2] = DrawProperty.Vector(HeatCId, new NVector4(
                model.OrbitalStrength * Mathf.Max(model.OrbitalAmplitude, 0.01f),
                model.OrbitalAmplitude, wallHeight, cam.Squash));
            props[3] = DrawProperty.Vector(HeatWindowId, new NVector4(
                invCapW, invCapH, -model.WinMinX * invCapW, -model.WinMinZ * invCapH));
            props[4] = DrawProperty.Vector(HeatCamAId, new NVector4(
                cam.EyeX, cam.EyeY, cam.EyeZ, cam.Persp ? 1f : 0f));
            props[5] = DrawProperty.Vector(HeatCamBId, new NVector4(
                cam.Fx, cam.Fy, cam.Fz, cam.TanHalf));
            props[6] = DrawProperty.Vector(HeatCamCId, new NVector4(
                cam.Rx, cam.Ry, cam.Rz, cam.Aspect));
            props[7] = DrawProperty.Vector(HeatCamDId, new NVector4(
                cam.Ux, cam.Uy, cam.Uz, cam.FocalPx));
            props[8] = DrawProperty.Vector(HeatOrthoId, new NVector4(
                cam.OrthoSize, cam.OrthoPxPerCell, firstPerson, -1f));
            props[9] = DrawProperty.Vector(HeatClipId, new NVector4(
                cam.Near, cam.Far, 1f, 0f));
            props[10] = DrawProperty.Vector(HeatLookAId, new NVector4(
                look.FireTopFraction, look.TempTopFraction, look.OrbitalTopFraction, look.DensityGain));
            props[11] = DrawProperty.Vector(HeatLookBId, new NVector4(
                look.VerticalFall, look.NoiseFreq, look.RiseSpeed, look.DisplacementGain));
            props[12] = DrawProperty.Vector(HeatLookCId, new NVector4(
                look.Sway, look.FirstPersonAttenuation, look.EyeInsideAttenuation, 0f));

            // Stacked floors (IsoRim.Floors / IsoRimZ FloorLayout): the heat mask
            // is baked over raw map rows, so the storeys above the ground live in
            // their own row bands and on their own floor heights. The full-screen
            // pass is run once per SHOWN storey that the mask's content rows
            // overlap, each with _HeatFloor = (storey height, row shift, peek
            // fade, 0): the shader integrates the plume from the storey's floor
            // up and reads the mask at raw row (P.z + shift), so every storey
            // gets its own heat columns on its own slab level. Hidden storeys
            // are skipped, peeked ones are dimmed by their kept share. Without
            // floors this is one pass with floor = ground (the historical draw).
            int sliceCount = IsoRimFloors3D.SliceByFloor(
                map,
                model.WinMinZ + Math.Max(0, model.ContentMinZ),
                Math.Max(1, model.ContentH),
                slices);
            bool drew = false;
            for (int i = 0; i < sliceCount; i++)
            {
                IsoRimFloors3D.FloorSlice s = slices[i];
                props[13] = DrawProperty.Vector(HeatFloorId, new NVector4(
                    s.Height, s.Shift, s.Fade, 0f));

                Graphics.DrawMesh(
                    mesh,
                    Matrix4x4.identity,
                    mat,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(props.AsSpan()));
                drew = true;
            }

            if (drew)
            {
                VisualTweaksLog.TraceOnce(ref loggedDraw, "Heat haze 3D presenter drawing (VisualTweaks3DHeatHaze).");
            }

            return drew;
        }

        private static bool IsPhotoOrFirstPersonBlocked()
        {
            // Photo / scene-image draws use a temporary camera installed through
            // IsoRim's own photo path; CurrentViewPose reports it, so the pass
            // follows that camera too. Nothing to block here.
            return false;
        }

        // ---- scene depth probe ----------------------------------------------------

        private bool ProbeDepth()
        {
            if (!probeResolved)
            {
                probeResolved = true;
                Type? grabType = typeof(IsoRimApi).Assembly.GetType("IsoRim.DepthGrab", false);
                if (grabType == null)
                {
                    throw new InvalidOperationException(
                        "IsoRim.DepthGrab not found: cannot confirm the scene depth copy, 3D heat haze disabled.");
                }

                copiesField = grabType.GetField("Copies", BindingFlags.Public | BindingFlags.Static);
                brokenField = grabType.GetField("Broken", BindingFlags.Public | BindingFlags.Static);
                if (copiesField == null || brokenField == null)
                {
                    throw new InvalidOperationException(
                        "IsoRim.DepthGrab fields changed (Copies/Broken missing): 3D heat haze disabled.");
                }
            }

            if (brokenField != null && brokenField.GetValue(null) is bool broken && broken)
            {
                throw new InvalidOperationException("IsoRim scene depth copy is broken; 3D heat haze disabled.");
            }

            int copies = copiesField != null && copiesField.GetValue(null) is int c ? c : 0;
            if (lastCopies < 0)
            {
                // First observation only establishes the baseline: the next
                // frame that advances the counter confirms live depth.
                lastCopies = copies;
                staleFrames = 0;
                depthConfirmed = false;
                return false;
            }

            if (copies != lastCopies)
            {
                lastCopies = copies;
                depthConfirmed = true;
                staleFrames = 0;
                return true;
            }

            staleFrames++;
            if (staleFrames > DepthStaleFrames)
            {
                // Transient: no copy arrived for a while (ambient occlusion and
                // sun shadows both off, or rendering paused). Report "no depth"
                // for this frame — the Base renderer draws its 2D quad — and keep
                // probing so 3D comes back on its own once copies resume.
                depthConfirmed = false;
            }

            return depthConfirmed;
        }

        // ---- camera ---------------------------------------------------------------

        private struct CameraFrame
        {
            public float EyeX, EyeY, EyeZ;
            public float Fx, Fy, Fz, TanHalf;
            public float Rx, Ry, Rz, Aspect;
            public float Ux, Uy, Uz, FocalPx;
            public float OrthoSize, OrthoPxPerCell;
            public float Near, Far;
            public float Squash;
            public bool Persp;
        }

        private static bool TryGetCamera(out CameraFrame cam)
        {
            cam = default;
            float w = Screen.width;
            float h = Screen.height;
            if (!(w > 1f) || !(h > 1f))
            {
                return false;
            }

            global::IsoRim.ViewPose pose = IsoRimApi.CurrentViewPose;
            float yawDeg = pose.Yaw;
            float pitchDeg = pose.Pitch;
            float p = pitchDeg * Mathf.Deg2Rad;
            float y = yawDeg * Mathf.Deg2Rad;
            float sy = Mathf.Sin(y), cy = Mathf.Cos(y);
            float sp = Mathf.Sin(p), cp = Mathf.Cos(p);

            cam.Aspect = w / h;
            cam.Persp = pose.Perspective;
            cam.Fx = sy * cp;
            cam.Fy = -sp;
            cam.Fz = cy * cp;
            cam.Rx = cy;
            cam.Ry = 0f;
            cam.Rz = -sy;
            cam.Ux = sy * sp;
            cam.Uy = cp;
            cam.Uz = cy * sp;

            float fov = pose.Fov > 1f ? pose.Fov : IsoRimApi.FieldOfView;
            cam.TanHalf = cam.Persp && fov > 1f ? Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) : 0f;
            cam.OrthoSize = pose.OrthoSize > 1e-4f ? pose.OrthoSize : 10f;
            cam.FocalPx = cam.Persp && cam.TanHalf > 1e-5f ? 0.5f * h / cam.TanHalf : 0f;
            cam.OrthoPxPerCell = 0.5f * h / Mathf.Max(cam.OrthoSize, 1e-4f);
            cam.Near = pose.Near > 1e-5f ? pose.Near : 0.3f;
            cam.Far = pose.Far > cam.Near + 1f ? pose.Far : cam.Near + 200f;
            float squash = IsoRimApi.HeightSquash;
            cam.Squash = squash > 1e-6f ? squash : 0.003f;

            Vector3 eye;
            if (pose.Eye.HasValue && IsFinite(pose.Eye.Value))
            {
                eye = pose.Eye.Value;
            }
            else if (!cam.Persp)
            {
                // Orthographic fallback: recover the eye from the focus ground
                // point (same construction as IsoRim's ortho camera).
                Vector3 focus = pose.Focus ?? IsoRimApi.ScreenToHeight(new Vector2(w * 0.5f, h * 0.5f), 0f);
                float half = cam.OrthoSize / Mathf.Max(Mathf.Tan(p), 1e-3f) + 45f;
                eye = new Vector3(
                    focus.x - cam.Fx * (half + 5f),
                    0f - cam.Fy * (half + 5f),
                    focus.z - cam.Fz * (half + 5f));
            }
            else
            {
                return false;
            }

            cam.EyeX = eye.x;
            cam.EyeY = eye.y;
            cam.EyeZ = eye.z;
            return true;
        }

        private static bool IsFinite(Vector3 v)
        {
            return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)
                || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
        }

        // ---- mesh & material ------------------------------------------------------

        private Mesh EnsureQuadMesh()
        {
            if (quadMesh == null)
            {
                Mesh mesh = new Mesh { name = "VisualTweaks3DHeatHazeQuad" };
                mesh.SetVertices(new[]
                {
                    new Vector3(-1f, -1f, 0f),
                    new Vector3(1f, -1f, 0f),
                    new Vector3(1f, 1f, 0f),
                    new Vector3(-1f, -1f, 0f),
                    new Vector3(1f, 1f, 0f),
                    new Vector3(-1f, 1f, 0f),
                });
                mesh.SetTriangles(new[] { 0, 1, 2, 3, 4, 5 }, 0);
                mesh.bounds = new Bounds(Vector3.zero, new Vector3(1e6f, 1e6f, 1e6f));
                quadMesh = mesh;
            }

            return quadMesh;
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
                throw new InvalidOperationException("Shader '" + ShaderDefName + "' failed to compile or parse.");
            }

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

        public void Dispose()
        {
            if (material != null)
            {
                UnityEngine.Object.Destroy(material);
                material = null;
            }

            if (quadMesh != null)
            {
                UnityEngine.Object.Destroy(quadMesh);
                quadMesh = null;
            }
        }
    }
}