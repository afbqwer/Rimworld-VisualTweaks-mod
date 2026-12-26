#version 450

// IsoRim 3D presenter fragment stage for the orbital strike column (M2).
//
// Replaces the 2D top-down decal look with a real vertical volume wrapped
// around a 16-sided cylinder:
//   * The 2D shader paints the whole column on a horizontal quad seen from
//     above; in 3D that quad would lie flat on the ground. Here the column is
//     a world-space cylinder from the impact point up to the sky, and the
//     fragment converts the surface normal into a front-facing wrap coordinate
//     rn = sqrt(1 - c^2) so the light profile is evaluated on the projected
//     lateral offset from the axis (0 on the centre line, radius at the
//     silhouette). The back half evaluates at the silhouette where the profile
//     is zero, so it never double-adds.
//   * Downward streamers now flow around the circumference (angle-based 2D
//     noise) with a slow spiral twist: a wrap-around texture that no flat
//     decal can show.
//   * The descending lance (tapered spear + tip glow), sustained body and
//     breathing brightness keep the 2D motion contract; the ground furnace /
//     rings / star burst live on the separate ground decal shader
//     (VisualTweaks3DOrbitalGround.frag.glsl) so they stay flat on the ground.
//
// Inputs:
//   vUv           uv.x = side around the cylinder, uv.y = 0 base .. 1 top
//   vWorldNormal  radial outward normal (xz plane)
//   vOrbitalB     radius, seed, ageSecs, alpha
//   vOrbitalC     intensity, width, height, progress
//   vOrbitalD     flash, flowSpeed, landed, 0
//   vOrbitalE     core rgb, 1
//   vOrbitalF     halo rgb, 1

layout(location = 0) in vec3 vWorldNormal;
layout(location = 1) in vec2 vUv;
layout(location = 2) in vec4 vOrbitalB;
layout(location = 3) in vec4 vOrbitalC;
layout(location = 4) in vec4 vOrbitalD;
layout(location = 5) in vec4 vOrbitalE;
layout(location = 6) in vec4 vOrbitalF;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _OrbitalB;     // @default = vec4(0.66, 0.0, 0.0, 1.0)
    vec4 _OrbitalC;     // @default = vec4(1.0, 8.0, 16.0, 1.0)
    vec4 _OrbitalD;     // @default = vec4(0.0, 1.0, 1.0, 0.0)
    vec4 _OrbitalE;     // @default = vec4(1.0, 0.97, 0.90, 1.0)
    vec4 _OrbitalF;     // @default = vec4(1.0, 0.58, 0.20, 1.0)
    vec4 _OrbitalShape; // @default = vec4(0.40, 1.04, 4.96, 2.40)
    vec4 _OrbitalView;  // @default = vec4(0.0, -0.7, 0.7, 0.0)
    vec4 _OrbitalUnusedA; // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _OrbitalUnusedB; // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _OrbitalUnusedC; // @default = vec4(0.0, 0.0, 0.0, 0.0)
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
    float t = f * f * (3.0 - 2.0 * f);
    return mix(hash11(i), hash11(i + 1.0), t);
}

float hash21(vec2 p)
{
    p = fract(p * vec2(0.1031, 0.1030));
    p += dot(p, p.yx + 33.33);
    return fract((p.x + p.y) * p.x);
}

float vnoise2(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 w = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), w.x),
               mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), w.x),
               w.y);
}

