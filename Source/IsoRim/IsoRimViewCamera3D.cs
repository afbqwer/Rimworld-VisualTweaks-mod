using UnityEngine;
using VisualTweaks.Gas3D;
using IsoRimApi = global::IsoRim.Api;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// True-space view camera shared by the 3D presenters that draw
    /// camera-aligned slice stacks (gas volume and ground-hugging cold mist).
    /// Built from IsoRim's public view API; falls back to a fixed iso-ortho
    /// frame when screen / view state is not available yet.
    /// </summary>
    internal static class IsoRimViewCamera3D
    {
        public static bool TryGet(out GasVolumeMath.GasViewCamera cam)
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

        public static GasVolumeMath.GasViewCamera Fallback()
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
        /// under two screen pixels (intersection of their camera rays).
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
    }
}
