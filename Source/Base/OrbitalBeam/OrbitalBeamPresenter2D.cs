using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;

namespace VisualTweaks
{
    /// <summary>
    /// 2D presenter for the orbital strike beam. Turns each pure
    /// <see cref="OrbitalBeamModel"/> back into the exact OrbitalBeamInstance
    /// the original <see cref="OrbitalBeamRenderer"/> always consumed (same
    /// matrix, same fields, same shader, same mesh, same queue), so the
    /// no-IsoRim / 3D-off path is pixel-identical to before.
    /// </summary>
    internal sealed class OrbitalBeamPresenter2D : IDisposable
    {
        private OrbitalBeamRenderer? renderer;
        private readonly List<OrbitalBeamInstance> instances = new List<OrbitalBeamInstance>();

        internal void Draw(CellRect view, List<OrbitalBeamModel> models)
        {
            if (renderer == null)
            {
                renderer = new OrbitalBeamRenderer();
            }

            instances.Clear();
            for (int i = 0; i < models.Count; i++)
            {
                instances.Add(ToInstance(models[i]));
            }

            renderer.Draw(view, instances);
        }

        internal static OrbitalBeamInstance ToInstance(OrbitalBeamModel model)
        {
            // Same construction as the original layer: local +Z follows the
            // horizontal downward axis (sky entry -> impact), centred half a
            // draw length back from the impact at the meta-overlay altitude.
            Quaternion rotation = Quaternion.AngleAxis(model.RotationDeg, Vector3.up);
            Vector3 center = new Vector3(
                model.ImpactX - model.DirX * model.Length * 0.5f,
                0f,
                model.ImpactZ - model.DirZ * model.Length * 0.5f);
            Vector3 position = new Vector3(center.x, OrbitalBeamRenderer.Altitude, center.z);
            Vector3 scale = new Vector3(model.QuadWidth, 1f, model.Length + model.Pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotation, scale);

            return new OrbitalBeamInstance
            {
                CenterX = model.CenterX,
                CenterZ = model.CenterZ,
                ImpactX = model.ImpactX,
                ImpactZ = model.ImpactZ,
                Radius = model.Radius,
                Length = model.Length,
                OrigLength = model.OrigLength,
                ExtendStart = model.ExtendStart,
                StartFade = model.StartFade,
                Width = model.Width,
                QuadWidth = model.QuadWidth,
                Pad = model.Pad,
                AgeSec = model.AgeSec,
                Alpha = model.Alpha,
                Head = model.Head,
                Flash = model.Flash,
                Seed = model.Seed,
                HeatRadius = model.HeatRadius,
                Intensity = model.Intensity,
                FlowSpeed = model.FlowSpeed,
                CoreR = model.CoreR,
                CoreG = model.CoreG,
                CoreB = model.CoreB,
                HaloR = model.HaloR,
                HaloG = model.HaloG,
                HaloB = model.HaloB,
                Matrix = matrix,
            };
        }

        public void Dispose()
        {
            renderer?.Dispose();
            renderer = null;
            instances.Clear();
        }
    }
}