#version 450

// IsoRim 3D presenter fragment stage for the orbital strike ground decal (M2).
//
// The impact half of the 2D orbital look (sustained furnace, landing flash,
// expanding ground rings, rotating 3-spoke star burst) moved onto its own
// horizontal mesh at the impact point so it hugs the ground in IsoRim's 3D
// view while the column stands up out of it.
//
// Inputs:
//   vUv           uv.x -> local X (planar world X), uv.y -> local Z
//   vOrbitalB     groundHalf, seed, ageSecs, alpha
//   vOrbitalC     intensity, width, height, progress
//   vOrbitalD     flash, flowSpeed, landed, 0
//   vOrbitalE     core rgb, 1
//   vOrbitalF     halo rgb, 1
//   _OrbitalShape coreBase, haloBase, ringMax, iR

layout(location = 0) in vec2 vUv;
layout(location = 1) in vec4 vOrbitalB;
layout(location = 2) in vec4 vOrbitalC;
layout(location = 3) in vec4 vOrbitalD;
layout(location = 4) in vec4 vOrbitalE;
layout(location = 5) in vec4 vOrbitalF;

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

void main()
{
    float groundHalf = max(vOrbitalB.x, 1e-3);
    float seed = vOrbitalB.y;
    float age = vOrbitalB.z;
    float alpha = clamp(vOrbitalB.w, 0.0, 1.0);
    float intensity = vOrbitalC.x;
    float W = max(vOrbitalC.y, 0.2);
    float progress = clamp(vOrbitalC.w, 0.0, 1.0);
    float flash = clamp(vOrbitalD.x, 0.0, 1.0);
    float landed = clamp(vOrbitalD.z, 0.0, 1.0);

    vec3 coreCol = clamp(vOrbitalE.rgb, 0.0, 1.0);
    vec3 haloCol = clamp(vOrbitalF.rgb, 0.0, 1.0);
    float iR = max(u._OrbitalShape.w, 0.2);
    float ringMax = max(u._OrbitalShape.z, 0.2);

    if (alpha <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // Ground offset from the impact point (cells).
    vec2 p = (vUv - 0.5) * 2.0 * groundHalf;
    float r2 = dot(p, p);
    float r = sqrt(r2);
    // atan(0, 0) is undefined and p is exactly (0, 0) on the impact centre pixel.
    float ang = r2 > 1e-12 ? atan(p.y, p.x) : 0.0;

    // The furnace ignites as the descending tip approaches the ground and
    // stays on once landed.
    float landAmt = mix(smoothstep(0.86, 0.995, progress), 1.0, landed);
    if (landAmt <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    float flick = 1.0 + (vnoise1(age * 14.0 + seed * 23.0) - 0.5) * 0.55
                + 0.10 * sin(age * 31.0 + seed * 4.0);
    // 3D retune of the 2D furnace: tighter white-hot core and softer halo weights
// so the 1 - exp(-x) shoulder maps a gradient instead of a flat white blob.
    float iHalo = exp(-r2 / (iR * iR * 0.55)) * flick;
    float iWide = exp(-r2 / (iR * iR * 2.4)) * flick;
    float iCore = exp(-r2 / (iR * iR * 0.050));
    float boost = 1.0 + flash * 1.25;

    vec3 col = vec3(0.0);
    col += haloCol * (iHalo * 0.50 + iWide * 0.22) * landAmt * boost;
    col += coreCol * iCore * (0.62 + flash * 0.75) * landAmt * boost;

    // Expanding ground shock rings, one every ~1.2 s born at the impact.
    float ringPhase = fract(age * 0.82 + 0.18);
    float ringR = ringPhase * ringMax;
    float ringW = max(W * 0.060, 0.18);
    float rd = (r - ringR) / ringW;
    float ring = exp(-rd * rd) * pow(1.0 - ringPhase, 2.0);
    col += haloCol * ring * 0.62 * landAmt;

    // Rotating 3-spoke star burst (slow world-space rotation, kept from the 2D
    // look where the star was beam-local).
    float starAng = ang - (age * 0.35 + seed * 5.0);
    float spokes = pow(abs(sin(starAng * 3.0)), 14.0);
    float spokeExt = exp(-r / (iR * 1.50)) * (1.0 - smoothstep(iR * 0.1, iR * 2.5, r));
    col += vec3(1.00, 0.975, 0.92) * spokes * spokeExt * 0.38 * flick * landAmt;

    // Soft edge dissolve so the square decal never shows its boundary.
    float edge = 1.0 - smoothstep(groundHalf * 0.78, groundHalf * 0.98, r);
    col *= edge;

    vec3 mapped = 1.0 - exp(-col * max(intensity, 0.0) * 1.35);
    mapped = pow(mapped, vec3(0.94));
    outColor = vec4(clamp(mapped * alpha, 0.0, 1.0), 1.0);
}