using System;
using UnityEngine;
using Verse;
using IsoRimApi = global::IsoRim.Api;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// Entry point of the optional IsoRim compatibility assembly. Mounted only
    /// when IsoRim (Peren.IsoRim17) is active (LoadFolders.xml), so the base
    /// assembly never references IsoRim.dll directly.
    ///
    /// M1 scope: the pulse beam (Beam Repeater, Mote_BeamRepeaterLaser) gets a
    /// 3D presenter. Registration is a delegate handshake on PulseBeam3D:
    /// without IsoRim, or after a failed version check, nothing is injected and
    /// the base keeps its original 2D path.
    /// </summary>
    [StaticConstructorOnStartup]
    internal static class IsoRim3DBootstrap
    {
        /// <summary>
        /// Lowest IsoRim API version this assembly was written against
        /// (Api.Version 82 while building). The fields used are all older than
        /// v20: ViewReady / ViewPitch / ViewYaw (v1), HeightSquash (v1),
        /// DrawnMatrix (v20), MuzzleHeight (v1). If IsoRim's API reports less,
        /// the 3D presenter is not registered and the 2D path stays active.
        /// </summary>
        internal const int MinApiVersion = 20;

        static IsoRim3DBootstrap()
        {
            try
            {
                int version = IsoRimApi.Version;
                if (version < MinApiVersion)
                {
                    Log.Warning("[Visual Tweaks] IsoRim API version " + version
                        + " is older than the required " + MinApiVersion
                        + "; pulse beam 3D presenter disabled, keeping 2D.");
                    return;
                }

                PulseBeam3D.CreatePresenter = CreatePresenter;
                PulseBeam3D.ResolveMuzzleHeight = ResolveMuzzleHeight;

                VisualTweaksLog.Info("IsoRim compatibility initialized (API v" + version
                    + ", pulse beam 3D presenter registered).");
            }
            catch (Exception ex)
            {
                // A failure here must leave the base mod working: no presenter
                // registered means the original 2D path is used untouched.
                Log.Error("[Visual Tweaks] IsoRim compatibility initialization failed: " + ex);
                PulseBeam3D.CreatePresenter = null;
                PulseBeam3D.ResolveMuzzleHeight = null;
            }
        }

        private static IPulseBeamPresenter3D CreatePresenter()
        {
            return new PulseBeamPresenter3D();
        }

        /// <summary>
        /// Muzzle height of the firing thing over its feet, from IsoRim's own
        /// weapon/body model query. Falls back to the base default on any
        /// failure (the resolver is guarded on the base side too).
        /// </summary>
        private static float ResolveMuzzleHeight(Thing? launcher)
        {
            if (launcher == null)
            {
                return PulseBeam3D.DefaultMuzzleHeight;
            }

            float height = IsoRimApi.MuzzleHeight(launcher);
            if (!(height > 0.05f) || float.IsNaN(height) || float.IsInfinity(height))
            {
                return PulseBeam3D.DefaultMuzzleHeight;
            }

            return Mathf.Clamp(height, 0.25f, 3f);
        }
    }
}