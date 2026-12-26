using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;

namespace VisualTweaks
{
    /// <summary>
    /// Reads the Graser look constants from the player settings into the pure
    /// <see cref="GraserBeamLook"/> shared by the 2D/3D presenters and the lab.
    /// </summary>
    public static class GraserBeamLooks
    {
        public static GraserBeamLook Read()
        {
            return new GraserBeamLook
            {
                CoreWidth = VisualTweaksSettings.graserCoreWidth,
                SheathWidth = VisualTweaksSettings.graserSheathWidth,
                HaloWidth = VisualTweaksSettings.graserHaloWidth,
                MuzzleSize = VisualTweaksSettings.graserMuzzleSize,
                ImpactSize = VisualTweaksSettings.graserImpactSize,
                ArcSize = VisualTweaksSettings.graserArcSize,
                ArcGain = VisualTweaksSettings.graserArcGain,
                // Vanilla Mote_GraserBeamBase carries _Intensity = 2 in its
                // shader parameters; scale every gain relative to that stock value.
                GainScale = GraserBeamBridge.MoteIntensity * 0.5f,
                CloudScrollA = GraserBeamBridge.AmCloudScrollA,
                CloudScrollB = GraserBeamBridge.AmCloudScrollB,
            };
        }
    }

    /// <summary>
    /// 2D presenter for the Graser sweep family. Turns each pure
    /// <see cref="GraserBeamModel"/> back into the exact GraserBeamInstance the
    /// original <see cref="GraserBeamRenderer"/> always consumed (same matrix,
    /// same fields, same shader, same mesh, same queue), so the no-IsoRim /
    /// 3D-off path is pixel-identical to before.
    /// </summary>
    internal sealed class GraserBeamPresenter2D : IDisposable
    {
        private GraserBeamRenderer? renderer;
        private readonly List<GraserBeamInstance> instances = new List<GraserBeamInstance>();

        internal void Draw(CellRect view, List<GraserBeamModel> models)
        {
            if (renderer == null)
            {
                renderer = new GraserBeamRenderer();
            }

            instances.Clear();
            for (int i = 0; i < models.Count; i++)
            {
                instances.Add(ToInstance(models[i]));
            }

            renderer.Draw(view, instances);
        }

        internal static GraserBeamInstance ToInstance(GraserBeamModel model)
        {
            Vector3 position = new Vector3(model.CenterX, GraserBeamRenderer.Altitude, model.CenterZ);
            Quaternion rotation = Quaternion.AngleAxis(model.RotationDeg, Vector3.up);
            Vector3 scale = new Vector3(model.QuadWidth, 1f, model.Length + model.Pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotation, scale);

            return new GraserBeamInstance
            {
                CenterX = model.CenterX,
                CenterZ = model.CenterZ,
                Radius = model.Radius,
                Length = model.Length,
                QuadWidth = model.QuadWidth,
                Pad = model.Pad,
                AgeSecs = model.AgeSecs,
                Alpha = model.Alpha,
                Intensity = model.Intensity,
                Seed = model.Seed,
                DirX = model.DirX,
                DirZ = model.DirZ,
                CoreR = model.CoreR,
                CoreG = model.CoreG,
                CoreB = model.CoreB,
                WidthScale = model.WidthScale,
                Cloud = model.Cloud,
                IsVge = model.IsVge,
                StartEdgeFade = model.StartEdgeFade,
                EndEdgeFade = model.EndEdgeFade,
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