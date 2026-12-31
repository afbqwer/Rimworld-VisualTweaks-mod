#version 450

// IsoRim 3D presenter fragment stage for the shield hit ripple (受击涟漪).
//
// A real 3D surface wave on the shield shell, NOT the 2D ground ripple:
//   * The 2D ripple (VisualTweaksExplosionRipple) is a flat quad on the ground
//     clipped at the dome silhouette. In the 3D view the shield is a real
//     hemisphere / ellipsoid, so "the surface rings when struck" has to be
//     evaluated ON that surface: the crest is a GEODESIC ring around the hit
//     direction (angular distance on the unit shell), growing from the hit
//     point with the same decelerating curve as the 2D front. The rest of the
//     shell is untouched (discarded), so the ripple never climbs off the shell
//     and never floats on the floor.
//   * Refraction is a scene-grab lens driven by the shell's true surface normal:
//     the sample is pulled along the screen projection of N by the ring's
//     compression profile, with a small per-channel dispersion so the crest
//     shows a thin chromatic edge. The grab is taken at 3151 — AFTER the shield
//     shell's additive pass — so the ripple visibly bends the shell's own rim
//     glow and hex lattice, exactly like the 2D version bent the dome's ring.
//   * The wake (inside the crest) is a rarefaction: a short counter-lens that
//     relaxes back to the untouched surface, so the band reads as a travelling
//     elastic disturbance rather than a static stripe.
//   * A compact crest glow tinted by the shell keeps the ring readable at night
//     and over dark ground; it is scaled by the ripple strength (damage).
//   * Facing uses the shell's own rule (camera inside a large dome flips to the
//     inner wall), so first-person inside a gravship dome still sees the wave.
//
// Blend: Alpha. The colour is (refracted grab sample * brightness lift + crest
// glow); alpha is the band coverage (max(crest, wake)), so outside the band the
// frame is left exactly as the earlier passes wrote it, and inside it the
// grabbed (pre-ripple) frame is re-emitted, never double-added.
//
// Queue contract (IsoRim/Defs/VisualTweaks3DShaders.xml):
//   material renderQueue 3152, sceneGrab "VisualTweaksShock" recorded at 3151
//   (shared with VisualTweaks3DShockwave: one full-frame copy serves both, no
//   second grab on shield hits). Depth tested, no depth write, no culling.
//
// Material block (16 vec4, layout shared with VisualTweaks3DShieldRipple.vert.glsl):
//   0  _RipA     centre x, centre z, centre height (true), shell radius (true cells)
//   1  _RipB     aspectY, kind (0 dome / 1 bubble), hit dir x, hit dir y (unit local)
//   2  _RipC     hit dir z, progress t (0..1), strength (intensity x fade?), seed
//   3  _RipD     maxAngle (rad), bandWidth (sigma fraction), warpAmp (fraction), tailLength (fraction)
//   4  _RipE     tint rgb, 1
//   5  _RipView  camera forward xyz (into scene), perspective flag
//   6  _RipEye   camera eye xyz (true), valid flag
//   7  _RipCamRight camera right xyz (true), projected shell radius (px)
//   8  _RipCamUp  camera up xyz (true), 0
//   9  _RipLens  refractGain, dispersion, liftGain, glintGain
//  10  _RipHot   hot (white-hot tint) rgb, ridgePow
//  11  _RipShape wakeDim, collapseInnerStart, collapseOuterStart, fadeStart
//  12  _RipStart frontStartFraction (angle fraction at t = 0), 0, 0, 0
//  13..15 _RipUnusedA..C

layout(location = 0) in vec3 vLocal;
layout(location = 1) in vec2 vUv;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _RipA;
    vec4 _RipB;
    vec4 _RipC;
    vec4 _RipD;
    vec4 _RipE;
    vec4 _RipView;
    vec4 _RipEye;
    vec4 _RipCamRight;
    vec4 _RipCamUp;
    vec4 _RipLens;
    vec4 _RipHot;
    vec4 _RipShape;
    vec4 _RipStart;
    vec4 _RipUnusedA;
    vec4 _RipUnusedB;
    vec4 _RipUnusedC;
} u;

