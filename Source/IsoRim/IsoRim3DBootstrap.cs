using System;
using UnityEngine;
using Verse;
using VisualTweaks.Beam3D;
using VisualTweaks.HeatHaze3D;
using VisualTweaks.ShieldRipple3D;
using IsoRimApi = global::IsoRim.Api;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// Entry point of the optional IsoRim compatibility assembly. Mounted only
    /// when IsoRim (Peren.IsoRim17) is active (LoadFolders.xml), so the base
    /// assembly never references IsoRim.dll directly.
    ///
    /// M2 scope: the whole beam family (pulse / pulse-compat / VGE / VWEL through
    /// DrawPulse, the Graser sweep and VGE sustained anticraft beam through
    /// DrawGraser, orbital strikes through DrawOrbital) shares one 3D presenter
    /// and one registration seam (<see cref="Beam3DSeam"/>): without IsoRim, or after
    /// a failed version check, nothing is injected and the base keeps its
    /// original 2D paths.
    /// </summary>
    [StaticConstructorOnStartup]
    internal static class IsoRim3DBootstrap
    {
        /// <summary>
        /// Lowest IsoRim API version this assembly was written against
        /// (Api.Version 82 while building). The fields used are all older than
        /// v20: ViewReady / ViewPitch / ViewYaw (v1), HeightSquash (v1),
        /// DrawnMatrix (v20), MuzzleHeight (v1). If IsoRim's API reports less,
        /// the 3D presenter is not registered and the 2D paths stay active.
        /// </summary>
        internal const int MinApiVersion = 20;

        /// <summary>
        /// Temporary kill switch for the volumetric heat-haze presenter.
        /// The 3D plume still has unresolved visual issues, so the Base
        /// renderer keeps its original 2D heat-haze quad until this is turned
        /// back on. Re-enabling also requires uncommenting the VisualTweaks3DHeatHaze
        /// ShaderDef in IsoRim/Defs/VisualTweaks3DShaders.xml.
        /// </summary>
        internal static readonly bool EnableHeatHaze3D = false;

        static IsoRim3DBootstrap()
        {
            try
            {
                int version = IsoRimApi.Version;
                if (version < MinApiVersion)
                {
                    Log.Warning("[Visual Tweaks] IsoRim API version " + version
                        + " is older than the required " + MinApiVersion
                        + "; beam 3D presenters disabled, keeping 2D.");
                    return;
                }

                Beam3DSeam.CreatePresenter = CreatePresenter;
                Beam3DSeam.ResolveMuzzleHeight = ResolveMuzzleHeight;
                Shield3DSeam.CreatePresenter = CreateShieldPresenter;
                Shockwave3DSeam.CreatePresenter = CreateShockwavePresenter;
                ShieldRipple3DSeam.CreatePresenter = CreateShieldRipplePresenter;
                Gas3DSeam.CreatePresenter = CreateGasPresenter;
                ColdMist3DSeam.CreatePresenter = CreateColdMistPresenter;

                // Effects that are not adapted to the 3D view (vacuum leak, mech
                // sparks, building impact debris, ground heat marks, the standalone
                // deadlife dust pass, AO wind streamlines) are auto-disabled while
                // the 3D view is live. They come back as soon as the flat view is.
                IsoRim3DGate.IsViewActive = IsViewActive;

                // Stacked floors (IsoRim.Floors + IsoRimZ FloorLayout): the Base
                // drivers cannot reference IsoRim, so the layout lift (stair step /
                // bridge deck) of a thing is handed over through Floor3DSeam. All
                // other floor placement happens inside the presenters through
                // IsoRimFloors3D, which reads the same IsoRim.Floors state.
                Floor3DSeam.ThingLift = IsoRimFloors3D.ThingLift;

                if (EnableHeatHaze3D)
                {
                    if (version >= 66)
                    {
                        HeatHaze3DSeam.CreatePresenter = CreateHeatHazePresenter;
                    }
                    else
                    {
                        Log.Warning("[Visual Tweaks] IsoRim API version " + version
                            + " lacks CurrentViewPose (needs 66+); 3D heat haze disabled, keeping 2D.");
                    }
                }
                // Else deliberately not registered: the Base heat-haze renderer
                // falls back to its original 2D quad.

                VisualTweaksLog.Info("IsoRim compatibility initialized (API v" + version
                    + ", 3D presenters registered: beam family pulse / graser / orbital, shield shells dome / bubble, shield hit ripple, explosion shockwave, volumetric gas, ground-hugging cold mist"
                    + (EnableHeatHaze3D && version >= 66 ? ", volumetric heat haze" : string.Empty)
                    + "; unadapted effects auto-disabled in 3D: vacuum leak, mech sparks, building impact debris, heat marks, standalone deadlife dust, AO wind streamlines"
                    + (EnableHeatHaze3D ? string.Empty : ", 3D heat haze temporarily disabled (2D heat haze active)")
                    + ").");
            }
            catch (Exception ex)
            {
                // A failure here must leave the base mod working: no presenter
                // registered means the original 2D paths are used untouched.
                Log.Error("[Visual Tweaks] IsoRim compatibility initialization failed: " + ex);
                Beam3DSeam.CreatePresenter = null;
                Beam3DSeam.ResolveMuzzleHeight = null;
                Shield3DSeam.CreatePresenter = null;
                Shockwave3DSeam.CreatePresenter = null;
                ShieldRipple3DSeam.CreatePresenter = null;
                Gas3DSeam.CreatePresenter = null;
                ColdMist3DSeam.CreatePresenter = null;
                HeatHaze3DSeam.CreatePresenter = null;
                IsoRim3DGate.IsViewActive = null;
                Floor3DSeam.ThingLift = null;
            }
        }

        /// <summary>
        /// True while IsoRim's 3D view is on and has drawn a frame; gates the
        /// auto-disable of effects that have no 3D presenter.
        /// </summary>
        private static bool IsViewActive()
        {
            return IsoRimApi.ViewReady;
        }

        private static IBeam3DPresenter? CreatePresenter()
        {
            return new BeamPresenter3D();
        }

        private static IShield3DPresenter? CreateShieldPresenter()
        {
            return new ShieldPresenter3D();
        }

        private static IShockwave3DPresenter? CreateShockwavePresenter()
        {
            return new ShockwavePresenter3D();
        }

        private static IShieldRipple3DPresenter? CreateShieldRipplePresenter()
        {
            return new ShieldRipplePresenter3D();
        }

        private static IGas3DPresenter? CreateGasPresenter()
        {
            return new GasPresenter3D();
        }

        private static IColdMist3DPresenter? CreateColdMistPresenter()
        {
            return new ColdMistPresenter3D();
        }

        private static IHeatHaze3DPresenter? CreateHeatHazePresenter()
        {
            return new HeatHazePresenter3D();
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
                return Beam3DSeam.DefaultMuzzleHeight;
            }

            float height = IsoRimApi.MuzzleHeight(launcher);
            if (!(height > 0.05f) || float.IsNaN(height) || float.IsInfinity(height))
            {
                return Beam3DSeam.DefaultMuzzleHeight;
            }

            return Mathf.Clamp(height, 0.25f, 3f);
        }
    }
}