using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// XML-configurable compatibility entry for a pulse beam Mote. Two forms:
    ///
    ///   Third-party beam (default): set <c>moteDef</c> to the beam's
    ///   MoteDualAttached ThingDef; PulseBeamBridge validates it and routes its
    ///   native MoteBeam draw into the procedural pulse layer with this entry's
    ///   width / hue / timing / sandwich / ground-mark settings.
    ///
    ///   Per-weapon vanilla-pulse override: leave <c>moteDef</c> empty (or set
    ///   it to the vanilla Mote_BeamRepeaterLaser) and set <c>weaponDef</c> to
    ///   the firing weapon's ThingDef. Several guns share the one vanilla pulse
    ///   Mote def, so this entry only restyles shots fired by that weapon while
    ///   the weapon stays on the vanilla pulse path (same switch, palette and
    ///   timing). Only <c>widthScale</c>, <c>intensityScale</c> and
    ///   <c>groundMarks</c> apply in that form; sampleHue / sandwich /
    ///   useDefClock are ignored so the vanilla pulse keeps its two-layer look.
    /// </summary>
    public sealed class PulseBeamCompatDef : Def
    {
        // ThingDef.defName of the MoteDualAttached beam to replace. Missing
        // defs (source mod not loaded) are skipped silently. With weaponDef
        // set this may be omitted or name the vanilla Mote_BeamRepeaterLaser.
        public string moteDef = string.Empty;

        // Optional ThingDef.defName of the firing weapon for a vanilla-pulse
        // override (see class summary). Empty for a normal third-party beam
        // entry. Missing weapons are skipped silently.
        public string weaponDef = string.Empty;

        // Absolute lateral width scale; for a third-party beam <= 0 uses the
        // def's own native quad width (graphicData.drawSize.x * drawSize.y),
        // same as VGE's beams. For a weapon override this multiplies the shared
        // pulse look (1 = the stock pulse width), so 1.5 widens it by half.
        public float widthScale;

        // Multiplier applied to the player's beam intensity for this beam /
        // weapon. Defaults to 1; lower it for rapid bursts whose beams stack
        // additively.
        public float intensityScale = 1f;

        // Sample the def's beam sprite once for its saturated hue, so each
        // external beam keeps its own red / gold / orange colour. When false
        // (or no sprite is readable) the material palette above is used.
        // Ignored for weapon overrides.
        public bool sampleHue = true;

        // Enable the white core -> coloured sheath -> dark same-hue rim -> halo
        // cross-section for this def. Off keeps the original two-layer pulse
        // look. Configured per def because the vanilla pulse must stay no-sandwich.
        // Ignored for weapon overrides.
        public bool sandwich;

        // Hollow dark-core cross-section: the beam axis stays dark and the
        // light is carried by two bright rails on either side plus a coloured
        // outer halo, mimicking edge-lit beam sprites (Moyo2's laminar field
        // colider has a black centre with blue-cyan edges). The rail and halo
        // colours come from the sampled hue (or the material halo colour when
        // sampleHue is off). Takes precedence over sandwich when both are set.
        // Ignored for weapon overrides.
        public bool hollowCore;

        // Use the Mote def's own lifespan and fade envelope (Mote.Alpha) like
        // VGE, instead of the shared pulse duration setting. Ignored for weapon
        // overrides (they keep the vanilla pulse duration setting).
        public bool useDefClock = true;

        // Whether this beam leaves ground heat / scorch marks at its impact.
        // Disable for many-round bursts to avoid stacking marks on one cell.
        public bool groundMarks = true;

        // Animation time multiplier for a weapon override: 1 = the shared pulse
        // timing (tuned for the vanilla Beam Repeater's rapid burst); 3 stretches
        // the whole pulse animation over 3x the time — beam lifetime, attack,
        // decay, ignition spike, muzzle / impact flash and the energy noise /
        // travelling pulse drift all run 3x slower. Clamped to 0.25-8. Ignored
        // for third-party beam entries (their clock comes from useDefClock).
        public float animationTimeScale = 1f;
    }
}