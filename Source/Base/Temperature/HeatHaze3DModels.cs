namespace VisualTweaks.HeatHaze3D
{
    /// <summary>
    /// Pure per-frame snapshot of the Base heat-haze bake, handed to the
    /// optional IsoRim 3D presenter. No UnityEngine / Verse types: the lab
    /// compiles this same file and builds the same model from its fixtures.
    ///
    /// The mask texture keeps the 2D layout (RGBA32, one texel per cell):
    ///   R = normalised cell temperature (0..1 of 240 C)
    ///   G = direct fire / heat-pusher / heater plume (0..1)
    ///   B = transient orbital-strike heating (0..1)
    /// </summary>
    public sealed class HeatHazeVolumeModel
    {
        // Mask texture capacity and the baked window inside it, in map cells.
        public int CapacityW = 1;
        public int CapacityH = 1;
        public int WinMinX;
        public int WinMinZ;
        public int WinW = 1;
        public int WinH = 1;

        // Tight bounding box of cells that can produce any shimmer, in
        // window-local cells (x from left, z from top-left, padded). ContentW/H
        // <= 0 means nothing hot is visible and the presenter must not draw.
        public int ContentMinX;
        public int ContentMinZ;
        public int ContentW;
        public int ContentH;

        // Existing heat-haze settings, unchanged meaning.
        public float Time;
        public float Intensity = 1f;
        public float Scale = 1f;
        public float Speed = 1f;
        public float StartNorm = 0.1458f;
        public float FullNorm = 0.3333f;
        public float FireBoost = 1f;
        public float Amplitude = 2.5f;
        public float OrbitalStrength = 1f;
        public float OrbitalAmplitude = 1f;

        public bool HasContent => ContentW > 0 && ContentH > 0 && WinW > 0 && WinH > 0;
    }

    /// <summary>
    /// Appearance constants of the 3D volumetric heat plume. Pure data so the
    /// lab and the presenter share one source of truth.
    /// </summary>
    public sealed class HeatHaze3DLook
    {
        // Plume ceiling as a fraction of the effective plume scale (WallHeight
        // clamped up to a minimum, see the shader — IsoRim's default wall is
        // only 1.2 cells, which made the plume hug the floor). Room
        // temperature is a broad shimmering body of hot air; a local fire or
        // heater rises as a tall narrow column well above the object; an
        // orbital strike is a wide, hot pillar.
        public float TempTopFraction = 0.55f;
        public float FireTopFraction = 1.05f;
        public float OrbitalTopFraction = 0.95f;

        // Density gain of the vertical integration (turns optical thickness
        // into screen displacement together with the amplitude slider).
        public float DensityGain = 1.0f;
        // Exponential falloff of density with normalised height. Kept gentle so
        // the upper part of the column is visible, not just a ground sheet.
        public float VerticalFall = 0.85f;
        // 3D turbulence frequency, cells^-1.
        public float NoiseFreq = 1.15f;
        // Advection speed of the turbulence upward, cells per speed unit.
        public float RiseSpeed = 0.85f;
        // World-space displacement gain (multiplied by the pixel scale at the
        // plume depth and by the amplitude slider).
        public float DisplacementGain = 0.30f;
        // Lateral sway of the plume with height, cells per cell.
        public float Sway = 0.10f;

        // First-person view attenuation (screen-filling shimmer is unpleasant);
        // a second, stronger attenuation applies when the eye is inside the plume.
        public float FirstPersonAttenuation = 0.35f;
        public float EyeInsideAttenuation = 0.15f;
    }

    public static class HeatHaze3DLooks
    {
        public static readonly HeatHaze3DLook Default = new HeatHaze3DLook();
    }
}