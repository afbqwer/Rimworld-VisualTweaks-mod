#version 450

// IsoRim 3D presenter fragment stage for the shield shell (M3).
//
// A real 3D energy shell — a hemisphere dome for projector / interceptor shields
// and a personal bubble for shield belts — NOT the 2D ground-quad shield shader
// re-projected:
//   * The 2D shader draws everything in flat disc coordinates (a painted ring, a
//     top-down hex atlas, wedges painted in the quad plane). On a 3D dome those
//     read as a decal wrapped over a balloon: the ring is a stripe, the hex
//     lattice pinches at the pole, the impact wedge lies in the wrong plane.
//   * Here every feature is evaluated in TRUE 3D on the unit shell:
//       - fresnel rim from the real outward normal and the view ray (camera eye
//         in perspective, -camForward in ortho) -> reads as a lit volume from any
//         orbit angle, never a flat decal;
//       - world-fixed hex lattice projected per cube face (no pole pinch), with
//         per-cell facet shading and a rotating key-light glint;
//       - impacts travel along the sphere: geodesic angle acos(dot(local, dir))
//         -> expanding ring / hex panels lighting up as the wave passes them;
//       - break is a geodesic tear or per-panel hex dissipate from the wound
//         direction, with the crack front glowing white-hot.
//   * Additive, depth tested, no depth write. Camera inside a large dome is
//     handled by flipping the facing test (inner wall lights the same way).
//
// Material block (16 vec4, layout shared with VisualTweaks3DShield.vert.glsl):
//   0 _ShieldA      centre x, centre z, base height, radius (true cells)
//   1 _ShieldB      aspectY, kind (0 dome / 1 bubble), surface style (0 Crisp,
//                   1 Hex, 2 Vanilla, 3 Bubble, 4 HexBubble), alpha
//   2 _ShieldC      time, seed, breakMode (0 none, 1 tear, 2 hex), breakProgress
//   3 _ShieldD      break origin xyz (unit local), break brightness
//   4 _ShieldE      tint rgb, 1
//   5 _ShieldView   camera forward xyz (into scene), perspective flag
//   6 _ShieldEye    camera eye xyz (true), valid flag
//   7 _ShieldLook   fresnelPow, rimGain, bodyGain, baseRing
//   8 _ShieldLattice cellsAcross, lineWidth, hexGain, facetGain
//   9 _ShieldFlow   flowSpeed, sweepSpeed, sweepWidth, sheenGain
//  10 _ShieldTrim   scanGain, 0, 0, 0
//  11 _ShieldImpactA impact dir xyz (unit local), progress
//  12 _ShieldImpactB strength, style+1 (0 = base pass), param, fadePow
//  13 _ShieldExtra  break seed, 0, 0, 0
//  14..15 _ShieldUnusedB/C

layout(location = 0) in vec3 vLocal;
layout(location = 1) in vec2 vUv;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _ShieldA;
    vec4 _ShieldB;
    vec4 _ShieldC;
    vec4 _ShieldD;
    vec4 _ShieldE;
    vec4 _ShieldView;
    vec4 _ShieldEye;
    vec4 _ShieldLook;
    vec4 _ShieldLattice;
    vec4 _ShieldFlow;
    vec4 _ShieldTrim;
    vec4 _ShieldImpactA;
    vec4 _ShieldImpactB;
    vec4 _ShieldExtra;
    vec4 _ShieldUnusedB;
    vec4 _ShieldUnusedC;
} u;

const float PI = 3.14159265;

// ---------------------------------------------------------------------------
// noise
// ---------------------------------------------------------------------------