void main()
{
    float radius = max(vOrbitalB.x, 1e-4);
    float seed = vOrbitalB.y;
    float age = vOrbitalB.z;
    float alpha = clamp(vOrbitalB.w, 0.0, 1.0);
    float intensity = vOrbitalC.x;
    float W = max(vOrbitalC.y, 0.2);
    float H = max(vOrbitalC.z, 1e-3);
    float progress = clamp(vOrbitalC.w, 0.0, 1.0);
    float flash = clamp(vOrbitalD.x, 0.0, 1.0);
    float speed = max(vOrbitalD.y, 0.0);
    float landed = clamp(vOrbitalD.z, 0.0, 1.0);

    vec3 coreCol = clamp(vOrbitalE.rgb, 0.0, 1.0);
    vec3 haloCol = clamp(vOrbitalF.rgb, 0.0, 1.0);
    float coreBase = max(u._OrbitalShape.x, 1e-3);
    float haloBase = max(u._OrbitalShape.y, 1e-3);

    if (alpha <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // ---- cylindrical wrap: projected lateral offset from the column axis ----
    vec3 N = normalize(vWorldNormal);
    vec2 vh = -u._OrbitalView.xz;
    float vl = length(vh);
    vh = vl > 1e-5 ? vh / vl : vec2(0.0, -1.0);
    float c = dot(N.xz, vh);                    // +1 facing the camera, 0 silhouette
    float rn = sqrt(max(1.0 - c * c, 0.0));     // 0 on the centre line, 1 at silhouette
    float lateral = rn * radius;
    // Fade the outer glow to zero well before the geometric silhouette so the
    // 16-gon mesh rim (and the zeroed back half) never shows as a hard band.
    float edgeGuard = 1.0 - smoothstep(0.72, 0.97, rn);
    if (edgeGuard <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    float ang = atan(N.z, N.x);
    float swirl = ang / 6.2831853;

    float y = vUv.y * H;                        // world height above the base

    // ---- descent: front mask, tapered spear, width focus ---------------------
    float frontY = H * (1.0 - progress);
    float frontCut = smoothstep(frontY - 0.15, frontY + 0.35, y);
    float front = mix(frontCut, 1.0, landed);
    float taperLen = min(max(H * 0.30, 0.8), 2.6);
    float taper = smoothstep(0.0, taperLen, y - frontY);
    float spear = mix(sqrt(taper), 1.0, landed);
    float focus = 0.30 + 0.70 * progress * progress;
    float widthMul = max(focus * spear, 1e-3);

    // Sky top dissolves instead of ending on the mesh rim.
    float topFade = max(haloBase * 2.4, 1.2);
    float topMask = 1.0 - smoothstep(H - topFade, H, y);
    float span = front * topMask;

    // ---- downward streamers + slow spiral wrap -------------------------------
    float nLow = vnoise1(y * 0.35 - age * 1.5 * speed + seed * 13.0);
    float streamA = vnoise2(vec2(swirl * 6.0 + 0.35 * sin(ang * 2.0 + y * 0.18) + seed * 21.0,
                                 y * 0.14 - age * 1.2 * speed + seed * 5.0));
    float streamB = vnoise2(vec2(swirl * 11.0 + seed * 37.0 + 3.0,
                                 y * 0.30 - age * 2.2 * speed + seed * 11.0));
    float spiral = 0.5 + 0.5 * sin(ang * 3.0 + y * 0.55 - age * 2.6 * max(speed, 0.2) + seed * 4.0);
    float streak = (streamA - 0.5) * 0.75 + (streamB - 0.5) * 0.55 + (spiral - 0.5) * 0.35;

    float breathe = 1.0 + 0.04 * sin(age * 1.9 + seed * 6.283);
    float energyCore = max(0.86 + 0.18 * (nLow - 0.5), 0.45) * breathe;
    float shimmer = 1.0 + 0.20 * streak;
    float energyHalo = energyCore * shimmer;

    float coreW = max(coreBase * widthMul, 1e-3);
    // 3D column reads as a wider pillar of light than the thin 2D bands: the
    // halo sigma is widened x1.35 and the fit radius (3.05 * haloBase) leaves
    // room for the bloom tail to fade inside the mesh silhouette.
    float haloW = max(haloBase * 1.35 * widthMul, coreW * 1.25);
    float l2 = lateral * lateral;

    float hot = exp(-l2 / max(coreW * coreW * 0.28, 1e-8));
    float core = exp(-l2 / max(coreW * coreW, 1e-7));
    float halo = exp(-l2 / max(haloW * haloW, 1e-7));
    float bloom = exp(-l2 / max(haloW * haloW * 3.2, 1e-7));

    float bodyGain = span * mix(1.0, 1.0 + flash * 0.35, landed);
    vec3 col = vec3(0.0);
    col += haloCol * (halo * 0.55 + bloom * 0.20) * 0.90 * energyHalo * bodyGain;
    col += coreCol * (core * 0.65 + hot * 0.75) * 0.95 * energyCore * bodyGain;

    // ---- leading point while the lance is still falling ----------------------
    float tipActive = 1.0 - landed;
    float td = y - frontY;
    float tipGlow = exp(-(td * td) / (0.42 * 0.42));
    float tipWide = exp(-(td * td) / (1.8 * 1.8)) * exp(-l2 / max(haloW * haloW * 2.4, 0.04));
    col += coreCol * tipGlow * 1.9 * tipActive * (core * 0.6 + hot);
    col += haloCol * tipWide * 0.45 * tipActive;

    // ---- foot furnace glow climbing the base of the column -------------------
    float footR = max(u._OrbitalShape.w, 0.2);
    float foot = exp(-y / max(footR * 1.1, 0.4));
    float footGain = mix(smoothstep(0.80, 0.99, progress), 1.0, 0.35) * (1.0 + flash * 1.4);
    col += haloCol * (halo * 0.55 + bloom * 0.30) * 0.85 * foot * footGain;
    col += coreCol * (core * 0.55 + hot * 0.65) * 0.70 * foot * footGain;

    col *= edgeGuard;

    vec3 mapped = 1.0 - exp(-col * max(intensity, 0.0) * 1.35);
    mapped = pow(mapped, vec3(0.94));
    outColor = vec4(clamp(mapped * alpha, 0.0, 1.0), 1.0);
}