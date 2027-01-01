#version 450

// M4 volumetric gas field (3D view) — FAST view-slice path.
// 24 camera-aligned slices, ONE column-density tap + ONE 128x128 noise tap per
// fragment (previous-window tap only during publish crossfade). Wide halo,
// sharpen and wind-flow helper passes are intentionally omitted: visual
// fidelity is relaxed for a much cheaper soft volumetric cloud.
// True-space self-shadow/scatter from the same noise value.

layout(location = 0) in vec3 vWorld;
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
    vec4 _GasVolume;  // @default = vec4(2.25, 0.25, 0.0, 0.0)
    vec4 _GasLookA;   // @default = vec4(0.95, 1.65, 0.42, 0.0)
    vec4 _GasLookB;   // @default = vec4(1.15, 0.55, 0.95, 0.50)
} u;

layout(set = 2, binding = 1) uniform sampler2D _GasTexCur;    // @default = black
layout(set = 2, binding = 2) uniform sampler2D _GasTexPrev;   // @default = black
layout(set = 2, binding = 3) uniform sampler2D _GasTexWideCur;  // @default = black
layout(set = 2, binding = 4) uniform sampler2D _GasTexWidePrev; // @default = black
layout(set = 2, binding = 5) uniform sampler2D _WindTex;      // @default = black
layout(set = 2, binding = 6) uniform sampler2D _NoiseTex;     // @default = black

const float NOISE_SPAN = 16.0;

void main()
{
    float fade = clamp(u._Params.x, 0.0, 1.0);
    float opacity = max(u._Params.z, 0.0);
    float faint = max(u._Params4.y, 0.0);
    float cloudy = u._Params4.z;

    float topHeight = max(u._GasVolume.x, 0.1);
    float slab = abs(u._GasVolume.w);
    float baseY = u._GasVolume.z;

    if (vWorld.y < baseY - 1e-4 || vWorld.x < u._Params3.w || vWorld.x > u._Params11.z
        || vWorld.z < u._GasLookA.w || vWorld.z > u._Params11.w)
    {
        discard;
    }
    float h = max((vWorld.y - baseY) / topHeight, 0.0);
    if (h > 1.45)
    {
        discard;
    }

    // Column density: one bilinear tap in steady state.
    vec2 uv = vWorld.xz * u._Params6.xy + u._Params6.zw;
    vec4 gas = texture(_GasTexCur, uv);
    if (fade < 0.999)
    {
        vec2 uvPrev = vWorld.xz * u._Params7.xy + u._Params7.zw;
        vec2 prevValid = step(vec2(0.0), uvPrev) * step(uvPrev, vec2(1.0));
        gas = mix(texture(_GasTexPrev, uvPrev) * prevValid.xyxy, gas, fade);
    }
    if (u._Params9.w < 0.5)
    {
        gas.a = 0.0;
    }
    gas = max(gas, vec4(0.0));
    float gasSum = gas.r + gas.g + gas.b + gas.a;
    if (gasSum < 0.0004)
    {
        discard;
    }

    float colMax = max(max(gas.r, gas.g), max(gas.b, gas.a));
    vec3 gasColor = (gas.r * u._SmokeColor.rgb
        + gas.g * u._ToxColor.rgb
        + gas.b * u._RotColor.rgb
        + gas.a * u._DustColor.rgb) / max(gasSum, 1e-4);

    float freq = max(u._Params3.x, 0.05);
    float anim = max(u._Params9.y, 0.0);
    float since = clamp(u._Params9.z, 0.0, 1.0);
    vec2 off0 = -(u._Params11.xy + u._Params2.zw * since);
    float clock = u._Params.w;
    float evolve = clock * max(u._GasLookB.y, 0.0) * max(anim, 0.15);
    float freqY = max(u._GasLookB.x, 0.2);

    float dense = smoothstep(0.0, 0.65, colMax);
    float topReach = mix(clamp(u._GasLookA.z, 0.15, 1.0), 1.0, dense);
    float hn = h / max(topReach, 0.05);
    if (hn > 1.45)
    {
        discard;
    }

    // Billow field: ONE bilinear tap (mipmapped), two fields morphed by a slow
    // height phase. Contrast is pulled toward neutral and the detail channel is
    // dropped so rotating the camera does not sweep hard noise edges across the
    // coarse slice lattice (temporal aliasing).
    float yN = h * topHeight * freq * freqY;
    vec2 nUv = (vWorld.xz * freq + off0) * (1.0 / NOISE_SPAN);
    nUv += vec2(evolve * 0.018, -evolve * 0.027);
    vec4 n = texture(_NoiseTex, nUv);
    float heightPhase = 0.5 + 0.5 * sin(yN * 1.35 + (n.a - 0.5) * 1.2 + evolve * 0.35);
    float nRaw = mix(n.r, n.g, heightPhase);
    float n2 = 0.5 + 0.42 * (smoothstep(0.20, 0.80, nRaw) - 0.5);

    float verticalFall = exp(-hn * mix(1.90, 0.70, dense));
    float topCut = 1.0 - smoothstep(0.55, 1.35, hn + (0.50 - n2) * 0.32);
    float carve = smoothstep(0.08, 0.95, n2 + dense * 0.18 * (1.0 - 0.50 * hn));
    float body = verticalFall * topCut * mix(0.75, 1.15, n2) * carve;
    body *= smoothstep(0.0, 0.38, h);

    float localDensity = gasSum * body * max(u._GasLookA.x, 0.0);
    if (cloudy > 0.5)
    {
        float bulk = smoothstep(0.26, 0.80, 0.68 * n2 + 0.32 * (n.a - 0.5) + 0.5);
        localDensity *= 0.52 + 0.70 * bulk;
    }
    float thinMix = 1.0 - smoothstep(0.08, 0.35, gasSum);
    float gain = 1.0 + (faint - 1.0) * thinMix;

    float extinction = max(u._GasLookA.y, 0.0) * opacity;
    float tau = localDensity * extinction * slab * gain;
    float alpha = 1.0 - exp(-tau);
    if (alpha < 0.0015)
    {
        discard;
    }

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
