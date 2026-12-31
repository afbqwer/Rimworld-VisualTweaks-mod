#version 450

// IsoRim 3D presenter vertex stage for the volumetric heat-haze refraction
// pass. The pass is a full-screen clip-space quad: the fragment stage casts the
// real view ray per pixel through the true-space hot plume, so no world mesh,
// no squash compensation and no perspective trapezoid is involved.

layout(location = 0) in vec3 inPosition; // @vertex Position required — full-screen quad in NDC xy

void main()
{
    gl_Position = vec4(inPosition.xy, 0.0, 1.0);
}