#version 450

// IsoRim 3D presenter fragment stage: impact flare of the pulse beam.
//
// Drawn as a separate vertical camera-facing billboard centred on the TRUE-space
// impact point (BeamRibbonMath.BuildImpactFlare), with the same vertex stage as
// VisualTweaks3DBeam. The quad's own UVs are the flare plane:
//   p = (vUv - 0.5) * 2           range -1..1
//   o = p * halfSize              true-world offset in cells
//     o.x along the horizontal direction perpendicular to the camera ground view
//         (local X of the billboard)
//     o.y along world up            (local Z of the billboard)
//
// Contents (all tone-mapped together with 1 - exp(-x), additive):
//   * round impact burst + soft bloom + white-hot core,
//   * a compact 4-point cross star: world-vertical arm + horizontal arm, short
//     thick and soft so it reads as a flare attached to the impact, never as a
//     detached streak or a second beam, with faint 45-degree sparkle arms.
//
// Per-draw parameters ride in the same MaterialUniforms / _BeamB..F layout as
// VisualTweaks3DBeam so the presenter only needs one parameter packing scheme:
//   _BeamB = (0, seed, t, animAge)
//   _BeamC = (intensity, halfSize cells, 0, alpha)
//   _BeamD = (sustain, 0, 0, widthScale)
//   _BeamE = (0, 0, spikeByT flag, 0)
//   _BeamF = (core hue r, g, b, useCoreColor)
// Material constants used: _TimeK.x (decay power), _Gain.w (impact gain),
// _Ends.y (impact size), _Arc.xyzw (star size, arm width, flicker, star gain),
// _CoreColor / _SheathColor / _HaloColor.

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
    vec4 _BeamC;     // @default = vec4(1.0, 1.97, 1.11, 0.0)
    vec4 _BeamD;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamE;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _BeamF;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _Shape;     // @default = vec4(0.04, 0.18, 0.35, 0.9)
    vec4 _Flow;      // @default = vec4(5.0, 3.0, 2.5, 0.35)
    vec4 _TimeK;     // @default = vec4(1.8, 0.9, 0.0, 0.0)
    vec4 _Gain;      // @default = vec4(1.6, 1.0, 1.0, 1.0)
    vec4 _Ends;      // @default = vec4(0.24, 0.34, 0.65, 1.1)
    vec4 _Arc;       // @default = vec4(0.42, 0.032, 0.25, 1.2)
    vec4 _CoreColor; // @default = vec4(0.90, 0.98, 1.0, 1.0)
    vec4 _SheathColor; // @default = vec4(0.985, 0.69, 0.46, 1.0)
    vec4 _OuterColor;  // @default = vec4(0.34, 0.13, 0.08, 1.0)
    vec4 _HaloColor; // @default = vec4(0.14, 0.55, 1.0, 1.0)
    vec4 _Sheath;    // @default = vec4(0.105, 1.0, 0.20, 1.0)
    vec4 _BeamAxis;  // @default = vec4(0.0, 0.0, 1.0, 1.0)
    vec4 _BeamSide;  // @default = vec4(1.0, 0.0, 0.0, 1.0)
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

void main()
{
    float seed = vBeamB.y;
    float t = vBeamB.z;
    float age = vBeamB.w;
    float intensity = vBeamC.x;
    float halfSize = max(vBeamC.y, 1e-4);
    float alpha = clamp(vBeamC.w, 0.0, 1.0);
    float sustain = vBeamD.x > 0.5 ? 1.0 : 0.0;
    float widthScale = vBeamD.w > 0.0 ? vBeamD.w : 1.0;
    bool spikeByT = vBeamE.z > 0.5;
    bool customHue = vBeamF.w > 0.5;
    vec3 beamHue = clamp(vBeamF.rgb, 0.0, 1.0);
    vec3 coreColor = customHue ? mix(beamHue, vec3(1.0), 0.62) : u._CoreColor.rgb;
    vec3 sheathColor = customHue ? mix(beamHue, vec3(1.0), 0.20) : u._SheathColor.rgb;
    vec3 haloColor = customHue ? beamHue : u._HaloColor.rgb;

    vec2 p = (vUv - 0.5) * 2.0;
    float edge = (1.0 - smoothstep(0.70, 1.0, abs(p.x))) * (1.0 - smoothstep(0.70, 1.0, abs(p.y)));
    if (edge <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // Temporal envelope (same clocks as the beam body).
    float hold = sustain * (spikeByT ? 0.0 : 1.0);
    float attack = mix(smoothstep(0.0, 0.025, t), smoothstep(0.0, 0.06, age), hold);
    // The flare lingers a touch longer than the beam body, then snaps out.
    float decay = mix(pow(max(1.0 - t, 0.0), max(u._TimeK.x * 0.9, 0.2)), 1.0, hold);
    float impactT = attack * decay;

    vec2 o = p * halfSize;
    float r2 = dot(o, o);

    // ---- round burst --------------------------------------------------------
    float iR = max(u._Ends.y * widthScale, 0.04) * mix(0.90 + 0.35 * t, 1.05, hold);
    float invR2 = 1.0 / max(iR * iR, 1e-6);
    float burst = exp(-r2 * invR2 * 0.85);
    float burstCore = exp(-r2 * invR2 * 26.0);
    float bloom = exp(-r2 * invR2 * 0.30);

    // ---- 4-point cross star -------------------------------------------------
    float flick = 1.0 + (vnoise1(age * 26.0 + seed * 37.0) - 0.5) * 2.0 * u._Arc.z;
    float starLen = max(u._Arc.x * widthScale, 0.08) * mix(1.00 + 0.16 * t, 1.0, hold);
    float starW = max(u._Arc.y * widthScale * 1.55, 0.012);
    float tail = starLen * 0.60;
    float invW2 = 1.0 / max(starW * starW, 1e-8);
    float invTail = 1.0 / max(tail, 1e-4);
    float ax = abs(o.x);
    float ay = abs(o.y);
    float armV = exp(-(o.x * o.x) * invW2) * exp(-ay * invTail);
    float armH = exp(-(o.y * o.y) * invW2) * exp(-ax * invTail);
    // faint 45-degree sparkle arms
    float du = (o.x + o.y) * 0.70710678;
    float dv = (o.x - o.y) * 0.70710678;
    float armD = (exp(-(du * du) * invW2 / 1.5) * exp(-abs(dv) * invTail * 1.65)
                + exp(-(dv * dv) * invW2 / 1.5) * exp(-abs(du) * invTail * 1.65)) * 0.24;
    float starCore = exp(-r2 / max(starLen * starLen * 0.035, 1e-6));
    float starGain = u._Gain.w * impactT * flick * u._Arc.w;

    vec3 lin = vec3(0.0);
    lin += haloColor * (burst * 0.42 + bloom * 0.13) * u._Gain.w * impactT;
    lin += coreColor * burstCore * 0.90 * u._Gain.w * impactT;
    lin += mix(sheathColor, coreColor, 0.68) * (armV + armH + armD) * 2.05 * starGain;
    lin += coreColor * starCore * 0.95 * starGain;

    vec3 mapped = 1.0 - exp(-lin * max(intensity, 0.0) * 1.35);
    mapped = pow(mapped, vec3(0.94));
    outColor = vec4(clamp(mapped * edge * alpha, 0.0, 1.0), 1.0);
}