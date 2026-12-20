#version 450

// Fully procedural beam visual for the Beam Repeater. No texture is sampled and
// no scene grab is needed: the whole beam is an analytic distance field plus 1D
// value noise plus a time envelope. Ported from Tools/BeamPreview.html; the
// preview's beamLight() is this main() with world-space coordinates, while the
// game derives the beam-local coordinates from the quad's UVs:
//
//   along   = -pad + vUv.y * (length + 2 * pad)   0 at the muzzle anchor, length at the target
//   lateral = (vUv.x - 0.5) * quad width          0 on the beam axis
//
// The quad's matrix stretches a 1x1 plane10 to (quad width, 1, length + 2 * pad)
// with local +Z pointing from the muzzle to the target, so vUv.y runs along the
// beam. The quad is auto-fitted in BeamLayer from the visible radii (halo,
// impact flare, muzzle flare); the soft edge fades below only guard the extreme
// tails.
//
// The baseline cross-section is a narrow white-hot core plus the soft coloured
// halo and bloom. Configured third-party pulse defs can opt into one of two
// alternate cross-sections via vBeamE.w (the cross-section style code):
//   1 = "sandwich": a saturated mid sheath and darker same-hue outer rim are
//       added around the core. This follows the core / coloured band / dark
//       rim structure of the Fray dvd_LaserFlareA / dvd_SniperFlareA sprites,
//       not FastBulletBeamA's wide desaturated smoke jacket (which would turn
//       muddy under additive light).
//   2 = "hollow": the beam axis stays dark (only a very faint inner filament)
//       and the light is carried by two bright rails on either side plus a
//       coloured outer halo, matching edge-lit sprites such as Moyo2's laminar
//       field colider (black centre, cyan-blue edges). The additive shader
//       cannot truly emit "black", so the dark centre is the unlit background
//       with every cross-section term carved out around the axis.
// Vanilla pulse beams, VGE and VEF lasers leave the code at 0 and keep the
// original two-layer look. Because the ShaderDef is additive, the sandwich
// rim forms a relative dark band by carving the halo under it, not by truly
// subtracting from the background.
//
// The beam is a hitscan: there is no travel front. Every frame the whole path
// from muzzle to target is lit; the temporal envelope is a sharp attack at
// t = 0 plus a smooth decay. The effect is straight and symmetric — no lateral
// jitter, no arc filaments, no per-frame random flicker — so it reads as a
// laser pulse rather than an electric arc.
//
// Per-shot data arrives through the vertex stage:
//   vBeamB  length (cells), seed, t (0..1), age (seconds)
//   vBeamC  intensity, quad width (cells), pad (cells), alpha (fade envelope)
//   vBeamD  world direction (dir.x, dir.z), sustain flag, width scale — the
//           world direction drives the world-axis aligned impact cross; sustain
//           (1 for any long-hold beam) holds the envelope at full strength
//           instead of decaying over t (used by sustained-beam fallbacks and
//           third-party lasers); width scale widens every lateral / radial
//           size for wide ship beams (1 for the pulse beam)
//   vBeamE  virtual-edge fade length at the start anchor, at the end anchor,
//           spike-clock flag (1 = normalised t), cross-section style code
//           (0 = default two-layer pulse, 1 = sandwich sheath + dark rim,
//           2 = hollow dark core with bright edge rails + coloured halo).
//           Edge fades are non-zero only for a VGE beam leaving or entering
//           across the map border: the beam fades to zero at that anchor and
//           the flare on that side (muzzle / impact cross) is suppressed —
//           maps without an edge cover (space) see a soft dissolve past the
//           border, clipped maps hide the faded tail under the edge cover.
//   vBeamF  per-instance beam hue (r, g, b) and its enable flag (w) — set
//           only by third-party beams that carry their own hue (VEF/VWEL
//           lasers, sampled from the saturated fringe of the def texture).
//           The hue drives the halo directly; the core is a brightened version
//           of it. When w = 0 the material palette below is used and native
//           beams look exactly as before.
//
// Material constants (shared by every shot, set from VisualTweaksSettings):
//   _Shape      core width, halo width, modulation, energy frequency
//   _Flow       energy speed, pulse spacing, pulse speed, pulse amount
//   _TimeK      decay power, flash boost, unused, unused
//   _Gain       core gain, halo gain, muzzle gain, impact gain
//   _Ends       muzzle radius, impact radius, flare length, flare width
//   _Arc        impact cross radius, arm width, flicker, gain (pulse constants)
//   _CoreColor  white-hot core colour
//   _SheathColor coloured middle-band colour (sandwich instances)
//   _OuterColor dark same-hue outer-rim colour (carves the halo underneath to
//               approximate the dark edge in the Fray laser sprites)
//   _HaloColor  coloured halo colour
//   _Sheath     sheath half-width (cells), sheath gain, outer-rim half-width
//               (cells), outer-rim gain — used only by sandwich instances
//
// _BeamB / _BeamC / _BeamD / _BeamE / _BeamF are only read by the non-instanced
// fallback path in the vertex shader; the declarations must stay in sync
// between stages.
//
// Output is additive (the ShaderDef uses queue 3179, above vanilla's multiply
// shadows and fog of war, below darkness): rgb carries the light, alpha 1 keeps
// SRC_ALPHA, ONE from scaling it back.

