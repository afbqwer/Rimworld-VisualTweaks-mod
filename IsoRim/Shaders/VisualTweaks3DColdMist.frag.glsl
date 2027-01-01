#version 450

// M4 ground-hugging 3D cold mist volume (room cold mist + AO water mist channel)
// — ground-parallel slice path, noise ported from the 2D cold mist shader.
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
// Noise: the 2D VisualTweaksColdMist vapour pipeline, evaluated against the
// baked gradient-noise atlas (ColdMistNoise, 256^2, 16 lattice cells per tile):
// one bilinear tap per gradient-noise call, six calls per fragment (warp,
// three rotated octaves, detail, life). The atlas carries the whole gradient
// noise, so the 2D look (anisotropic diagonal grain, curled domain warp,
// counter-sliding in-place octaves, ragged detail threshold, orbiting life
// field) costs taps instead of 24 hashes per fragment. All slices of a column
// read the same xz silhouette (no R/G morph); height only shears it slightly
// and drives the envelope, so the layer reads as ground fog rather than as
// billowing clouds.
//
// Envelope: exponential ground falloff + a noise-torn top that reaches zero
// just above hn ~ 1.08 (the top of the box never shows a rectangular hard
// face), the 2D occupancy band (coverage slider) so a cold room breaks into
// banks and holes instead of one uniform veil, and a 1.25-cell alpha feather
// at the slab content-box edge (no straight seam at the bbox).
//
// Blend: Alpha (SrcAlpha, OneMinusSrcAlpha), depthTest true, depthWrite false,
// queue 2991 (shared with the gas volume, the mod's 2D gas / wind band; before
// IsoRim's Blend at 3050 and lighting overlay at 3099/3100 so night / indoor
// shading still darkens the mist).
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
//   8  _ColdLookB  noise freq, vertical shear per height, evolve speed, warp amount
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
    vec4 _ColdLookA;  // @default = vec4(1.0, 6.0, 1.25, 0.55)
    vec4 _ColdLookB;  // @default = vec4(0.78, 0.35, 0.55, 1.9)
    vec4 _ColdLookC;  // @default = vec4(0.50, 1.25, 0.0, 0.0)
    vec4 _ColdThin;   // @default = vec4(0.84, 0.89, 0.97, 1.0)
    vec4 _ColdThick;  // @default = vec4(0.68, 0.77, 0.90, 1.0)
    vec4 _ColdBox;    // @default = vec4(0.0, 1.0, 0.0, 1.0)
} u;

layout(set = 2, binding = 1) uniform sampler2D _ColdMask;     // @default = black
layout(set = 2, binding = 2) uniform sampler2D _ColdMaskPrev; // @default = black
layout(set = 2, binding = 3) uniform sampler2D _NoiseTex;     // @default = black

