#version 450

// Fully procedural sweeping beam visual for the Beam Graser
// (Mote_GraserBeamBase). Ported from Tools/GraserBeamPreview.html: the
// preview's beamLight() is this main() with world-space coordinates, while the
// game derives the beam-local coordinates from the quad's UVs:
//
//   along   = -pad + vUv.y * (length + 2 * pad)   0 at the muzzle, length at the sweep head
//   lateral = (vUv.x - 0.5) * quad width          0 on the beam axis
//
// Unlike the Beam Repeater pulse (white-hot core + cold halo, fixed lifetime,
// hitscan), this beam is sustained: its envelope is the driving Mote's own
// Alpha (0.2 s fade-in, maintained plateau, 0.3 s fade-out once the verb stops
// maintaining it), its core takes the Mote's real colour (graphicData.color *
// instanceColor; white for the vanilla Graser), and its halo hue follows the
// core (near-neutral cores get a warm ember rim, saturated cores keep their own
// hue). There is no texture and no scene grab.
//
// Per-instance data arrives through the vertex stage:
//   vBeamB  length (cells), seed, age (seconds), alpha (Mote.Alpha)
//   vBeamC  intensity, quad width (cells), pad (cells), unused
//   vBeamD  world direction (dir.x, dir.z), unused, width scale — the world
//           direction drives the world-axis aligned welding-arc cross at the
//           sweep head; width scale widens every lateral / radial size (1 for
//           the vanilla Graser, 2 for VGE's 2-cell-wide anticraft beam)
//   vBeamE  core colour rgb (effective beam colour), unused
//   vBeamF  virtual-edge fade length at the start anchor, at the end anchor,
//           core/sheath width boost (0 = stock proportions; > 0 widens the
//           coloured body for the AM red-beam style), unused — non-zero only
//           for a VGE cross-map beam. The beam
//           fades to zero at that anchor and the flare on that side (muzzle /
//           sweep-head glow and welding arc) is suppressed, so a map without an
//           edge cover (space) sees a soft dissolve past the border.
//
// Material constants (shared by every sweep, set from VisualTweaksSettings):
//   _Shape      core width, sheath width, halo width, energy frequency
//   _Flow       energy speed, pulse spacing, pulse speed, pulse amount
//   _Sustain    modulation, shimmer amount, shimmer speed, strike boost
//   _TimeK      strike decay, envelope power, unused, unused
//   _Gain       core gain, halo gain, muzzle gain, impact gain
//   _Ends       muzzle radius, head radius, flare length, flare width
//   _Arc        welding-arc cross radius, arm width, flicker, gain
//   _HaloColor  warm ember halo reference (near-neutral cores only)
//   _Cloud      cloud layer gain, uv scale (tiles per cell), scroll A, scroll B
//               (the AM graser cannon's secondary-noise mist; vBeamC.w = 1)
//
// The cloud layer samples the two vanilla MoteBeam secondary-noise sprites
// (_BeamNoiseA/B, bound from Things/Mote/BeamSecondaryNoise_A/B) scrolling
// along the beam and adds them as a white translucent mist. It runs only for
// sweeps that carry vBeamC.w = 1 (AM graser cannon); every other sweep skips
// the branch.
//
// Output is additive (the ShaderDef uses queue 3179, above vanilla's multiply
// shadows and fog of war, below darkness).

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

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;     // @default = vec4(0.85, 3.0, 1.0, 0.0)
    vec4 _BeamD;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamE;     // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamF;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _Shape;     // @default = vec4(0.055, 0.11, 0.30, 0.8)
    vec4 _Flow;      // @default = vec4(8.0, 2.6, 2.6, 0.5)
    vec4 _Sustain;   // @default = vec4(0.30, 0.10, 3.0, 0.8)
    vec4 _TimeK;     // @default = vec4(8.0, 0.75, 0.0, 0.0)
    vec4 _Gain;      // @default = vec4(0.90, 0.50, 1.0, 1.0)
    vec4 _Ends;      // @default = vec4(0.30, 0.40, 0.65, 1.0)
    vec4 _Arc;       // @default = vec4(0.50, 0.035, 0.35, 1.2)
    vec4 _HaloColor; // @default = vec4(1.0, 0.36, 0.18, 1.0)
    vec4 _Cloud;     // @default = vec4(0.35, 0.45, -4.0, 3.0)
} u;

