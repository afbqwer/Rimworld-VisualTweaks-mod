#version 450

// IsoRim 3D volumetric heat haze (M5).
//
// Heat shimmer is not a surface: it is the bending of scene light passing
// through turbulent hot air standing over heated cells. A flat ground quad
// (the 2D effect) or horizontal gas slices cannot bend the upright world
// correctly. This pass therefore runs as a screen-space refraction AFTER the
// opaque 3D scene + additive layers and BEFORE fog:
//
//   * Every pixel casts its real view ray (perspective or orthographic) in
//     TRUE space, then samples 6 heights from the ground up to the plume
//     ceiling. At each height the baked heat mask (R temperature, G fire,
//     B orbital) is evaluated at the swayed column position, multiplied by a
//     rising 3D turbulence field and a per-channel vertical envelope, and
//     integrated into optical thickness.
//   * The visible surface depth (_IsoSceneDepth, reverse-Z) clips the
//     integration per sample: hot air behind a wall does not distort that
//     wall, while a wall behind the fire shimmers with its full height.
//   * The screen displacement is the camera-plane gradient of the 3D
//     turbulence at the optical centroid, scaled by the pixel scale at the
//     plume depth (perspective: focal/z, orthographic: px per cell). Same
//     world turbulence for every orbit angle, natural near-big/far-small,
//     no screen-space noise that swims when the camera turns.
//   * Output is an opaque replacement: mix(sceneGrab, refractedGrab, weight),
//     alpha = 1. The effect only bends light (no emission), so night, indoor
//     lighting and space stay correct.
//
// Queue contract: material renderQueue 3154, sceneGrab VisualTweaksHeat at
// 3153 (after shockwave 3152, before IsoRimFog 3175). Fog / roofs drawn later
// still cover the pass normally.
//
// Material block (16 vec4, layout shared with HeatHazePresenter3D):
//   0  _HeatA      shader time, intensity, scale, speed
//   1  _HeatB      startNorm, fullNorm, fireBoost, amplitudePx
//   2  _HeatC      orbitalStrength, orbitalAmplitude, wallHeight, squash
//   3  _HeatWindow 1/capW, 1/capH, -winMinX/capW, -winMinZ/capH
//   4  _HeatCamA   camera eye xyz (true), perspective flag
//   5  _HeatCamB   camera forward xyz, tanHalfFov
//   6  _HeatCamC   camera right xyz, aspect
//   7  _HeatCamD   camera up xyz, focalPixels (perspective)
//   8  _HeatOrtho  orthoSize, pixelsPerCell(ortho), firstPerson flag, fbUpSign
//   9  _HeatClip   near, far, depthMode (0 = GL standard [0..1], 1 = reverse-Z)
//  10  _HeatLookA  fireTopFrac, tempTopFrac, orbitalTopFrac, densityGain
//  11  _HeatLookB  verticalFall, noiseFreq, riseSpeed, displacementGain
//  12  _HeatLookC  sway, firstPersonAtten, eyeInsideAtten, unused
//  13  _HeatFloor  storey height (true cells), raw row shift, peek fade energy (<=0 = 1), unused
//  14..15 unused
//
// Stacked floors (IsoRim.Floors / IsoRimZ): the pass is drawn once per shown
// storey slice and _HeatFloor places that pass: the plume is integrated from
// y = storey height up to storey height + topMax (the vertical envelope is
// measured from the storey floor), the baked heat mask is read at raw row
// (P.z + shift) so upper-storey rows are sampled where they were baked, and
// the optical thickness is scaled by the peek fade energy. On the ground (or
// without floors) _HeatFloor is zero/absent and every term reduces to the
// original ground-only pass.

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _HeatA;
    vec4 _HeatB;
    vec4 _HeatC;
    vec4 _HeatWindow;
    vec4 _HeatCamA;
    vec4 _HeatCamB;
    vec4 _HeatCamC;
    vec4 _HeatCamD;
    vec4 _HeatOrtho;
    vec4 _HeatClip;
    vec4 _HeatLookA;
    vec4 _HeatLookB;
    vec4 _HeatLookC;
    vec4 _HeatFloor;
    vec4 _HeatUnusedB;
    vec4 _HeatUnusedC;
};

// IsoRim scene grab (queue 3153) and IsoRim's own reverse-Z scene depth.
layout(set = 2, binding = 1) uniform sampler2D _GrabVisualTweaksHeat;
layout(set = 2, binding = 2) uniform sampler2D _IsoSceneDepth;
// Baked RGBA heat mask (R temp, G fire, B orbital).
layout(set = 2, binding = 3) uniform sampler2D _HeatMask;

