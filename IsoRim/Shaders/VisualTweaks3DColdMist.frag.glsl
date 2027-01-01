#version 450

// M4 ground-hugging 3D cold mist volume (room cold mist + AO water mist channel)
// — fast ground-parallel slice path (same tap budget as the 3D gas).
//
// Geometry: ColdMist3DModels.SliceCount (8) GROUND-PARALLEL slices from the
// floor up to ColdMist3DLooks.TopCells (0.55 true cells, ABSOLUTE — not scaled
// by the wall height). The box is thin vertically and wide in x/z, so vertical
// is the axis worth sampling: every ray that enters the top face crosses all 8
// planes and integrates the slab depth. Each slice is depth-tested on its own
// so walls, pawns and roofs clip the haze at its real height.
//
// Mask: mode 0 = room temperature (R normalised temp, A indoor), full-map
// texture; mode 1 = AO density field (R density, G open), window texture with
// current/previous cross-fade.
//
// Noise: ONE bilinear tap of the shared 128^2 gas noise atlas (_NoiseTex):
// R/G billow pair morphed by a height phase, A as a low-frequency phase
// offset. No per-fragment hash noise.
//
// Envelope: exponential ground falloff + a noise-torn top that reaches zero
// just above hn ~ 1.08 (the top of the box never shows a rectangular hard
// face), a noise occupancy threshold (mode 0, coverage slider) so a cold room
// breaks into banks and holes instead of one uniform veil, and a 1.25-cell
// alpha feather at the slab content-box edge (no straight seam at the bbox).
//
// Blend: Alpha (SrcAlpha, OneMinusSrcAlpha), depthTest true, depthWrite false,
// queue 3005 (after the gas volume at 3000, before IsoRim's lighting overlay at
// 3099/3100 so night / indoor shading still darkens the mist).
//
// Material block (13 vec4, kept row-identical to ColdMistPresenter3D,
// GasPresenter3D's mist pass and Tools/IsoRimLab/LabRenderer.cs):
//   0  _Params     shader clock, opacity, haze size (scale), churn speed
//   1  _Params2    startNorm, fullNorm, coverage, mode (0 room / 1 density)
//   2  _Params3    world -> uv mapping, current mask
//   3  _Params4    world -> uv mapping, previous mask (density mode)
//   4  _Params5    cross-fade, drift x, drift z, unused
//   5  _Params6    drift velocity x, z, seconds since publish, unused
//   6  _ColdVolume ceiling true cells, slice thickness (top/slices), unused, unused
//   7  _ColdLookA  densityGain, extinction, fall exponent, thin reach
//   8  _ColdLookB  noise freq, vertical freq, evolve speed, unused
//   9  _ColdLookC  top carve, edge fade cells, unused, unused
//  10  _ColdThin   thin wisp colour rgb, 1
//  11  _ColdThick  denser core colour rgb, 1
//  12  _ColdBox    minX, maxX, minZ, maxZ of the slab footprint (true x/z)

layout(location = 0) in vec3 vWorld; // true-space (x, height cells, z)
layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _Params;     // @default = vec4(0.0, 0.3, 1.0, 2.0)
    vec4 _Params2;    // @default = vec4(0.52, 0.0, 0.5, 0.0)
    vec4 _Params3;    // @default = vec4(0.0625, 0.0625, 0.0, 0.0)
    vec4 _Params4;    // @default = vec4(0.0625, 0.0625, 0.0, 0.0)
    vec4 _Params5;    // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _Params6;    // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _ColdVolume; // @default = vec4(0.55, 0.06875, 0.0, 0.0)
    vec4 _ColdLookA;  // @default = vec4(1.0, 7.5, 1.25, 0.55)
    vec4 _ColdLookB;  // @default = vec4(0.78, 3.2, 0.55, 1.15)
    vec4 _ColdLookC;  // @default = vec4(0.50, 1.25, 0.0, 0.0)
    vec4 _ColdThin;   // @default = vec4(0.84, 0.89, 0.97, 1.0)
    vec4 _ColdThick;  // @default = vec4(0.68, 0.77, 0.90, 1.0)
    vec4 _ColdBox;    // @default = vec4(0.0, 1.0, 0.0, 1.0)
} u;