// Vanilla MoteBeam secondary-noise sprites (scrollable white cloud masks).
// Set 2 bindings: 0 uniform, 1 sampler; 2 is reserved by
// InstanceTransforms.glsl (_InstanceTransforms) and 3 is this shader's
// _BeamParams storage buffer, so the second sampler sits at 4 — the same
// layout the vanilla instanced+textured shaders use (OxygenOverlayIndoors).
layout(set = 2, binding = 1) uniform sampler2D _BeamNoiseA; // @default = black
layout(set = 2, binding = 4) uniform sampler2D _BeamNoiseB; // @default = black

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

// Halo colour derived from the core colour. A near-neutral (white / cream)
// core keeps the warm ember rim; a saturated instance colour gets its own hue
// as the halo (lifting it slightly lighter, with a touch of warmth). A fixed
// red rim does not work for coloured cores: additive red + green / cyan /
// violet mixes into a muddy yellow-brown.
vec3 haloFromCore(vec3 core, vec3 warm)
{
    float mx = max(core.r, max(core.g, core.b));
    float mn = min(core.r, min(core.g, core.b));
    float sat = (mx - mn) / max(mx, 1e-4);
    vec3 sameHue = mix(core, vec3(1.0), 0.10);
    sameHue = mix(sameHue, warm, 0.08);
    return mix(warm, sameHue, smoothstep(0.12, 0.55, sat));
}