const int kSamples = 6;
const float kEps = 0.12;

float hash13(vec3 p3)
{
    p3 = fract(p3 * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float noise3(vec3 p)
{
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float a = mix(hash13(i + vec3(0.0, 0.0, 0.0)), hash13(i + vec3(1.0, 0.0, 0.0)), u.x);
    float b = mix(hash13(i + vec3(0.0, 1.0, 0.0)), hash13(i + vec3(1.0, 1.0, 0.0)), u.x);
    float c = mix(hash13(i + vec3(0.0, 0.0, 1.0)), hash13(i + vec3(1.0, 0.0, 1.0)), u.x);
    float d = mix(hash13(i + vec3(0.0, 1.0, 1.0)), hash13(i + vec3(1.0, 1.0, 1.0)), u.x);
    return mix(mix(a, b, u.y), mix(c, d, u.y), u.z);
}

// Rising, vertically stretched turbulence in true space. Pattern moves upward
// (sample y minus the rise offset), plus a slow lateral drift.
float turbAt(vec3 p, float time, float freq, float rise, float drift)
{
    vec3 q = vec3(p.x * freq + time * drift, p.y * freq * 0.68 - time * rise, p.z * freq + 0.31);
    return noise3(q + vec3(0.37, 0.11, 0.73));
}

float triWave(float x){ return abs(fract(x) - 0.5) * 4.0 - 1.0; }

float envelope(float y, float top, float fall)
{
    if (top <= 1e-4 || y >= top)
    {
        return 0.0;
    }
    float t = y / top;
    float body = exp(-fall * t);
    float cut = 1.0 - smoothstep(0.72, 1.0, t);
    return body * cut;
}

// Inverse of the scene depth copy to positive view-space distance along the
// camera forward axis. Returns a very large distance for "nothing drawn / sky".
float surfaceViewZ(float d)
{
    float near = _HeatClip.x;
    float far = _HeatClip.y;
    bool persp = _HeatCamA.w > 0.5;
    bool reverseZ = _HeatClip.z > 0.5;
    if (reverseZ)
    {
        // Vulkan reverse-Z: d = 1 near, 0 far / nothing drawn.
        if (d <= 1e-6) return 1e9;
        return persp ? (far * near) / (near + d * (far - near)) : (far - d * (far - near));
    }
    // OpenGL laboratory standard depth: d = 0 near, 1 far / nothing drawn.
    if (d >= 0.999999) return 1e9;
    return persp ? near / max(1.0 - d * (far - near) / far, 1e-5) : (near + d * (far - near));
}

void main()
{
    vec2 grabSize = vec2(textureSize(_GrabVisualTweaksHeat, 0));
    vec2 frag = gl_FragCoord.xy;
    float fbUp = _HeatOrtho.w;
    vec2 ndc = vec2(frag.x / grabSize.x * 2.0 - 1.0, (frag.y / grabSize.y * 2.0 - 1.0) * fbUp);

    bool persp = _HeatCamA.w > 0.5;
    vec3 eye = _HeatCamA.xyz;
    vec3 fwd = normalize(_HeatCamB.xyz);
    float tanHalf = max(_HeatCamB.w, 0.0);
    vec3 right = normalize(_HeatCamC.xyz);
    float aspect = _HeatCamC.w;
    vec3 up = normalize(_HeatCamD.xyz);
    float focalPx = _HeatCamD.w;
    float orthoSize = _HeatOrtho.x;
    float orthoPxPerCell = _HeatOrtho.y;
    bool firstPerson = _HeatOrtho.z > 0.5;

    vec3 rayDir;
    vec3 orthoOrigin = vec3(0.0);
    if (persp)
    {
        rayDir = normalize(fwd + right * (ndc.x * tanHalf * aspect) + up * (ndc.y * tanHalf));
    }
    else
    {
        orthoOrigin = eye + right * (ndc.x * orthoSize * aspect) + up * (ndc.y * orthoSize);
        rayDir = fwd;
    }

    float time = _HeatA.x;
    float intensity = _HeatA.y;
    float scale = max(_HeatA.z, 0.05);
    float speed = _HeatA.w;
    if (intensity <= 0.001)
    {
        discard;
    }

    float startN = _HeatB.x;
    float fullN = max(_HeatB.y, startN + 0.001);
    float fireBoost = _HeatB.z;
    float amplitudePx = _HeatB.w;
    float orbStrength = _HeatC.x;
    float orbAmplitude = _HeatC.y;
    // IsoRim's default wall height is only 1.2 cells; heat columns are not
    // capped by furniture/wall height, so keep a minimum plume scale in cells.
    float wallHeight = max(_HeatC.z, 2.4);

    float fireTop = wallHeight * _HeatLookA.x;
    float tempTop = wallHeight * _HeatLookA.y;
    float orbTop = wallHeight * _HeatLookA.z;
    float densityGain = _HeatLookA.w;
    float fall = _HeatLookB.x;
    float noiseFreq = _HeatLookB.y * scale;
    float rise = _HeatLookB.z * speed;
    float dispGain = _HeatLookB.w;
    float swayAmt = _HeatLookC.x;
    float fpAtten = _HeatLookC.y;
    float eyeAtten = _HeatLookC.z;

    // Stacked-floor slice parameters (zero / absent on the ground).
    float floorY = _HeatFloor.x;
    float floorShift = _HeatFloor.y;
    float floorFade = _HeatFloor.z > 0.0 ? clamp(_HeatFloor.z, 0.0, 1.0) : 1.0;

    // Visible surface along this pixel's ray. texelFetch is undefined outside
    // the texture, and the depth copy can differ in size from the colour grab
    // (render scale, a resize in flight), so clamp into the depth texture first
    // — the same guard IsoRim's own AO passes use.
    ivec2 depthSize = max(textureSize(_IsoSceneDepth, 0), ivec2(1));
    ivec2 depthCoord = clamp(ivec2(frag), ivec2(0), depthSize - ivec2(1));
    float rawDepth = texelFetch(_IsoSceneDepth, depthCoord, 0).r;
    float zSurf = surfaceViewZ(rawDepth);

    // World point at a given true height along this pixel's ray.
    // Returns false when the ray cannot reach that height in front of the eye.
    float dummy = 0.0;
    #define POINT_AT(Y, P, OK) \
        bool OK = false; \
        vec3 P = vec3(0.0); \
        float zView = 0.0; \
        if (persp) \
        { \
            float dy = rayDir.y; \
            if (abs(dy) > 1e-4) \
            { \
                float tt = ((Y) - eye.y) / dy; \
                if (tt > 0.0) \
                { \
                    P = eye + rayDir * tt; \
                    zView = dot(P - eye, fwd); \
                    OK = true; \
                } \
            } \
        } \
        else \
        { \
            if (abs(fwd.y) > 1e-4) \
            { \
                float tt = ((Y) - orthoOrigin.y) / fwd.y; \
                P = orthoOrigin + fwd * tt; \
                zView = dot(P - eye, fwd); \
                OK = tt > 0.0; \
            } \
        }

    // The plume ceiling covers every channel; pixels that see no hot air at
    // any height are rejected after the vertical loop (cheap: the mask lookup
    // happens before any turbulence noise).
    float topMax = max(fireTop, max(tempTop, orbTop));
    if (topMax <= 0.02)
    {
        discard;
    }
    float drift = 0.05 * speed;
    vec2 winMin = -_HeatWindow.zw / _HeatWindow.xy;
    vec2 winMax = winMin + vec2(1.0 / _HeatWindow.x, 1.0 / _HeatWindow.y);
    float stepH = topMax / float(kSamples);
    float tau = 0.0;
    vec3 wsum = vec3(0.0);

    for (int i = 0; i < kSamples; i++)
    {
        float yLocal = (float(i) + 0.5) * stepH;
        float y = floorY + yLocal;
        POINT_AT(y, P, ok)
        if (!ok)
        {
            continue;
        }

        // Raw map row of this sample: drawn rows + this storey's shift.
        float rawZ = P.z + floorShift;

        // Cheap window reject before the sway wave (cold pixels pay no trig).
        float margin = 0.06;
        if (P.x < winMin.x - margin || P.x > winMax.x + margin || rawZ < winMin.y - margin || rawZ > winMax.y + margin)
        {
            continue;
        }

        // Rising column sway: the mask lookup bends sideways with height.
        float yt = yLocal * swayAmt;
        vec2 sway = vec2(
            triWave(yLocal * 0.37 + time * 0.14 * speed + rawZ * 0.13),
            triWave(yLocal * 0.31 + time * 0.12 * speed + P.x * 0.13)) * yt;
        vec2 colXZ = vec2(P.x, rawZ); // strict: mask lookup stays on the physical ray point
        vec2 uv = colXZ * _HeatWindow.xy + _HeatWindow.zw;
        if (uv.x <= 0.0 || uv.y <= 0.0 || uv.x >= 1.0 || uv.y >= 1.0)
        {
            continue;
        }

        vec4 mk = texture(_HeatMask, uv);
        float hTemp = smoothstep(startN, fullN, mk.r);
        float hFire = clamp(mk.g * fireBoost, 0.0, 2.0);
        // Square root widens the faint halo around a small flame/heater so the
        // shimmer visibly wraps the hot object instead of only its hottest cell.
        hFire = sqrt(hFire);
        float hOrb = clamp(mk.b * orbStrength, 0.0, 2.0);
        hOrb = sqrt(hOrb);

        float envT = hTemp * envelope(yLocal, tempTop, fall) * 0.62;
        float envF = hFire * envelope(yLocal, fireTop, fall);
        float envO = hOrb * envelope(yLocal, orbTop, fall) * 0.9;
        float dens = envT + envF + envO;
        if (dens <= 1e-4)
        {
            continue;
        }

        // Strict occlusion: air behind the visible surface contributes nothing.
        if (zView > zSurf - 0.01)
        {
            continue;
        }

        float tn = turbAt(vec3(colXZ.x + sway.x, y, colXZ.y + sway.y), time, noiseFreq, rise, drift);
        float w = dens * (0.65 + 0.55 * tn) * stepH;
        tau += w;
        wsum += w * P;
    }

    // Peeked storey: the whole column is drawn at its kept-share energy.
    tau *= floorFade;

    if (tau <= 1e-4)
    {
        discard;
    }

    vec3 pcen = wsum / max(tau, 1e-5);

    // Camera-plane gradient of the turbulence at the optical centroid.
    float e = kEps / max(noiseFreq, 0.05);
    float nr = turbAt(pcen + right * e, time, noiseFreq, rise, drift)
             - turbAt(pcen - right * e, time, noiseFreq, rise, drift);
    float nu = turbAt(pcen + up * e, time, noiseFreq, rise, drift)
             - turbAt(pcen - up * e, time, noiseFreq, rise, drift);
    vec2 gradPx = vec2(nr, nu) * (0.5 / e);

    // Pixel scale at the plume centroid.
    float pxPerCell;
    if (persp)
    {
        float zc = max(dot(pcen - eye, fwd), 0.25);
        pxPerCell = focalPx / zc;
    }
    else
    {
        pxPerCell = orthoPxPerCell;
    }

    float amp = amplitudePx * intensity * dispGain;
    float att = 1.0;
    if (firstPerson)
    {
        att = fpAtten;
        // Stronger attenuation when the eye itself sits inside hot air of this
        // storey (eye at or above the storey floor, below its plume ceiling).
        vec2 eyeUv = vec2(eye.x, eye.z + floorShift) * _HeatWindow.xy + _HeatWindow.zw;
        float eyeLocalY = eye.y - floorY;
        if (eyeUv.x > 0.0 && eyeUv.y > 0.0 && eyeUv.x < 1.0 && eyeUv.y < 1.0 && eyeLocalY >= 0.0)
        {
            vec4 em = texture(_HeatMask, eyeUv);
            float eh = smoothstep(startN, fullN, em.r) * tempTop
                     + clamp(em.g * fireBoost, 0.0, 2.0) * fireTop
                     + clamp(em.b * orbStrength, 0.0, 2.0) * orbTop;
            if (eyeLocalY < eh) att = eyeAtten;
        }
    }

    vec2 offsetPx = gradPx * (pxPerCell * amp * densityGain * tau * att);
    // Rising warm air carries a slight upward screen lift (mirage bias).
    offsetPx.y += amplitudePx * intensity * 0.16 * tau * att * (pxPerCell / 36.0);
    // Clamp to avoid tearing on extreme settings; keep it smooth.
    float mag = length(offsetPx);
    float magMax = 28.0 * clamp(att * 2.0, 0.0, 1.0);
    if (mag > magMax)
    {
        offsetPx *= magMax / mag;
    }

    vec2 uvGrab = frag / grabSize;
    vec2 offUv = vec2(offsetPx.x / grabSize.x, offsetPx.y * fbUp / grabSize.y);
    vec2 suv = clamp(uvGrab + offUv, vec2(0.001), vec2(0.999));
    vec3 original = texture(_GrabVisualTweaksHeat, uvGrab).rgb;
    vec3 refracted = texture(_GrabVisualTweaksHeat, suv).rgb;

    float weight = smoothstep(0.004, 0.09, tau);
    // First person also dims the refraction blend; the offset is already
    // scaled by att, this keeps the shimmer from staying as dense on screen.
    if (firstPerson)
    {
        weight *= 0.65;
    }
    outColor = vec4(mix(original, refracted, weight), 1.0);
}