layout(set = 2, binding = 1) uniform sampler2D _ColdMask;     // @default = black
layout(set = 2, binding = 2) uniform sampler2D _ColdMaskPrev; // @default = black
layout(set = 2, binding = 3) uniform sampler2D _NoiseTex;     // @default = black

const float NOISE_SPAN = 16.0;

void main()
{
    // Slab box clip.
    if (vWorld.x < u._ColdBox.x || vWorld.x > u._ColdBox.y
        || vWorld.z < u._ColdBox.z || vWorld.z > u._ColdBox.w)
    {
        discard;
    }

    float h = clamp(vWorld.y, 0.0, 1.0); // height01 of this slice
    float topHeight = max(u._ColdVolume.x, 0.05);

    float opacity = u._Params.y;
    float scale = max(u._Params.z, 0.05);
    float speed = u._Params.w;
    int mode = int(u._Params2.w + 0.5);
    float coverage = clamp(u._Params2.z, 0.0, 1.0);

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
        // between the current and previous baked windows.
        vec2 uvPrev = world * u._Params4.xy + u._Params4.zw;
        vec2 prevValid = step(vec2(0.0), uvPrev) * step(uvPrev, vec2(1.0));
        vec2 prev = texture(_ColdMaskPrev, uvPrev).rg * prevValid;
        vec2 cur = maskCur.rg;
        vec2 m = mix(prev, cur, clamp(u._Params5.x, 0.0, 1.0));
        cold = m.x * m.y;
    }

    // Content-box edge feather: alpha fades to zero over EdgeFadeCells so the
    // slab footprint border never reads as a straight cut.
    float edgeW = max(u._ColdLookC.y, 0.01);
    float edgeD = min(min(vWorld.x - u._ColdBox.x, u._ColdBox.y - vWorld.x),
                      min(vWorld.z - u._ColdBox.z, u._ColdBox.w - vWorld.z));
    float edge = clamp(edgeD / edgeW, 0.0, 1.0);
    cold *= edge * edge * (3.0 - 2.0 * edge);
    if (cold <= 0.002)
    {
        discard;
    }

    float t = u._Params.x;
    float evolve = t * speed * u._ColdLookB.z;
    float freq = u._ColdLookB.x / scale;
    vec2 drift = vec2(0.0);
    if (mode == 1)
    {
        // Density mode follows the gas field's accumulated ambient drift.
        drift = -(vec2(u._Params5.y, u._Params5.z) + u._Params6.xy * u._Params6.z);
    }

    // Shared gas noise atlas: ONE bilinear tap, R/G billow pair morphed by a
    // height phase, A as a low-frequency phase offset.
    float yTrue = h * topHeight;
    vec2 nUv = (world * freq + drift) * (1.0 / NOISE_SPAN);
    nUv += vec2(evolve * 0.0078, -evolve * 0.0112);
    vec4 nTex = texture(_NoiseTex, nUv);
    float yN = yTrue * freq * u._ColdLookB.y;
    float heightPhase = 0.5 + 0.5 * sin(yN * 1.35 + (nTex.a - 0.5) * 1.2 + evolve * 0.35);
    float nRaw = mix(nTex.r, nTex.g, heightPhase);
    float n = smoothstep(0.20, 0.80, nRaw);

    // Height envelope: gentle exponential falloff from the floor + a billowing
    // top that reaches zero just above hn ~ 1.08 (no flat rectangular top face).
    float dense = smoothstep(0.0, 0.65, cold);
    float reach = mix(u._ColdLookA.w, 1.0, dense);
    float hn = h / max(reach, 0.05);
    float fall = exp(-hn * u._ColdLookA.z);
    float topCut = 1.0 - smoothstep(0.55, 1.08, hn + (0.5 - n) * u._ColdLookC.x * 0.60);

    float shape;
    if (mode == 0)
    {
        // Noise occupancy band (same slider semantics as the 2D mist: 0 leaves
        // only the densest wisps, 1 fills the room) -> banks and holes.
        float lo = mix(0.62, 0.30, coverage);
        float hi = mix(0.88, 0.56, coverage);
        shape = smoothstep(lo, hi, n);
    }
    else
    {
        // AO density already carries its own coverage: the noise billows the body.
        shape = mix(0.55, 1.0, smoothstep(0.15, 0.85, n));
    }

    float body = shape * fall * topCut;
    float bodyGain = (mode == 0) ? 2.10 : 1.45;
    body *= bodyGain + 0.34 * n;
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
