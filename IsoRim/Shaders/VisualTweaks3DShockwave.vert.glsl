#version 450

// IsoRim 3D presenter vertex stage for the explosion shockwave compression
// shell (dome hemisphere, same unit mesh as the M3 shield dome:
// Shield3DMath.BuildDomeMesh).
//
// Mesh contract:
//   location 0 = inPosition (float3)  unit hemisphere: xz radius 1, y in 0..1
//   location 3 = inUv0      (float4)  uv (unused: every feature is evaluated
//                                     from the shell-local direction)
//
// Matrix: Shockwave3DMath.BuildShockMatrix in IsoRim DRAWN space (unit shell
// scaled to frontRadius x frontRadius*heightRatio/squash x frontRadius, placed
// at the blast centre on the ground; wrapped in Api.DrawnMatrix by the
// presenter for stacked floors).

layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 1) in vec3 inNormal; // @vertex Normal required
layout(location = 3) in vec4 inUv0; // @vertex TexCoord0 optional @default = vec4(0.0, 0.0, 0.0, 0.0)

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec3 vLocal;
layout(location = 1) out vec2 vUv;

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

void main()
{
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    gl_Position = uVertex.ViewProj * world;
    vLocal = inPosition;
    vUv = inUv0.xy;
}