#version 450

// IsoRim 3D presenter vertex stage for the shield hit ripple (M5 / 受击涟漪).
//
// Mesh contract (Shield3DMath.BuildDomeMesh / BuildBubbleMesh, the same unit
// shell meshes the M3 shield shell uses):
//   location 0 = inPosition (float3)  unit shell: hemisphere y in 0..1 (dome)
//                                     or full sphere y in -1..1 (personal bubble)
//   location 1 = inNormal   (float3)  outward unit normal == position on the unit shell
//   location 3 = inUv0      (float4)  uv (unused: everything is evaluated from
//                                     the shell-local direction)
//
// Matrix: ShieldRipple3DMath.BuildRippleMatrix in IsoRim DRAWN space (unit shell
// scaled to radius x radius*aspectY/squash x radius at the shell centre; wrapped
// in Api.DrawnMatrix by the presenter for stacked floors).
//
// Everything else is evaluated in TRUE space inside the fragment stage from the
// unit-shell direction vLocal (no squash anywhere in the geodesic / lens math),
// so the ripple is a ring on the real 3D shell, not a screen-space decal.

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
