#version 450

// One small ground quad per residual heat mark deposited by the Beam Graser's
// sweep head (see GraserHeatRenderer). The quad's instance matrix / model
// matrix is a square of size 4.8 * heat mark radius centred on the mark, so
// vUv maps straight to the local offset from the mark's centre; per-mark data
// (age seconds, seed) rides in _HeatParams (one vec4 per instance) or the
// _HeatA material uniform on the small-count path.

#ifdef INSTANCED
#include "InstanceTransforms.glsl"

layout(std430, set = 2, binding = 3) readonly buffer _HeatParams
{
    vec4 heatParams[];
};
#endif

layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 3) in vec4 inUv0; // @vertex TexCoord0 optional @default = vec4(0.0, 0.0, 0.0, 0.0)

layout(push_constant) uniform Push { mat4 modelMatrix; } push;

layout(location = 0) out vec2 vUv;
layout(location = 1) out vec4 vHeatA;  // age (seconds), seed, size scale, unused

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _HeatA; // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _HeatK; // @default = vec4(0.24, 1.4, 0.55, 0.0)
} u;

void main()
{
#ifdef INSTANCED
    vec4 world = instanceTransforms[gl_InstanceIndex] * vec4(inPosition, 1.0);
    vHeatA = heatParams[gl_InstanceIndex];
#else
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    vHeatA = u._HeatA;
#endif

    gl_Position = uVertex.ViewProj * world;
    vUv = inUv0.xy;
}
