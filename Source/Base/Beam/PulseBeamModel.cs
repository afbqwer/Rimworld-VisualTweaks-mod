// Pure value types and 3D ribbon math for the pulse beam effect.
//
// IMPORTANT: this file must stay free of UnityEngine / Verse / RimWorld
// references. The offline IsoRim Visual Lab compiles the very same file
// (Tools/IsoRimLab/IsoRimLab.csproj links it) so the lab consumes the same
// EffectModel values and produces the same 3D ribbon matrix as the in-game
// presenter. Anything added here has to compile under plain net10.0.

using System;

namespace VisualTweaks.Beam3D
{
    /// <summary>Driver-family codes stored in PulseBeamModel.Owner.</summary>
    public static class BeamOwners
    {
        public const int Pulse = 0;
        public const int Vge = 1;
        public const int Vwel = 2;
        public const int PulseCompat = 3;
    }

    /// <summary>
    /// EffectModel for one pulse beam (Beam Repeater shot). Pure value snapshot of
    /// the driver state: every field is a float/int/bool so the whole model can
    /// be serialised to JSON (lab fixtures) and diffed between frames.
    /// </summary>
    public sealed class PulseBeamModel
    {
        // ---- driver / clock -------------------------------------------------
        /// <summary>Which driver family produced this entry (BeamOwners constant).</summary>
        public int Owner;
        public int StartTick;
        public float StartRealtime;
        public bool UseTicks;
        public float Life;
        public float InvLife;
        public float Seed;

        // ---- transform (world, xz plane: 1 cell = 1 unit) --------------------
        /// <summary>Midpoint of the beam footprint on the map (cell units).</summary>
        public float CenterX;
        public float CenterZ;
        /// <summary>Unity yaw in degrees: local +Z points from muzzle to target.</summary>
        public float RotationDeg;
        /// <summary>Horizontal distance muzzle to target, in cells.</summary>
        public float Length;
        public float DirX;
        public float DirZ;

        // ---- per-shot look multipliers ---------------------------------------
        public float WidthScale = 1f;
        public float Intensity = 1f;
        public float TimeScale = 1f;
        public float Alpha = 1f;

        // ---- optional third-party pulse styling (0 for the vanilla pulse) -----
        public float Sustain;
        public float SpikeByT;
        public float StartEdgeFade;
        public float EndEdgeFade;
        public float CoreR;
        public float CoreG;
        public float CoreB;
        public float UseCoreColor;
        public float Sandwich;
        public float HollowCore;

        // ---- auto-fitted 2D quad geometry (BeamLayer.ComputeGeometry) ---------
        public float QuadWidth;
        public float Pad;
        /// <summary>Bounding radius of the quad: cheap view cull.</summary>
        public float Radius;

        // ---- 3D heights in true cells (used by the IsoRim 3D presenter only) --
        public float MuzzleHeight = 0.8f;
        public float ImpactHeight = 0.5f;
        /// <summary>Layout lift (stair step / bridge deck) of the launcher in true cells above its floor.</summary>
        public float StartLift;
        /// <summary>Layout lift of the target thing in true cells above its floor (0 for a cell target).</summary>
        public float EndLift;

        // ---- raw true-space endpoints (IsoRim stacked floors only) -------------
        /// <summary>
        /// Non-zero when <see cref="StartX"/>/<see cref="StartZ"/>/<see cref="EndX"/>/<see cref="EndZ"/>
        /// hold the attach links' raw true-space map positions. 0 keeps the legacy
        /// Center ± Dir * Length/2 derivation (ground path / 2D / lab).
        /// </summary>
        public float RawEnds;
        public float StartX;
        public float StartZ;
        public float EndX;
        public float EndZ;

        // ---- per-frame snapshot (filled by the driver every frame) ------------
        public float Age;
        public float T;
        public float AnimAge;

        public float AgeSeconds(int nowTick, float realtimeNow)
        {
            // Mirrors BeamInstance.AgeSeconds: the +1 tick / +1/60 s keeps the shot
            // visible on the frame it is fired (attack ramp starts at t=0).
            float age = UseTicks
                ? (nowTick - StartTick + 1) / 60f
                : realtimeNow - StartRealtime + (1f / 60f);
            return age > 0f ? age : 0f;
        }

