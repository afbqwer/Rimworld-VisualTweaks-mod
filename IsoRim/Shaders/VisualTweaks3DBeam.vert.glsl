#version 450

// M1 IsoRim 3D presenter: one camera-facing ribbon per Beam Repeater shot.
//
// Same per-shot parameter layout as Shaders/VisualTweaksBeam.vert.glsl (five
// vec4 per instance in _BeamParams / _BeamB.._BeamF). What changes is how the
// quad reaches the scene:
//
//   * The instance matrix is built in TRUE space by BeamRibbonMath.BuildRibbon:
//     local X = ribbon width (camera-facing side vector, scaled to the auto-fit
//     quad width), local Z = the beam's 3D axis (muzzle height -> impact height,
//     length3D + 2 * pad), then true heights are divided by IsoRim's
//     HeightSquash so the view matrix's Y-squash cancels and the ribbon stands
//     upright in IsoRim's 3D view. The game side additionally wraps the matrix
//     in IsoRim.Api.DrawnMatrix for stacked floors.
//   * Two extra material constants tell the fragment stage the true-space
//     orientation of the ribbon so its impact splash (a short world-vertical
//     flare built in the redesigned 3D fragment shader) stays upright from
//     every camera yaw and pitch:
//       _BeamAxis   world axis xyz (unit), w = length3D (cells)  [also _BeamB.x]
//       _BeamSide   world side xyz (unit), w = quad width (cells) [also _BeamC.y]
//   * vCrossPerp carries the horizontal unit direction perpendicular to the
//     beam's ground trace (kept for effects that need a ground-plane basis).
//
// The offline lab (Tools/IsoRimLab) compiles this exact source with LAB_SHIM
// defined: the Vulkan push-constant block becomes a std140 uniform block (GL
// has no push constants) and its GLSL preprocessor strips the `set =` qualifiers.
//
// The storage buffer is declared in the fragment shader as well even though it
// does not read it: Waylith builds the material descriptor set from the
// fragment source, so without those declarations the bindings would not exist.

#ifdef INSTANCED
#include "InstanceTransforms.glsl"

layout(std430, set = 2, binding = 3) readonly buffer _BeamParams
{
    vec4 beamParams[];
};
#endif

layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 3) in vec4 inUv0; // @vertex TexCoord0 optional @default = vec4(0.0, 0.0, 0.0, 0.0)

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec2 vUv;
layout(location = 1) out vec4 vBeamB;  // length3D (cells), seed, t (0..1), age (seconds)
layout(location = 2) out vec4 vBeamC;  // intensity, quad width (cells), pad (cells), alpha
layout(location = 3) out vec4 vBeamD;  // world direction x, z (unit), sustain flag, width scale
layout(location = 4) out vec4 vBeamE;  // virtual-edge fade start, end, spikeByT flag, cross-section style code
layout(location = 5) out vec4 vBeamF;  // per-instance beam hue r, g, b, useCore flag
layout(location = 6) out vec2 vCrossPerp; // horizontal unit direction perpendicular to the beam ground trace
layout(location = 7) out vec4 vAxis;   // world beam axis xyz (unit), w = length3D
layout(location = 8) out vec4 vSide;   // world ribbon side xyz (unit), w = quad width

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

// Only used by the non-instanced fallback. The declaration must match the
// fragment block exactly so both stages agree on the material set layout.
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
    vec4 _BeamAxis;  // @default = vec4(0.0, 0.0, 1.0, 1.0)
    vec4 _BeamSide;  // @default = vec4(1.0, 0.0, 0.0, 1.0)
} u;

void main()
{
#ifdef INSTANCED
    vec4 world = instanceTransforms[gl_InstanceIndex] * vec4(inPosition, 1.0);
    vBeamB = beamParams[gl_InstanceIndex * 5];
    vBeamC = beamParams[gl_InstanceIndex * 5 + 1];
    vBeamD = beamParams[gl_InstanceIndex * 5 + 2];
    vBeamE = beamParams[gl_InstanceIndex * 5 + 3];
    vBeamF = beamParams[gl_InstanceIndex * 5 + 4];
#else
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    vBeamB = u._BeamB;
    vBeamC = u._BeamC;
    vBeamD = u._BeamD;
    vBeamE = u._BeamE;
    vBeamF = u._BeamF;
#endif

    gl_Position = uVertex.ViewProj * world;
    vUv = inUv0.xy;

    // Horizontal perpendicular to the beam's ground trace (handedness does not
    // matter: consumers only use squares).
    vec2 dir = vBeamD.xy;
    float dl = length(dir);
    vCrossPerp = dl > 1e-3 ? vec2(-dir.y, dir.x) / dl : vec2(1.0, 0.0);
    vAxis = u._BeamAxis;
    vSide = u._BeamSide;
}