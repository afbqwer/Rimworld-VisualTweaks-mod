#version 450

// IsoRim 3D presenter fragment stage for the explosion shockwave (M4 / M5 pilot).
//
// A real 3D blast wave, NOT the 2D ground ripple re-projected:
//   * The 2D ripple paints a ring on a flat ground quad. On the isometric 3D
//     view that is a decal lying on the floor: nothing rises, nothing bends
//     what stands in the blast, and walls are crossed in screen space.
//   * Here the wave is an expanding HEMISPHERICAL COMPRESSION SHELL standing on
//     the blast centre (a real 3D dome mesh). Everything is evaluated per
//     fragment in TRUE space from the shell-local direction:
//       - limb filament and vapour sheath from the true outward normal N and
//         the true view ray V (camera eye in perspective) -> a lit volume from
//         every orbit angle, never a flat decal;
//       - refraction is a scene-grab lens driven by the shell's real
//         view-plane normal: the sight ray bends towards the centre by
//         |N.xy| x (body + rim) x screen radius, with per-channel dispersion
//         (blue bends more than red) so the silhouette shows a chromatic
//         fringe. The lens is depth-tested against the scene, so a wall in
//         front of the shell hides it, and the fireball inside is refracted
//         through the shell around it;
//       - turbulent vapour filaments, a ground-hugging dust skirt and the
//         base contact ring are evaluated on the shell, so they follow the
//         wave as it grows and read in 3D parallax;
//       - hot early phase (fire-lit warm vapour) cools to pale condensation.
//
// Blend: Alpha with alpha = 1 (opaque replacement). The pass samples the scene
// grab taken BEFORE any shockwave is drawn (queue 3151), re-emits the refracted
// scene plus emission, so it never double-adds the background and leaves the
// rest of the frame untouched. Discarded fragments outside the near facing side
// / angular mask leave the frame as the earlier passes left it.
//
// Queue contract (IsoRim/Defs/VisualTweaks3DShaders.xml):
//   material renderQueue 3152, sceneGrab "VisualTweaksShock" recorded at 3151
//   (after IsoRimAdd 3151, before IsoRimFog 3175). M5 (heat haze / shield
//   refraction) can declare its own grab at the same point and share the copy.
//
// Material block (16 vec4, layout shared with VisualTweaks3DShockwave.vert.glsl):
//   0  _ShockA        centre x, centre z, front radius (true cells), age t (0..1)
//   1  _ShockB        seed, intensity, heightRatio, rimPow
//   2  _ShockC        ageSec, lifeSec, angleMinDeg, angleMaxDeg (< 0 = off)
//   3  _ShockD        rimGlow, sheathGain, streakGain, dustGain
//   4  _ShockE        refractBody, refractRim, rimLensPow, dispersion
//   5  _ShockF        tintGain, flashGain, baseRingGain, 1
//   6  _ShockView     camera forward xyz (into scene), perspective flag
//   7  _ShockEye      camera eye xyz (true), valid flag
//   8  _ShockCamRight camera right xyz (true), projected shell radius (px)
//   9  _ShockCamUp    camera up xyz (true), 0
//  10  _ShockHot      hot vapour rgb, 1
//  11  _ShockCool     cool condensation rgb, 1
//  12  _ShockDust     dust rgb, 1
//  13..15 _ShockUnusedA..C

layout(location = 0) in vec3 vLocal;
layout(location = 1) in vec2 vUv;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _ShockA;
    vec4 _ShockB;
    vec4 _ShockC;
    vec4 _ShockD;
    vec4 _ShockE;
    vec4 _ShockF;
    vec4 _ShockView;
    vec4 _ShockEye;
    vec4 _ShockCamRight;
    vec4 _ShockCamUp;
    vec4 _ShockHot;
    vec4 _ShockCool;
    vec4 _ShockDust;
    vec4 _ShockUnusedA;
    vec4 _ShockUnusedB;
    vec4 _ShockUnusedC;
} u;

