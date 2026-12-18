#version 450

// Residual heat marks left on the ground along the Beam Graser's swept path.
// Ported from Tools/GraserBeamPreview.html's heatMark(): each mark cools from a
// white-yellow core to orange embers to a deep red smoulder and fades out. The
// warm palette is fixed (independent of the beam colour): this is heat in the
// ground, not beam light. Fully procedural — 2D value noise gives an irregular
// outline, a mottled ember texture and patches that keep burning longer than
// their neighbours while the mark cools.
//
// Per-instance: vHeatA = age (seconds), seed, size scale, unused.
// Material: _HeatK = base mark radius (cells), cool time (s), gain, unused.
//
// Output is additive (own ShaderDef, same late queue 3179 as the beams, drawn
// at a ground altitude below pawns and buildings).

#ifdef INSTANCED
#include "InstanceTransforms.glsl"

layout(std430, set = 2, binding = 3) readonly buffer _HeatParams
{
    vec4 heatParams[];
};
#endif

layout(location = 0) in vec2 vUv;
layout(location = 1) in vec4 vHeatA;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _HeatA; // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _HeatK; // @default = vec4(0.24, 1.4, 0.55, 0.0)
} u;

float hash21(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

// 2D value noise for the granular ember texture of a heat mark.
float vnoise2(vec2 x)
{
    vec2 i = floor(x);
    vec2 f = fract(x);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
               mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x), u.y);
}

// One residual heat mark deposited where the sweep head passed.
vec3 heatMark(vec2 rel, float age, float seed, float sizeScale)
{
    float cool = max(u._HeatK.y, 0.05);
    float t = age / cool;
    if (t >= 1.0)
        return vec3(0.0);
    float size = max(u._HeatK.x, 0.02) * max(sizeScale, 0.01);
    float r = length(rel) / size;
    // The visible mark ends at r <= 1.10 (the outline term is at most
    // 0.82 + 0.20 + 0.08); everything beyond is exactly zero. Reject before
    // any noise is evaluated so the outer part of the quad is nearly free.
    if (r > 1.2)
        return vec3(0.0);

    vec2 q = rel / size;
    // Granular 2D noise: irregular outline, mottled ember texture, and patches
    // that keep burning longer than their neighbours while the mark cools.
    float n1 = vnoise2(q * 2.4 + seed * 23.0);
    float n2 = vnoise2(q * 5.2 - seed * 17.0 + vec2(0.0, 3.1));
    float blotch = vnoise2(q * 1.9 + seed * 41.0 + vec2(0.0, 1.7));
    float localT = clamp(t + (0.5 - blotch) * 0.36, 0.0, 1.1);
    if (localT >= 1.0)
        return vec3(0.0);

    float ang = atan(q.y, q.x);
    float outline = 0.82 + 0.20 * sin(ang * 3.0 + seed * 40.0) + 0.16 * (n1 - 0.5);
    float body = 1.0 - smoothstep(outline * 0.30, outline, r);
    float grain = smoothstep(0.18, 0.80, n1 * 0.60 + n2 * 0.40 + (0.72 - r) * 0.42);
    float ember = body * (0.30 + 0.70 * grain);

    float decay = pow(max(1.0 - localT, 0.0), 1.35);
    vec3 cFresh = vec3(1.00, 0.86, 0.50);
    vec3 cOrange = vec3(1.00, 0.36, 0.07);
    vec3 cDeep = vec3(0.48, 0.07, 0.015);
    vec3 tint = mix(cFresh, cOrange, smoothstep(0.0, 0.22, localT));
    tint = mix(tint, cDeep, smoothstep(0.28, 0.95, localT));

    vec3 c = tint * ember * decay;
    // Fresh contact: a white-hot core only for the first instants.
    float core = exp(-(r * r) / 0.045) * exp(-t * 12.0);
    c += vec3(1.00, 0.90, 0.62) * core * 1.3;
    // A few isolated embers keep glowing after the patch has mostly cooled.
    float spot = smoothstep(0.66, 0.92, n2) * body;
    c += vec3(1.00, 0.48, 0.10) * spot * decay * decay * 0.9;
    return c * u._HeatK.z;
}

void main()
{
    float sizeScale = max(vHeatA.z, 0.01);
    float size = max(u._HeatK.x, 0.02) * sizeScale;
    // Matches QuadSizeFactor in GraserHeatRenderer: the quad side is 2.4 * size
    // (radius 1.2 * size), just past the visible mark radius ~1.10 * size.
    float quadSize = size * 2.4;
    vec2 rel = (vUv - 0.5) * quadSize;
    vec3 c = heatMark(rel, vHeatA.x, vHeatA.y, sizeScale);
    outColor = vec4(clamp(c, 0.0, 1.0), 1.0);
}
