#version 450

// IsoRim 3D presenter vertex stage for the orbital strike ground decal (M2).
//
// Drawn on MeshPool.plane10 (local -0.5..0.5 in X/Z) with the horizontal
// matrix from OrbitalBeamMath.BuildGroundMatrix (drawn space: ground half size,
// impact xz, ground lift). The UV (uv.x -> X, uv.y -> Z) maps the fragment to
// world offsets on the ground plane, so the furnace, expanding rings and the
// rotating 3-spoke star stay flat on the ground while the strike column is a
// separate 3D volume in front of them.
//
// Material block: same 10-vec4 Orbital layout as VisualTweaks3DOrbital.vert.glsl.

layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 3) in vec4 inUv0; // @vertex TexCoord0 optional @default = vec4(0.0, 0.0, 0.0, 0.0)

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec2 vUv;
layout(location = 1) out vec4 vOrbitalB;
layout(location = 2) out vec4 vOrbitalC;
layout(location = 3) out vec4 vOrbitalD;
layout(location = 4) out vec4 vOrbitalE;
layout(location = 5) out vec4 vOrbitalF;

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
    vUv = inUv0.xy;
    vOrbitalB = u._OrbitalB;
    vOrbitalC = u._OrbitalC;
    vOrbitalD = u._OrbitalD;
    vOrbitalE = u._OrbitalE;
    vOrbitalF = u._OrbitalF;
}