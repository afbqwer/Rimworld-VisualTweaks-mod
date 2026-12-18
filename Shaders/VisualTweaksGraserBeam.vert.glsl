#version 450

// One quad per Beam Graser sweep (driven by the vanilla Mote_GraserBeamBase).
//
// Mirrors the pulse beam layout: the instance matrix stretches a 1x1 plane10 to
// (quad width, 1, beam length + 2 * pad), local +Z pointing from the muzzle
// towards the sweep head. Per-instance values ride in the _BeamParams storage
// buffer (five vec4 per instance, written by GraserBeamRenderer); the
// non-instanced variant reads the _BeamB.._BeamF material uniforms instead.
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

layout(push_constant) uniform Push { mat4 modelMatrix; } push;

layout(location = 0) out vec2 vUv;
layout(location = 1) out vec4 vBeamB;  // length (cells), seed, age (seconds), alpha (Mote.Alpha)
layout(location = 2) out vec4 vBeamC;  // intensity, quad width (cells), pad (cells), cloud style flag
layout(location = 3) out vec4 vBeamD;  // world direction x, z (unit), unused, width scale
layout(location = 4) out vec4 vBeamE;  // core colour rgb (beam instance colour), unused
layout(location = 5) out vec4 vBeamF;  // virtual-edge fade length at start, at end, core/sheath width boost, unused

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;     // @default = vec4(0.85, 3.0, 1.0, 0.0)
    vec4 _BeamD;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamE;     // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamF;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _Shape;     // @default = vec4(0.055, 0.11, 0.30, 0.8)
    vec4 _Flow;      // @default = vec4(8.0, 2.6, 2.6, 0.5)
    vec4 _Sustain;   // @default = vec4(0.30, 0.10, 3.0, 0.8)
    vec4 _TimeK;     // @default = vec4(8.0, 0.75, 0.0, 0.0)
    vec4 _Gain;      // @default = vec4(0.90, 0.50, 1.0, 1.0)
    vec4 _Ends;      // @default = vec4(0.30, 0.40, 0.65, 1.0)
    vec4 _Arc;       // @default = vec4(0.50, 0.035, 0.35, 1.2)
    vec4 _HaloColor; // @default = vec4(1.0, 0.36, 0.18, 1.0)
    vec4 _Cloud;     // @default = vec4(0.35, 0.45, -4.0, 3.0)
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