#ifdef INSTANCED
#include "InstanceTransforms.glsl"

layout(std430, set = 2, binding = 3) readonly buffer _BeamParams
{
    vec4 beamParams[];
};
#endif

layout(location = 0) in vec2 vUv;
layout(location = 1) in vec4 vBeamB;
layout(location = 2) in vec4 vBeamC;
layout(location = 3) in vec4 vBeamD;
layout(location = 4) in vec4 vBeamE;
layout(location = 5) in vec4 vBeamF;  // per-instance core colour r, g, b, useCore flag

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;     // @default = vec4(1.0, 1.97, 1.11, 0.0)
    vec4 _BeamD;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamE;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _BeamF;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _Shape;     // @default = vec4(0.04, 0.18, 0.35, 0.9)
    vec4 _Flow;      // @default = vec4(5.0, 3.0, 2.5, 0.35)
    vec4 _TimeK;     // @default = vec4(1.8, 0.9, 0.0, 0.0)
    vec4 _Gain;      // @default = vec4(1.6, 1.0, 1.0, 1.0)
    vec4 _Ends;      // @default = vec4(0.24, 0.34, 0.65, 1.1)
    vec4 _Arc;       // @default = vec4(0.42, 0.032, 0.25, 1.2)
    vec4 _CoreColor; // @default = vec4(0.90, 0.98, 1.0, 1.0)
    vec4 _SheathColor; // @default = vec4(0.985, 0.69, 0.46, 1.0)
    vec4 _OuterColor;  // @default = vec4(0.34, 0.13, 0.08, 1.0)
    vec4 _HaloColor; // @default = vec4(0.14, 0.55, 1.0, 1.0)
    vec4 _Sheath;    // @default = vec4(0.105, 1.0, 0.20, 1.0)
} u;

