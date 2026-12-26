#version 450

// IsoRim 3D presenter fragment stage for the Graser sweep beam (M2).
//
// A volumetric-looking cutting lance built for the camera-facing 3D ribbon,
// NOT a port of the 2D top-down graser shader:
//   * The 2D look is a flat decal of stacked lateral bands drawn in TRUE space
//     above the ground. Seen from an oblique 3D camera those bands read as thin
//     parallel stripes, the 2D cross-section cannot wrap around a 3D axis and
//     the hard quad ends look like cut paper.
//   * Here the beam is a single monotonic light profile (white-hot core with a
//     slight plasma wobble, coloured mid sheath, exponential halo, wide bloom)
//     summed in linear light and tone mapped with 1 - exp(-x), so it reads as a
//     glowing volume from every camera angle. The muzzle gets a compact source
//     glow and the sweep head is finished by a separate welding-arc billboard
//     (VisualTweaks3DGraserFlare.frag.glsl) anchored on the same 3D point.
//   * The "sustain" family (VGE / AM cloud graser) modulates the same volume
//     with a breathing shimmer, an ignition strike boost and procedural mist
//     wisps instead of drawing extra rings.
//
// Beam-local coordinates come from the quad UVs:
//   along   = -pad + vUv.y * (length3D + 2 * pad)   0 at the muzzle, length3D at the head
//   lateral = (vUv.x - 0.5) * quad width            0 on the ribbon centre line

layout(location = 0) in vec2 vUv;
layout(location = 1) in vec4 vBeamB; // length3D, seed, ageSecs, alpha
layout(location = 2) in vec4 vBeamC; // intensity, quadW, pad, cloudFlag
layout(location = 3) in vec4 vBeamD; // dirX, dirZ, widthScale, 0
layout(location = 4) in vec4 vBeamE; // core rgb, 1
layout(location = 5) in vec4 vBeamF; // startEdgeFade, endEdgeFade, 0, 0
layout(location = 6) in vec3 vCrossPerp;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;      // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;      // @default = vec4(0.85, 2.5, 0.4, 0.0)
    vec4 _BeamD;      // @default = vec4(1.0, 0.0, 1.0, 0.0)
    vec4 _BeamE;      // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamF;      // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _Shape;      // @default = vec4(0.055, 0.11, 0.30, 0.8)
    vec4 _Flow;       // @default = vec4(8.0, 2.6, 2.6, 0.5)
    vec4 _TimeK;      // @default = vec4(8.0, 0.75, 0.0, 0.0)
    vec4 _Gain;       // @default = vec4(0.90, 0.50, 1.0, 1.0)
    vec4 _Ends;       // @default = vec4(0.30, 0.40, 0.65, 1.0)
    vec4 _Arc;        // @default = vec4(0.50, 0.035, 0.35, 1.2)
    vec4 _Sustain;    // @default = vec4(0.30, 0.10, 3.0, 0.8)
    vec4 _Cloud;      // @default = vec4(0.35, 0.25, -4.0, 3.0)
    vec4 _HaloColor;  // @default = vec4(1.0, 0.36, 0.18, 1.0)
    vec4 _UnusedA;    // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _UnusedB;    // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _BeamAxis;   // @default = vec4(0.0, 0.0, 1.0, 1.0)
    vec4 _BeamSide;   // @default = vec4(1.0, 0.0, 0.0, 1.0)
} u;

float hash11(float p)
{
    p = fract(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return fract(p);
}

float vnoise1(float x)
{
    float i = floor(x);
    float f = fract(x);
    float u = f * f * (3.0 - 2.0 * f);
    return mix(hash11(i), hash11(i + 1.0), u);
}

float hash21(vec2 p)
{
    p = fract(p * vec2(0.1031, 0.1030));
    p += dot(p, p + 33.33);
    return fract((p.x + p.y) * p.x);
}

float vnoise2(vec2 x)
{
    vec2 i = floor(x);
    vec2 f = fract(x);
    vec2 w = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, w.x), mix(c, d, w.x), w.y);
}