layout(set = 2, binding = 1) uniform sampler2D _GrabVisualTweaksShock;

// gl_FragCoord y axis: OpenGL (lab) is bottom-up, Vulkan (game) is top-down.
#ifdef LAB_SHIM
const float kFbUpSign = 1.0;
#else
const float kFbUpSign = -1.0;
#endif

// ---------------------------------------------------------------------------
// noise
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

float fbm3(vec3 p)
{
    return vnoise3(p) * 0.55 + vnoise3(p * 2.03 + vec3(17.1, 9.2, 4.3)) * 0.30
        + vnoise3(p * 4.01 - vec3(9.7, 3.3, 21.4)) * 0.15;
}

// Soft angular gate. az/min/max in degrees, same bearing as the 2D ripple
// (0 = +X, 90 = -Z). Returns 1 inside the sector, 0 outside, soft edge inside.
float sectorMask(float az, float amin, float amax)
{
    float span = amax - amin;
    if (span <= 0.0)
    {
        return 1.0;
    }

    if (span >= 359.0)
    {
        return 1.0;
    }

    float soft = min(10.0, span * 0.35);
    float d = mod(az - amin + 720.0, 360.0);
    float dist = (d <= span) ? min(d, span - d) : -min(d - span, 360.0 - d);
    return smoothstep(0.0, soft, dist);
}

