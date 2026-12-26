#version 450

// IsoRim 3D presenter fragment stage for the pulse beam: a volumetric-looking
// plasma lance designed for the camera-facing 3D ribbon, NOT a port of the 2D
// top-down decal shader.
//
// Why it is not a port of the 2D look:
//   * The 2D shader paints stacked lateral bands (sheath ring, outer ring,
//     hollow rails, 2D cross flash). On a billboard seen at an angle those
//     detached rings read as parallel extra "beams" and the additive sum clips
//     into a flat white strip with hard stair-stepped edges.
//   * Here the cross-section is one monotonic light profile - a tiny white-hot
//     core (with a slight plasma wobble), a coloured mid sheath, an exponential
//     halo and a very wide soft bloom - all summed in linear light and tone
//     mapped with 1 - exp(-x), so the beam reads as a single glowing volume
//     with a soft white centre and coloured shoulders.
//   * The impact burst and its 4-point cross star are NOT drawn here: they live
//     on a separate vertical billboard centred on the impact point
//     (VisualTweaks3DImpact.frag.glsl), because a single ribbon plane cannot
//     carry a world-aligned cross. This stage only draws the beam body and the
//     muzzle ignition, and lets the glow bump softly around the target.
//
// Beam-local coordinates come from the quad UVs:
//   along   = -pad + vUv.y * (length3D + 2 * pad)   0 at the muzzle, length3D at the target
//   lateral = (vUv.x - 0.5) * quad width            0 on the ribbon's centre line
//
// Ribbon orientation arrives from the vertex stage:
//   vAxis       world beam axis xyz (unit), w = length3D
//   vSide       world ribbon side xyz (unit), w = quad width
//   vCrossPerp  horizontal unit direction perpendicular to the beam ground trace

#ifdef INSTANCED
#include "InstanceTransforms.glsl"

layout(std430, set = 2, binding = 3) readonly buffer _BeamParams
{
    vec4 beamParams[];
};
#endif

layout(location = 0) in vec2 vUv;
layout(location = 1) in vec4 vBeamB;
layout(location = 2) in vec4 vBeamC;
layout(location = 3) in vec4 vBeamD;
layout(location = 4) in vec4 vBeamE;
layout(location = 5) in vec4 vBeamF;  // per-instance core colour r, g, b, useCore flag
layout(location = 6) in vec2 vCrossPerp;
layout(location = 7) in vec4 vAxis;
layout(location = 8) in vec4 vSide;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;     // @default = vec4(1.0, 1.97, 1.11, 0.0)
    vec4 _BeamD;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamE;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _BeamF;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _Shape;     // @default = vec4(0.04, 0.18, 0.35, 0.9)
    vec4 _Flow;      // @default = vec4(5.0, 3.0, 2.5, 0.35)
    vec4 _TimeK;     // @default = vec4(1.8, 0.9, 0.0, 0.0)
    vec4 _Gain;      // @default = vec4(1.6, 1.0, 1.0, 1.0)
    vec4 _Ends;      // @default = vec4(0.24, 0.34, 0.65, 1.1)
    vec4 _Arc;       // @default = vec4(0.42, 0.032, 0.25, 1.2)  impact splash radius / width / flicker / gain
    vec4 _CoreColor; // @default = vec4(0.90, 0.98, 1.0, 1.0)
    vec4 _SheathColor; // @default = vec4(0.985, 0.69, 0.46, 1.0)
    vec4 _OuterColor;  // @default = vec4(0.34, 0.13, 0.08, 1.0)
    vec4 _HaloColor; // @default = vec4(0.14, 0.55, 1.0, 1.0)
    vec4 _Sheath;    // @default = vec4(0.105, 1.0, 0.20, 1.0)  mid sheath width / gain
    vec4 _BeamAxis;  // @default = vec4(0.0, 0.0, 1.0, 1.0)  xyz world axis, w length3D
    vec4 _BeamSide;  // @default = vec4(1.0, 0.0, 0.0, 1.0)  xyz world side, w quad width
} u;