float hash11(float p)
{
    p = fract(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return fract(p);
}

float hash21(vec2 p)
{
    p = fract(p * vec2(0.1031, 0.1030));
    p += dot(p, p + 33.33);
    return fract((p.x + p.y) * p.x);
}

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

// Gaussian bell exp(-x^2). Written as a square instead of pow(x, 2.0): GLSL
// leaves pow() undefined for a negative base, and every caller here feeds it a
// signed distance from a moving band / impact front / break front, which is
// negative on one side. d * d is the same value for x >= 0 and well defined
// everywhere else.
float gauss(float x)
{
    return exp(-(x * x));
}

// ---------------------------------------------------------------------------
// geodesic hex lattice: Voronoi cells of an icosahedral triangular grid
// (Goldberg polyhedron — hexagons everywhere, pentagons at the 12 corners).
//
// A cube-face projection was tried first and rejected: at every cube seam the
// cell grid is cut in two, derivatives jump across the seam (derivative-based
// anti-aliasing then speckles) and the projected cell size changes by 2x near
// face edges, which read as a visible ring on a low camera angle. The geodesic
// grid is seamless, uniform in world size at every latitude, has no pole, and
// its cells are true regular hexagons everywhere except the 12 pentagons.
// ---------------------------------------------------------------------------

const vec3 ICO_V[12] = vec3[12](
    vec3(-0.525731,  0.850651,  0.0),
    vec3( 0.525731,  0.850651,  0.0),
    vec3(-0.525731, -0.850651,  0.0),
    vec3( 0.525731, -0.850651,  0.0),
    vec3( 0.0, -0.525731,  0.850651),
    vec3( 0.0,  0.525731,  0.850651),
    vec3( 0.0, -0.525731, -0.850651),
    vec3( 0.0,  0.525731, -0.850651),
    vec3( 0.850651,  0.0, -0.525731),
    vec3( 0.850651,  0.0,  0.525731),
    vec3(-0.850651,  0.0, -0.525731),
    vec3(-0.850651,  0.0,  0.525731)
);

// Frequency-N geodesic hex lookup on the unit direction l.
//   cellDir  unit direction of the hexagon centre (a grid vertex)
//   en       edge distance normalised to cell units (0 at a seam, ~1.05 at a centre)
//   cellId   hash constant across the whole cell (stable across icosa faces)
void icoHex(vec3 l, float freq, out vec3 cellDir, out float en, out float cellId)
{
    // 1. containing icosahedron face = the three closest icosa vertices.
    int i0 = 0;
    int i1 = 1;
    int i2 = 2;
    float s0 = -9.0;
    float s1 = -9.0;
    float s2 = -9.0;
    for (int i = 0; i < 12; i++)
    {
        float s = dot(l, ICO_V[i]);
        if (s > s0)
        {
            s2 = s1; i2 = i1;
            s1 = s0; i1 = i0;
            s0 = s; i0 = i;
        }
        else if (s > s1)
        {
            s2 = s1; i2 = i1;
            s1 = s; i1 = i;
        }
        else if (s > s2)
        {
            s2 = s; i2 = i;
        }
    }
    vec3 A = ICO_V[i0];
    vec3 B = ICO_V[i1];
    vec3 C = ICO_V[i2];

    // 2. barycentric coordinates of l in that face. The face plane sits inside
    //    the unit sphere, so the ray through l is scaled back onto it and the
    //    coordinates are renormalised to sum to 1 (spherical barycentrics).
    float det = dot(A, cross(B, C));
    vec3 bc = vec3(dot(l, cross(B, C)), dot(A, cross(l, C)), dot(A, cross(B, l))) / det;
    bc = max(bc, vec3(0.0));
    bc /= max(bc.x + bc.y + bc.z, 1e-5);

    // 3. vertices of the small subdivision triangle containing l.
    float u = bc.x * freq;
    float v = bc.y * freq;
    float fu = floor(u);
    float fv = floor(v);
    float ru = u - fu;
    float rv = v - fv;
    vec2 g0;
    vec2 g1;
    vec2 g2;
    if (ru + rv <= 1.0)
    {
        g0 = vec2(fu, fv);
        g1 = vec2(fu + 1.0, fv);
        g2 = vec2(fu, fv + 1.0);
    }
    else
    {
        g0 = vec2(fu + 1.0, fv);
        g1 = vec2(fu, fv + 1.0);
        g2 = vec2(fu + 1.0, fv + 1.0);
    }

    // barycentric grid vertex (i, j) -> direction normalised onto the sphere.
    vec2 a0 = clamp(g0, vec2(0.0), vec2(freq));
    vec2 a1 = clamp(g1, vec2(0.0), vec2(freq));
    vec2 a2 = clamp(g2, vec2(0.0), vec2(freq));
    vec3 n0 = normalize(A * a0.x + B * a0.y + C * max(freq - a0.x - a0.y, 0.0));
    vec3 n1 = normalize(A * a1.x + B * a1.y + C * max(freq - a1.x - a1.y, 0.0));
    vec3 n2 = normalize(A * a2.x + B * a2.y + C * max(freq - a2.x - a2.y, 0.0));

    // 4. chord distances: nearest vertex = hex centre, (second - nearest) = 2x
    //    the distance to the hexagon edge (perpendicular bisector of the pair).
    float k0 = length(l - n0);
    float k1 = length(l - n1);
    float k2 = length(l - n2);
    float kmin = min(k0, min(k1, k2));
    float kmax = max(k0, max(k1, k2));
    float kmid = k0 + k1 + k2 - kmin - kmax;
    en = (kmid - kmin) * freq;
    cellDir = k0 <= k1 && k0 <= k2 ? n0 : (k1 <= k2 ? n1 : n2);

    // canonical cell key: quantised vertex direction, identical on both faces
    // of an icosahedron edge (a face-local index would flip the hash there).
    cellId = hash31(floor(cellDir * 400.0 + 0.5));
}

// ---------------------------------------------------------------------------
// main
// ---------------------------------------------------------------------------

void main()
{
    float aspectY = max(u._ShieldB.x, 0.25);
    float kind = u._ShieldB.y;                 // 0 dome, 1 bubble
    float style = u._ShieldB.z;                // 0..4
    float alpha = clamp(u._ShieldB.w, 0.0, 2.0);
    float radius = max(u._ShieldA.w, 1e-3);

    float time = u._ShieldC.x;
    float seed = u._ShieldC.y;
    // Noise inputs only see a wrapped clock: at 8+ hours of play raw seconds lose
    // float32 fractional bits inside the lattice hash and the noise turns blocky.
    float tn = mod(time, 1800.0);

    vec3 center = vec3(u._ShieldA.x, u._ShieldA.z, u._ShieldA.y); // true: x, height, z
    vec3 local = normalize(vLocal);

    vec3 P = center + vec3(local.x * radius, local.y * radius * aspectY, local.z * radius);
    vec3 N = normalize(vec3(local.x, local.y / aspectY, local.z));

    vec3 camFwd = normalize(u._ShieldView.xyz);
    bool persp = u._ShieldView.w > 0.5 && u._ShieldEye.w > 0.5;
    vec3 V = persp ? normalize(u._ShieldEye.xyz - P) : -camFwd;

    float facing = dot(N, V);

    // The camera may sit inside a large dome: then the inner wall is the visible
    // face and the facing test flips, so the shell still lights like a volume.
    float camInside = 0.0;
    if (persp)
    {
        vec3 ce = u._ShieldEye.xyz - center;
        float cl = length(vec3(ce.x / radius, ce.y / (radius * aspectY), ce.z / radius));
        camInside = step(cl, 0.95);
    }
    float side = mix(facing, -facing, camInside);
    if (side <= 0.0)
    {
        discard;
    }
    float ndv = clamp(side, 0.0, 1.0);

    vec3 tint = clamp(u._ShieldE.rgb, 0.0, 1.0);
    vec3 hot = mix(tint, vec3(1.0), 0.42);

    float fresnelPow = max(u._ShieldLook.x, 0.5);
    float rimGain = u._ShieldLook.y;
    float bodyGain = u._ShieldLook.z;
    float baseRing = u._ShieldLook.w;
    float cellsAcross = max(u._ShieldLattice.x, 1.0);
    float lineW = u._ShieldLattice.y;
    float hexGain = u._ShieldLattice.z;
    float facetGain = u._ShieldLattice.w;
    float flowSpeed = u._ShieldFlow.x;
    float sweepSpeed = u._ShieldFlow.y;
    float sweepWidth = max(u._ShieldFlow.z, 0.005);
    float sheenGain = u._ShieldFlow.w;
    float scanGain = u._ShieldTrim.x;

    // ---- large-scale energy flow (3D noise on the shell direction: seamless) ----
    float flow = vnoise3(local * 3.1 + vec3(seed * 1.7, -tn * flowSpeed, seed * 0.7));
    flow = flow * 0.66 + 0.34 * vnoise3(local * 7.3 + vec3(-tn * flowSpeed * 0.6, seed * 0.3, tn * 0.11));
    float breathe = 0.82 + 0.36 * flow;

    // ---- rising latitude sweep band ----
    float sweepY = fract(time * sweepSpeed + seed * 0.19);
    float sweep = gauss((local.y - sweepY) / sweepWidth);

    // ---- geodesic hex lattice (Voronoi cells of an icosahedral grid) ----
    float freq = max(floor(cellsAcross + 0.5), 2.0);
    vec3 cellLocal;
    float en;
    float cellHash;
    icoHex(local, freq, cellLocal, en, cellHash);
    vec3 cellN = normalize(vec3(cellLocal.x, cellLocal.y / aspectY, cellLocal.z));
    // continuous limb factor: the panel lighting must follow the true surface
    // normal, not the quantised cell normal, or the lattice reads as a step.
    float cellFace = ndv;

    float aa = max(fwidth(en), 1e-4) * 1.2;
    float lineW0 = lineW * 2.1;
    float lineMask = 1.0 - smoothstep(lineW0, lineW0 + aa, en);
    float deriv = max(length(dFdx(en)), length(dFdy(en))) / 1.05;
    float legible = 1.0 - smoothstep(0.16, 0.34, deriv);

    // rotating key light -> facet glint sweep across the panels
    float la = time * 0.21 + seed;
    vec3 keyDir = normalize(vec3(cos(la), 0.78, sin(la)));
    // V + keyDir is exactly zero when the eye looks straight against the key
    // light: guard the normalize so that pixel cannot turn into NaN.
    vec3 halfSum = V + keyDir;
    float halfLen = length(halfSum);
    vec3 halfDir = halfLen > 1e-4 ? halfSum / halfLen : vec3(0.0, 1.0, 0.0);
    float glint = pow(max(dot(cellN, halfDir), 0.0), 34.0) * (0.4 + 0.6 * cellHash);

    // =====================================================================
    // Impact pass: additive light from one live hit, on the same shell mesh.
    // =====================================================================
    float impactCode = u._ShieldImpactB.y;
    if (impactCode > 0.5)
    {
        float strength = u._ShieldImpactB.x;
        float istyle = impactCode - 1.0;            // 0 flare, 1 brighten, 2 hex wave, 3 pulse
        float iparam = u._ShieldImpactB.z;
        float iprog = clamp(u._ShieldImpactA.w, 0.0, 1.0);
        vec3 idir = normalize(u._ShieldImpactA.xyz);
        float fade = pow(max(1.0 - iprog, 0.0), max(u._ShieldImpactB.w, 0.5));

        float ang = acos(clamp(dot(local, idir), -1.0, 1.0));   // geodesic angle, radians
        vec3 whiteHot = mix(hot, vec3(1.0), 0.55);
        vec3 imp = vec3(0.0);

        if (istyle < 0.5)
        {
            // Flare: white-hot contact core + a ring running out along the sphere.
            float rr = iprog * 1.25;
            float wdt = 0.040 + 0.060 * iprog;
            float ring = gauss((ang - rr) / wdt);
            float core = gauss(ang / 0.20);
            float coreHot = gauss(ang / 0.085);
            imp = whiteHot * (ring * 1.35 * (0.7 + 0.5 * flow) + core * 0.95 + coreHot * 1.7) * fade;
        }
        else if (istyle < 1.5)
        {
            // Brighten: the struck sector of the shell lights up (half-angle via cos).
            float cosA = dot(local, idir);
            float sector = smoothstep(iparam, mix(iparam, 1.0, 0.45), cosA);
            float rimLift = 0.35 + 0.85 * pow(1.0 - ndv, fresnelPow * 0.7);
            imp = tint * sector * rimLift * (0.9 + 0.35 * flow) * fade;
            imp += hot * sector * hexGain * lineMask * legible * 0.7 * fade;
        }
        else if (istyle < 2.5)
        {
            // Hex wave: panels light up as the geodesic front passes their centre.
            float cang = acos(clamp(dot(cellN, idir), -1.0, 1.0));
            float rr = iprog * 1.25;
            float wave = gauss((cang - rr) / 0.17);
            float wake = gauss((cang - rr) / 0.60) * 0.22;
            float lit = (wave + wake) * (0.40 + 0.60 * cellHash) * legible;
            float hexVis = max(hexGain, 0.35);
            imp = hot * hexVis * (lit * (0.50 + 0.50 * cellFace) * 1.35 + lineMask * wave * 0.75);
            imp += whiteHot * gauss(ang / 0.16) * 0.85;
            imp *= fade;
        }
        else
        {
            // Pulse: one soft surface ring travelling from the contact point out.
            float reach = max(iparam, 0.1);
            float rr = iprog * reach * 1.5708;
            float wdt = 0.11 + 0.06 * iprog;
            float ring = gauss((ang - rr) / wdt);
            float core = gauss((ang - rr * 0.35) / 0.22) * 0.22;
            imp = whiteHot * (ring * 1.00 + core) * fade;
            imp += hot * hexGain * lineMask * legible * ring * 0.6 * fade;
        }

        vec3 outc = 1.0 - exp(-imp * max(strength, 0.0) * alpha * 1.15);
        outColor = vec4(outc, 1.0);
        return;
    }

    // =====================================================================
    // Base pass: the shell surface.
    // =====================================================================
    float inv = 1.0 - ndv;
    float fres = pow(inv, fresnelPow);
    float wing = pow(inv, max(fresnelPow * 0.42, 1.2));
    float wingGain = style > 1.5 && style < 2.5 ? 0.42 : 0.30;

    vec3 lit = vec3(0.0);

    // (a) inner haze so the shell reads as a volume without hiding units
    float bodyProfile = 0.55 + 0.45 * inv;
    float body = bodyGain * bodyProfile * (0.65 + 0.70 * flow);
    lit += tint * body;

    // (b) fresnel rim + wide inner wing
    lit += hot * (fres * rimGain * 1.35 + wing * wingGain * rimGain * 1.5) * breathe;

    // (c) per-surface signature
    if (style < 0.5)
    {
        // Crisp: a clean glass shell with a hard silhouette ridge and a thin
        // white-hot inner core ring — the 3D reading of the 2D crisp ring — plus
        // a slow angular shimmer so the surface does not look frozen.
        // atan(0, 0) is undefined: at the dome apex local.x and local.z are both 0.
        float ang = (local.x * local.x + local.z * local.z) > 1e-12 ? atan(local.x, local.z) : 0.0;
        float drift = 0.86 + 0.14 * sin(ang * 2.0 + time * 0.45) * sin(ang * 3.0 - time * 0.27);
        float ridge = smoothstep(0.90, 0.985, inv);
        float core = gauss((inv - 0.80) / 0.055);
        lit += hot * ridge * 1.50 * drift;
        lit += mix(tint, vec3(1.0), 0.70) * core * 0.80 * drift;
        lit += tint * pow(inv, 2.4) * 0.85 * drift;
    }
    else if (style > 1.5 && style < 2.5)
    {
        // Vanilla (stock-like): the classic translucent energy dome, rebuilt in
        // 3D from the 2D stock radial profile — a narrow bright limb line, a
        // wide soft inner shoulder and a thin haze filling in toward the rim.
        float limb = gauss((inv - 0.90) / 0.085);
        float shoulder = pow(inv, 2.2) * 0.50;
        float haze = 0.03 + 0.26 * pow(inv, 3.5);
        lit += mix(hot, tint, 0.35) * (limb * 1.75 + shoulder) * breathe;
        lit += tint * haze * (0.80 + 0.40 * flow);
    }
    else if (style > 2.5)
    {
        // soap-film iridescence (Bubble / HexBubble)
        float fphase = flow * 1.35 + inv * 1.9 + time * 0.07 + seed;
        vec3 irid = 0.55 + 0.45 * cos(6.2831 * fphase + vec3(0.0, 2.1, 4.2));
        vec3 filmCol = mix(tint, irid, 0.42);
        float band = 0.5 + 0.5 * sin(flow * 7.0 + inv * 9.0 + time * 0.45 + seed);
        float film = pow(inv, 1.25) * (0.22 + 0.78 * band * band) * 0.44;
        lit += filmCol * film;
    }

    // (e) hex lattice: glowing seams + faceted panel fill + key-light glint
    float hexVis = hexGain * legible;
    if (hexGain > 0.01)
    {
        // A personal bubble shell is a real bubble: the net is clearest toward
        // the limb and thins out in front of the wearer so the pawn stays readable.
        float shellGain = 1.0;
        if (kind > 0.5 && style > 2.5)
        {
            shellGain = 0.40 + 0.60 * smoothstep(0.0, 0.55, inv);
        }
        float lineBright = 0.46 + 0.42 * flow + sweep * scanGain * 0.9;
        lit += hot * lineMask * lineBright * 0.62 * hexVis * shellGain;
        float panel = (0.42 + 0.58 * cellHash) * (0.30 + 0.70 * cellFace);
        lit += tint * panel * facetGain * 0.20 * hexVis * shellGain;
        lit += hot * glint * sheenGain * 0.80 * hexVis * shellGain;
    }

    // (f) rising sweep band on every style (lattice styles read it as a scan)
    lit += hot * sweep * scanGain * 0.26 * (0.35 + 0.65 * inv);

    // (g) dome ground-contact ring
    if (kind < 0.5 && baseRing > 0.001)
    {
        float baseBand = exp(-local.y * radius / 0.36) * baseRing;
        lit += hot * baseBand * (0.75 + 0.35 * flow);
    }

    // =====================================================================
    // Break: geodesic fracture tear (mode 1) or per-panel hex dissipate (mode 2)
    // =====================================================================
    float breakMode = u._ShieldC.z;
    if (breakMode > 0.5)
    {
        float b = clamp(u._ShieldC.w, 0.0, 1.0);
        float bright = max(u._ShieldD.w, 0.05);
        float bseed = u._ShieldExtra.x;
        vec3 bdir = normalize(u._ShieldD.xyz);
        float ang = acos(clamp(dot(local, bdir), -1.0, 1.0));
        float d = ang / PI;
        float wob = (vnoise3(local * 5.0 + vec3(bseed, bseed * 0.7, bseed * 1.3)) - 0.5);

        if (breakMode < 1.5)
        {
            // Tear: a jagged crack front walks out from the wound around the shell,
            // leaving a hard fracture edge with a white-hot line along it. The
            // wobble is kept below the crack width so the line stays a line and
            // never folds back into blobs.
            float dd = d + wob * 0.070;
            float front = b * 1.18;
            float cut = smoothstep(front - 0.022, front + 0.008, dd);
            lit *= cut;
            float crack = gauss((dd - front) / 0.016);
            float ember = gauss((dd - front) / 0.070) * 0.30;
            float live = 1.0 - smoothstep(0.86, 1.0, b);
            lit += mix(hot, vec3(1.0), 0.5) * (crack * 2.6 + ember) * live * bright;
        }
        else
        {
            // Hex dissipate: every panel dies as a whole a little later the further
            // it is from the wound; its phase is constant across the panel (cell
            // centre only), so panels switch off cleanly instead of dithering at the
            // front, and the panels at the front flare white-hot before they go.
            float dCell = acos(clamp(dot(cellLocal, bdir), -1.0, 1.0)) / PI;
            float jitter = hash21(vec2(cellHash, bseed * 3.7 + 1.3)) - 0.5;
            float cellPhase = 0.40 * cellHash + 0.60 * dCell + 0.10 * jitter;
            float kill = b * 1.12;
            // Each panel stays whole, then dims over a short span before it
            // dies, so panel death never pops in a single frame.
            float alive = smoothstep(kill - 0.085, kill + 0.005, cellPhase);
            lit *= alive;
            float frontGlow = gauss((cellPhase - kill) / 0.085);
            float live = 1.0 - smoothstep(0.90, 1.0, b);
            lit += mix(hot, vec3(1.0), 0.30) * frontGlow * (0.45 + 0.55 * cellFace) * 1.15 * live * bright;
            lit += hot * lineMask * hexGain * legible * frontGlow * 0.9 * live * bright;
        }

        // The intact part of the shell flares a little brighter while it fails.
        if (breakMode < 1.5)
        {
            lit *= 1.0 + 0.35 * bright * b;
        }
    }

    vec3 outc = 1.0 - exp(-lit * alpha * 1.0);
    outColor = vec4(outc, 1.0);
}