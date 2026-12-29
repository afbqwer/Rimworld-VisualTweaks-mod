#version 450

// IsoRim 3D presenter vertex stage for the M4 ground-hugging cold mist volume.
//
// Mesh contract:
//   location 0 = inPosition (float3)  (u, height01, v) on one horizontal
//                                    integration slice of the shallow mist slab.
//                                    Mesh: GasVolumeMath.BuildSliceMesh with
//                                    ColdMist3DLooks.SliceCount (16) slices,
//                                    ordered top -> bottom.
//
// Matrix: ColdMistVolumeMath.BuildVolumeMatrix in IsoRim DRAWN space (the unit
// slice mesh covers the tight non-empty mist footprint recorded in
// ColdMistVolumeModel.Content*, while the fragment shader's mask uv mapping
// still uses the full baked window Origin/TexW; height01 scaled to the thin
// mist ceiling / squash; wrapped in Api.DrawnMatrix by the presenter for
// stacked floors).
//
// The fragment stage receives the true-space horizontal position and the
// normalised height inside the mist slab. Height, wisps, the billowing top and
// Beer-Lambert slice thickness are evaluated per fragment in TRUE space.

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