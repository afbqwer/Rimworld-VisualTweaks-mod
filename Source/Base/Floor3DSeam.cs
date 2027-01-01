using System;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Seam for stacked-floor geometry that the Base assembly may not compute
    /// itself (it never references IsoRim or IsoRimZ). VisualTweaksIsoRim
    /// injects <see cref="ThingLift"/> at startup; without IsoRim, or without a
    /// floor layout on the current map, every query here answers zero and the
    /// 3D models keep their ground-only values.
    ///
    /// What a lift is: the extra TRUE-space height (cells) at which a thing is
    /// drawn above the floor its row belongs to — a pawn standing on a stair
    /// step, a thing on a bridge deck. The value is SIGNED: a pawn descending a
    /// ladder / elevator / stair ramp has a negative rise upstream (IsoRimZ
    /// Jumps.Rise, kept by IsoRim Floors.ThingOffset) and the lift follows below
    /// the floor plane there. The floor's own storey height is NOT part of it:
    /// the IsoRim 3D presenters derive the storey height from the row band
    /// (IsoRim.Floors.FloorOfRow / FloorPlane), so passing only the layout lift
    /// keeps the two sources of height from double counting.
    /// </summary>
    public static class Floor3DSeam
    {
        /// <summary>
        /// Layout/bridge lift of one thing in true cells above its floor. Set by
        /// the IsoRim compatibility assembly; null means "no floors".
        /// </summary>
        public static Func<Thing, float>? ThingLift;

        public static bool Registered => ThingLift != null;

        /// <summary>
        /// Safe query: 0 when no seam is registered, the thing is null, the row
        /// has no floor, or the delegate throws.
        /// </summary>
        public static float Lift(Thing? thing)
        {
            Func<Thing, float>? resolver = ThingLift;
            if (thing == null || resolver == null)
            {
                return 0f;
            }

            try
            {
                float lift = resolver(thing);
                if (float.IsNaN(lift) || float.IsInfinity(lift))
                {
                    return 0f;
                }

                // Signed on purpose: upstream ThingOffset keeps a negative rise while
                // a pawn descends a ladder / elevator / stair ramp (IsoRimZ Jumps.Rise);
                // clamping to >= 0 here would leave the anchor hovering at the floor.
                if (lift > 20f)
                {
                    return 20f;
                }

                if (lift < -20f)
                {
                    return -20f;
                }

                return lift;
            }
            catch (Exception)
            {
                return 0f;
            }
        }
    }
}
