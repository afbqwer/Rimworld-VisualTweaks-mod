#version 450

// IsoRim 3D presenter vertex stage for the M4 volumetric gas field.
//
// Mesh contract:
//   location 0 = inPosition (float3)  (u, height01, v) on one horizontal
//                                    integration slice of the gas slab.
//                                    Mesh: GasVolumeMath.BuildSliceMesh, 96
//                                    slices ordered top -> bottom.
//
// Matrix: GasVolumeMath.BuildVolumeMatrix in IsoRim DRAWN space (the shared
// unit slice mesh is fitted to the tight non-empty gas footprint recorded in
// GasVolumeModel.Content*, while the fragment shader's uv mapping still uses
// the full baked window Origin/TexW; height01 scaled to ceiling / squash;
// wrapped in Api.DrawnMatrix by the presenter for stacked floors).
//
// The fragment stage receives the true-space horizontal position and the
// normalised height inside the gas slab. Everything volumetric (billows,
// height envelope, self-shadowing, Beer-Lambert slab thickness) is evaluated
// per fragment in TRUE space, never from a flat decal projection.

layout(location = 0) in vec3 inPosition; // @vertex Position required

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec3 vWorld;   // xz = true map cells, y = height01
layout(location = 1) out float vLayerH; // height01 of this integration slice

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

void main()
{
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    gl_Position = uVertex.ViewProj * world;
    vWorld = vec3(world.x, inPosition.y, world.z);
    vLayerH = inPosition.y;
}