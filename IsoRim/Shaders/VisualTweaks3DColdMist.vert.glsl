#version 450

// IsoRim 3D presenter vertex stage for the M4 ground-hugging cold mist volume.
//
// Mesh contract:
//   location 0 = inPosition (float3)  (u, height01, v) on one ground-parallel
//                                    integration slice of the shallow mist box.
//                                    Mesh: GasVolumeMath.BuildSliceMesh with
//                                    ColdMist3DLooks.SliceCount (8) slices,
//                                    ordered top -> bottom.
//
// Matrix: ColdMistVolumeMath.BuildVolumeMatrix in IsoRim DRAWN space (the unit
// slice mesh covers the tight non-empty mist footprint recorded in
// ColdMistVolumeModel.Content*, while the fragment shader's mask uv mapping
// still uses the full baked window Origin/TexW; height01 scaled to the ABSOLUTE
// mist ceiling / squash; storey base placed through the presenter's matrix).
// Every slice is depth-tested on its own, so walls and roofs clip the layer at
// their real height.
//
// The fragment stage receives the true-space horizontal position and the
// normalised height inside the mist box (vWorld.y = height01). Height
// envelope, the noise-torn top, occupancy and Beer-Lambert slice absorption
// are evaluated per fragment from the shared gas noise atlas.

layout(location = 0) in vec3 inPosition; // @vertex Position required

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec3 vWorld; // xz = true map cells, y = height01

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

void main()
{
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    gl_Position = uVertex.ViewProj * world;
    vWorld = vec3(world.x, inPosition.y, world.z);
}