        /// <summary>Fills Age / T / AnimAge from the current clocks.</summary>
        public void UpdateFrame(int nowTick, float realtimeNow)
        {
            float age = AgeSeconds(nowTick, realtimeNow);
            float ts = TimeScale > 0f ? TimeScale : 1f;
            Age = age;
            T = InvLife > 0f ? Clamp01(age * InvLife) : 1f;
            AnimAge = age / ts;
        }

        public PulseBeamModel Clone()
        {
            return (PulseBeamModel)MemberwiseClone();
        }

        private static float Clamp01(float v)
        {
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }
    }

    /// <summary>
    /// All material-level constants of the pulse beam shader (VisualTweaks3DBeam.frag.glsl).
    /// Shared by the mod (filled from VisualTweaksSettings) and the lab (defaults, or
    /// overridden from a fixture's "look" object).
    /// </summary>
    public sealed class PulseBeamLook
    {
        // _Shape: core width, halo width, modulation, energy frequency
        public float CoreWidth = 0.04f;
        public float HaloWidth = 0.18f;
        public float Modulation = 0.35f;
        public float EnergyFreq = 0.9f;
        // _Flow: energy speed, pulse spacing, pulse speed, pulse amount
        public float EnergySpeed = 5f;
        public float PulseSpacing = 3f;
        public float PulseSpeed = 2.5f;
        public float PulseAmt = 0.35f;
        // _TimeK: decay power, flash boost
        public float DecayPow = 1.8f;
        public float FlashBoost = 0.9f;
        // _Gain: core, halo, muzzle, impact
        public float CoreGain = 1.6f;
        public float HaloGain = 1f;
        public float MuzzleGain = 1f;
        public float ImpactGain = 1f;
        // _Ends: muzzle radius, impact radius, flare length, flare width
        public float MuzzleSize = 0.24f;
        public float ImpactSize = 0.34f;
        public float FlareLen = 0.65f;
        public float FlareWidth = 1.1f;
        // _Arc: cross radius, arm width, flicker, gain
        public float ArcSize = 0.42f;
        public float ArcWidth = 0.032f;
        public float ArcFlicker = 0.25f;
        public float ArcGain = 1.2f;
        // _Sheath: sheath half-width, gain, outer rim half-width, gain
        public float SheathWidth = 0.105f;
        public float SheathGain = 1f;
        public float OuterWidth = 0.20f;
        public float OuterGain = 1f;

        // Palette (BeamPalette enum value: 0 Cyan, 1 Gamma, 2 Violet, 3 Gold).
        public int Palette = 0;
        public float CoreR = 0.90f, CoreG = 0.98f, CoreB = 1.00f;
        public float SheathR = 0.20f, SheathG = 0.72f, SheathB = 1.00f;
        public float OuterR = 0.035f, OuterG = 0.14f, OuterB = 0.34f;
        public float HaloR = 0.14f, HaloG = 0.55f, HaloB = 1.00f;

        public void ApplyPalette(int palette)
        {
            Palette = palette;
            switch (palette)
            {
                case 1: // Gamma
                    CoreR = 0.98f; CoreG = 1.00f; CoreB = 0.86f;
                    SheathR = 0.46f; SheathG = 0.95f; SheathB = 0.42f;
                    OuterR = 0.09f; OuterG = 0.25f; OuterB = 0.08f;
                    HaloR = 0.30f; HaloG = 0.90f; HaloB = 0.36f;
                    break;
                case 2: // Violet
                    CoreR = 0.96f; CoreG = 0.88f; CoreB = 1.00f;
                    SheathR = 0.68f; SheathG = 0.38f; SheathB = 1.00f;
                    OuterR = 0.20f; OuterG = 0.08f; OuterB = 0.36f;
                    HaloR = 0.52f; HaloG = 0.24f; HaloB = 1.00f;
                    break;
                case 3: // Gold
                    CoreR = 1.00f; CoreG = 0.97f; CoreB = 0.88f;
                    SheathR = 0.985f; SheathG = 0.69f; SheathB = 0.46f;
                    OuterR = 0.34f; OuterG = 0.13f; OuterB = 0.08f;
                    HaloR = 1.00f; HaloG = 0.55f; HaloB = 0.28f;
                    break;
                default: // Cyan
                    CoreR = 0.90f; CoreG = 0.98f; CoreB = 1.00f;
                    SheathR = 0.20f; SheathG = 0.72f; SheathB = 1.00f;
                    OuterR = 0.035f; OuterG = 0.14f; OuterB = 0.34f;
                    HaloR = 0.14f; HaloG = 0.55f; HaloB = 1.00f;
                    break;
            }
        }

