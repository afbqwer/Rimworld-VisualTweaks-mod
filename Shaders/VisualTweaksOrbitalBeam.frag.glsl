#version 450

// Fully procedural orbital-strike beam for the vanilla CompOrbitalBeam
// (PowerBeam / Bombardment strikes). Ported from
// Tools/OrbitalBeamPreview.html: the preview's orbitalLight() is this main(),
// with beam-local coordinates derived from the quad UVs:
//
//   along   = -pad + vUv.y * (drawLength + 2 * pad)  mesh axis, 0 at the
//             extended sky-side tip, drawLength at the impact
//   u       = along - extendStart                    0 at the original sky
//             entry, origLength at the impact
//   lateral = (vUv.x - 0.5) * quad width             0 on the beam axis
//
// Visual contract: a wide sustained plasma column descending from the sky, a
// tapered lance during the 10-tick slide-in, downward-flowing vertical
// streamers (2D stretched noise sampled on |lateral| for mirror symmetry),
// breathing brightness, and an impact furnace with landing flash, expanding
// ground rings and a rotating star burst. No muzzle disc, no texture and no
// scene grab.
//
// Per-instance data arrives through the vertex stage:
//   vBeamB  drawLength (cells), seed, age (seconds), alpha (breathing envelope)
//   vBeamC  intensity, quad width (cells), pad (cells), original beam length
//   vBeamD  head (along position of the descending front), Props.width,
//           landing ignition flash 0..1, flow speed multiplier
//   vBeamE  core colour rgb (def colour lifted toward white)
//   vBeamF  halo colour rgb (derived from the core in C#)
//   vBeamG  sky-side extension, start-edge fade length, unused, unused
//
// Output is additive (ShaderDef queue 3179, above vanilla's multiply shadows
// and fog of war, below darkness).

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
layout(location = 5) in vec4 vBeamF;
layout(location = 6) in vec4 vBeamG;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;     // @default = vec4(1.0, 3.0, 1.0, 1.0)
    vec4 _BeamD;     // @default = vec4(0.0, 8.0, 0.0, 1.0)
    vec4 _BeamE;     // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamF;     // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamG;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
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
    float t = f * f * (3.0 - 2.0 * f);
    return mix(hash11(i), hash11(i + 1.0), t);
}

float hash21(vec2 p)
{
    p = fract(p * vec2(0.1031, 0.1030));
    p += dot(p, p.yx + 33.33);
    return fract((p.x + p.y) * p.x);
}

// 2D value noise, smooth interpolation. Used for the orbital beam's
// along-stretched streamers: long vertical strands flowing to the impact.
float vnoise2(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
               mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x),
               u.y);
}

