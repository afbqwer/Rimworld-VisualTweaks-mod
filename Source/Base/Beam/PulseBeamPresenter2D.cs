using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;

namespace VisualTweaks
{
    /// <summary>
    /// Reads the shared pulse-beam look constants from the player settings into
    /// the pure <see cref="PulseBeamLook"/> that both the mod presenters and the
    /// offline lab consume. Constants that are not player-tunable keep the
    /// defaults baked into PulseBeamLook (same values as BeamRenderer).
    /// </summary>
    public static class PulseBeamLooks
    {
        public static PulseBeamLook Read()
        {
            PulseBeamLook look = new PulseBeamLook
            {
                CoreWidth = VisualTweaksSettings.beamCoreWidth,
                HaloWidth = VisualTweaksSettings.beamHaloWidth,
                MuzzleSize = VisualTweaksSettings.beamMuzzleSize,
                ImpactSize = VisualTweaksSettings.beamImpactSize,
            };
            look.ApplyPalette((int)VisualTweaksSettings.beamPalette);
            return look;
        }
    }

    /// <summary>
    /// M1 2D presenter for the pulse beam. Built from the code that used to live
    /// in BeamLayer.Track / BeamLayer.Draw: turns each <see cref="PulseBeamModel"/>
    /// back into the exact BeamInstance the shared <see cref="BeamRenderer"/>
    /// always consumed (same matrix, same fields, same shader, same mesh, same
    /// queue), so the no-IsoRim / 3D-off path is pixel-identical to before.
    /// </summary>
    internal sealed class PulseBeamPresenter2D : IDisposable
    {
        private BeamRenderer? renderer;
        private readonly List<BeamInstance> instances = new List<BeamInstance>();

        internal void Draw(CellRect view, List<PulseBeamModel> models, int nowTick)
        {
            if (renderer == null)
            {
                renderer = new BeamRenderer();
            }

            instances.Clear();
            for (int i = 0; i < models.Count; i++)
            {
                instances.Add(ToInstance(models[i]));
            }

            renderer.Draw(view, instances, nowTick);
        }

        /// <summary>
        /// The original pulse-beam quad transform: same altitude, same yaw, same
        /// auto-fitted width/length, same per-instance shader parameters.
        /// </summary>
        internal static BeamInstance ToInstance(PulseBeamModel model)
        {
            Vector3 position = new Vector3(model.CenterX, BeamRenderer.Altitude, model.CenterZ);
            Quaternion rotation = Quaternion.AngleAxis(model.RotationDeg, Vector3.up);
            Vector3 scale = new Vector3(model.QuadWidth, 1f, model.Length + model.Pad * 2f);
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotation, scale);

            return new BeamInstance
            {
                CenterX = model.CenterX,
                CenterZ = model.CenterZ,
                Radius = model.Radius,
                Length = model.Length,
                QuadWidth = model.QuadWidth,
                Pad = model.Pad,
                Life = model.Life,
                InvLife = model.InvLife,
                Intensity = model.Intensity,
                Seed = model.Seed,
                DirX = model.DirX,
                DirZ = model.DirZ,
                Matrix = matrix,
                // Owner codes match the BeamSource enum order (Pulse=0, Vge=1,
                // Vwel=2, PulseCompat=3), so every source routed through the
                // unified model keeps its original switch gating / semantics.
                Source = (BeamSource)model.Owner,
                WidthScale = model.WidthScale,
                TimeScale = model.TimeScale,
                Alpha = model.Alpha,
                Sustain = model.Sustain,
                SpikeByT = model.SpikeByT,
                StartEdgeFade = model.StartEdgeFade,
                EndEdgeFade = model.EndEdgeFade,
                CoreR = model.CoreR,
                CoreG = model.CoreG,
                CoreB = model.CoreB,
                UseCoreColor = model.UseCoreColor,
                Sandwich = model.Sandwich,
                HollowCore = model.HollowCore,
                StartTick = model.StartTick,
                StartRealtime = model.StartRealtime,
                UseTicks = model.UseTicks,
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