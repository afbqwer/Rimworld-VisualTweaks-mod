using System;
using HarmonyLib;
using Verse;

namespace VisualTweaks
{
    [StaticConstructorOnStartup]
    internal static class VisualTweaksBootstrap
    {
        static VisualTweaksBootstrap()
        {
            try
            {
                GasFieldBridge.Initialize();
                ExplosionRippleBridge.Initialize();
                HeatHazeBridge.Initialize();
                ColdMistBridge.Initialize();
                VacuumLeakBridge.Initialize();
                ShieldDomeBridge.Initialize();
                MechSparkBridge.Initialize();
                BuildingImpactBridge.Initialize();
                BeamBridge.Initialize();
                GraserBeamBridge.Initialize();
                OrbitalBeamBridge.Initialize();
                VgeBeamBridge.Initialize();
                VwelBeamBridge.Initialize();

                int culledDefsFixed = ShieldCullFix.Apply();

                Harmony harmony = new Harmony("assssssqwww.visualtweaks");
                GasFieldPatches.Apply(harmony);
                ExplosionRipplePatches.Apply(harmony);
                ShieldRipplePatches.Apply(harmony);
                ShieldVisibilityPatches.Apply(harmony);
                ShieldDomePatches.Apply(harmony);
                PersonalShieldPatches.Apply(harmony);
                CombatExtendedShieldCompat.Apply(harmony);
                CombatExtendedExplosionCompat.Apply(harmony);
                VefRepulsorShieldCompat.Apply(harmony);
                VefShieldBubbleCompat.Apply(harmony);
                VefHediffShieldCompat.Apply(harmony);
                ShieldOverridePatches.Apply(harmony);
                ShieldRestorePatches.Apply(harmony);
                VacuumBreachPatches.Apply(harmony);
                MechSparkPatches.Apply(harmony);
                BuildingImpactPatches.Apply(harmony);
                BeamPatches.Apply(harmony);
                BeamLandingPatches.Apply(harmony);
                OrbitalBeamPatches.Apply(harmony);
                VgeBeamPatches.Apply(harmony);
                VwelBeamPatches.Apply(harmony);
                RenderDrawDiagnostics.Apply(harmony);

                // The hex lattice is baked HERE, not on the first shield that gets
                // drawn. Mod settings are read in the Mod constructor (CreateModClasses,
                // before static constructors), so the enabled flag and the density are
                // already the saved values, and the cost lands on the loading screen
                // instead of on a frame in the middle of a fight. No-ops when the
                // style is off or the shader did not compile.
                //
                // After the compat layers are installed on purpose: whether a VEF
                // shield family is drawing decides whether its atlas is needed, and
                // that is only known once those patches have resolved their types.
                ShieldHexMap.Prewarm();

                VisualTweaksLog.Info("base initialized (gas field renderer "
                    + (GasFieldBridge.ShaderReady ? "ready" : "disabled")
                    + ", explosion shockwave "
                    + (ExplosionRippleBridge.ShaderReady ? "ready" : "disabled")
                    + ", heat haze "
                    + (HeatHazeBridge.ShaderReady ? "ready" : "disabled")
                    + ", cold mist "
                    + (ColdMistBridge.ShaderReady ? "ready" : "disabled")
                    + ", vacuum leak "
                    + (VacuumLeakBridge.ShaderReady ? "ready" : "disabled")
                    + ", shield dome "
                    + (ShieldDomeBridge.ShaderReady ? "ready" : "disabled")
                    + ", metal-hit sparks "
                    + (MechSparkBridge.ShaderReady ? "ready" : "disabled")
                    + ", building impact debris "
                    + (BuildingImpactBridge.ShaderReady ? "ready" : "disabled")
                    + ", procedural beams "
                    + (BeamBridge.ShaderReady ? "ready" : "disabled")
                    + ", procedural Graser beam "
                    + (GraserBeamBridge.ShaderReady ? "ready" : "disabled")
                    + ", procedural orbital beam "
                    + (OrbitalBeamBridge.ShaderReady ? "ready" : "disabled")
                    + ", VFES wide graser compat "
                    + (GraserBeamBridge.VfesAvailable ? "present" : "n/a")
                    + ", VGE ship beam compat "
                    + (VgeBeamBridge.Available
                        ? (VgeBeamBridge.Active ? "ready" : "present, disabled")
                        : "n/a")
                    + ", VEF laser compat "
                    + (VwelBeamBridge.Available
                        ? (VwelBeamBridge.Active ? "ready" : "present, disabled")
                        : "n/a")
                    + ", off-screen shield culling fixed on "
                    + culledDefsFixed + " def(s)).");
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Base initialization failed: " + ex);
            }
        }
    }
}
