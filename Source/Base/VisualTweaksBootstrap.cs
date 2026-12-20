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
            // Every bridge initializer, patch install and prewarm step is isolated:
            // one failing step must never skip the steps registered after it.
            Run("GasFieldBridge.Initialize", GasFieldBridge.Initialize);
            Run("ExplosionRippleBridge.Initialize", ExplosionRippleBridge.Initialize);
            Run("HeatHazeBridge.Initialize", HeatHazeBridge.Initialize);
            Run("ColdMistBridge.Initialize", ColdMistBridge.Initialize);
            Run("VacuumLeakBridge.Initialize", VacuumLeakBridge.Initialize);
            Run("ShieldDomeBridge.Initialize", ShieldDomeBridge.Initialize);
            Run("MechSparkBridge.Initialize", MechSparkBridge.Initialize);
            Run("BuildingImpactBridge.Initialize", BuildingImpactBridge.Initialize);
            Run("BeamBridge.Initialize", BeamBridge.Initialize);
            Run("GraserBeamBridge.Initialize", GraserBeamBridge.Initialize);
            Run("OrbitalBeamBridge.Initialize", OrbitalBeamBridge.Initialize);
            Run("VgeBeamBridge.Initialize", VgeBeamBridge.Initialize);
            Run("VwelBeamBridge.Initialize", VwelBeamBridge.Initialize);
            Run("PulseBeamBridge.Initialize", PulseBeamBridge.Initialize);

            int culledDefsFixed = 0;
            Run("ShieldCullFix.Apply", () => culledDefsFixed = ShieldCullFix.Apply());

            Harmony harmony = new Harmony("assssssqwww.visualtweaks");
            Run("GasFieldPatches.Apply", () => GasFieldPatches.Apply(harmony));
            Run("ExplosionRipplePatches.Apply", () => ExplosionRipplePatches.Apply(harmony));
            Run("ShieldRipplePatches.Apply", () => ShieldRipplePatches.Apply(harmony));
            Run("ShieldVisibilityPatches.Apply", () => ShieldVisibilityPatches.Apply(harmony));
            Run("ShieldDomePatches.Apply", () => ShieldDomePatches.Apply(harmony));
            Run("PersonalShieldPatches.Apply", () => PersonalShieldPatches.Apply(harmony));
            Run("CombatExtendedShieldCompat.Apply", () => CombatExtendedShieldCompat.Apply(harmony));
            Run("CombatExtendedExplosionCompat.Apply", () => CombatExtendedExplosionCompat.Apply(harmony));
            Run("VefRepulsorShieldCompat.Apply", () => VefRepulsorShieldCompat.Apply(harmony));
            Run("VefShieldBubbleCompat.Apply", () => VefShieldBubbleCompat.Apply(harmony));
            Run("VefHediffShieldCompat.Apply", () => VefHediffShieldCompat.Apply(harmony));
            Run("ShieldOverridePatches.Apply", () => ShieldOverridePatches.Apply(harmony));
            Run("ShieldRestorePatches.Apply", () => ShieldRestorePatches.Apply(harmony));
            Run("VacuumBreachPatches.Apply", () => VacuumBreachPatches.Apply(harmony));
            Run("MechSparkPatches.Apply", () => MechSparkPatches.Apply(harmony));
            Run("BuildingImpactPatches.Apply", () => BuildingImpactPatches.Apply(harmony));
            Run("BeamPatches.Apply", () => BeamPatches.Apply(harmony));
            Run("BeamLandingPatches.Apply", () => BeamLandingPatches.Apply(harmony));
            Run("OrbitalBeamPatches.Apply", () => OrbitalBeamPatches.Apply(harmony));
            Run("VgeBeamPatches.Apply", () => VgeBeamPatches.Apply(harmony));
            Run("VwelBeamPatches.Apply", () => VwelBeamPatches.Apply(harmony));
            Run("RenderDrawDiagnostics.Apply", () => RenderDrawDiagnostics.Apply(harmony));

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
            Run("ShieldHexMap.Prewarm", ShieldHexMap.Prewarm);

            Run("startup log", () => VisualTweaksLog.Info("base initialized (gas field renderer "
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
                + ", configured pulse compat "
                + (PulseBeamBridge.Available
                    ? (PulseBeamBridge.Active ? "ready" : "present, disabled")
                    : "n/a")
                + ", off-screen shield culling fixed on "
                + culledDefsFixed + " def(s))."));
        }

        private static void Run(string step, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("[Visual Tweaks] Bootstrap step '" + step + "' failed: " + ex);
            }
        }
    }
}