// Same rule as the 2D graser shader: saturated custom colours keep their own hue
// for the halo, while near-white tubes (vanilla Graser) fall back to the warm
// ember halo so the beam gets coloured shoulders in 3D.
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
    float intensity = vBeamC.x;
    float quadW = vBeamC.y;
    float pad = max(vBeamC.z, 0.0);
    float cloudStyle = vBeamC.w > 0.5 ? 1.0 : 0.0;
    float widthScale = vBeamD.z > 0.0 ? vBeamD.z : 1.0;
    float startEdgeFade = max(vBeamF.x, 0.0);
    float endEdgeFade = max(vBeamF.y, 0.0);
    float startFlare = startEdgeFade > 0.0 ? 0.0 : 1.0;
    float endFlare = endEdgeFade > 0.0 ? 0.0 : 1.0;
    float halfW = quadW * 0.5;

    vec3 coreColor = clamp(vBeamE.rgb, 0.0, 1.0);
    vec3 haloColor = haloFromCore(coreColor, u._HaloColor.rgb);
    vec3 sheathColor = mix(coreColor, haloColor, 0.55);

    float along = -pad + vUv.y * (lengthT + 2.0 * pad);
    float lateral = (vUv.x - 0.5) * quadW;

    // Guard the extreme tails so the outer glow never ends on a visible quad edge.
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

    // ---- sustained cutting envelope -----------------------------------------
    // Mote.Alpha owns fade in/out; a short ignition strike at birth and a slow
    // breathing shimmer keep a held beam alive without per-frame flicker.
    float env = pow(alpha, max(u._TimeK.y, 0.1));
    float strike = u._Sustain.w * exp(-age * max(u._TimeK.x, 0.1));
    float bodyEnergy = 1.0 + strike;
    float shimmer = 1.0 + (vnoise1(age * u._Sustain.z + seed * 29.0) - 0.5) * 2.0 * u._Sustain.y;

    // ---- flowing plasma + packets travelling muzzle -> head ------------------
    float flowT = age * u._Flow.x;
    float nLow = vnoise1(along * u._Shape.w - flowT + seed * 17.0);
    float nHigh = vnoise1(along * u._Shape.w * 2.7 - flowT * 1.6 + seed * 31.0 + 5.0);
    float spacing = max(u._Flow.y, 0.2);
    float pp = fract(along / spacing - age * u._Flow.z + seed * 0.7);
    float pq = (pp - 0.5) / 0.17;
    float packet = exp(-pq * pq);
    float energy = 0.80 + (nLow - 0.5) * 2.0 * u._Sustain.x
                       + (nHigh - 0.5) * u._Sustain.x * 0.55
                       + packet * u._Flow.w * 0.50;
    energy = max(energy, 0.30);
    float swell = 1.0 + packet * u._Flow.w * 0.14;

    // ---- emitter fan at the muzzle ------------------------------------------
    float alongP = max(along, 0.0);
    float flareLen = max(u._Ends.z, 1e-3);
    float flareAmt = exp(-alongP / flareLen) * startFlare;
    float emerge = 1.0 - exp(-alongP / (flareLen * 0.26));
    // AM cloud style widens the hot core (GraserBeamLook.AmCoreScale = 2.4).
    float coreBoost = mix(1.0, 2.4, cloudStyle);

    // ---- cross-section: one monotonic light profile -------------------------
    float coreW = max(u._Shape.x * widthScale * coreBoost, 0.012)
                * (0.95 + 0.10 * nLow)
                * (1.0 + strike * 0.30)
                * (1.0 + flareAmt * u._Ends.w * 0.45)
                * swell;
    float midW = max(u._Shape.y * widthScale * coreBoost, coreW * 1.6)
               * (0.94 + 0.12 * nLow)
               * (1.0 + flareAmt * u._Ends.w * 0.35)
               * swell;
    float haloW = max(u._Shape.z * widthScale, midW * 1.35)
                * (0.94 + 0.12 * nLow)
                * (1.0 + flareAmt * u._Ends.w * 0.40)
                * swell;

    float wob = (vnoise1(along * 1.5 - age * 3.1 + seed * 5.3) - 0.5) * coreW * 0.55;
    float dc = lateral - wob;
    float hot = exp(-(dc * dc) / max(coreW * coreW * 0.22, 1e-9));
    float core = exp(-(dc * dc) / max(coreW * coreW, 1e-9));
    float mid = exp(-(lateral * lateral) / max(midW * midW, 1e-9));
    float halo = exp(-abs(lateral) / max(haloW * 0.50, 1e-4));
    float bloom = exp(-(lateral * lateral) / max(haloW * haloW * 3.6, 1e-9));

    // The cutting head is a working point: the hot core stops at the head, only
    // the halo wraps a short distance past it. A virtual map-edge end dissolves
    // over its edge fade instead.
    float coreTail = endFlare * max(u._Ends.y * widthScale * 0.12, 0.03) + endEdgeFade * 0.25;
    float spanCore = smoothstep(0.0, 0.02, along)
                   * (1.0 - smoothstep(lengthT - 0.02, lengthT + coreTail, along));
    float glowWrap = mix(0.0, 0.26, endFlare);
    float glowTail = haloW * glowWrap + endEdgeFade * 0.40 * haloW + 0.05;
    float spanGlow = smoothstep(-haloW * 0.9, 0.0, along)
                   * (1.0 - smoothstep(lengthT, lengthT + glowTail, along));
    float bodyCore = spanCore * env * emerge;
    float bodyGlow = spanGlow * env;

    vec3 lin = vec3(0.0);
    // white-hot core
    lin += coreColor * (hot * 0.98 + core * 0.40) * u._Gain.x
         * bodyEnergy * energy * shimmer * bodyCore;
    // coloured mid sheath bridging core -> halo
    lin += sheathColor * mid * 0.52 * u._Gain.x
         * (1.0 + packet * u._Flow.w * 0.30) * bodyEnergy * energy * bodyCore;
    // wide halo + atmospheric bloom
    lin += haloColor * (halo * 0.52 + bloom * 0.22) * u._Gain.y
         * (1.0 + packet * u._Flow.w * 0.35) * bodyEnergy * energy * shimmer * bodyGlow;

    // ---- muzzle: compact steady source glow ---------------------------------
    float mR = max(u._Ends.x * widthScale, 0.02);
    vec2 mq = vec2((along - 0.02) / (mR * 1.20), lateral / (mR * 0.95));
    float md2 = dot(mq, mq);
    float mBurst = exp(-md2);
    float mCore = exp(-md2 * 8.0);
    float mWide = exp(-md2 * 0.32);
    float muzzleAmt = env * shimmer * (0.85 + 0.15 * strike) * startFlare;
    lin += haloColor * (mBurst * 0.50 + mWide * 0.20) * u._Gain.z * muzzleAmt;
    lin += coreColor * mCore * 0.85 * u._Gain.z * muzzleAmt;

    // ---- head: soft light bump; the welding-arc flare has its own billboard --
    float hq = (along - lengthT) / max(haloW * 0.95, 0.05);
    float endBump = exp(-hq * hq);
    lin += haloColor * endBump * 0.14 * u._Gain.w * env * endFlare;

    // ---- AM cloud style: procedural mist wisps around the beam --------------
    if (cloudStyle > 0.5)
    {
        float cuv = max(u._Cloud.y, 0.05);
        float ca = vnoise2(vec2(lateral * cuv * 2.4 + seed * 11.0,
                                along * cuv * 0.9 + age * u._Cloud.z + seed * 3.0));
        float cb = vnoise2(vec2(lateral * cuv * 4.1 - seed * 7.0 + 4.0,
                                along * cuv * 1.5 + age * u._Cloud.w + seed * 5.0));
        float mist = smoothstep(0.30, 0.86, 0.55 * ca + 0.45 * cb);
        float mistMask = exp(-(lateral * lateral) / max(haloW * haloW * 2.6, 0.02));
        float mistSpan = smoothstep(-haloW * 1.4, -haloW * 0.3, along)
                       * (1.0 - smoothstep(lengthT - haloW * 0.3, lengthT + haloW * 1.4, along));
        float mistAmt = mist * mistMask * mistSpan * env * max(u._Cloud.x, 0.0) * 1.15;
        lin += mix(haloColor, vec3(1.0), 0.25) * mistAmt * 0.9;
    }

    // ---- tone map: soft shoulder, white-hot core, coloured shoulders ---------
    vec3 mapped = 1.0 - exp(-lin * max(intensity, 0.0) * 1.35);
    mapped = pow(mapped, vec3(0.94));
    outColor = vec4(clamp(mapped * fade, 0.0, 1.0), 1.0);
}