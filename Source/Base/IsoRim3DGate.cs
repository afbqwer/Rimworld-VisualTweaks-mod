using System;

namespace VisualTweaks
{
    /// <summary>
    /// Handshake for the effects that are NOT adapted to IsoRim's 3D view and are
    /// simply switched off while it is live (vacuum leak, mech sparks, building
    /// impact debris, ground heat marks, the standalone deadlife dust pass and
    /// AO's wind streamline overlay).
    ///
    /// The optional VisualTweaksIsoRim assembly injects <see cref="IsViewActive"/>
    /// at startup; the base assembly and the AO assembly never reference IsoRim
    /// themselves. Without IsoRim, or after a failed version check, the delegate
    /// stays null and nothing is suppressed. While IsoRim's 3D view is off (key 0)
    /// or has not drawn a frame yet, <see cref="Suppressed"/> is false as well, so
    /// every effect behaves exactly as before.
    /// </summary>
    public static class IsoRim3DGate
    {
        /// <summary>
        /// Injected once at startup by VisualTweaksIsoRim; true while IsoRim's 3D
        /// view is on and has drawn a frame (Api.ViewReady). Null while IsoRim is
        /// absent or failed its version check.
        /// </summary>
        public static Func<bool>? IsViewActive;

        /// <summary>
        /// True once the IsoRim compatibility assembly is loaded and injected its
        /// probe. The settings window keys its "auto-disabled in 3D" notes off this,
        /// so they only appear when IsoRim is actually present.
        /// </summary>
        public static bool Available => IsViewActive != null;

        /// <summary>
        /// True while IsoRim's 3D view is live. Unadapted effects skip drawing and
        /// spawning on this flag; a failing probe is treated as "not 3D" so the
        /// flat path keeps working.
        /// </summary>
        public static bool Suppressed
        {
            get
            {
                Func<bool>? probe = IsViewActive;
                if (probe == null)
                {
                    return false;
                }

                try
                {
                    return probe();
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }
    }
}