// The grab texture (and its name) is the explosion shockwave's grab point:
// VisualTweaks3DShockwave declares <sceneGrab><name>VisualTweaksShock</name>
// <queue>3151</queue>, and Waylith copies the frame once for every shader that
// references the same grab.
layout(set = 2, binding = 1) uniform sampler2D _GrabVisualTweaksShock;

// gl_FragCoord y axis: OpenGL (lab) is bottom-up, Vulkan (game) is top-down.
#ifdef LAB_SHIM
const float kFbUpSign = 1.0;
#else
const float kFbUpSign = -1.0;
#endif

// ---------------------------------------------------------------------------
// noise (seamless on the sphere: evaluated on the 3D shell-local direction)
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

float fbm2(vec3 p)
{
    return vnoise3(p) * 0.62 + vnoise3(p * 2.07 + vec3(13.1, 7.3, 3.9)) * 0.38;
}

void main()
{
    float radius = max(u._RipA.w, 0.01);
    float aspectY = max(u._RipB.x, 0.25);
    float centerY = u._RipA.z;
    float t = clamp(u._RipC.y, 0.0, 1.0);
    float strength = u._RipC.z;
    float seed = u._RipC.w;

    vec3 hitDir = normalize(vec3(u._RipB.z, u._RipB.w, u._RipC.x));

    vec3 center = vec3(u._RipA.x, centerY, u._RipA.y); // true: x, height, z
    vec3 local = normalize(vLocal);

    vec3 P = center + vec3(local.x * radius, local.y * radius * aspectY, local.z * radius);
    vec3 N = normalize(vec3(local.x, local.y / aspectY, local.z));

    vec3 camFwd = normalize(u._RipView.xyz);
    bool persp = u._RipView.w > 0.5 && u._RipEye.w > 0.5;
    vec3 V = persp ? normalize(u._RipEye.xyz - P) : -camFwd;

    float facing = dot(N, V);

    // Same camera-inside rule as the shield shell shader: inside a large dome
    // the inner wall is the visible face, so the facing test flips.
    float camInside = 0.0;
    if (persp)
    {
        vec3 ce = u._RipEye.xyz - center;
        float cl = length(vec3(ce.x / radius, ce.y / (radius * aspectY), ce.z / radius));
        camInside = step(cl, 0.95);
    }
    float side = mix(facing, -facing, camInside);
    if (side <= 0.0)
    {
        discard; // back side of the shell, or just outside the silhouette
    }
    float ndv = clamp(side, 0.0, 1.0);
    float ndvW = max(fwidth(ndv), 1e-4);
    float aa = smoothstep(0.0, ndvW * 1.6, ndv);
    if (aa <= 0.0)
    {
        discard;
    }

    // ---- geodesic ring around the hit direction --------------------------------
    // atan(length(cross), dot) instead of acos(dot): accurate for the small
    // angles a ripple covers (a few degrees on a dome).
    vec3 cr = cross(local, hitDir);
    float ang = atan(length(cr), dot(local, hitDir));

    float maxAngle = max(u._RipD.x, 0.01);
    float bandW = max(u._RipD.y, 0.02);
    float warpAmp = u._RipD.z;
    float tailLen = max(u._RipD.w, 0.01);

    float frontStart = clamp(u._RipStart.x, 0.0, 0.5);
    float wakeDim = u._RipShape.x;
    float collapseInStart = u._RipShape.y;
    float collapseOutStart = u._RipShape.z;
    float fadeStart = clamp(u._RipShape.w, 0.05, 0.999);

    // Decelerating front, identical curve to the 2D ripple (fast, then coasting).
    float eased = 1.0 - (1.0 - t) * (1.0 - t);
    float front = maxAngle * (frontStart + (1.0 - frontStart) * eased);

    // Organic wobble of the front: 3D noise on the shell-local direction has no
    // seam or pole, and it does not scroll over time (a ripple is a single snap,
    // not a running wave).
    vec3 q = local * vec3(4.7, 5.1, 4.7) + vec3(seed * 17.3, seed * 9.1, seed * 5.7);
    float wobble = (fbm2(q) - 0.5) * 2.0 * warpAmp * maxAngle;
    float d = ang - (front + wobble);

    // Band collapse from the 2D ripple: the trailing side tightens first, then
    // the leading edge, so the ring sharpens into a snap as it fades.
    float collapseIn = smoothstep(collapseInStart, 1.0, t);
    float collapseOut = smoothstep(collapseOutStart, 1.0, t);
    float baseSigma = max(bandW * maxAngle, 1e-4);
    float sigma = d < 0.0
        ? baseSigma * mix(1.0, 0.12, collapseIn)
        : baseSigma * mix(1.0, 0.35, collapseOut);
    float x = d / max(sigma, 1e-4);
    float crest = exp(-x * x);

    // Rarefaction wake: a short relaxation behind the crest (inside the ring).
    float tail = max(tailLen * maxAngle, 1e-4);
    float wake = d < 0.0 ? exp(d / tail) : 0.0;

    float env = 1.0 - smoothstep(fadeStart, 1.0, t);
    float cover = max(crest, wake * 0.55) * env * aa;
    if (cover <= 0.004)
    {
        discard; // outside the ring: leave the frame as earlier passes wrote it
    }

    // Signed band profile used by the lens: crest compresses (positive), the
    // wake relaxes (negative while the collapse has not eaten it).
    float signedS = (crest - wake * wakeDim * (1.0 - collapseIn)) * env * aa;

    // ---- scene-grab refraction lens (true 3D normal -> screen displacement) -----
    float radiusPx = u._RipCamRight.w;
    vec2 nv2 = vec2(dot(N, u._RipCamRight.xyz), dot(N, u._RipCamUp.xyz));
    float tang = length(nv2);
    vec2 dirV = tang > 1e-4 ? nv2 / tang : vec2(0.0);

    float refractGain = u._RipLens.x;
    float disp = clamp(u._RipLens.y, 0.0, 0.6);
    float liftGain = u._RipLens.z;
    float glintGain = u._RipLens.w;

    vec2 grabSize = vec2(textureSize(_GrabVisualTweaksShock, 0));
    vec2 baseUv = gl_FragCoord.xy / max(grabSize, vec2(1.0));
    vec2 fbDir = vec2(dirV.x, dirV.y * kFbUpSign)
        * (radiusPx / max(grabSize, vec2(1.0)));
    vec2 dC = fbDir * (signedS * refractGain);

    vec3 refr;
    refr.r = texture(_GrabVisualTweaksShock, baseUv - dC * (1.0 - disp)).r;
    refr.g = texture(_GrabVisualTweaksShock, baseUv - dC).g;
    refr.b = texture(_GrabVisualTweaksShock, baseUv - dC * (1.0 + disp)).b;

    // ---- brightness lift + tinted crest glow ------------------------------------
    vec3 tint = clamp(u._RipE.rgb, 0.0, 1.0);
    vec3 hot = clamp(u._RipHot.rgb, 0.0, 1.0);
    float ridgePow = max(u._RipHot.w, 0.5);

    float vis = clamp(crest, 0.0, 1.0) * env;
    float ridge = pow(clamp(crest, 0.0, 1.0), ridgePow);

    float lift = 1.0 + liftGain * vis;
    vec3 glow = (hot * (ridge + 0.22 * vis) + tint * (0.30 * vis)) * (glintGain * strength * aa);

    vec3 col = refr * lift + glow;
    outColor = vec4(clamp(col, 0.0, 1.0), clamp(cover, 0.0, 1.0));
}