        public PulseBeamLook Clone()
        {
            return (PulseBeamLook)MemberwiseClone();
        }
    }

    /// <summary>Output of <see cref="BeamRibbonMath.BuildRibbon"/>.</summary>
    public struct BeamRibbon
    {
        /// <summary>
        /// Model matrix in drawn space (y divided by HeightSquash), column-major
        /// (element [col * 4 + row]), local X = ribbon width, local Z = beam axis.
        /// The in-game presenter already builds it in drawn space; stacked-floor
        /// endpoints are placed directly via IsoRimFloors3D.Place, so the matrix
        /// is not wrapped in Api.DrawnMatrix; the lab uses it as-is.
        /// </summary>
        public float[] Matrix;

        /// <summary>True-space unit axis muzzle -> impact.</summary>
        public float AxisX, AxisY, AxisZ;
        /// <summary>True-space unit ribbon width direction (camera-facing).</summary>
        public float SideX, SideY, SideZ;
        /// <summary>Length of the 3D ribbon axis (cells), always >= the 2D footprint length.</summary>
        public float Length3D;
        public float StartX, StartY, StartZ;
        public float EndX, EndY, EndZ;

        public void TransformPoint(float lx, float ly, float lz, out float wx, out float wy, out float wz)
        {
            // Column-major matrix * column vector.
            wx = Matrix[0] * lx + Matrix[4] * ly + Matrix[8] * lz + Matrix[12];
            wy = Matrix[1] * lx + Matrix[5] * ly + Matrix[9] * lz + Matrix[13];
            wz = Matrix[2] * lx + Matrix[6] * ly + Matrix[10] * lz + Matrix[14];
        }
    }

    public static class BeamRibbonMath
    {
        /// <summary>
        /// Auto-fit of the quad from the visible radii, identical to
        /// BeamLayer.ComputeGeometry and Tools/BeamPreview.html computeGeometry():
        ///   lateral: flared halo + outer bloom tail, impact bloom, wide muzzle lobe,
        ///            the impact cross flash arms
        ///   along:   pad beyond the muzzle, beyond the target, and the soft halo wrap
        /// The +0.10 / +0.12 guard bands keep the shader's soft edge fade on the
        /// extreme tails instead of visible glow.
        /// </summary>
        public static void ComputeGeometry(
            float haloW,
            float flareWidth,
            float muzzleSize,
            float impactSize,
            float arcSize,
            out float quadW,
            out float pad)
        {
            float effHalo = haloW * (1f + flareWidth * 0.85f);
            float arcExt = arcSize * 2.2f;
            float halfW = MathF.Max(
                MathF.Max(effHalo * 4.6f, impactSize * 2.6f),
                MathF.Max(muzzleSize * 3.0f, arcExt)) + 0.10f;
            pad = MathF.Max(
                MathF.Max(impactSize * 2.9f, muzzleSize * 3.0f),
                MathF.Max(effHalo * 2.0f, arcExt)) + 0.12f;
            quadW = halfW * 2f;
        }

        /// <summary>Fills QuadWidth / Pad / Radius of the model from the look and the width scale.</summary>
        public static void ApplyGeometry(PulseBeamModel model, PulseBeamLook look)
        {
            float widthScale = model.WidthScale > 0f ? model.WidthScale : 1f;
            ComputeGeometry(
                look.HaloWidth * widthScale,
                look.FlareWidth,
                look.MuzzleSize * widthScale,
                look.ImpactSize * widthScale,
                look.ArcSize * widthScale,
                out float quadW,
                out float pad);
            model.QuadWidth = quadW;
            model.Pad = pad;
            float halfLength = (model.Length + pad * 2f) * 0.5f;
            float halfWidth = quadW * 0.5f;
            model.Radius = MathF.Sqrt(halfLength * halfLength + halfWidth * halfWidth);
        }

        /// <summary>True-space camera forward vector from IsoRim's pitch/yaw (degrees, Unity Euler order ZXY).</summary>
        public static void CameraForward(float pitchDeg, float yawDeg, out float fx, out float fy, out float fz)
        {
            float p = pitchDeg * (MathF.PI / 180f);
            float y = yawDeg * (MathF.PI / 180f);
            float cp = MathF.Cos(p);
            fx = MathF.Sin(y) * cp;
            fy = -MathF.Sin(p);
            fz = MathF.Cos(y) * cp;
        }