void main()
{
    float L = max(vBeamB.x, 1e-3);
    float len = max(vBeamC.w, 1e-3);
    float seed = vBeamB.y;
    float age = vBeamB.z;
    float alpha = clamp(vBeamB.w, 0.0, 1.0);
    float gain = vBeamC.x;
    float quadW = vBeamC.y;
    float pad = max(vBeamC.z, 0.0);

    float extendStart = max(vBeamG.x, 0.0);
    float startFade = max(vBeamG.y, 0.0);
    float impactAlong = L - extendStart;

    float head = vBeamD.x;
    float W = max(vBeamD.y, 0.2);
    float flash = vBeamD.z;
    float speed = vBeamD.w;

    vec3 coreCol = vBeamE.rgb;
    vec3 haloCol = vBeamF.rgb;

    float along = -pad + vUv.y * (L + 2.0 * pad);
    // Position relative to the original sky entry (0 at the entry, len at the
    // impact); the sky-side extension only exists past the map border.
    float u = along - extendStart;
    float lateral = (vUv.x - 0.5) * quadW;
    float halfW = quadW * 0.5;

    if (along < -pad || along > L + pad || abs(lateral) > halfW)
    {
        outColor = vec4(0.0);
        return;
    }

    float edge = 1.0 - smoothstep(halfW * 0.86, halfW, abs(lateral));
    // Sky-side tail fades in over startFade from the extended tip; the impact
    // end keeps its normal pad tail.
    float endFade = smoothstep(-pad, -pad + 0.3, along)
                  * (1.0 - smoothstep(impactAlong + pad - 0.3, impactAlong + pad, along));
    // Virtual map-edge fade: dissolve the sky-side extension past the border
    // so a map without edge cover sees a gradual dissolve, not a hard cut.
    float edgeFade = 1.0;
    if (startFade > 0.0)
        edgeFade *= smoothstep(0.0, startFade, along);

    gain *= edge * endFade * edgeFade * alpha;
    if (gain <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // ---- slide-in: descending tapered lance --------------------------------
    // progress 0..1 over the slide ticks. The leading edge is not a flat cut
    // across the full column: the width tapers to a point at the head, and the
    // whole shaft starts slim and widens into the full column as the head
    // reaches the ground.
    float progress = clamp(head / len, 0.0, 1.0);
    float front = 1.0 - smoothstep(head - 0.10, head + 0.25, u);
    float taperLen = min(max(len * 0.30, 0.8), 2.2);
    float taper = smoothstep(0.0, taperLen, head - u);
    // Once the head reaches the impact the taper switches off completely,
    // otherwise it keeps shrinking the column into a cone toward the ground.
    float landedNow = smoothstep(len - 0.20, len - 0.02, head);
    float spear = mix(sqrt(taper), 1.0, landedNow);
    float focus = 0.30 + 0.70 * progress * progress;

    // ---- downward streamers -------------------------------------------------
    // 2D noise stretched along the beam: long strands sliding toward the
    // impact. Sampled on |lateral| so the pattern is mirror-symmetric —
    // signed lateral makes one side of the halo brighter / darker and shoves
    // the white core off-centre.
    float latS = abs(lateral);
    float nLow = vnoise1(u * 0.35 - age * 1.5 * speed + seed * 13.0);
    float streamA = vnoise2(vec2(latS * 0.75 + seed * 21.0,
                                 u * 0.14 - age * 1.2 * speed + seed * 5.0));
    float streamB = vnoise2(vec2(latS * 1.60 + seed * 37.0 + 3.0,
                                 u * 0.30 - age * 2.2 * speed + seed * 11.0));
    float streak = (streamA - 0.5) * 0.75 + (streamB - 0.5) * 0.55;

    // Shimmer and breathing are brightness only; never scale the Gaussian
    // sigma with them (a smaller sigma keeps peak brightness but shrinks the
    // whole cross-section, thinning the beam to a thread at each trough).
    float breathe = 1.0 + 0.04 * sin(age * 1.9 + seed * 6.283);
    float energyCore = max(0.86 + 0.18 * (nLow - 0.5), 0.45) * breathe;
    float shimmer = 1.0 + 0.20 * streak;
    float energyHalo = energyCore * shimmer;

    float coreBase = max(W * 0.050, 0.07);
    float haloBase = max(W * 0.130, 0.22);
    float widthMul = focus * spear;
    float coreW = coreBase * widthMul;
    float haloW = haloBase * widthMul;

    // The column body lives between the sky entry (u 0) and the impact
    // (u len). Outside that span the wide halo fades to zero instead of
    // running the whole quad length and hard-cutting on the quad end.
    float spanWide = smoothstep(-0.4, 0.6, u)
                   * (1.0 - smoothstep(len - 0.1, len + max(haloBase * 2.2, 1.0), u));
    float body = front * spanWide;

    float l2 = lateral * lateral;
    float core = exp(-l2 / max(coreW * coreW, 1e-7));
    float hot = exp(-l2 / max(coreW * coreW * 0.28, 1e-8));
    float halo = exp(-l2 / max(haloW * haloW, 1e-7));
    float bloom = exp(-l2 / max(haloW * haloW * 3.2, 1e-7));

    vec3 col = vec3(0.0);
    col += haloCol * (halo * 0.55 + bloom * 0.20) * 0.90 * energyHalo * body;
    col += coreCol * (core * 0.65 + hot * 0.75) * 0.95 * energyCore * body;

    // ---- leading point while the lance is still falling ---------------------
    float tipActive = 1.0 - smoothstep(len - 0.7, len - 0.05, head);
    float td = u - head;
    float tipGlow = exp(-(td * td) / (0.42 * 0.42));
    float tipWide = exp(-(td * td) / (1.8 * 1.8))
                  * exp(-l2 / max(haloW * haloW * 2.4, 0.04));
    col += coreCol * tipGlow * 1.9 * tipActive * (core * 0.6 + hot);
    col += haloCol * tipWide * 0.45 * tipActive;

    // ---- impact: sustained furnace + landing flash + rings + star burst ------
    float land = smoothstep(len - 1.8, len - 0.05, head);
    float iR = max(W * 0.30, 0.65);
    vec2 irel = vec2(u - len, lateral);
    float id2 = dot(irel, irel);
    float r = sqrt(id2);
    float flick = 1.0 + (vnoise1(age * 14.0 + seed * 23.0) - 0.5) * 0.55
                + 0.10 * sin(age * 31.0 + seed * 4.0);

    float iHalo = exp(-id2 / (iR * iR)) * flick;
    float iWide = exp(-id2 / (iR * iR * 1.8)) * flick;
    float iCore = exp(-id2 / (iR * iR * 0.085));
    float boost = 1.0 + flash * 1.6;

    col += haloCol * (iHalo * 0.60 + iWide * 0.24) * land * boost;
    col += coreCol * iCore * (0.95 + flash * 0.9) * land * boost;

    // Expanding ground shock rings, one every ~1.2 s born at the impact.
    float ringPhase = fract(age * 0.82 + 0.18);
    float ringR = ringPhase * max(W * 0.62, 2.6);
    float ringW = max(W * 0.060, 0.18);
    float rd = (r - ringR) / ringW;
    float ring = exp(-rd * rd) * pow(1.0 - ringPhase, 2.0);
    col += haloCol * ring * 0.60 * land;

    // Rotating star burst (beam-local axes; distinct from the pulse beam's
    // world-axis "+" cross).
    vec2 dirLocal = vec2(0.0, 1.0);
    vec2 perpLocal = vec2(-1.0, 0.0);
    vec2 wrel = irel.x * dirLocal + irel.y * perpLocal;
    float ang = atan(wrel.y, wrel.x);
    float spokes = pow(abs(sin(ang * 3.0 + age * 0.9 + seed * 5.0)), 14.0);
    float spokeExt = exp(-r / (iR * 1.50)) * (1.0 - smoothstep(iR * 0.1, iR * 2.5, r));
    col += vec3(1.00, 0.975, 0.92) * spokes * spokeExt * 0.42 * flick * land;

    outColor = vec4(col * gain, 1.0);
}
