#version 450

// One quad per vanilla CompOrbitalBeam strike.
//
// Mirrors the pulse / Graser beam layout: the instance matrix stretches a
// 1x1 plane10 to (quad width, 1, beam length + 2 * pad), local +Z pointing
// from the sky entry toward the impact. Per-instance values ride in the
// _BeamParams storage buffer (six vec4 per beam, written by
// OrbitalBeamRenderer); the non-instanced variant reads the _BeamB.._BeamG
// material uniforms instead.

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
layout(location = 1) out vec4 vBeamB;  // length (cells), seed, age (seconds), alpha
layout(location = 2) out vec4 vBeamC;  // intensity, quad width (cells), pad (cells), original length
layout(location = 3) out vec4 vBeamD;  // head along, Props.width, landing flash, flow speed
layout(location = 4) out vec4 vBeamE;  // core colour rgb, unused
layout(location = 5) out vec4 vBeamF;  // halo colour rgb, unused
layout(location = 6) out vec4 vBeamG;  // sky-side extension, start-edge fade, unused

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;     // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;     // @default = vec4(1.0, 3.0, 1.0, 0.0)
    vec4 _BeamD;     // @default = vec4(0.0, 8.0, 0.0, 1.0)
    vec4 _BeamE;     // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamF;     // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamG;     // @default = vec4(0.0, 0.0, 0.0, 0.0)
} u;

void main()
{
#ifdef INSTANCED
    vec4 world = instanceTransforms[gl_InstanceIndex] * vec4(inPosition, 1.0);
    vBeamB = beamParams[gl_InstanceIndex * 6];
    vBeamC = beamParams[gl_InstanceIndex * 6 + 1];
    vBeamD = beamParams[gl_InstanceIndex * 6 + 2];
    vBeamE = beamParams[gl_InstanceIndex * 6 + 3];
    vBeamF = beamParams[gl_InstanceIndex * 6 + 4];
    vBeamG = beamParams[gl_InstanceIndex * 6 + 5];
#else
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    vBeamB = u._BeamB;
    vBeamC = u._BeamC;
    vBeamD = u._BeamD;
    vBeamE = u._BeamE;
    vBeamF = u._BeamF;
    vBeamG = u._BeamG;
#endif

    gl_Position = uVertex.ViewProj * world;
    vUv = inUv0.xy;
}