void main()
{
    vec4 shockA = u._ShockA;
    float t = clamp(shockA.w, 0.0, 1.0);
    float seed = u._ShockB.x;
    float intensity = max(u._ShockB.y, 0.0);
    float heightRatio = max(u._ShockB.z, 0.1);
    float rimPow = max(u._ShockB.w, 0.5);
    float ageSec = u._ShockC.x;

    // Same envelopes as Shockwave3DMath.Envelope / Heat (kept in sync by hand:
    // the lab metrics call the CPU copies for the expected front radius).
    float env = 1.0 - smoothstep(0.55, 1.0, t);
    float heat = max(0.0, 1.0 - 1.8 * t);
    heat *= heat;
    float strength = intensity * env;
    if (strength <= 0.0005)
    {
        discard;
    }

    // ---- shell frame: local direction -> true position / normal / view -------
    float ly = max(vLocal.y, 0.0);
    vec3 local = normalize(vec3(vLocal.x, ly, vLocal.z));
    float lxz = length(local.xz);
    float sectorMul = 1.0;

    if (u._ShockC.w >= 0.0 && lxz > 1e-4)
    {
        // atan(-z, x): 0 deg = +X, 90 deg = -Z (2D ripple bearing convention).
        float az = degrees(atan(-local.z, local.x));
        az = mod(az + 360.0, 360.0);
        sectorMul = sectorMask(az, u._ShockC.z, u._ShockC.w);
        if (sectorMul <= 0.001)
        {
            discard;
        }
    }

    float radius = max(shockA.z, 0.01);
    float cx = shockA.x;
    float cz = shockA.y;
    vec3 P = vec3(cx + local.x * radius, local.y * radius * heightRatio, cz + local.z * radius);
    vec3 N = normalize(vec3(local.x, local.y / heightRatio, local.z));

    float persp = u._ShockView.w;
    vec3 camFwd = u._ShockView.xyz;
    vec3 eye = u._ShockEye.xyz;
    vec3 V = (persp > 0.5 && u._ShockEye.w > 0.5) ? normalize(eye - P) : -camFwd;

    float ndv = dot(N, V);
    float ndvW = max(fwidth(ndv), 1e-4);
    float aa = smoothstep(0.0, ndvW * 1.6, ndv);
    if (ndv <= 0.0 || aa <= 0.0)
    {
        discard; // back side of the shell, or the silhouette just outside
    }

    float inv = clamp(1.0 - ndv, 0.0, 1.0); // 0 facing -> 1 limb
    float h = clamp(local.y, 0.0, 1.0);     // 0 ground contact -> 1 apex

    // ---- noise fields anchored on the shell (ride the expansion) -------------
    vec3 q = local * vec3(3.1, 4.6, 3.1)
        + vec3(seed * 13.7, seed * 5.3 - ageSec * 0.85, seed * 8.1 + ageSec * 0.35);
    float n1 = fbm3(q);
    float n2 = fbm3(q * 2.17 + vec3(-ageSec * 0.75, 3.1, seed * 4.9));
    float nDust = fbm3(vec3(local.x, local.y * 2.6, local.z) * 4.2
        + vec3(seed * 9.1, -ageSec * 1.6, seed * 2.3));
    // Circumferential vapour strata: stretched around the dome like pressure
    // rings left in the wake of the front.
    float nRing = fbm3(vec3(local.x, local.y * 3.1, local.z) * vec3(2.3, 3.4, 2.3)
        + vec3(seed * 7.7, -ageSec * 0.45, seed * 3.1));
    float strata = pow(max(0.0, 1.0 - abs(2.0 * nRing - 1.0)), 4.0);
    float azNoise = vnoise3(local * 2.7 + vec3(seed * 31.0, ageSec * 0.55, 4.0));
    // Meridional streamers: the air on the shell is dragged radially outward
    // from the crown down the flanks, so the vapour trails are stretched along
    // meridian arcs (fast around the azimuth, slow along the arc). They read
    // as speed lines riding the expanding front instead of static clouds.
    float rr = 1.0 - h;
    // atan(0, 0) is undefined: at the apex local.x and local.z are both 0.
    float phi = (local.x * local.x + local.z * local.z) > 1e-12 ? atan(local.z, local.x) : 0.0;
    vec2 circ = vec2(cos(phi), sin(phi));
    vec3 qm = vec3(circ * 3.4, rr * 1.15)
        + vec3(seed * 11.3, seed * 4.7 + ageSec * 0.35, seed * 6.1 - ageSec * 1.1);
    float nMer = fbm3(qm);
    float nMer2 = fbm3(qm * 2.3 + vec3(5.1, -ageSec * 0.6, 2.7));
    float filament = pow(max(0.0, 1.0 - abs(2.0 * nMer - 1.0)), 3.5) * 0.72
        + pow(max(0.0, 1.0 - abs(2.0 * nMer2 - 1.0)), 4.0) * 0.42;

    // ---- emission: vapour sheath / limb filament / dust ------------------------
    vec3 hotCol = u._ShockHot.rgb;
    vec3 coolCol = u._ShockCool.rgb;
    vec3 dustCol = u._ShockDust.rgb;
    float hotness = clamp(heat * (1.0 - 0.22 * h), 0.0, 1.0);
    vec3 vapourCol = mix(coolCol, hotCol, hotness);

    float gRim = u._ShockD.x;
    float gSheath = u._ShockD.y;
    float gStreak = u._ShockD.z;
    float gDust = u._ShockD.w;
    float gTint = u._ShockF.x;
    float gFlash = u._ShockF.y;
    float gBase = u._ShockF.z;

    float rimMod = 0.42 + 1.00 * azNoise;
    float rimSharp = pow(inv, rimPow);
    // Soft outer halo, then the condensation sheath, then thin streaks. All of
    // it hugs the limb and thickens towards the ground (dust-loaded air), so
    // the crown reads as a thin fast air front and the base as a rolling dust
    // collar, while the middle of the shell stays optically clear (the lens
    // must read through it; a filled fog ball reads as a snow globe).
    float bandPow = mix(2.2, 5.0, smoothstep(0.0, 0.68, h));
    float rimSoft = pow(inv, bandPow + 1.1);
    float limbBand = smoothstep(0.26, 0.62, inv);
    float sheathBody = pow(inv, bandPow) * (0.22 + 0.60 * n1 + 0.64 * strata);
    float patchMask = smoothstep(0.20, 0.62, fbm3(q * 0.62 + vec3(seed * 21.3, ageSec * 0.15, 4.7)));
    float streak = filament * patchMask * smoothstep(0.24, 0.66, inv)
        * (1.0 - smoothstep(0.70, 0.97, h))
        * (0.35 + 0.70 * n1 + 0.60 * strata);
    float dustSkirt = exp(-h * 8.0) * (0.28 + 1.00 * nDust) * (0.55 + 0.45 * smoothstep(0.0, 0.4, inv));
    float baseRing = exp(-h * 26.0) * (0.55 + 0.35 * inv);
    float flashCore = heat * pow(inv, 1.6) * (0.45 + 0.65 * n1);

    vec3 ringCol = mix(dustCol * 1.12, hotCol, clamp(heat * 1.15, 0.0, 1.0) * 0.55);
    vec3 glow = vapourCol * ((rimSharp * rimMod + rimSoft * 0.22) * gRim
            + sheathBody * gSheath * limbBand
            + streak * gStreak * limbBand)
        + dustCol * (dustSkirt * gDust)
        + ringCol * (baseRing * gBase * 0.70)
        + hotCol * (flashCore * gFlash * limbBand);
    glow *= strength * sectorMul;

    // ---- scene-grab refraction lens (true 3D normal -> screen displacement) ---
    float radiusPx = u._ShockCamRight.w;
    vec2 nv2 = vec2(dot(N, u._ShockCamRight.xyz), dot(N, u._ShockCamUp.xyz));
    float tang = length(nv2);
    vec2 dirV = tang > 1e-4 ? nv2 / tang : vec2(0.0);

    float rBody = u._ShockE.x;
    float rRim = u._ShockE.y;
    float rimLensPow = max(u._ShockE.z, 0.5);
    float disp = clamp(u._ShockE.w, 0.0, 0.6);

    float lensFade = env;
    float bodyLens = tang * rBody * (0.45 + 0.55 * smoothstep(0.0, 0.50, inv)) * lensFade;
    float rimLens = tang * rRim * pow(inv, rimLensPow) * lensFade;

    float swirl = (n2 - 0.5) * 0.55;
    vec2 turbDir = vec2(dirV.x - dirV.y * swirl, dirV.y + dirV.x * swirl);
    float turb = 0.80 + 0.40 * n1;
    float edgeMul = aa * sectorMul;

    vec2 grabSize = vec2(textureSize(_GrabVisualTweaksShock, 0));
    vec2 baseUv = gl_FragCoord.xy / max(grabSize, vec2(1.0));
    // outward radial on the framebuffer; "towards centre" = magnify the scene
    vec2 fbDir = vec2(turbDir.x, turbDir.y * kFbUpSign) * (turb * radiusPx * edgeMul / max(grabSize, vec2(1.0)));
    vec2 dBody = fbDir * bodyLens;
    vec2 dRim = fbDir * rimLens;

    // Chromatic dispersion is concentrated on the limb lens (where the sight
    // ray bends hardest): blue bends most, red least; the body lens stays near
    // achromatic so the middle of the bubble does not rainbow.
    vec3 refr;
    refr.r = texture(_GrabVisualTweaksShock, baseUv - dBody - dRim * (1.0 - disp)).r;
    refr.g = texture(_GrabVisualTweaksShock, baseUv - dBody - dRim).g;
    refr.b = texture(_GrabVisualTweaksShock, baseUv - dBody - dRim * (1.0 + disp)).b;
    refr *= gTint;

    // Compressed vapour scatters a little of its own lit look: the veil is
// multiplicative on the refracted light (a black scene stays black, so this
// term is light transport of the scene, not self-emission).
    float haze = clamp(dustSkirt * gDust * 0.11 + sheathBody * gSheath * 0.05 * limbBand, 0.0, 0.50);
    vec3 scattered = refr * (0.78 + vapourCol * 1.25)
        + dustCol * (0.20 * dot(refr, vec3(0.3333)));
    refr = mix(refr, scattered, haze * edgeMul);

    vec3 col = refr + glow * edgeMul;
    outColor = vec4(clamp(col, 0.0, 1.0), 1.0);
}