#version 450

// IsoRim 3D presenter vertex stage for the M4 volumetric gas field.
//
// Mesh contract:
//   location 0 = inPosition (float3)  TRUE-space point on one view-aligned
//                                    integration slice: x = map X (cells),
//                                    y = true height (cells, including the
//                                    storey base), z = map Z (cells).
//                                    Mesh: GasVolumeMath.BuildViewSliceMesh,
//                                    24 slices ordered near -> far.
//
// Matrix: GasVolumeMath.BuildSquashMatrix maps true height into IsoRim DRAWN
// space (y / HeightSquash); x and z are unchanged. Camera-facing slices stay
// smooth from any view pitch (no horizontal-plane banding) and still receive
// one hardware depth test per slice, so walls clip the volume where the wall
// actually stands along the view ray.
//
// The fragment stage receives the true-space world position and evaluates the
// billows, height envelope, self-shadowing and Beer-Lambert slab absorption
// per fragment. Each slice integrates the true-space step between adjacent
// view planes, so opacity is view-angle independent.

layout(location = 0) in vec3 inPosition; // @vertex Position required

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec3 vWorld; // true-space x, height (cells), z

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

void main()
{
    vec4 drawn = push.modelMatrix * vec4(inPosition, 1.0);
    gl_Position = uVertex.ViewProj * drawn;
    vWorld = inPosition;
}
