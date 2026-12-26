#version 450

// IsoRim 3D presenter fragment stage for the Graser welding-arc flare (M2).
//
// Drawn as a separate vertical camera-facing billboard (BeamRibbonMath.BuildImpactFlare)
// anchored on the sweep head's 3D point, so the arc keeps a true round/star
// silhouette from any camera angle instead of being flattened onto the beam
// ribbon plane. Supersedes the old 2D ground cross decal for the 3D path.
//
// Parameter packing from GraserBeamPresenter3D (same vertex contract as the
// beam ribbon: VisualTweaks3DGraser.vert.glsl):
//   vBeamB = (0,           seed, ageSecs, alpha)
//   vBeamC = (intensity,   halfSize, 0, 1)
//   vBeamD = (0, 0,        widthScale, 0)
//   vBeamE = (coreR, coreG, coreB, 1)
//   vBeamF = (0, 0, 0, 0)
//
// MaterialUniforms: same Graser 18-slot layout; _Arc = (arcSize, armWidth,
// flicker, arcGain) and _HaloColor drive the look, _Gain.w scales the flare.

layout(location = 0) in vec2 vUv;
layout(location = 1) in vec4 vBeamB;
layout(location = 2) in vec4 vBeamC;
layout(location = 3) in vec4 vBeamD;
layout(location = 4) in vec4 vBeamE;
layout(location = 5) in vec4 vBeamF;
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
    float seed = vBeamB.y;
    float age = vBeamB.z;
    float alpha = clamp(vBeamB.w, 0.0, 1.0);
    float intensity = vBeamC.x;
    float halfSize = max(vBeamC.y, 1e-4);
    float widthScale = vBeamD.z > 0.0 ? vBeamD.z : 1.0;

    vec3 coreColor = clamp(vBeamE.rgb, 0.0, 1.0);
    vec3 haloColor = haloFromCore(coreColor, u._HaloColor.rgb);
    vec3 arcColor = mix(coreColor, vec3(1.0), 0.55);
    vec3 arcElectric = mix(arcColor, vec3(0.78, 0.90, 1.0), 0.45);

    vec2 p = (vUv - 0.5) * 2.0;
    float edge = (1.0 - smoothstep(0.72, 1.0, abs(p.x)))
               * (1.0 - smoothstep(0.72, 1.0, abs(p.y)));
    if (edge <= 0.0 || alpha <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // o is in world units around the sweep head; q settles a touch after birth.
    vec2 o = p * halfSize;
    float settle = 1.0 + 0.25 * exp(-age * 8.0);
    vec2 q = o / max(settle, 0.01);
    float r2 = dot(o, o);

    // ---- welding arc: boiling 4-point star + diagonal sparks ----------------
    float flick = 1.0 + (vnoise1(age * 26.0 + seed * 37.0) - 0.5) * 2.0 * u._Arc.z;
    float flick2 = 1.0 + (vnoise1(age * 41.0 + seed * 19.0 + 7.0) - 0.5) * 2.0 * u._Arc.z * 1.3;
    float arcLen = max(u._Arc.x * widthScale, 0.06);
    float arcW = max(u._Arc.y * widthScale, 0.012);
    float tail = arcLen * 0.78;
    float invW2 = 1.0 / max(arcW * arcW, 1e-8);
    float invTail = 1.0 / max(tail, 1e-4);
    float ax = abs(q.x);
    float ay = abs(q.y);
    float armV = exp(-(q.x * q.x) * invW2) * exp(-ay * invTail);
    float armH = exp(-(q.y * q.y) * invW2) * exp(-ax * invTail);
    float du = (q.x + q.y) * 0.70710678;
    float dv = (q.x - q.y) * 0.70710678;
    float armD = (exp(-(du * du) * invW2 / 2.2) * exp(-abs(dv) * invTail * 1.9)
               +  exp(-(dv * dv) * invW2 / 2.2) * exp(-abs(du) * invTail * 1.9))
               * 0.42 * flick2;
    float arcCore = exp(-r2 / max(arcLen * arcLen * 0.030, 1e-6));
    float arcHot = exp(-r2 / max(arcLen * arcLen * 0.008, 1e-7));
    float burst = exp(-r2 / max(arcLen * arcLen * 0.65, 1e-6));
    float bloom = exp(-r2 / max(arcLen * arcLen * 2.6, 1e-6));
    float sparkNoise = vnoise2(vec2(q.x * 9.0 + seed * 13.0, q.y * 9.0 - age * 9.0 + seed * 5.0));
    float sparks = smoothstep(0.72, 0.98, sparkNoise) * exp(-r2 / max(arcLen * arcLen * 0.9, 1e-6));

    float arcGain = max(u._Arc.w, 0.0) * max(u._Gain.w, 0.0);
    float env = alpha;
    vec3 lin = vec3(0.0);
    lin += haloColor * (burst * 0.36 + bloom * 0.14) * arcGain * env;
    lin += coreColor * burst * 0.38 * arcGain * env;
    lin += arcColor * (armV + armH * 0.92 * flick + armD * 0.75) * 1.55 * arcGain * flick * env;
    lin += arcElectric * (arcCore * 0.85 + arcHot * 0.75) * arcGain * (0.80 + 0.35 * flick) * env;
    lin += haloColor * sparks * 0.55 * arcGain * flick2 * env;

    vec3 mapped = 1.0 - exp(-lin * max(intensity, 0.0) * 1.35);
    mapped = pow(mapped, vec3(0.94));
    outColor = vec4(clamp(mapped * edge, 0.0, 1.0), 1.0);
}