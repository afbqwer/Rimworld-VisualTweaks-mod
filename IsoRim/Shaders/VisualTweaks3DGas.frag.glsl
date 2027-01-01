#version 450

// M4 volumetric gas field (3D view, only gas; cold mist / dust / wind deferred).
//
// Why this is not a 2D gas-wave re-projection and not IsoRim's built-in
// rotating gas sheets:
//   * Geometry: GasVolumeMath.BuildSliceMesh gives a true slab of horizontal
//     integration slices from the ground up to ~0.9 * WallHeight. Every slice
//     is depth-tested on its own, so walls, pawns and roofs clip the volume
//     at its real height instead of hiding or leaking a flat card.
//   * Density is a REAL 3D field: the baked per-cell texture only supplies how
//     much gas occupies each column; the fragment stage evaluates animated 3D
//     fbm billows at (world x, true height, world z). The cloud has a dense
//     irregular base, rising wisps and an uneven billowing top that changes
//     with height, so orbiting/reframing the camera shows interior parallax
//     instead of sprites spinning in place.
//   * Each slice integrates an actual slab thickness (ceiling / sliceCount)
//     with Beer-Lambert absorption: alpha = 1 - exp(-sigma * rho * dy). Thin
//     wisps stay translucent, cores read heavy, and opacity is conserved when
//     WallHeight changes.
//   * Lighting is evaluated in TRUE space: a directional self-shadow sample
//     above the fragment makes lit tops / grazing billows brighter than dense
//     cores, with a small grey scatter lift so dark deadlife dust stays legible.
//   * The 3D noise response uses only slow drift + height rise + gentle domain
//     warp; there is no rotating texture or sheet at all.
//
// Blend: Alpha (SrcAlpha, OneMinusSrcAlpha), depthTest true, depthWrite false,
// queue 3000 (before IsoRim's lighting overlay 3099/3100, so night / indoor
// shading still darkens the gas as it darkens terrain).
//
// Material block (16 vec4, kept row-identical to GasPresenter3D and
// Tools/IsoRimLab/LabRenderer.cs):
//   0  _SmokeColor   smoke rgb, 1
//   1  _ToxColor     tox rgb, 1
//   2  _RotColor     rot rgb, 1
//   3  _DustColor    deadlife dust rgb, 1
//   4  _Params       fade t, legacy optical slope, opacity, shader clock
//   5  _Params2      tex w, tex h, ambient drift velocity x/y
//   6  _Params3      noise frequency, warp amount, detail 0..1, unused
//   7  _Params4      blur, faint boost, cloudy flag, sharpen
//   8  _Params6      world -> uv mapping, current gas window
//   9  _Params7      world -> uv mapping, previous gas window
//  10  _Params9      noise mode, animation, seconds since publish, draw dust
//  11  _Params10     world -> uv mapping, wind flow grid
//  12  _Params11     accumulated ambient displacement (noise units) xy
//  13  _GasVolume    ceiling true cells, slab thickness true cells, unused, unused
//  14  _GasLookA     densityGain, extinction, thin top fraction, unused
//  15  _GasLookB     vertical freq ratio, evolve speed, light gain, scatter gain

layout(location = 0) in vec3 vWorld;   // xz true map cells, y = height01
layout(location = 1) in float vLayerH; // height01 of this slab sample
layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _SmokeColor; // @default = vec4(0.784, 0.784, 0.784, 1.0)
    vec4 _ToxColor;   // @default = vec4(0.706, 0.839, 0.094, 1.0)
    vec4 _RotColor;   // @default = vec4(0.839, 0.353, 0.094, 1.0)
    vec4 _DustColor;  // @default = vec4(0.02, 0.08, 0.32, 1.0)
    vec4 _Params;     // @default = vec4(1.0, 2.6, 1.0, 0.0)
    vec4 _Params2;    // @default = vec4(16.0, 16.0, 0.0, 0.0)
    vec4 _Params3;    // @default = vec4(1.1, 0.35, 1.0, 0.0)
    vec4 _Params4;    // @default = vec4(0.5, 1.0, 0.0, 0.0)
    vec4 _Params6;    // @default = vec4(0.0625, 0.0625, 0.0, 0.0)
    vec4 _Params7;    // @default = vec4(0.0625, 0.0625, 0.0, 0.0)
    vec4 _Params9;    // @default = vec4(0.0, 1.0, 0.0, 1.0)
    vec4 _Params10;   // @default = vec4(0.03125, 0.03125, 0.0, 0.0)
    vec4 _Params11;   // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _GasVolume;  // @default = vec4(2.25, 0.0234375, 0.0, 0.0)
    vec4 _GasLookA;   // @default = vec4(0.95, 1.65, 0.42, 0.0)
    vec4 _GasLookB;   // @default = vec4(1.15, 0.55, 0.95, 0.50)
} u;

