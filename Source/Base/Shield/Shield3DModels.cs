// Pure value types and 3D math for the shield shells (M3 of the IsoRim 3D
// effect family: dome hemisphere, personal bubble, break, geodesic impacts).
//
// IMPORTANT: this file must stay free of UnityEngine / Verse / RimWorld
// references. The offline IsoRim Visual Lab compiles the very same file
// (Tools/IsoRimLab/IsoRimLab.csproj links it), so the dome/bubble renderers
// (Base), the 3D presenter (IsoRim assembly) and the lab all consume one model,
// one mesh generator and one look table.

using System;

namespace VisualTweaks.Shield3D
{
    /// <summary>One live hit reaction carried on a shield shell.</summary>
    public struct ShieldImpact3D
    {
        /// <summary>Unit direction from the shell centre towards the hit point (true space, local to the shell).</summary>
        public float DirX, DirY, DirZ;
        /// <summary>0..1 age over the reaction lifetime.</summary>
        public float Progress;
        /// <summary>Light scale of the reaction.</summary>
        public float Strength;
        /// <summary>0 flare (core + geodesic ring), 1 sector brighten, 2 hex wave, 3 surface pulse.</summary>
        public int Style;
        /// <summary>Style-specific parameter: cos(half angle) for brighten, share for hex wave, reach for pulse.</summary>
        public float Param;
        public float FadePow;
    }

    /// <summary>
    /// EffectModel for one shield shell drawn in 3D: a dome hemisphere (projector /
    /// interceptor shields) or a personal bubble (shield belts, VEF bubbles).
    /// Holds the state the base renderer already computed (alpha, radius with
    /// restore / shrink scaling, dissolve progress, tint) — the presenter only
    /// turns it into a triangle mesh draw. Radius / centre are in TRUE space.
    /// </summary>
    public sealed class ShieldShellModel
    {
        public const int MaxImpacts = 8;

        /// <summary>False: dome hemisphere sitting on the ground (CenterY = 0, AspectY = 1). True: full sphere around a pawn.</summary>
        public bool Bubble;
        public float CenterX;
        public float CenterZ;
        /// <summary>Height of the shell centre above the ground in true cells (dome: 0).</summary>
        public float CenterY;
        public float Radius;
        public float AspectY = 1f;

        /// <summary>
        /// Layout/bridge lift of the emitter in true cells above its own floor
        /// (0 on the ground; a projector on a stair step or bridge deck raises
        /// the whole shell by this much). Filled by the Base renderer through
        /// Floor3DSeam; the storey height of the row band is added by the
        /// presenter on top of this.</summary>
        public float LiftY;

        /// <summary>0 Crisp, 1 Hex, 2 Vanilla (stock-like), 3 Bubble, 4 HexBubble.</summary>
        public int Surface;
        public float Alpha;
        public float Time;
        public float Seed;
        public float TintR = 1f, TintG = 1f, TintB = 1f;

        public bool Breaking;
        /// <summary>0..1 over the break lifetime.</summary>
        public float BreakProgress;
        /// <summary>True: hex panel dissipate (mode 5); false: fracture tear (mode 2).</summary>
        public bool BreakHex;
        /// <summary>Unit direction on the shell where the failure starts (apex for a centred break).</summary>
        public float BreakOriginX, BreakOriginY = 1f, BreakOriginZ;
        public float BreakSeed;
        public float BreakBrightness = 1f;

        public readonly ShieldImpact3D[] Impacts = new ShieldImpact3D[MaxImpacts];
        public int ImpactCount;

        /// <summary>
        /// Restores every field to the value of a freshly constructed instance
        /// (the impact array is kept so a renderer can reuse one model per frame
        /// without allocating). Must set exactly the same values as the field
        /// initialisers above so a pooled model and a new one are identical.
        /// </summary>
        public void Reset()
        {
            Bubble = false;
            CenterX = 0f;
            CenterZ = 0f;
            CenterY = 0f;
            Radius = 0f;
            AspectY = 1f;
            LiftY = 0f;
            Surface = 0;
            Alpha = 0f;
            Time = 0f;
            Seed = 0f;
            TintR = 1f;
            TintG = 1f;
            TintB = 1f;
            Breaking = false;
            BreakProgress = 0f;
            BreakHex = false;
            BreakOriginX = 0f;
            BreakOriginY = 1f;
            BreakOriginZ = 0f;
            BreakSeed = 0f;
            BreakBrightness = 1f;
            ImpactCount = 0;
        }

        public void ClearImpacts()
        {
            ImpactCount = 0;
        }

        public void AddImpact(in ShieldImpact3D impact)
        {
            if (ImpactCount >= MaxImpacts)
            {
                return;
            }

            Impacts[ImpactCount++] = impact;
        }

