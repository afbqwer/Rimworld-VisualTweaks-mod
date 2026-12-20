#version 450

// One quad per Beam Repeater shot.
//
// Mirrors the spark / building-impact layout: the instance matrix carries the
// world transform — quad width x 1 x (length + 2 * pad), with local +Z
// pointing from the muzzle anchor to the target — and the per-shot parameters
// ride in the _BeamParams storage buffer (five vec4 per instance, written by
// BeamRenderer). The non-instanced variant is kept for the small-count path
// and reads the _BeamB / _BeamC / _BeamD / _BeamE / _BeamF material uniforms
// instead.
//
// The storage buffer is declared in the fragment shader as well even though it
// does not read it: Waylith builds the material descriptor set from the
// fragment source, so without those declarations the bindings would not exist.
// This mirrors Mote.vert / Mote.frag in the vanilla shaders.

#ifdef INSTANCED
#include "InstanceTransforms.glsl"

layout(std430, set = 2, binding = 3) readonly buffer _BeamParams
{
    vec4 beamParams[];
};
#endif

layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 3) in vec4 inUv0; // @vertex TexCoord0 optional @default = vec4(0.0, 0.0, 0.0, 0.0)

layout(push_constant) uniform Push { mat4 modelMatrix; } push;

layout(location = 0) out vec2 vUv;
layout(location = 1) out vec4 vBeamB;  // length (cells), seed, t (0..1), age (seconds)
layout(location = 2) out vec4 vBeamC;  // intensity, quad width (cells), pad (cells), alpha
layout(location = 3) out vec4 vBeamD;  // world direction x, z (unit), sustain flag, width scale
layout(location = 4) out vec4 vBeamE;  // virtual-edge fade start, end, spikeByT flag, cross-section style code
layout(location = 5) out vec4 vBeamF;  // per-instance beam hue r, g, b, useCore flag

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
}