layout(set = 2, binding = 1) uniform sampler2D _GasTexCur;    // @default = black
layout(set = 2, binding = 2) uniform sampler2D _GasTexPrev;   // @default = black
layout(set = 2, binding = 3) uniform sampler2D _GasTexWideCur;  // @default = black
layout(set = 2, binding = 4) uniform sampler2D _GasTexWidePrev; // @default = black
layout(set = 2, binding = 5) uniform sampler2D _WindTex;      // @default = black

// ---------------------------------------------------------------------------
// noise: stable at map coordinates (Hoskins hash)
// ---------------------------------------------------------------------------

float hash31(vec3 p)
{
    p = fract(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

float vnoise3(vec3 x)
{
    vec3 i = floor(x);
    vec3 f = fract(x);
    vec3 w = f * f * (3.0 - 2.0 * f);

    float n000 = hash31(i);
    float n100 = hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31(i + vec3(1.0, 1.0, 1.0));

    return mix(
        mix(mix(n000, n100, w.x), mix(n010, n110, w.x), w.y),
        mix(mix(n001, n101, w.x), mix(n011, n111, w.x), w.y),
        w.z);
}

float fbm3_3(vec3 p)
{
    float a = vnoise3(p);
    vec3 q = vec3(p.x * 0.8 - p.z * 0.6, p.y * 0.85 + p.x * 0.2, p.x * 0.6 + p.z * 0.8) * 2.03
        + vec3(17.31, -9.73, 5.17);
    float b = vnoise3(q);
    vec3 r = vec3(q.x * 0.8 - q.z * 0.6, q.y * 0.85 + q.x * 0.2, q.x * 0.6 + q.z * 0.8) * 2.11
        + vec3(-7.13, 11.47, 3.71);
    float c = vnoise3(r);
    return a * 0.52 + b * 0.30 + c * 0.18;
}

// Manual bilinear fetch of the RGBA32F flow texture (same contract as the 2D
// gas shader): rg = accumulated displacement in cells, ba = velocity cells/s.
vec4 sampleFlow(sampler2D tex, vec2 uv)
{
    vec2 size = vec2(textureSize(tex, 0));
    vec2 p = clamp(uv, vec2(0.0), vec2(0.999999)) * size - 0.5;
    vec2 i = floor(p);
    vec2 f = p - i;
    vec2 hi = size - 1.0;
    ivec2 c0 = ivec2(clamp(i, vec2(0.0), hi));
    ivec2 c1 = ivec2(clamp(i + vec2(1.0, 0.0), vec2(0.0), hi));
    ivec2 c2 = ivec2(clamp(i + vec2(0.0, 1.0), vec2(0.0), hi));
    ivec2 c3 = ivec2(clamp(i + vec2(1.0, 1.0), vec2(0.0), hi));
    vec4 a = texelFetch(tex, c0, 0);
    vec4 b = texelFetch(tex, c1, 0);
    vec4 c = texelFetch(tex, c2, 0);
    vec4 d = texelFetch(tex, c3, 0);
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

vec4 softMax4(vec4 a, vec4 b, float k)
{
    vec4 m = max(a, b);
    vec4 t = max(vec4(k) - abs(a - b), vec4(0.0)) / k;
    vec4 w = smoothstep(vec4(0.08), vec4(0.30), m);
    return m + t * t * (k * 0.25) * w;
}

vec2 sharpenUv2(vec2 uv, vec2 size, float sharp)
{
    vec2 cellp = uv * size - 0.5;
    vec2 f = fract(cellp);
    float k = 1.0 + 3.0 * sharp;
    f = clamp((f - 0.5) * k + 0.5, 0.0, 1.0);
    return (floor(cellp) + f + 0.5) / size;
}

void main()
{
    float fade = clamp(u._Params.x, 0.0, 1.0);
    float opacity = max(u._Params.z, 0.0);
    float blur = clamp(u._Params4.x, 0.0, 1.0);
    float faint = max(u._Params4.y, 0.0);
    float cloudy = u._Params4.z;
    float sharp = clamp(u._Params4.w, 0.0, 1.0);

    // ---- 1. column density (the solver's baked information) --------------
    vec2 uv = vWorld.xz * u._Params6.xy + u._Params6.zw;
    vec2 uvPrev = vWorld.xz * u._Params7.xy + u._Params7.zw;
    vec2 prevValid = step(vec2(0.0), uvPrev) * step(uvPrev, vec2(1.0));

    vec2 texSize = max(u._Params2.xy, vec2(1.0));
    vec2 suv = sharp > 0.002 ? sharpenUv2(uv, texSize, sharp) : uv;
    vec2 suvPrev = sharp > 0.002 ? sharpenUv2(uvPrev, texSize, sharp) : uvPrev;

    vec4 cur = texture(_GasTexCur, suv);
    vec4 prev = texture(_GasTexPrev, suvPrev) * prevValid.xyxy;
    vec4 gas = mix(prev, cur, fade);

    vec4 wide = mix(
        texture(_GasTexWidePrev, uvPrev) * prevValid.xyxy,
        texture(_GasTexWideCur, uv),
        fade);
    float halo = smoothstep(0.0, 0.5, blur);
    wide *= smoothstep(vec4(0.02), vec4(0.40), wide) * halo * 0.72;
    gas = softMax4(gas, wide, 0.12);

    if (u._Params9.w < 0.5)
    {
        gas.a = 0.0;
    }

    gas = max(gas, vec4(0.0));
    float gasSum = gas.r + gas.g + gas.b + gas.a;

    // Empty columns cost only the bilinear fetches above: the 3D noise chain
    // never runs outside the gas footprint.
    if (gasSum < 0.0004)
    {
        discard;
    }

    float colMax = max(max(gas.r, gas.g), max(gas.b, gas.a));
    vec3 gasColor = (gas.r * u._SmokeColor.rgb
        + gas.g * u._ToxColor.rgb
        + gas.b * u._RotColor.rgb
        + gas.a * u._DustColor.rgb) / max(gasSum, 1e-4);

    // ---- 2. 3D billow field in true space --------------------------------
    float freq = max(u._Params3.x, 0.05);
    float detail = clamp(u._Params3.z, 0.0, 1.0);
    float anim = max(u._Params9.y, 0.0);
    float since = clamp(u._Params9.z, 0.0, 1.0);
    float topHeight = max(u._GasVolume.x, 0.1);
    float slab = max(u._GasVolume.y, 1e-4);

    int noiseMode = int(u._Params9.x + 0.5);
    vec2 off0;
    if (noiseMode == 1)
    {
        vec2 windUv = vWorld.xz * u._Params10.xy + u._Params10.zw;
        vec4 flow = sampleFlow(_WindTex, windUv);
        vec2 displacement = flow.rg + flow.ba * (since * anim);
        off0 = -displacement * freq;
    }
    else
    {
        off0 = -(u._Params11.xy + u._Params2.zw * since);
    }

    float clock = u._Params.w;
    float evolve = clock * max(u._GasLookB.y, 0.0) * max(anim, 0.15);
    float freqY = max(u._GasLookB.x, 0.2);

    float h = clamp(vLayerH, 0.0, 1.0);
    vec3 q = vec3(
        vWorld.x * freq + off0.x,
        h * topHeight * freq * freqY,
        vWorld.z * freq + off0.y);

    // Slow upwelling + gently evolving warp: no spinning sheet, no rotation.
    vec3 warpQ = q * 0.55 + vec3(0.0, -evolve * 0.12, 0.0);
    float wA = vnoise3(warpQ + vec3(11.7, 3.1, -5.3));
    float wB = vnoise3(warpQ + vec3(-3.3, 8.9, 2.7));
    vec3 warp = vec3(wA, wB, wA * 0.62 + wB * 0.38) - 0.5;

    float warpAmt = max(u._Params3.y, 0.0) * (0.55 + 0.75 * detail);
    vec3 qw = q + warp * warpAmt * 1.6;
    qw.y -= evolve * 0.22;

    float n = fbm3_3(qw);
    float n2 = smoothstep(0.18, 0.82, n);

    // ---- 3. vertical envelope + billow carving ---------------------------
    // Dense columns support a taller cloud body; sparse columns only hold a
    // low wisp. The top is cut by the 3D noise, so it rolls and billows
    // rather than fading as a uniform plane.
    float dense = smoothstep(0.0, 0.65, colMax);
    float topReach = mix(clamp(u._GasLookA.z, 0.15, 1.0), 1.0, dense);
    float hn = h / max(topReach, 0.05);

    float verticalFall = exp(-hn * mix(2.0, 0.55, dense));
    // Descending edge: written as 1 - smoothstep(lo, hi, x). smoothstep with
    // edge0 > edge1 is undefined in GLSL even though most drivers return the
    // mirrored ramp.
    float topCut = 1.0 - smoothstep(0.54, 1.16, hn + (0.55 - n2) * 0.58);
    float carve = smoothstep(0.22, 0.80, n2 + dense * 0.30 * (1.0 - 0.60 * hn));
    float body = verticalFall * topCut * mix(0.42, 1.35, n2) * carve;

    // A little softer base contact; the bottom stays dense but not a hard slab.
    body *= 0.65 + 0.35 * smoothstep(0.0, 0.10, h);

    float localDensity = gasSum * body * max(u._GasLookA.x, 0.0);
    if (cloudy > 0.5)
    {
        float bulk = smoothstep(0.26, 0.80, 0.68 * n2 + 0.32 * warp.x + 0.5);
        localDensity *= 0.52 + 0.70 * bulk;
    }

    float thinMix = 1.0 - smoothstep(0.08, 0.35, gasSum);
    float gain = 1.0 + (faint - 1.0) * thinMix;

    // ---- 4. Beer-Lambert slab integration --------------------------------
    float extinction = max(u._GasLookA.y, 0.0) * opacity;
    float tau = localDensity * extinction * slab * gain;
    float alpha = 1.0 - exp(-tau);
    if (alpha < 0.0015)
    {
        discard;
    }

    // ---- 5. true-space self-shadowing / scattering -----------------------
    // Directional occlusion is carried by the 3D billow value itself plus the
    // height inside the slab: hollows and the dense base sit darker, raised
    // billow tops catch the light. Folded into the same noise chain (no extra
    // sample per slice) so 96 integration slices stay affordable.
    float occ = clamp(0.70 * n2 + 0.30 * (1.0 - hn), 0.0, 1.0);
    float trans = exp(-localDensity * (0.55 + 1.50 * occ) * 1.75);
    float lit = 0.42 + 0.58 * trans + 0.32 * n2 * (0.35 + 0.65 * h);

    float lightGain = max(u._GasLookB.z, 0.0);
    float scatter = clamp(u._GasLookB.w, 0.0, 1.0);
    float mixT = clamp(lit * lightGain + 0.05, 0.0, 1.0);

    vec3 deepColor = gasColor * 0.42;
    vec3 brightColor = mix(gasColor * 0.95, gasColor * 1.08 + vec3(0.025, 0.028, 0.032), scatter);
    vec3 rgb = mix(deepColor, brightColor, mixT);

    outColor = vec4(clamp(rgb, 0.0, 1.0), clamp(alpha, 0.0, 0.92));
}