        /// <summary>
        /// Direction from the shell centre to a shot's hit point: the 2D bearing
        /// convention (FromAngleFlat: 0 = +Z, 90 = +X, the stored angle points from
        /// the projectile towards the shield, so the hit is the negated vector) plus
        /// a small elevation so the impact sits on the shell wall a shot's height
        /// above the ground, not on the equator line.
        /// </summary>
        public static void ImpactDirection(float flatAngleRad, float elevation, out float x, out float y, out float z)
        {
            x = -MathF.Sin(flatAngleRad);
            z = -MathF.Cos(flatAngleRad);
            y = elevation;
            Normalize(ref x, ref y, ref z);
        }

        public static void Normalize(ref float x, ref float y, ref float z)
        {
            float len = MathF.Sqrt(x * x + y * y + z * z);
            if (len < 1e-6f)
            {
                x = 0f;
                y = 1f;
                z = 0f;
                return;
            }

            x /= len;
            y /= len;
            z /= len;
        }

        /// <summary>
        /// Dissolve origin on the shell from the 2D log's (OriginX, OriginZ): the zero
        /// vector is a centred break (apex), a unit vector is a wound on the wall at
        /// that bearing, lifted a little off the ground line.
        /// </summary>
        public static void BreakOrigin(float originX, float originZ, float wallHeight, out float x, out float y, out float z)
        {
            if (MathF.Abs(originX) + MathF.Abs(originZ) < 1e-4f)
            {
                x = 0f;
                y = 1f;
                z = 0f;
                return;
            }

            x = originX;
            y = wallHeight;
            z = originZ;
            Normalize(ref x, ref y, ref z);
        }
    }

    /// <summary>
    /// Look constants of the 3D shield shader for one surface choice. One table
    /// shared by the presenter and the lab, so the offline gate measures exactly
    /// the look the game draws.
    /// </summary>
    public struct Shield3DLook
    {
        public float FresnelPow;
        public float RimGain;
        public float HexGain;
        public float BodyGain;
        public float BaseRing;
        public float FlowSpeed;
        public float SweepSpeed;
        public float SweepWidth;
        public float ScanGain;
        public float LineWidth;
        public float FacetGain;
        public float SheenGain;
        public float CellSize;
    }

    public static class Shield3DLooks
    {
        /// <summary>
        /// World cells of shield radius per geodesic lattice frequency step:
        /// cellsAcross = round(radius / CellSize). Dome radius 3 -> frequency 7
        /// (about 0.47 cell hexagons); a personal bubble radius 1.15 -> 3.
        /// </summary>
        public const float CellSizeDome = 0.43f;
        public const float CellSizeBubble = 0.38f;

        /// <summary>Resolves the look table for a surface (0 Crisp .. 4 HexBubble) and shell kind.</summary>
        public static Shield3DLook Resolve(int surface, bool bubble)
        {
            Shield3DLook look = new Shield3DLook
            {
                FresnelPow = 2.2f,
                RimGain = 1.0f,
                HexGain = 0f,
                BodyGain = 0.10f,
                BaseRing = bubble ? 0f : 0.85f,
                FlowSpeed = 0.35f,
                SweepSpeed = 0.11f,
                SweepWidth = 0.045f,
                ScanGain = 0.35f,
                LineWidth = 0.040f,
                FacetGain = 0.5f,
                SheenGain = 0.55f,
                CellSize = bubble ? CellSizeBubble : CellSizeDome,
            };

            switch (surface)
            {
                case 0: // Crisp: clean glass rim + hard silhouette ridge + thin inner core ring
                    look.FresnelPow = 2.6f;
                    look.RimGain = 0.45f;
                    look.BodyGain = 0.05f;
                    look.ScanGain = 0.25f;
                    break;
                case 1: // Hex: fresnel shell + faceted geodesic hex panels
                    look.FresnelPow = 2.0f;
                    look.RimGain = 0.95f;
                    look.HexGain = 1f;
                    look.BodyGain = 0.06f;
                    look.BaseRing = bubble ? 0f : 0.75f;
                    break;
                case 2: // Vanilla (stock-like): narrow limb line + inner shoulder + rim haze
                    look.FresnelPow = 2.0f;
                    look.RimGain = 0.55f;
                    look.BodyGain = 0.06f;
                    look.BaseRing = bubble ? 0f : 0.55f;
                    look.SweepSpeed = 0.08f;
                    break;
                case 3: // Bubble: thin bright rim + iridescent film
                    look.FresnelPow = 3.6f;
                    look.RimGain = 1.0f;
                    look.HexGain = 0f;
                    look.BodyGain = 0.10f;
                    look.BaseRing = bubble ? 0f : 0.35f;
                    look.ScanGain = 0.15f;
                    break;
                case 4: // HexBubble: bubble + lattice
                    look.FresnelPow = 2.2f;
                    look.RimGain = 1.45f;
                    look.HexGain = 0.95f;
                    look.BodyGain = 0.05f;
                    look.BaseRing = bubble ? 0f : 0.35f;
                    look.FacetGain = 0.35f;
                    look.SheenGain = 0.35f;
                    look.LineWidth = 0.034f;
                    look.ScanGain = 0.30f;
                    break;
            }

            return look;
        }
    }

