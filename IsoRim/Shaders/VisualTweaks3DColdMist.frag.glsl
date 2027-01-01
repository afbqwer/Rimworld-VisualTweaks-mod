#version 450

// M4 ground-hugging 3D cold mist volume (room cold mist + AO water mist channel).
//
// Why this is not the 2D mist sheet re-projected:
//   * Geometry: GasVolumeMath.BuildSliceMesh builds a SHALLOW slab of 16
//     horizontal integration slices from the floor up to ~0.14 * WallHeight
//     (~0.35 cells). That ceiling is the whole point: cold mist is a thin,
//     faint veil hugging the ground, not the tall gas column. Every slice
//     is depth-tested on its own, so walls, pawns and roofs clip the haze at
//     its real height (and a foreground wall hides it completely).
//   * The 2D masks only answer "how cold / how much mist is this column":
//       mode 0 room temperature mask : R = normalised temperature, A = indoor
//       mode 1 AO mist density field: RG density * open-cell mask, with the
//           current/previous window cross-fade handled exactly like the gas field.
//     Height, density profile, wisps, the billowing irregular top, colour and
//     lighting are evaluated per fragment in TRUE space (world x, true height y,
//     world z). Orbiting or reframing shows genuine interior parallax: the
//     crests sit at different heights than the troughs.
//   * Each slice integrates a real slab thickness (ceiling / sliceCount) with
//     Beer-Lambert absorption: tau = sigma * rho * dy, alpha = 1 - exp(-tau),
//     then modulated by the Opacity slider (maximum opacity at the thickest
//     point). Thin wisps stay translucent, dense banks approach Opacity.
//   * Churn is in place: only the 3D noise field evolves (slow warp + gentle
//     vertical roll); the haze never slides across the map as a whole card.
//     Density-mode follows the gas field's accumulated ambient drift so the AO
//     mist detail moves with the gas detail, like the 2D shader.
//
// Blend: Alpha (SrcAlpha, OneMinusSrcAlpha), depthTest true, depthWrite false,
// queue 3005 (after the gas volume at 3000, before IsoRim's lighting overlay at
// 3099/3100 so night / indoor shading still darkens the mist).
//
// Material block (12 vec4, kept row-identical to ColdMistPresenter3D,
// GasPresenter3D's mist pass and Tools/IsoRimLab/LabRenderer.cs):
//   0  _Params     shader clock, opacity, haze size (scale), churn speed
//   1  _Params2    startNorm, fullNorm, coverage, mode (0 room / 1 density)
//   2  _Params3    world -> uv mapping, current mask window
//   3  _Params4    world -> uv mapping, previous mask window (density mode)
//   4  _Params5    cross-fade, drift x, drift z, unused
//   5  _Params6    drift velocity x, y, seconds since publish, unused
//   6  _ColdVolume ceiling true cells, slab thickness true cells, unused, unused
//   7  _ColdLookA  densityGain, extinction, fall exponent, thin reach
//   8  _ColdLookB  noise freq, vertical freq ratio, evolve speed, warp amount
//   9  _ColdLookC  top carve, unused, unused, unused
//  10  _ColdThin   thin wisp colour rgb, 1
//  11  _ColdThick  denser core colour rgb, 1

layout(location = 0) in vec3 vWorld;   // xz true map cells, y = height01
layout(location = 1) in float vLayerH; // height01 of this slab sample
layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _Params;     // @default = vec4(0.0, 0.3, 1.0, 2.0)
    vec4 _Params2;    // @default = vec4(0.52, 0.12, 0.5, 0.0)
    vec4 _Params3;    // @default = vec4(0.0625, 0.0625, 0.0, 0.0)
    vec4 _Params4;    // @default = vec4(0.0625, 0.0625, 0.0, 0.0)
    vec4 _Params5;    // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _Params6;    // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _ColdVolume; // @default = vec4(0.35, 0.021875, 0.0, 0.0)
    vec4 _ColdLookA;  // @default = vec4(1.0, 9.0, 2.4, 0.55)
    vec4 _ColdLookB;  // @default = vec4(0.78, 3.2, 0.55, 1.15)
    vec4 _ColdLookC;  // @default = vec4(0.50, 0.0, 0.0, 0.0)
    vec4 _ColdThin;   // @default = vec4(0.84, 0.89, 0.97, 1.0)
    vec4 _ColdThick;  // @default = vec4(0.68, 0.77, 0.90, 1.0)
} u;

layout(set = 2, binding = 1) uniform sampler2D _ColdMask;     // @default = black
layout(set = 2, binding = 2) uniform sampler2D _ColdMaskPrev; // @default = black

// ---------------------------------------------------------------------------
// noise: same stable Hoskins-hash value noise as the gas volume shader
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

// Two octaves are enough for a thin haze: the slab is sampled 16 times along
// the view ray, so the vertical integration already supplies the fine grain.
float fbm2_3(vec3 p)
{
    float a = vnoise3(p);
    vec3 q = vec3(p.x * 0.8 - p.z * 0.6, p.y * 0.85 + p.x * 0.2, p.x * 0.6 + p.z * 0.8) * 2.03
        + vec3(17.31, -9.73, 5.17);
    float b = vnoise3(q);
    return a * 0.62 + b * 0.38;
}

