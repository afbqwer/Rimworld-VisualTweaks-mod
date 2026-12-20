using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// XML-configurable compatibility entry for a third-party pulse beam Mote.
    /// Add one of these to Defs/VisualTweaksPulseBeamCompat.xml (or a patch)
    /// naming the beam's ThingDef; PulseBeamBridge validates the def and routes
    /// its native MoteBeam draw into the procedural pulse layer. The vanilla
    /// pulse beam is handled separately and never needs an entry here.
    /// </summary>
    public sealed class PulseBeamCompatDef : Def
    {
        // ThingDef.defName of the MoteDualAttached beam to replace. Missing
        // defs (source mod not loaded) are skipped silently.
        public string moteDef = string.Empty;

        // Absolute lateral width scale; <= 0 uses the def's own native quad
        // width (graphicData.drawSize.x * drawSize.y), same as VGE's beams.
        public float widthScale;

        // Multiplier applied to the player's beam intensity for this def.
        // Defaults to 1; lower it for rapid bursts whose beams stack additively.
        public float intensityScale = 1f;

        // Sample the def's beam sprite once for its saturated hue, so each
        // external beam keeps its own red / gold / orange colour. When false
        // (or no sprite is readable) the material palette above is used.
        public bool sampleHue = true;

        // Enable the white core -> coloured sheath -> dark same-hue rim -> halo
        // cross-section for this def. Off keeps the original two-layer pulse
        // look. Configured per def because the vanilla pulse must stay no-sandwich.
        public bool sandwich;

        // Use the Mote def's own lifespan and fade envelope (Mote.Alpha) like
        // VGE, instead of the shared pulse duration setting.
        public bool useDefClock = true;

        // Whether this beam leaves ground heat / scorch marks at its impact.
        // Disable for many-round bursts to avoid stacking marks on one cell.
        public bool groundMarks = true;
    }
}