// ColdMistNoise.Span: lattice cells across the atlas tile. Any shader-space
// point p (in noise cells) maps to atlas uv = p * INV_SPAN.
const float INV_SPAN = 1.0 / 16.0;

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

    // ---- 2D vapour noise, in place -----------------------------------------
    //
    // Ported from Shaders/VisualTweaksColdMist.frag.glsl. There is no global
    // drift anywhere: one field translating over time reads as a cloud bank
    // being blown past; instead every term moves by a tiny amount in its own
    // direction so the vapour churns where it sits.
    float t = u._Params.x * speed * u._ColdLookB.z;
    float freq = u._ColdLookB.x / scale;

    // Slight diagonal grain, stretched 1.6:1 (25 degrees): isotropic noise
    // reads as cotton wool, a stretched field reads as a breath of cold air.
    const mat2 grain = mat2(0.906, 0.423, -0.423, 0.906);
    // Fixed phase offset of the vapour domain (arbitrary seed choice like the
    // atlas seeds; puts the lab's canonical 4x4 test room in a typical patch
    // of the field rather than a near-empty trough).
    vec2 cell = grain * (world + vec2(6.3, 7.7));
    vec2 p = cell * vec2(freq, freq * 0.62);

    // Same silhouette on every slice; a small shear per slice height makes the
    // top lean instead of extruding a flat cutout straight up.
    float shear = h * u._ColdLookB.y;
    p += vec2(shear, -shear * 0.7);

    // Domain warp: edges curl instead of following the lattice, and the warp
    // field itself keeps moving so the curls change shape rather than travel.
    float warp = texture(_NoiseTex,
        (p * 0.45 + vec2(7.1, -3.3) + vec2(t * 0.017, t * -0.011)) * INV_SPAN).a - 0.5;
    p += vec2(warp * u._ColdLookB.w, warp * -u._ColdLookB.w * 0.6842);

    // Three octaves, each rotated and each carrying its own slowly revolving
    // offset, so the octaves churn against each other.
    const mat2 rotate = mat2(0.80, 0.60, -0.60, 0.80);
    float n0 = texture(_NoiseTex, (p + vec2(t * 0.032, t * -0.020)) * INV_SPAN).r;
    vec2 pr = rotate * p * 2.03;
    float n1 = texture(_NoiseTex, (pr + vec2(t * -0.050, t * 0.038)) * INV_SPAN).r;
    pr = rotate * pr * 2.03;
    float n2 = texture(_NoiseTex, (pr + vec2(t * 0.075, t * 0.060)) * INV_SPAN).r;
    float cloud = (0.5 * n0 + 0.25 * n1 + 0.125 * n2) * (1.0 / 0.875);

    // Fine detail added to the threshold rather than to the alpha: that is what
    // gives the silhouette its ragged vapour edge. Skewed by the warp so it
    // breaks up instead of forming concentric rings.
    float detail = texture(_NoiseTex,
        (p * 3.0 + vec2(warp * 2.7, warp * -2.1) + vec2(t * 0.030, t * -0.045)) * INV_SPAN).r - 0.5;
    cloud += detail * 0.22;

    // Broad life field on a circular orbit: banks thicken and dissolve where
    // they sit instead of sliding by (the term that carries the floating read).
    vec2 orbit = vec2(cos(t * 0.70), sin(t * 0.70)) * 0.25;
    float life = texture(_NoiseTex, (p * 0.22 + orbit) * INV_SPAN).r - 0.5;
    cloud += life * 0.46;

    // Threshold the RAW field with the 2D shader's own band: the gradient-noise
    // sum has mean ~0.50 and sigma ~0.15, so coverage = 0.5 selects the same
    // sparse banks + clear gaps as the 2D version. Do not renormalise per room:
    // that forced every room (even one sitting in a low patch) to full veil.
    float cloudBand = cloud;
    // Normalised copy only for the 0..1 envelope / shading helper.
    float nc = clamp((cloud - 0.5) * 1.9 + 0.5, 0.0, 1.0);

    // ---- occupancy band + height envelope -----------------------------------
    float dense = smoothstep(0.0, 0.65, cold);
    float reach = mix(u._ColdLookA.w, 1.0, dense);
    float hn = h / max(reach, 0.05);
    float fall = exp(-hn * u._ColdLookA.z);
    float topCut = 1.0 - smoothstep(0.55, 1.08, hn + (0.5 - nc) * u._ColdLookC.x * 0.60);

    float shape;
    if (mode == 0)
    {
        // 2D occupancy band: the slider slides the band across almost the whole
        // cloud distribution, so density varies continuously instead of
        // snapping between clear and solid.
        float lo = mix(0.78, 0.05, coverage);
        float hi = mix(1.02, 0.55, coverage);
        shape = smoothstep(lo, hi, cloudBand);
        // Faint floor so a cold room is never completely bare. Much lower than
        // the 2D 0.04: eight stacked slices multiply it by ~8, and a 0.04 floor
        // there washed the whole room into a flat veil.
        shape = max(shape, 0.012);
    }
    else
    {
        // AO density already carries its own coverage: the noise billows the body.
        shape = mix(0.55, 1.0, smoothstep(0.15, 0.85, nc));
    }

    float body = shape * fall * topCut;
    float bodyGain = (mode == 0) ? 2.60 : 1.45;
    body *= bodyGain + 0.34 * nc;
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
    rgb *= 0.90 + 0.14 * nc * (0.35 + 0.65 * h);

    outColor = vec4(rgb, alpha);
}