void main()
{
    float lengthT = max(vBeamB.x, 1e-3);
    float seed = vBeamB.y;
    float age = vBeamB.z;
    float alpha = clamp(vBeamB.w, 0.0, 1.0);
    float gain = vBeamC.x;
    float quadW = vBeamC.y;
    float pad = max(vBeamC.z, 0.0);
    float cloudAmt = vBeamC.w;
    float widthScale = vBeamD.w > 0.0 ? vBeamD.w : 1.0;
    float startEdgeFade = max(vBeamF.x, 0.0);
    float endEdgeFade = max(vBeamF.y, 0.0);
    float startFlare = startEdgeFade > 0.0 ? 0.0 : 1.0;
    float endFlare = endEdgeFade > 0.0 ? 0.0 : 1.0;
    float halfW = quadW * 0.5;

    float along = -pad + vUv.y * (lengthT + 2.0 * pad);
    float lateral = (vUv.x - 0.5) * quadW;

    if (alpha <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // Same handedness as the quad transform: local +X (= lateral) maps to
    // the world right vector (dir.y, -dir.x), not (-dir.y, dir.x). The wrong
    // sign mirrors the head offset across the beam axis, rotating the
    // world-axis welding cross by 2 * beam angle on screen.
    vec2 dir = vBeamD.xy;
    vec2 perp = vec2(dir.y, -dir.x);

    // Soft fade so the outer glow never ends on a hard quad edge.
    float edge = 1.0 - smoothstep(halfW * 0.86, halfW, abs(lateral));
    float endFade = smoothstep(-pad, -pad + 0.2, along)
                  * (1.0 - smoothstep(lengthT + pad - 0.2, lengthT + pad, along));
    // Virtual map-edge fade: dissolve along the beam toward the extended
    // endpoint (space maps have no edge cover to hide the extension).
    float edgeFade = 1.0;
    if (startEdgeFade > 0.0)
        edgeFade *= smoothstep(0.0, startEdgeFade, along);
    if (endEdgeFade > 0.0)
        edgeFade *= 1.0 - smoothstep(lengthT - endEdgeFade, lengthT, along);
    gain *= edge * endFade * edgeFade;
    if (gain <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // ---- sustained envelope --------------------------------------------------
    // The Mote's own alpha supplies fade-in, the maintained plateau and the
    // post-burst fade-out. envPow shapes that ramp; strike is a short ignition
    // spike at the moment the sweep starts.
    float env = pow(alpha, u._TimeK.y);
    float strike = u._Sustain.w * exp(-age * u._TimeK.x);
    float bodyEnergy = 1.0 + strike;

    // Slow coherent breathing of the whole beam (low frequency, not flicker).
    float nAge = vnoise1(age * u._Sustain.z + seed * 29.0);
    float shimmer = 1.0 + (nAge - 0.5) * 2.0 * u._Sustain.y;

    // ---- coherent plasma flow: smooth value noise drifting muzzle -> head ----
    float nLow = vnoise1(along * u._Shape.w - age * u._Flow.x * u._Shape.w + seed * 17.0);
    float nHigh = vnoise1(along * u._Shape.w * 2.3 - age * u._Flow.x * u._Shape.w * 2.3
                          + seed * 31.0 + 5.0);
    float energy = 1.0 + (nLow - 0.5) * 2.0 * u._Sustain.x
                       + (nHigh - 0.5) * u._Sustain.x * 0.5;
    energy = max(energy, 0.15);

    // Energy packets streaming toward the sweep head.
    float spacing = max(u._Flow.y, 0.2);
    float pp = fract(along / spacing - age * u._Flow.z + seed * 0.7);
    float pq = (pp - 0.5) / 0.22;
    float pulse = exp(-pq * pq);
    energy *= 1.0 + pulse * u._Flow.w * 0.6;

    // ---- emitter flare: the body widens and emerges out of the muzzle glow --
    float alongP = max(along, 0.0);
    float flareLen = max(u._Ends.z, 1e-3);
    float flareAmt = exp(-alongP / flareLen);
    float emerge = 1.0 - exp(-alongP / (flareLen * 0.30));

    // ---- cross-section: coloured core + plasma sheath + halo + bloom --------
    // AM red-beam style thickens the coloured core / sheath (the cloud-flagged
    // instances carry coreBoost in vBeamF.z). Halo, flares and every other
    // sweep keep the stock proportions.
    float coreBoost = vBeamF.z > 0.0 ? vBeamF.z : 1.0;
    float coreW = u._Shape.x * widthScale * coreBoost * (0.95 + 0.10 * nLow) * (1.0 + strike * 0.30)
                * (1.0 + flareAmt * u._Ends.w);
    float sheathW = u._Shape.y * widthScale * coreBoost * (0.96 + 0.08 * nLow)
                  * (1.0 + flareAmt * u._Ends.w * 0.95);
    float haloW = u._Shape.z * widthScale * (0.95 + 0.10 * nLow)
                * (1.0 + flareAmt * u._Ends.w * 0.85);

    float l2 = lateral * lateral;
    float core = exp(-l2 / max(coreW * coreW, 1e-7));
    float hot = exp(-l2 / max(coreW * coreW * 0.28, 1e-8));
    float sheath = exp(-l2 / max(sheathW * sheathW, 1e-7));
    float halo = exp(-l2 / max(haloW * haloW, 1e-7));
    float bloom = exp(-l2 / max(haloW * haloW * 4.5, 1e-7));

    // Core / sheath live strictly between muzzle (along 0) and head (along L).
    // The wide halo / bloom wraps softly past both ends over ~1.9 haloW so a
    // glow wider than a cell never stops with a hard cut at the beam ends.
    float spanCore = smoothstep(0.0, 0.02, along)
                   * (1.0 - smoothstep(lengthT - 0.02, lengthT, along));
    float wideFade = max(haloW * 1.9, 0.1);
    float spanWide = smoothstep(-wideFade, 0.0, along)
                   * (1.0 - smoothstep(lengthT, lengthT + wideFade, along));
    float bodyCore = spanCore * env * emerge * shimmer;
    float bodyWide = spanWide * env * shimmer;

    // The core takes the beam's own instance colour (vBeamE); the halo hue
    // follows it (see haloFromCore): near-white cores get the warm ember rim,
    // vivid cores keep their own hue. A direct additive halo would wash the
    // core hue out, so it is carved away there.
    vec3 coreCol = vBeamE.rgb;
    vec3 haloCol = haloFromCore(coreCol, u._HaloColor.rgb);
    float energyCore = mix(1.0, energy, 0.55);

    vec3 midColor = mix(coreCol, haloCol, 0.22);
    // Carve the halo only where the core body is actually drawn. Using the raw
    // lateral core term without the along-beam span left a dark groove along
    // the beam axis past the sweep head: the halo was carved out where the
    // core would be, but the core itself is not drawn there — that was the
    // "shadow" line trailing off the end of the beam.
    float coreMask = smoothstep(0.0, 0.02, along)
                   * (1.0 - smoothstep(lengthT - 0.02, lengthT, along));
    float haloHole = 1.0 - 0.94 * core * coreMask;
    vec3 col = vec3(0.0);
    col += coreCol * (hot * 0.95 + core * 0.55)
         * u._Gain.x * bodyEnergy * energyCore * bodyCore;
    col += midColor * (sheath * 0.34)
         * u._Gain.x * bodyEnergy * mix(energyCore, energy, 0.5) * bodyCore;
    col += haloCol * (halo + bloom * 0.18) * haloHole * u._Gain.y
         * (1.0 + pulse * u._Flow.w * 0.25) * bodyEnergy * energy * bodyWide;

    // ---- AM graser cannon: scrolling secondary-noise white mist -------------
    // The def's native MoteBeam look layers two vanilla noise sprites over the
    // red beam, scrolled at the def's _ScrollSpeedA/_ScrollSpeedB (-4 / 3).
    // Reproduce that as a white translucent cloud confined to the beam body
    // and envelope. Only sweeps flagged in vBeamC.w enter here.
    if (cloudAmt > 0.01)
    {
        vec2 cuv = vec2(lateral, along) * max(u._Cloud.y, 0.01);
        float drift = age * 0.12;
        vec2 uvA = cuv + vec2(seed * 3.7 + drift * 0.20, drift * u._Cloud.z);
        vec2 uvB = cuv * 1.63 + vec2(seed * 5.3 - drift * 0.15, drift * u._Cloud.w);
        // Explicit LOD: the branch is driven by a varying and implicit
        // derivatives are not legal in non-uniform control flow.
        vec4 sA = textureLod(_BeamNoiseA, uvA, 0.0);
        vec4 sB = textureLod(_BeamNoiseB, uvB, 0.0);
        // Luminance * alpha: white clouds stored as alpha masks and greyscale
        // masks stored with opaque alpha both reduce to their coverage value.
        float nA = dot(sA.rgb, vec3(0.33333)) * sA.a;
        float nB = dot(sB.rgb, vec3(0.33333)) * sB.a;
        float mist = smoothstep(0.15, 0.85, clamp(nA * 0.85 + nB * 0.95, 0.0, 1.0));
        float mistW = max(haloW * 1.25, 0.12);
        float mistMask = exp(-l2 / (mistW * mistW));
        float mistSpan = smoothstep(-wideFade, 0.0, along)
                       * (1.0 - smoothstep(lengthT, lengthT + wideFade, along));
        col += vec3(1.0, 0.97, 0.94) * mist * mistMask * mistSpan
             * env * shimmer * cloudAmt * u._Cloud.x;
    }

    // ---- muzzle: steady source glow for as long as the beam is alive --------
    float mR = max(u._Ends.x * widthScale, 0.02);
    vec2 mrel = vec2(along, lateral);
    float md2 = dot(mrel, mrel);
    float muzzleT = env * (0.90 + 0.45 * strike) * shimmer * startFlare;
    float muzzle = exp(-md2 / (mR * mR));
    float muzzleWide = exp(-md2 / max(mR * mR * 3.4, 1e-6));
    float muzzleCore = exp(-md2 / max(mR * mR * 0.10, 1e-6));
    col += haloCol * (muzzle * 0.65 + muzzleWide * 0.38) * u._Gain.z * muzzleT;
    col += coreCol * muzzleCore * 1.15 * u._Gain.z * muzzleT;

    // ---- sweep head: persistent cutting point --------------------------------
    float iR = max(u._Ends.y * widthScale, 0.04) * (0.95 + 0.16 * strike);
    vec2 irel = vec2(along - lengthT, lateral);
    float id2 = dot(irel, irel);
    float impact = exp(-id2 / (iR * iR));
    float impactBloom = exp(-id2 / max(iR * iR * 3.4, 1e-6));
    float impactCore = exp(-id2 / max(iR * iR * 0.10, 1e-6));
    float impactT = env * (0.92 + 0.16 * (nAge - 0.5)) * (1.0 + 0.35 * strike) * endFlare;
    col += haloCol * (impact * 0.72 + impactBloom * 0.30) * u._Gain.w * impactT;
    col += coreCol * impactCore * 1.25 * u._Gain.w * impactT;

    // ---- welding arc at the sweep head --------------------------------------
    // A high-intensity white cross flash sits exactly where the heat marks are
    // deposited, so each mark appears out of a welding arc instead of popping
    // in under a plain coloured bulb. The arc boils quickly via 1D value noise
    // (not per-frame random), driven by the Mote age. The arms follow the world
    // axes (map X / Z = screen horizontal / vertical), not the beam direction,
    // so the "+" stays upright while the sweep turns: convert the beam-local
    // offset from the head back to world xz for the arms.
    float aR = max(u._Arc.x * widthScale, 0.02);
    float aW = max(u._Arc.y * widthScale, 0.004);
    float flick = 1.0 + (vnoise1(age * 26.0 + seed * 37.0) - 0.5) * 2.0 * u._Arc.z;
    vec2 hw = irel.x * dir + irel.y * perp;
    float hx2 = hw.x * hw.x;
    float hz2 = hw.y * hw.y;
    float arcCore = exp(-(hx2 + hz2) / (aR * aR * 0.06));
    float crossH = exp(-hz2 / (aW * aW)) * exp(-hx2 / (aR * aR * 0.55));
    float crossV = exp(-hx2 / (aW * aW)) * exp(-hz2 / (aR * aR * 0.55));
    float arc = (arcCore * 1.25 + (crossH + crossV) * 0.85) * flick * u._Arc.w;
    col += vec3(1.00, 0.98, 0.94) * arc * env * endFlare * u._Gain.w;

    outColor = vec4(clamp(col * gain, 0.0, 1.0), 1.0);
}
