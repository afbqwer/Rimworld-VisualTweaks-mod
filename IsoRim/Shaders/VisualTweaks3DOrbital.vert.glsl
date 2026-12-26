#version 450

// IsoRim 3D presenter vertex stage for the orbital strike column (M2).
//
// Mesh contract (OrbitalBeamMath.BuildUnitCylinder): unit 16-sided vertical
// cylinder, xz radius 1, y in 0..1, radial outward normals (cos, 0, sin),
// uv.y = 0 at the ground base .. 1 at the sky top.
//   location 0 = inPosition (float3)
//   location 1 = inNormal   (float3)
//   location 3 = inUv0      (float4)
//
// Matrix: OrbitalBeamMath.BuildColumnMatrix (drawn space: radius, height /
// squash, impact xz, base lift). Per-draw data and material constants travel in
// the 10-vec4 Orbital material block (layout shared with the column fragment
// and the ground decal shaders):
//   0 _OrbitalB  radius, seed, ageSecs, alpha
//   1 _OrbitalC  intensity, width, height, progress
//   2 _OrbitalD  flash, flowSpeed, landed, 0
//   3 _OrbitalE  core rgb, 1
//   4 _OrbitalF  halo rgb, 1
//   5 _OrbitalShape  coreBase, haloBase, ringMax, iR
//   6 _OrbitalView   camera forward xyz (into the scene), 0
//   7..9 _OrbitalUnusedA..C

layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 1) in vec3 inNormal; // @vertex Normal required
layout(location = 3) in vec4 inUv0; // @vertex TexCoord0 optional @default = vec4(0.0, 0.0, 0.0, 0.0)

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec3 vWorldNormal;
layout(location = 1) out vec2 vUv;
layout(location = 2) out vec4 vOrbitalB;
layout(location = 3) out vec4 vOrbitalC;
layout(location = 4) out vec4 vOrbitalD;
layout(location = 5) out vec4 vOrbitalE;
layout(location = 6) out vec4 vOrbitalF;

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _OrbitalB;     // @default = vec4(0.66, 0.0, 0.0, 1.0)
    vec4 _OrbitalC;     // @default = vec4(1.0, 8.0, 16.0, 1.0)
    vec4 _OrbitalD;     // @default = vec4(0.0, 1.0, 1.0, 0.0)
    vec4 _OrbitalE;     // @default = vec4(1.0, 0.97, 0.90, 1.0)
    vec4 _OrbitalF;     // @default = vec4(1.0, 0.58, 0.20, 1.0)
    vec4 _OrbitalShape; // @default = vec4(0.40, 1.04, 4.96, 2.40)
    vec4 _OrbitalView;  // @default = vec4(0.0, -0.7, 0.7, 0.0)
    vec4 _OrbitalUnusedA; // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _OrbitalUnusedB; // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _OrbitalUnusedC; // @default = vec4(0.0, 0.0, 0.0, 0.0)
} u;

void main()
{
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    gl_Position = uVertex.ViewProj * world;
    vWorldNormal = normalize(mat3(push.modelMatrix) * inNormal);
    vUv = inUv0.xy;
    vOrbitalB = u._OrbitalB;
    vOrbitalC = u._OrbitalC;
    vOrbitalD = u._OrbitalD;
    vOrbitalE = u._OrbitalE;
    vOrbitalF = u._OrbitalF;
}