        /// <summary>
        /// Builds the camera-facing 3D ribbon for one pulse beam.
        ///
        /// True space: x/z are map cells, y is height in cells; the muzzle end sits
        /// at model.MuzzleHeight over the ground, the impact end at model.ImpactHeight.
        /// The ribbon spans the full 3D axis with the same lateral auto-fit (quadW)
        /// and end padding (pad) as the 2D quad; its width direction is perpendicular
        /// to both the beam axis and the camera's line of sight, so it is always seen
        /// face-on (no paper-thin edge at any yaw/pitch).
        ///
        /// The returned matrix maps the unit plane (local X across, local Z along,
        /// vertices x,z in -0.5..0.5) into IsoRim's drawn space: true heights are
        /// divided by <paramref name="squash"/> so the view matrix's Y-squash cancels
        /// out and the beam stands upright in the 3D scene.
        /// </summary>
        public static bool BuildRibbon(
            PulseBeamModel model,
            float camForwardX,
            float camForwardY,
            float camForwardZ,
            float squash,
            out BeamRibbon ribbon)
        {
            ribbon = default;
            float pad = model.Pad > 0f ? model.Pad : 0f;
            float quadW = model.QuadWidth;
            float len = model.Length;
            if (!(len > 1e-4f) || !(quadW > 1e-4f) || !(squash > 1e-6f))
            {
                return false;
            }

            float half = len * 0.5f;
            float sx = model.CenterX - model.DirX * half;
            float sz = model.CenterZ - model.DirZ * half;
            float ex = model.CenterX + model.DirX * half;
            float ez = model.CenterZ + model.DirZ * half;
            return BuildRibbonBetween(
                sx,
                model.MuzzleHeight,
                sz,
                ex,
                model.ImpactHeight,
                ez,
                quadW,
                pad,
                camForwardX,
                camForwardY,
                camForwardZ,
                squash,
                out ribbon);
        }

        /// <summary>
        /// Builds a camera-facing 3D ribbon between two arbitrary TRUE-space
        /// endpoints (muzzle and impact/head), sharing the exact matrix
        /// construction of the pulse beam so every beam family that draws a 3D
        /// ribbon (pulse variants and the Graser sweep) uses one math path.
        /// </summary>
        public static bool BuildRibbonBetween(
            float sx,
            float sy,
            float sz,
            float ex,
            float ey,
            float ez,
            float quadW,
            float pad,
            float camForwardX,
            float camForwardY,
            float camForwardZ,
            float squash,
            out BeamRibbon ribbon)
        {
            ribbon = default;
            if (!(quadW > 1e-4f) || !(squash > 1e-6f))
            {
                return false;
            }

            float ax = ex - sx;
            float ay = ey - sy;
            float az = ez - sz;
            float length3D = MathF.Sqrt(ax * ax + ay * ay + az * az);
            if (!(length3D > 1e-4f))
            {
                return false;
            }

            ax /= length3D;
            ay /= length3D;
            az /= length3D;

            // Side = normalize(cross(axis, toCamera)); toCamera = -camForward.
            float tx = -camForwardX;
            float ty = -camForwardY;
            float tz = -camForwardZ;
            float cxp = ay * tz - az * ty;
            float cyp = az * tx - ax * tz;
            float czp = ax * ty - ay * tx;
            float sl = MathF.Sqrt(cxp * cxp + cyp * cyp + czp * czp);
            if (sl < 1e-3f) // beam (nearly) parallel to the line of sight
            {
                // Fall back to perpendicular to world up so the ribbon stays vertical:
                // cross(axis, up=(0,1,0)) = (-az, 0, ax).
                cxp = -az;
                cyp = 0f;
                czp = ax;
                sl = MathF.Sqrt(cxp * cxp + czp * czp);
                if (sl < 1e-4f)
                {
                    // Beam is straight vertical and viewed straight along it: pick world X.
                    cxp = 1f;
                    cyp = 0f;
                    czp = 0f;
                    sl = 1f;
                }
            }

            float sideX = cxp / sl;
            float sideY = cyp / sl;
            float sideZ = czp / sl;

            float midTrueX = (sx + ex) * 0.5f;
            float midTrueY = (sy + ey) * 0.5f;
            float midTrueZ = (sz + ez) * 0.5f;

            float axisLen = length3D + pad * 2f;
            float invS = 1f / squash;

            float[] m = new float[16];
            // column 0: local X = side * quadW
            m[0] = sideX * quadW;
            m[1] = sideY * quadW * invS;
            m[2] = sideZ * quadW;
            m[3] = 0f;
            // column 1: local Y = world up (unused by the flat plane mesh, kept for completeness)
            m[4] = 0f;
            m[5] = invS;
            m[6] = 0f;
            m[7] = 0f;
            // column 2: local Z = beam axis * (length3D + 2 * pad)
            m[8] = ax * axisLen;
            m[9] = ay * axisLen * invS;
            m[10] = az * axisLen;
            m[11] = 0f;
            // column 3: midpoint in drawn space
            m[12] = midTrueX;
            m[13] = midTrueY * invS;
            m[14] = midTrueZ;
            m[15] = 1f;

            ribbon.Matrix = m;
            ribbon.AxisX = ax; ribbon.AxisY = ay; ribbon.AxisZ = az;
            ribbon.SideX = sideX; ribbon.SideY = sideY; ribbon.SideZ = sideZ;
            ribbon.Length3D = length3D;
            ribbon.StartX = sx; ribbon.StartY = sy; ribbon.StartZ = sz;
            ribbon.EndX = ex; ribbon.EndY = ey; ribbon.EndZ = ez;
            return true;
        }

