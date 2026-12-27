#version 450

// IsoRim 3D presenter vertex stage for the shield shell (M3).
//
// Mesh contract (Shield3DMath.BuildDomeMesh / BuildBubbleMesh):
//   location 0 = inPosition (float3)  unit shell: hemisphere y in 0..1 (dome)
//                                     or full sphere y in -1..1 (personal bubble)
//   location 1 = inNormal   (float3)  outward unit normal == position on the unit shell
//   location 3 = inUv0      (float4)  u = azimuth / 2pi, v = 0 base .. 1 apex (dome) / 0 south .. 1 north (bubble)
//
// Matrix: Shield3DMath.BuildShellMatrix in IsoRim DRAWN space (unit shell scaled
// to radius x radius*aspectY/squash x radius, placed at the shell centre;
// wrapped in Api.DrawnMatrix by the presenter for stacked floors).
//
// Everything else is evaluated in TRUE space inside the fragment stage from the
// unit-shell direction vLocal (no squash anywhere in the lighting math), so the
// fresnel / geodesic impact distances are honest 3D distances on the real shell,
// not screen-space decals.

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

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _ShieldA;      // @default = vec4(0.0, 0.0, 0.0, 4.0)    centre x, centre z, base height, radius (true cells)
    vec4 _ShieldB;      // @default = vec4(1.0, 0.0, 1.0, 0.5)    aspectY, kind (0 dome / 1 bubble), surface style, alpha
    vec4 _ShieldC;      // @default = vec4(0.0, 0.0, 0.0, 0.0)    time, seed, breakMode, breakProgress
    vec4 _ShieldD;      // @default = vec4(0.0, 1.0, 0.0, 1.0)    break origin xyz (unit local), break brightness
    vec4 _ShieldE;      // @default = vec4(0.6, 0.9, 1.0, 1.0)    tint rgb, 1
    vec4 _ShieldView;   // @default = vec4(0.5, -0.7, 0.5, 0.0)   camera forward xyz (into scene), perspective flag
    vec4 _ShieldEye;    // @default = vec4(0.0, 0.0, 0.0, 0.0)    camera eye xyz (true), valid flag
    vec4 _ShieldLook;   // @default = vec4(2.4, 0.9, 0.05, 0.8)   fresnelPow, rimGain, bodyGain, baseRing
    vec4 _ShieldLattice;// @default = vec4(3.0, 0.055, 1.0, 0.5)  cellsAcross, lineWidth, hexGain, facetGain
    vec4 _ShieldFlow;   // @default = vec4(0.35, 0.11, 0.045, 0.55) flowSpeed, sweepSpeed, sweepWidth, sheenGain
    vec4 _ShieldTrim;   // @default = vec4(0.35, 0.0, 0.0, 0.0)    scanGain, 0, 0, 0
    vec4 _ShieldImpactA;// @default = vec4(0.0, 1.0, 0.0, 0.0)    impact dir xyz (unit local), progress
    vec4 _ShieldImpactB;// @default = vec4(0.0, 0.0, 1.0, 2.0)    strength, style+1 (0 = base pass), param, fadePow
    vec4 _ShieldExtra;  // @default = vec4(0.0, 0.0, 0.0, 0.0)    break seed, 0, 0, 0
    vec4 _ShieldUnusedB;// @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _ShieldUnusedC;// @default = vec4(0.0, 0.0, 0.0, 0.0)
} u;

void main()
{
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    gl_Position = uVertex.ViewProj * world;
    vLocal = inPosition;
    vUv = inUv0.xy;
}