float hash11(float p)
{
    p = fract(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return fract(p);
}

// 1D value noise, smooth interpolation.
float vnoise1(float x)
{
    float i = floor(x);
    float f = fract(x);
    float u = f * f * (3.0 - 2.0 * f);
    return mix(hash11(i), hash11(i + 1.0), u);
}

void main()
{
    float lengthT = max(vBeamB.x, 1e-3);
    float seed = vBeamB.y;
    float t = vBeamB.z;
    float age = vBeamB.w;
    float intensity = vBeamC.x;
    float quadW = vBeamC.y;
    float pad = max(vBeamC.z, 0.0);
    float alpha = clamp(vBeamC.w, 0.0, 1.0);
    float sustain = vBeamD.z > 0.5 ? 1.0 : 0.0;
    float widthScale = vBeamD.w > 0.0 ? vBeamD.w : 1.0;
    float startEdgeFade = max(vBeamE.x, 0.0);
    float endEdgeFade = max(vBeamE.y, 0.0);
    bool spikeByT = vBeamE.z > 0.5;
    float startFlare = startEdgeFade > 0.0 ? 0.0 : 1.0;
    float endFlare = endEdgeFade > 0.0 ? 0.0 : 1.0;
    float halfW = quadW * 0.5;

    // Palette: the native beam uses the material colours; third-party lasers
    // carry a sampled hue (vBeamF) that drives the halo while the core becomes
    // a brightened, near-white version of it.
    vec3 beamHue = clamp(vBeamF.rgb, 0.0, 1.0);
    bool customHue = vBeamF.w > 0.5;
    vec3 coreColor = customHue ? mix(beamHue, vec3(1.0), 0.62) : u._CoreColor.rgb;
    vec3 sheathColor = customHue ? mix(beamHue, vec3(1.0), 0.20) : u._SheathColor.rgb;
    vec3 haloColor = customHue ? beamHue : u._HaloColor.rgb;

    float along = -pad + vUv.y * (lengthT + 2.0 * pad);
    float lateral = (vUv.x - 0.5) * quadW;

    // The quad is auto-fitted from the effect radii; these fades only guard the
    // extreme tails so the outer glow never ends on a visible quad edge.
    float edge = 1.0 - smoothstep(halfW * 0.45, halfW * 0.95, abs(lateral));
    float endFade = smoothstep(-pad, -pad + 0.28, along)
                  * (1.0 - smoothstep(lengthT + pad - 0.28, lengthT + pad, along));
    float edgeFade = 1.0;
    if (startEdgeFade > 0.0)
    {
        edgeFade *= smoothstep(0.0, startEdgeFade, along);
    }
    if (endEdgeFade > 0.0)
    {
        edgeFade *= 1.0 - smoothstep(lengthT - endEdgeFade, lengthT, along);
    }
    float fade = edge * endFade * edgeFade * alpha;
    if (fade <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // ---- temporal envelope --------------------------------------------------
    float hold = sustain * (spikeByT ? 0.0 : 1.0);
    float attack = mix(smoothstep(0.0, 0.025, t), smoothstep(0.0, 0.06, age), hold);
    float decay = mix(pow(max(1.0 - t, 0.0), u._TimeK.x), 1.0, sustain);
    float env = attack * decay;
    // Coherent ignition spike at the start of the shot (not per-frame flicker).
    float spikeClock = spikeByT ? t : mix(t, age, sustain);
    float spike = u._TimeK.y * exp(-spikeClock * 12.0);
    float bodyEnergy = 1.0 + spike;

    // ---- flowing energy -----------------------------------------------------
    float flowT = age * u._Flow.x;
    float nLow = vnoise1(along * u._Shape.w - flowT + seed * 17.0);
    float nHigh = vnoise1(along * u._Shape.w * 2.7 - flowT * 1.6 + seed * 31.0 + 5.0);
    // Packets of energy travelling muzzle -> target.
    float spacing = max(u._Flow.y, 0.2);
    float pp = fract(along / spacing - age * u._Flow.z + seed * 0.7);
    float pq = (pp - 0.5) / 0.17;
    float packet = exp(-pq * pq);
    float energy = 0.80 + (nLow - 0.5) * 2.0 * u._Shape.z
                       + (nHigh - 0.5) * u._Shape.z * 0.55
                       + packet * u._Flow.w * 0.50;
    energy = max(energy, 0.30);
    // Radial expansion of the whole beam when a packet passes.
    float swell = 1.0 + packet * u._Flow.w * 0.14;

    // ---- emitter fan --------------------------------------------------------
    float alongP = max(along, 0.0);
    float flareLen = max(u._Ends.z, 1e-3);
    float flareAmt = exp(-alongP / flareLen);
    float emerge = 1.0 - exp(-alongP / (flareLen * 0.26));

    // ---- cross-section: one monotonic light profile -------------------------
    float coreW = max(u._Shape.x * widthScale, 0.012)
                * (0.90 + 0.20 * nLow)
                * (1.0 + flareAmt * u._Ends.w * 0.45)
                * swell
                * (1.0 + spike * 0.15);
    float midW = max(u._Sheath.x * widthScale, coreW * 1.3)
               * (0.94 + 0.12 * nLow)
               * (1.0 + flareAmt * u._Ends.w * 0.60)
               * swell;
    float haloW = max(u._Shape.y * widthScale, midW * 1.2)
                * (0.94 + 0.12 * nLow)
                * (1.0 + flareAmt * u._Ends.w * 0.55)
                * swell;

    // A tiny plasma wobble on the hot core only; the halo stays straight.
    float wob = (vnoise1(along * 1.7 - age * 2.6 + seed * 5.3) - 0.5) * coreW * 0.62;
    float dc = lateral - wob;
    float hot = exp(-(dc * dc) / max(coreW * coreW * 0.24, 1e-9));
    float core = exp(-(dc * dc) / max(coreW * coreW, 1e-9));
    float mid = exp(-(lateral * lateral) / max(midW * midW, 1e-9));
    float halo = exp(-abs(lateral) / max(haloW * 0.50, 1e-4));
    float bloom = exp(-(lateral * lateral) / max(haloW * haloW * 3.6, 1e-9));

    // Soft rounded ends: the hot core stops shortly past the target, the glow
    // wraps a little further past both ends like light scattering in dust.
    float coreTail = max(u._Ends.y * widthScale * 0.16, 0.04);
    float spanCore = smoothstep(0.0, 0.018, along)
                   * (1.0 - smoothstep(lengthT - 0.02, lengthT + coreTail, along));
    float glowTail = max(haloW * 1.9, 0.12);
    float spanGlow = smoothstep(-glowTail, 0.0, along)
                   * (1.0 - smoothstep(lengthT, lengthT + glowTail, along));
    float bodyCore = spanCore * env * emerge;
    float bodyGlow = spanGlow * env;

    vec3 lin = vec3(0.0);
    // white-hot core
    lin += coreColor * (hot * 1.25 + core * 0.50) * u._Gain.x
         * bodyEnergy * energy * bodyCore;
    // coloured mid sheath bridging core -> halo
    lin += sheathColor * mid * 0.42 * u._Sheath.y
         * (1.0 + packet * u._Flow.w * 0.30) * bodyEnergy * energy * bodyCore;
    // wide halo + atmospheric bloom
    lin += haloColor * (halo * 0.50 + bloom * 0.38) * u._Gain.y
         * (1.0 + packet * u._Flow.w * 0.35) * bodyEnergy * energy * bodyGlow;

    // ---- muzzle flash: compact radial ignition burst ------------------------
    float mR = max(u._Ends.x * widthScale, 0.02);
    vec2 mq = vec2((along - 0.02) / (mR * 1.20), lateral / (mR * 0.95));
    float md2 = dot(mq, mq);
    float muzzleT = attack * mix(exp(-t * 7.0), 0.4 + 0.6 * exp(-age * 8.0), hold)
                  * startFlare;
    float mBurst = exp(-md2);
    float mCore = exp(-md2 * 8.0);
    float mWide = exp(-md2 * 0.32);
    lin += haloColor * (mBurst * 0.55 + mWide * 0.24) * u._Gain.z * muzzleT;
    lin += coreColor * mCore * 1.00 * u._Gain.z * muzzleT;

    // ---- beam end: the round impact burst and the 4-point cross star live on
    // the dedicated impact-flare billboard (VisualTweaks3DImpact.frag.glsl),
    // drawn as its own vertical camera-facing quad at the TRUE-space impact
    // point. A single flat ribbon cannot represent a world-aligned cross in 3D
    // (its plane only spans the beam axis and the camera side vector), which is
    // why the star gets its own geometry. The ribbon only bumps its glow softly
    // around the target so the two meshes meet seamlessly.
    float endBump = exp(-((along - lengthT) / max(haloW * 1.1, 0.05)) * ((along - lengthT) / max(haloW * 1.1, 0.05)));
    lin += haloColor * endBump * 0.12 * u._Gain.w * env * endFlare;
    // ---- tone map: soft shoulder, white-hot core, coloured shoulders ---------
    vec3 mapped = 1.0 - exp(-lin * max(intensity, 0.0) * 1.35);
    mapped = pow(mapped, vec3(0.94));
    outColor = vec4(clamp(mapped * fade, 0.0, 1.0), 1.0);
}