float hash11(float p)
{
    p = fract(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return fract(p);
}

// 1D value noise, smooth interpolation.
float vnoise1(float x)
{
    float i = floor(x);
    float f = fract(x);
    float u = f * f * (3.0 - 2.0 * f);
    return mix(hash11(i), hash11(i + 1.0), u);
}

// Flatter-than-Gaussian profile used for the coloured sheath / dark rim so the
// layers read as distinct bands instead of one smooth glow.
float superGaussian(float x, float w, float p)
{
    float q = max(abs(x) / max(w, 1e-5), 1e-4);
    return exp(-pow(q, p));
}

void main()
{
    float lengthT = max(vBeamB.x, 1e-3);
    float seed = vBeamB.y;
    float t = vBeamB.z;
    float age = vBeamB.w;
    float gain = vBeamC.x;
    float quadW = vBeamC.y;
    float pad = max(vBeamC.z, 0.0);
    float alpha = clamp(vBeamC.w, 0.0, 1.0);
    float sustain = vBeamD.z > 0.5 ? 1.0 : 0.0;
    float widthScale = vBeamD.w > 0.0 ? vBeamD.w : 1.0;
    // Per-instance cross-section style: only XML-configured third-party defs
    // set it. Vanilla pulses / VGE / VEF lasers leave it 0, so their original
    // two-layer look is untouched (sheath/outer/hollow terms stay zero).
    // 1 = sandwich sheath + dark rim, 2 = hollow dark core with edge rails.
    float crossStyle = vBeamE.w;
    float sandwich = (crossStyle > 0.5 && crossStyle < 1.5) ? 1.0 : 0.0;
    float hollow = crossStyle > 1.5 ? 1.0 : 0.0;
    float sheathW0 = max(u._Sheath.x * widthScale, 0.0);
    float sheathGain = max(u._Sheath.y, 0.0);
    float outerW0 = max(u._Sheath.z * widthScale, sheathW0 * 1.08);
    float outerGain = max(u._Sheath.w, 0.0);
    float startEdgeFade = max(vBeamE.x, 0.0);
    float endEdgeFade = max(vBeamE.y, 0.0);
    bool spikeByT = vBeamE.z > 0.5;
    float startFlare = startEdgeFade > 0.0 ? 0.0 : 1.0;
    float endFlare = endEdgeFade > 0.0 ? 0.0 : 1.0;
    float halfW = quadW * 0.5;

    // Native pulses and VGE beams keep the material palette (useCore = 0).
    // Third-party lasers (VEF/VWEL) carry their own per-instance hue, sampled
    // from the saturated fringe of the beam texture. That hue drives the halo
    // directly (a red beam glows red); the core is a bright, near-white version
    // of the same hue so the hot centre still reads as white-hot.
    vec3 beamHue = clamp(vBeamF.rgb, 0.0, 1.0);
    vec3 coreColor = vBeamF.w > 0.5 ? mix(beamHue, vec3(1.0), 0.55) : u._CoreColor.rgb;
    vec3 sheathColor = vBeamF.w > 0.5
        ? mix(beamHue, vec3(1.0), 0.16)
        : u._SheathColor.rgb;
    vec3 outerColor = vBeamF.w > 0.5
        ? mix(beamHue * 0.24, vec3(0.10, 0.08, 0.07), 0.35)
        : u._OuterColor.rgb;
    vec3 haloColor = vBeamF.w > 0.5 ? beamHue : u._HaloColor.rgb;

    // Hollow dark-core palette: normalise the (often dim) sampled hue to full
    // brightness, then split it into a hot cyan-white rail colour and a
    // blue-shifted outer halo colour — a black-centre beam still needs bright
    // edges and a coloured glow to read against terrain.
    vec3 baseHue = vBeamF.w > 0.5 ? beamHue : u._HaloColor.rgb;
    float baseMax = max(max(baseHue.r, baseHue.g), max(baseHue.b, 1e-4));
    vec3 hollowHue = baseHue / baseMax;
    vec3 railColor = mix(hollowHue, vec3(1.0), 0.34);
    vec3 hollowHaloColor = mix(hollowHue, vec3(0.16, 0.45, 1.0), 0.42);
    if (hollow > 0.5)
    {
        coreColor = railColor;
        haloColor = hollowHaloColor;
    }

    float along = -pad + vUv.y * (lengthT + 2.0 * pad);
    float lateral = (vUv.x - 0.5) * quadW;

    // Soft fade so the outer glow never ends on a hard quad edge. The quad is
    // auto-fit from the effect radii, so these only touch the extreme tails and
    // act as a guard if a parameter is pushed far.
    float edge = 1.0 - smoothstep(halfW * 0.86, halfW, abs(lateral));
    float endFade = smoothstep(-pad, -pad + 0.2, along)
                  * (1.0 - smoothstep(lengthT + pad - 0.2, lengthT + pad, along));
    // Virtual map-edge fade: dissolve the beam along its length toward the
    // extended endpoint so a map without an edge cover sees it fade instead of
    // a hard end or a floating flare.
    float edgeFade = 1.0;
    if (startEdgeFade > 0.0)
        edgeFade *= smoothstep(0.0, startEdgeFade, along);
    if (endEdgeFade > 0.0)
        edgeFade *= 1.0 - smoothstep(lengthT - endEdgeFade, lengthT, along);
    gain *= edge * endFade * edgeFade * alpha;
    if (gain <= 0.0)
    {
        outColor = vec4(0.0);
        return;
    }

    // ---- temporal envelope: instant full-length beam, sharp attack ---------
    // Pulse (sustain 0): sharp attack at t = 0 plus a smooth decay over its
    // short life. Sustained (sustain 1): attack on the absolute age, then hold
    // at full strength; fade in / out comes from the Mote's Alpha envelope
    // folded into gain above, not from t.
    // hold = 1 only for a genuine sustained beam. VEF lasers are flagged
    // spikeByT: their life is many seconds but they must read as a short pulse,
    // so every seconds-based "hold" branch is disabled for them.
    float hold = sustain * (spikeByT ? 0.0 : 1.0);
    float attack = mix(smoothstep(0.0, 0.025, t), smoothstep(0.0, 0.06, age), hold);
    // Decay keys on sustain, NOT hold: a VEF laser has sustain=1 but spikeByT=1,
    // so it needs decay=1 (no pulse taper) while its spike/muzzle/impact stay in
    // pulse form. VEF's own Opacity envelope, already folded into alpha above,
    // is then the single fade. Using hold here would taper the beam twice and
    // make it die faster than VEF's lifetime and shape intend.
    float decay = mix(pow(max(1.0 - t, 0.0), u._TimeK.x), 1.0, sustain);
    float env = attack * decay;
    // Coherent white-hot spike at the start of the shot, not per-frame flicker.
    // The sustained beam keys it to real seconds so it is a brief ignition pop
    // instead of a fraction of the long hold.
    // VEF lasers set spikeByT: a sustained beam whose life is many seconds
    // would otherwise keep the seconds-based ignition swell alive long enough
    // to read as a permanently fat beam. Clocking it on normalised t gives
    // them the same quick, tapering ignition as the short pulse beam.
    float spikeClock = spikeByT ? t : mix(t, age, sustain);
    float spike = u._TimeK.y * exp(-spikeClock * 12.0);
    float bodyEnergy = 1.0 + spike;

    // ---- coherent longitudinal structure -----------------------------------
    // Smooth value noise only: low frequency, slow drift. No per-tick random
    // crackle, no lateral jitter, no detached arc filaments.
    float nLow = vnoise1(along * u._Shape.w - age * u._Flow.x + seed * 17.0);
    float nHigh = vnoise1(along * u._Shape.w * 2.3 - age * u._Flow.x * 1.4 + seed * 31.0 + 5.0);
    float energy = 1.0 + (nLow - 0.5) * 2.0 * u._Shape.z
                       + (nHigh - 0.5) * u._Shape.z * 0.5;
    energy = max(energy, 0.15);

    // Soft energy pulses drifting from muzzle to target.
    float spacing = max(u._Flow.y, 0.2);
    float pp = fract(along / spacing - age * u._Flow.z + seed * 0.7);
    float pq = (pp - 0.5) / 0.22;
    float pulse = exp(-pq * pq);
    energy *= 1.0 + pulse * u._Flow.w * 0.6;

    // ---- emitter flare: widen and fade the body out of the muzzle glow ------
    // The beam does not start as a constant-width line glued to a disc: near
    // the muzzle its cross-section fans out and its intensity ramps up from 0
    // over roughly flareLen cells, so the emitter reads as the source.
    float alongP = max(along, 0.0);
    float flareLen = max(u._Ends.z, 1e-3);
    float flareAmt = exp(-alongP / flareLen);
    float emerge = 1.0 - exp(-alongP / (flareLen * 0.30));

    // ---- cross-section: core -> coloured sheath -> dark outer rim -> halo ---
    float coreW = u._Shape.x * widthScale * (0.94 + 0.12 * nLow)
                * (1.0 + spike * 0.25) * (1.0 + flareAmt * u._Ends.w);
    float core = exp(-(lateral * lateral) / max(coreW * coreW, 1e-7));
    float hot = exp(-(lateral * lateral) / max(coreW * coreW * 0.30, 1e-8));

    float haloW = u._Shape.y * widthScale * (0.94 + 0.12 * nLow)
                * (1.0 + flareAmt * u._Ends.w * 0.85);
    float halo = exp(-(lateral * lateral) / max(haloW * haloW, 1e-7));
    float bloom = exp(-(lateral * lateral) / max(haloW * haloW * 4.5, 1e-7));

    // Sandwich layers, modelled after the Fray laser textures dvd_LaserFlareA /
// dvd_SniperFlareA: a narrow white-hot core, a saturated middle band with a
// fairly flat top, then a darker same-hue outer rim that separates the beam
// from the soft halo. The additive renderer cannot truly darken the background,
// so the rim carves the halo underneath and adds a dim colour band; this reads
// as a relative dark edge without copying FastBulletBeamA's grey-black casing.
    float sheathW = sheathW0 * (0.94 + 0.12 * nLow)
                  * (1.0 + flareAmt * u._Ends.w * 0.85);
    float outerW = outerW0 * (0.94 + 0.12 * nLow)
                 * (1.0 + flareAmt * u._Ends.w * 0.55);
    float sheathRaw = superGaussian(lateral, sheathW, 3.2);
    float sheathCut = superGaussian(lateral, coreW * 1.85, 2.2);
    float sheathBand = max(sheathRaw - 0.92 * sheathCut, 0.0) * sandwich;
    float outerEdgeW = max(sheathW, 1e-3);
    float outerBand = superGaussian(lateral, outerW, 2.6)
                    * smoothstep(0.78 * outerEdgeW, 1.10 * outerEdgeW, abs(lateral))
                    * sandwich;

    // Hollow dark-core layers (style 2): the axis is carved out of every
    // cross-section term, two bright rails sit just outside the core radius
    // (scale with the core-width setting so they stay proportional), and a
    // blue halo wraps around them. A very faint central filament keeps the
    // beam readable as a solid tube without lighting up the centre.
    float railOff = max(u._Shape.x * 1.45 * widthScale, 0.006)
                  * (0.94 + 0.12 * nLow)
                  * (1.0 + flareAmt * u._Ends.w * 0.55);
    float railW = max(u._Shape.x * 0.34 * widthScale, 0.003)
                * (0.94 + 0.12 * nHigh);
    float railD = abs(lateral) - railOff;
    float rail = exp(-(railD * railD) / max(railW * railW, 1e-8));
    float railHot = exp(-(railD * railD) / max(railW * railW * 0.32, 1e-8));
    float hollowCut = 1.0 - exp(-(lateral * lateral) / max(railOff * railOff * 0.52, 1e-7));
    float hollowHaloW = haloW * 0.85;
    float hollowHalo = exp(-(lateral * lateral) / max(hollowHaloW * hollowHaloW, 1e-7)) * hollowCut;
    float hollowBloom = exp(-(lateral * lateral) / max(hollowHaloW * hollowHaloW * 2.8, 1e-7)) * hollowCut;
    float centerThread = exp(-(lateral * lateral) / max(railW * railW * 0.9, 1e-8));

    // Core lives only between muzzle (along 0) and target (along length). The
    // wide halo / bloom wraps softly past both ends over ~1.9 haloW.
    // The core ends with a tiny rounded tip just past the target (~0.22
    // impactSize, about 0.075 cells) instead of a blunt 0.02-cell cut. The
    // impact flare decays faster than the beam body, so late in the shot that
    // cut was fully exposed; a short tip is enough to round it off.
    float coreTail = max(u._Ends.y * widthScale * 0.22, 0.05);
    float spanCore = smoothstep(0.0, 0.02, along)
                   * (1.0 - smoothstep(lengthT - 0.02, lengthT + coreTail, along));
    float wideFade = max(haloW * 1.9, 0.1);
    float spanWide = smoothstep(-wideFade, 0.0, along)
                   * (1.0 - smoothstep(lengthT, lengthT + wideFade, along));
    float bodyCore = spanCore * env * emerge;
    float bodyWide = spanWide * env;

    float solid = 1.0 - hollow;
    vec3 col = vec3(0.0);
    col += coreColor * (core * 0.85 + hot * 0.90) * u._Gain.x
         * bodyEnergy * energy * bodyCore * solid;
    col += sheathColor * sheathBand * sheathGain
         * (1.0 + pulse * u._Flow.w * 0.18) * bodyEnergy * energy * bodyCore;
    col += outerColor * outerBand * outerGain
         * bodyEnergy * mix(1.0, energy, 0.55) * bodyCore;
    // Carve the outer halo under the dark rim so the broad glow does not wash
    // the sandwich edge away.
    float haloCarve = 1.0 - 0.88 * outerBand;
    col += haloColor * (halo + bloom * 0.28) * haloCarve * u._Gain.y
         * (1.0 + pulse * u._Flow.w * 0.25) * bodyEnergy * energy * bodyWide * solid;
    // Hollow dark-core body: bright edge rails + faint axis filament + blue halo.
    col += railColor * (rail * 0.95 + railHot * 0.45) * u._Gain.x
         * bodyEnergy * energy * bodyCore * hollow;
    col += railColor * centerThread * 0.08 * u._Gain.x
         * bodyEnergy * energy * bodyCore * hollow;
    col += haloColor * (hollowHalo + hollowBloom * 0.22) * u._Gain.y
         * (1.0 + pulse * u._Flow.w * 0.25) * bodyEnergy * energy * bodyWide * hollow;

    // ---- muzzle flash: brief radial bloom at the emitter --------------------
    float mR = max(u._Ends.x * widthScale, 0.02);
    vec2 mrel = vec2(along - 0.02, lateral);
    float md2 = dot(mrel, mrel);
    // Pulse flash fades quickly; a sustained beam keeps a steady emitter glow
    // (plus a short stronger ignition flare) for as long as it holds.
    float muzzleT = attack * mix(exp(-t * 7.0), 0.4 + 0.6 * exp(-age * 8.0), hold)
                  * startFlare;
    float muzzle = exp(-md2 / (mR * mR)) * muzzleT;
    float muzzleWide = exp(-md2 / max(mR * mR * 3.2, 1e-6)) * muzzleT;
    float muzzleCore = exp(-md2 / (mR * mR * 0.12)) * muzzleT;
    col += haloColor * (muzzle * 0.70 + muzzleWide * 0.35) * u._Gain.z;
    col += coreColor * muzzleCore * 1.15 * u._Gain.z;

    // ---- impact flare: radial glow + world-aligned white cross flash ---------
    // The cross arms follow the world axes (map X / Z = screen horizontal /
    // vertical), not the beam direction: no matter where the beam points the
    // "+" stays upright. vBeamD carries the beam's world direction, so the
    // beam-local offset from the impact point is converted back to world xz.
    // A sustained beam keeps its impact flare and world-axis cross alive for
    // the whole hold (its flicker still comes from age below).
    float impactT = attack * mix(pow(max(1.0 - t, 0.0), 2.2), 1.0, hold) * endFlare;
    float iR = max(u._Ends.y * widthScale, 0.04) * mix(0.90 + 0.35 * t, 1.05, hold);
    vec2 irel = vec2(along - lengthT, lateral);
    float id2 = dot(irel, irel);
    float impact = exp(-id2 / (iR * iR));
    float impactCore = exp(-id2 / (iR * iR * 0.12));
    col += haloColor * impact * impactT * u._Gain.w;
    col += coreColor * impactCore * impactT * 1.25 * u._Gain.w;

    // The quad is yaw-rotated by AngleAxis(rotation, up); under Unity's
    // left-handed yaw, local +X (= lateral, uv.x - 0.5) maps to the world
    // right vector (wdir.y, -wdir.x), NOT (-wdir.y, wdir.x). Using the wrong
    // handedness mirrors the offset across the beam axis, which turns the
    // world-axis cross into a cross rotated by 2 * beam angle.
    vec2 wdir = vBeamD.xy;
    vec2 wperp = vec2(wdir.y, -wdir.x);
    vec2 hw = irel.x * wdir + irel.y * wperp;
    float hx2 = hw.x * hw.x;
    float hz2 = hw.y * hw.y;
    float aR = max(u._Arc.x * widthScale, 0.02);
    float aW = max(u._Arc.y * widthScale, 0.004);
    float flick = 1.0 + (vnoise1(age * 26.0 + seed * 37.0) - 0.5) * 2.0 * u._Arc.z;
    float arcCore = exp(-(hx2 + hz2) / (aR * aR * 0.06));
    float crossH = exp(-hz2 / (aW * aW)) * exp(-hx2 / (aR * aR * 0.55));
    float crossV = exp(-hx2 / (aW * aW)) * exp(-hz2 / (aR * aR * 0.55));
    float arc = (arcCore * 1.25 + (crossH + crossV) * 0.85) * flick * u._Arc.w;
    col += vec3(1.00, 0.98, 0.94) * arc * env * endFlare * u._Gain.w;

    outColor = vec4(clamp(col * gain, 0.0, 1.0), 1.0);
}