    /// <summary>Mesh generation and matrix math for the shield shells (pure, lab-shared).</summary>
    public static class Shield3DMath
    {
        /// <summary>
        /// Personal bubble proportions: a sphere of radius r lifted so it hugs the
        /// ground under the wearer, stretched vertically just enough to enclose a
        /// standing pawn (about 1.9 cells). Returns the ellipsoid aspect (ry/rx) and
        /// the centre height in true cells.
        /// </summary>
        public static void PersonalBubbleGeometry(float radius, out float aspectY, out float centerY)
        {
            float r = radius > 0.05f ? radius : 0.05f;
            float ry = MathF.Max(r * 1.06f, 0.86f);
            aspectY = ry / r;
            centerY = ry * 0.94f;
        }

        /// <summary>
        /// Unit hemisphere (y >= 0, radius 1): apex at +Y, rim on the equator.
        /// Winding is counter-clockwise seen from outside (cull mode is None and
        /// the shader does its own facing test, so winding is informational).
        /// uv = (azimuth / 2pi, 0 at apex .. 1 at rim).
        /// </summary>
        public static void BuildDomeMesh(int rings, int segments, out float[] positions, out float[] normals, out float[] uvs, out ushort[] indices)
        {
            BuildShellMesh(rings, segments, true, out positions, out normals, out uvs, out indices);
        }

        /// <summary>Unit full sphere (bubble shell), uv = (azimuth / 2pi, 0 at south pole .. 1 at north pole).</summary>
        public static void BuildBubbleMesh(int rings, int segments, out float[] positions, out float[] normals, out float[] uvs, out ushort[] indices)
        {
            BuildShellMesh(rings, segments, false, out positions, out normals, out uvs, out indices);
        }

        private static void BuildShellMesh(
            int rings,
            int segments,
            bool hemisphere,
            out float[] positions,
            out float[] normals,
            out float[] uvs,
            out ushort[] indices)
        {
            rings = Math.Max(2, rings);
            segments = Math.Max(6, segments);
            int rows = rings + 1;
            int cols = segments + 1;
            positions = new float[rows * cols * 3];
            normals = new float[rows * cols * 3];
            uvs = new float[rows * cols * 2];

            // phi runs 0 (north pole, +Y) .. pi/2 for a dome, 0 .. pi for a full
            // bubble, so y = cos(phi) sweeps +1 .. 0 (dome) or +1 .. -1 (bubble).
            // (A negative phi0 would keep the whole lower half above the equator
            // and render the bubble as a two-sided cap — only the "upper body".)
            float phi0 = 0f;
            float phiSpan = hemisphere ? MathF.PI * 0.5f : MathF.PI;

            for (int i = 0; i < rows; i++)
            {
                float v = (float)i / rings;
                float phi = phi0 + v * phiSpan; // 0 = +Y pole
                float sinPhi = MathF.Sin(phi);
                float cosPhi = MathF.Cos(phi);
                for (int j = 0; j < cols; j++)
                {
                    float u = (float)j / segments;
                    float a = u * MathF.PI * 2f;
                    float x = sinPhi * MathF.Cos(a);
                    float y = cosPhi;
                    float z = sinPhi * MathF.Sin(a);
                    int p = i * cols + j;
                    positions[p * 3] = x;
                    positions[p * 3 + 1] = y;
                    positions[p * 3 + 2] = z;
                    normals[p * 3] = x;
                    normals[p * 3 + 1] = y;
                    normals[p * 3 + 2] = z;
                    uvs[p * 2] = u;
                    // v: 0 at the bottom rim for a dome (matches the shader's "height along shell" read), 0 at south pole for a bubble.
                    uvs[p * 2 + 1] = hemisphere ? 1f - v : v;
                }
            }

            indices = new ushort[rings * segments * 6];
            int t = 0;
            for (int i = 0; i < rings; i++)
            {
                for (int j = 0; j < segments; j++)
                {
                    int a = i * cols + j;
                    int b = a + 1;
                    int c = a + cols;
                    int d = c + 1;
                    indices[t++] = (ushort)a;
                    indices[t++] = (ushort)c;
                    indices[t++] = (ushort)b;
                    indices[t++] = (ushort)b;
                    indices[t++] = (ushort)c;
                    indices[t++] = (ushort)d;
                }
            }
        }

        /// <summary>
        /// Column-major TRS matrix in IsoRim DRAWN space (true heights already
        /// divided by squash): unit shell scaled to (radius, radius * aspectY / squash,
        /// radius), placed at (centerX, centerY / squash, centerZ). The 3D presenter
        /// hands it to Graphics.DrawMesh directly in that drawn space; it is NOT
        /// wrapped in Api.DrawnMatrix (the row has already been placed).
        /// </summary>
        public static void BuildShellMatrix(
            float centerX,
            float centerZ,
            float centerY,
            float radius,
            float aspectY,
            float squash,
            float[] m)
        {
            float s = squash > 1e-6f ? squash : 0.003f;
            Array.Clear(m, 0, 16);
            m[0] = radius;
            m[5] = radius * aspectY / s;
            m[10] = radius;
            m[12] = centerX;
            m[13] = centerY / s;
            m[14] = centerZ;
            m[15] = 1f;
        }
    }
}