        /// <summary>
        /// Half size (true cells) of the square impact-flare billboard. Must match
        /// the radii the fragment shader draws (star arms + impact burst + bloom),
        /// so the flare always fades out inside its quad.
        /// </summary>
        public static float ImpactFlareHalfSize(float arcSize, float impactSize, float widthScale)
        {
            float ws = widthScale > 0f ? widthScale : 1f;
            return MathF.Max(MathF.Max(arcSize * ws * 2.0f, impactSize * ws * 2.2f), 0.25f);
        }

        /// <summary>
        /// Builds the impact-flare billboard: a vertical camera-facing quad centred
        /// on the TRUE-space impact point (the beam's end). Local X = the horizontal
        /// direction perpendicular to the camera's ground view direction, local Z =
        /// world up (both scaled to 2 * halfSize), so the fragment stage can draw a
        /// compact 4-point star (world-vertical arm + horizontal arm) plus the
        /// round impact burst in the quad's own 2D coordinates. Returns a
        /// column-major matrix in IsoRim drawn space (y divided by squash).
        /// </summary>
        public static bool BuildImpactFlare(
            float endX,
            float endY,
            float endZ,
            float camForwardX,
            float camForwardY,
            float camForwardZ,
            float squash,
            float halfSize,
            out float[] matrix)
        {
            matrix = Array.Empty<float>();
            if (!(squash > 1e-6f) || !(halfSize > 1e-4f))
            {
                return false;
            }

            // toCam = -camForward; horizontal right = normalize(cross(up, toCam))
            // = normalize((-camForwardZ, 0, camForwardX)).
            float ux = -camForwardZ;
            float uz = camForwardX;
            float ul = MathF.Sqrt(ux * ux + uz * uz);
            if (ul < 1e-4f)
            {
                // Looking straight down: any horizontal axis works.
                ux = 1f;
                uz = 0f;
                ul = 1f;
            }
            ux /= ul;
            uz /= ul;

            // Depth nudge: slide the billboard toward the camera along the view
            // ray by a fraction of its own size. Moving along the view ray keeps
            // the screen position EXACTLY unchanged (orthographic and
            // perspective alike) but lets the flare float just in front of the
            // target's body silhouette, so the cross star is not half-swallowed
            // when the impact point sits on / inside the target.
            float bias = halfSize * 0.80f;
            float cx = endX - camForwardX * bias;
            float cy = endY - camForwardY * bias;
            float cz = endZ - camForwardZ * bias;

            float s = halfSize * 2f;
            float invS = 1f / squash;
            float[] m = new float[16];
            // column 0: local X = horizontal right * size
            m[0] = ux * s;
            m[1] = 0f;
            m[2] = uz * s;
            m[3] = 0f;
            // column 1: local Y (unused by the flat plane mesh)
            m[4] = 0f;
            m[5] = invS;
            m[6] = 0f;
            m[7] = 0f;
            // column 2: local Z = world up * size (drawn space: y / squash)
            m[8] = 0f;
            m[9] = s * invS;
            m[10] = 0f;
            m[11] = 0f;
            // column 3: impact point in drawn space (nudged toward the camera)
            m[12] = cx;
            m[13] = cy * invS;
            m[14] = cz;
            m[15] = 1f;
            matrix = m;
            return true;
        }
    }
}