#version 450

// IsoRim 3D presenter vertex stage for the Graser sweep family (M2).
//
// Shared by VisualTweaks3DGraser.frag.glsl (the volumetric ribbon between the
// muzzle and the sweep head) and VisualTweaks3DGraserFlare.frag.glsl (the
// vertical camera-facing welding-arc billboard at the sweep head).
//
// Same vertex contract as VisualTweaks3DBeam.vert.glsl (non-instanced path):
//   push.modelMatrix : drawn-space ribbon/billboard matrix (y pre-divided by squash)
//   Set 0 binding 0  : VertexUniforms { ViewProj }
//   Set 2 binding 0  : MaterialUniforms (18-vec4 block, Graser layout below)
//
// Graser MaterialUniforms slot layout (kept identical in both Graser shaders):
//   0..4  _BeamB.._BeamF per-draw parameters
//   5     _Shape      core width, sheath width, halo width, energy frequency
//   6     _Flow       energy speed, pulse spacing, pulse speed, pulse amount
//   7     _TimeK      strike decay, envelope power, unused, unused
//   8     _Gain       core gain, halo gain, muzzle gain, head gain
//   9     _Ends       muzzle size, head size, flare length, flare width
//   10    _Arc        arc size, arm width, flicker, arc gain
//   11    _Sustain    modulation, shimmer amount, shimmer speed, strike boost
//   12    _Cloud      cloud gain, cloud uv scale, scroll A, scroll B
//   13    _HaloColor  warm ember halo rgb, 1
//   14    _UnusedA    reserved
//   15    _UnusedB    reserved
//   16    _BeamAxis   world ribbon axis xyz, length3D
//   17    _BeamSide   world ribbon side xyz, quad width

layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 3) in vec4 inUv0; // @vertex TexCoord0 optional @default = vec4(0.0, 0.0, 0.0, 0.0)

#ifdef LAB_SHIM
layout(std140, binding = 5) uniform Push { mat4 modelMatrix; } push;
#else
layout(push_constant) uniform Push { mat4 modelMatrix; } push;
#endif

layout(location = 0) out vec2 vUv;
layout(location = 1) out vec4 vBeamB;
layout(location = 2) out vec4 vBeamC;
layout(location = 3) out vec4 vBeamD;
layout(location = 4) out vec4 vBeamE;
layout(location = 5) out vec4 vBeamF;
layout(location = 6) out vec3 vCrossPerp;

layout(set = 0, binding = 0) uniform VertexUniforms
{
    mat4 ViewProj;
} uVertex;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _BeamB;      // @default = vec4(1.0, 0.0, 0.0, 0.0)
    vec4 _BeamC;      // @default = vec4(0.85, 2.5, 0.4, 0.0)
    vec4 _BeamD;      // @default = vec4(1.0, 0.0, 1.0, 0.0)
    vec4 _BeamE;      // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BeamF;      // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _Shape;      // @default = vec4(0.055, 0.11, 0.30, 0.8)
    vec4 _Flow;       // @default = vec4(8.0, 2.6, 2.6, 0.5)
    vec4 _TimeK;      // @default = vec4(8.0, 0.75, 0.0, 0.0)
    vec4 _Gain;       // @default = vec4(0.90, 0.50, 1.0, 1.0)
    vec4 _Ends;       // @default = vec4(0.30, 0.40, 0.65, 1.0)
    vec4 _Arc;        // @default = vec4(0.50, 0.035, 0.35, 1.2)
    vec4 _Sustain;    // @default = vec4(0.30, 0.10, 3.0, 0.8)
    vec4 _Cloud;      // @default = vec4(0.35, 0.25, -4.0, 3.0)
    vec4 _HaloColor;  // @default = vec4(1.0, 0.36, 0.18, 1.0)
    vec4 _UnusedA;    // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _UnusedB;    // @default = vec4(0.0, 0.0, 0.0, 0.0)
    vec4 _BeamAxis;   // @default = vec4(0.0, 0.0, 1.0, 1.0)
    vec4 _BeamSide;   // @default = vec4(1.0, 0.0, 0.0, 1.0)
} u;

void main()
{
    vec4 world = push.modelMatrix * vec4(inPosition, 1.0);
    gl_Position = uVertex.ViewProj * world;
    vUv = inUv0.xy;
    vBeamB = u._BeamB;
    vBeamC = u._BeamC;
    vBeamD = u._BeamD;
    vBeamE = u._BeamE;
    vBeamF = u._BeamF;

    // Horizontal unit direction perpendicular to the beam ground trace: the
    // welding-arc billboard can use it as a stable horizontal axis.
    vec3 dirH = vec3(u._BeamD.x, 0.0, u._BeamD.y);
    float dl = length(dirH);
    vCrossPerp = dl > 1e-4 ? vec3(-dirH.z, 0.0, dirH.x) / dl : vec3(1.0, 0.0, 0.0);
}