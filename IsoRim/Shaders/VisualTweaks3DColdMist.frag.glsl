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

// FAST cold mist noise: cheap 2D value noise (4 hashes per call) instead of
// four analytic 3D vnoise3 calls (32 hashes). Two low-contrast fields are
// blended by a slow height phase so the shallow slab still billows softly and
// rotating the camera does not sweep hard noise edges across the slices.
float hash21(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float vnoise2(vec2 x)
{
    vec2 i = floor(x);
    vec2 f = fract(x);
    vec2 w = f * f * (3.0 - 2.0 * f);
    float n00 = hash21(i);
    float n10 = hash21(i + vec2(1.0, 0.0));
    float n01 = hash21(i + vec2(0.0, 1.0));
    float n11 = hash21(i + vec2(1.0, 1.0));
    return mix(mix(n00, n10, w.x), mix(n01, n11, w.x), w.y);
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

    // Fast 2D billow field: two value-noise taps sheared gently with the thin
    // slab height and cross-blended by a slow height phase. No 3D hash chain.
    vec2 q = vec2(world.x * freq + drift.x, world.y * freq + drift.y);
    vec2 anim = vec2(t * 0.024, -t * 0.018);
    float yShear = y * freq;
    float a = vnoise2(q + anim + vec2(yShear * 1.6, -yShear * 1.2));
    float b = vnoise2(q * 1.37 + vec2(13.7, 7.1) - anim * 0.6 + vec2(-yShear * 1.4, yShear * 2.0));
    float phase = 0.5 + 0.5 * sin(y * freq * 5.0 + evolve * 0.5);
    float f = mix(a, b, phase);
    // Low contrast: soft banks, no hard carved noise edges to alias.
    float n = clamp(0.5 + (f - 0.5) * 1.02, 0.0, 1.0);

    // Coverage band: same slider semantics as the 2D room mist (0 clear, 1
    // full). Density mode already carries its own coverage in the AO mask, so
    // there the noise only billows the body instead of gating whole patches.
    float shape;
    if (mode == 0)
    {
        float lo = mix(0.62, 0.04, coverage);
        float hi = mix(0.92, 0.48, coverage);
        shape = smoothstep(lo, hi, n);
    }
    else
    {
        shape = mix(0.45, 1.0, smoothstep(0.12, 0.88, n));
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
    float topCut = 1.0 - smoothstep(0.30, 1.30, hn + (0.5 - n) * u._ColdLookC.x * 0.65);
    float body = shape * fall * topCut;
    // Room cold mist (mode 0) is the visible cold-room signal, so keep its
    // optical depth readable even after the low-contrast denoise; AO mist
    // (mode 1) already carries its density in the mask and stays gentle.
    float bodyGain = (mode == 0) ? 2.10 : 1.45;
    body *= bodyGain + 0.34 * n; // soft denser billows inside the envelope
    body *= 0.78 + 0.22 * smoothstep(0.0, 0.16, h); // soft floor contact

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