void main()
{
    float t = u._Params.x;
    float opacity = u._Params.y;
    float scale = max(u._Params.z, 0.05);
    float speed = u._Params.w;
    int mode = int(u._Params2.w + 0.5);

    vec2 world = vWorld.xz;
    vec2 uv = world * u._Params3.xy + u._Params3.zw;
    vec4 maskCur = texture(_ColdMask, uv);

    float cold;
    if (mode == 0)
    {
        // Room temperature mask: descending cold ramp over R, indoor gate in A.
        float ramp = 1.0 - smoothstep(u._Params2.y, u._Params2.x, maskCur.r);
        cold = ramp * maskCur.a;
    }
    else
    {
        // AO mist density field: RG = density * open-cell mask, cross-faded
        // between the current and previous baked windows (same contract as the
        // gas field's _MistTexCur/_MistTexPrev).
        vec2 uvPrev = world * u._Params4.xy + u._Params4.zw;
        vec2 prevValid = step(vec2(0.0), uvPrev) * step(uvPrev, vec2(1.0));
        vec2 prev = texture(_ColdMaskPrev, uvPrev).rg * prevValid;
        vec2 cur = maskCur.rg;
        vec2 m = mix(prev, cur, clamp(u._Params5.x, 0.0, 1.0));
        cold = m.x * m.y;
    }

    if (cold <= 0.002)
    {
        discard;
    }

    float h = clamp(vLayerH, 0.0, 1.0);
    float topHeight = max(u._ColdVolume.x, 0.05);
    float y = h * topHeight; // true height in cells

    float coverage = clamp(u._Params2.z, 0.0, 1.0);
    float evolve = t * speed * u._ColdLookB.z;

    // Haze size slider: larger = broader banks, so frequency divides by it.
    float freq = u._ColdLookB.x / scale;
    vec2 drift = vec2(u._Params5.y, u._Params5.z);
    if (mode == 1)
    {
        // Density mode follows the gas field's accumulated ambient drift.
        drift = -(drift + u._Params6.xy * u._Params6.z);
    }

    // True-space noise coordinates: (world x, true height, world z). The
    // vertical axis is boosted so the 0.35-cell slab still holds a few
    // vertical noise periods (crests vs troughs at different heights).
    vec3 p = vec3(world.x * freq + drift.x, y * freq * u._ColdLookB.y + 3.7, world.y * freq + drift.y);

    // Slow in-place churn: a 3D warp field and the detail coordinates evolve
    // with time; nothing translates the haze across the map.
    vec3 wc = vec3(p.x * 0.6 + p.z * 0.25, p.y * 0.9 + 2.3, p.z * 0.6 - p.x * 0.25) * 0.55
        + vec3(t * 0.019, -evolve * 0.09, t * -0.014);
    float wx = vnoise3(wc + vec3(3.1, 7.7, -2.4));
    float wz = vnoise3(wc * 1.06 + vec3(-8.2, 1.9, 5.6));
    vec3 warp = vec3(wx - 0.5, (wx + wz - 1.0) * 0.55, wz - 0.5);
    vec3 q = p + warp * u._ColdLookB.w;
    q.y -= evolve * 0.20; // gentle upward roll inside the slab

    float f = fbm2_3(q);
    // Widen the two-octave distribution so the 0.0..1.0 coverage band keeps
    // the same meaning (and visual spread) as the old vapour field.
    float n = clamp((f - 0.5) * 1.55 + 0.5, 0.0, 1.0);

    // Coverage band: same slider semantics as the 2D room mist (0 clear, 1
    // full). Density mode already carries its own coverage in the AO mask, so
    // there the noise only billows the body instead of gating whole patches.
    float shape;
    if (mode == 0)
    {
        float lo = mix(0.78, 0.05, coverage);
        float hi = mix(1.02, 0.55, coverage);
        shape = smoothstep(lo, hi, n);
    }
    else
    {
        shape = mix(0.35, 1.0, smoothstep(0.18, 0.78, n));
    }

    // Ground-hugging profile: exponential falloff from the floor, plus a
    // billowing top that the same 3D noise tears into wisps. Thin columns
    // (cold just below the threshold, or low mist density) reach less high.
    float dense = smoothstep(0.0, 0.65, cold);
    float reach = mix(u._ColdLookA.w, 1.0, dense);
    float hn = h / max(reach, 0.05);
    float fall = exp(-hn * u._ColdLookA.z);
    // Descending edge: written as 1 - smoothstep(lo, hi, x). smoothstep with
    // edge0 > edge1 is undefined in GLSL even though most drivers return the
    // mirrored ramp.
    float topCut = 1.0 - smoothstep(0.38, 1.12, hn + (0.5 - n) * u._ColdLookC.x);
    float body = shape * fall * topCut;
    body *= 0.62 + 0.55 * n; // denser billows inside the envelope
    body *= 0.72 + 0.28 * smoothstep(0.0, 0.14, h); // soft floor contact

    float local = cold * body * u._ColdLookA.x;
    float tau = local * u._ColdLookA.y * u._ColdVolume.y; // optical depth of this slice
    float alpha = (1.0 - exp(-tau)) * opacity;
    alpha = clamp(alpha, 0.0, 0.97);
    if (alpha < 0.0012)
    {
        discard;
    }

    // Pale cool identity: wispy edges near white, denser banks settle toward
    // the cooler grey-blue; crests catch a little more light than low cores.
    float thick = clamp(body * 1.25 + dense * 0.22, 0.0, 1.0);
    vec3 rgb = mix(u._ColdThin.rgb, u._ColdThick.rgb, thick);
    rgb *= 0.90 + 0.14 * n * (0.35 + 0.65 * h);

    outColor = vec4(rgb, alpha);
}