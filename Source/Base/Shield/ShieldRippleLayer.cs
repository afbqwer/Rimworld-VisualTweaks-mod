using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using VisualTweaks.Shield3D;
using VisualTweaks.ShieldRipple3D;

namespace VisualTweaks
{
    /// <summary>
    /// Ripples on projectile-interceptor shields at the moment a shot is stopped.
    ///
    /// 2D path: a shield hit and an explosion shockwave are the same shape on
    /// screen — a ring expanding on a ground-plane quad — so the ripples are
    /// queued through the existing shockwave renderer with their own material
    /// constants. Two reasons that is the right call and not just the cheap one:
    ///
    /// 1. The 2D shockwave scene grab is taken at queue 3177, which is after the
    ///    shield itself (MoteGlow, 3151). The refracted sample therefore already
    ///    contains the shield's own glow ring, and the ripple visibly bends it —
    ///    exactly the "the surface is being disturbed" read we want.
    /// 2. A second shader with its own scene grab would mean a second full-frame
    ///    copy every frame. Shield hits are not rare: a mech cluster shield can
    ///    soak dozens of bullets per second in a raid. Refraction-by-reuse costs
    ///    nothing extra when no ripple is alive.
    ///
    /// 3D path (IsoRim view on): the same spawn is also recorded as a
    /// <see cref="ShieldRippleModel"/> (shell centre / radius / hit direction /
    /// arc length) and handed to the optional IsoRim presenter. The 3D ripple is
    /// a geodesic compression ring running over the real dome / bubble shell
    /// with a scene-grab lens, so the 2D ground quad is not drawn while the 3D
    /// presenter is live. Everything 2D-only (the rim pin and the silhouette
    /// clip) stays on the 2D instance untouched.
    /// </summary>
    internal sealed class ShieldRippleLayer : IOverlayLayer
    {
        /// <summary>Fallback ripple tint when the caller could not resolve the shell colour (pale cyan, the 2D default dome colour).</summary>
        private static readonly Color DefaultTint = new Color(0.78f, 0.93f, 1f, 1f);
        /// <summary>
        /// Independent of <see cref="VisualTweaksSettings.MaxRippleCount"/>: a shield
        /// ripple is a fraction of the size of a shockwave and several hits often land
        /// inside one animation, so a much smaller ceiling still never looks starved.
        /// </summary>
        private const int MaxRipples = 64;

        // ------------------------------------------------------------------
        // Damage response.
        //
        // The impact decides how big the ripple is, not the shield: a pistol round and a
        // charge lance hitting the same dome should not look identical. The shield only
        // supplies a ceiling, because a ripple wider than the dome has nowhere to travel
        // and the silhouette clip turns it into a flat arc plastered along the edge.
        //
        // Size itself is not decided here — it lives in ShieldImpactFootprint, which the
        // interception flare also uses (same curve shape, separate tuning). Only the two
        // responses unique to a ripple are local: strength and duration.
        // ------------------------------------------------------------------

        private const float StrengthExponent = 0.35f;
        private const float DurationExponent = 0.5f;

        /// <summary>Strength ceiling per ripple; the settings slider multiplies below it.</summary>
        private const float MaxRippleStrength = 2.6f;

        /// <summary>
        /// Material constants for this renderer instance. The renderer creates its own
        /// material, so these do not leak into the explosion shockwaves.
        ///
        /// _Params3 = (radial noise amplitude, angular frequency, angular softness, -).
        /// The angular frequency is lower than the shockwave's because the quad is small:
        /// the same frequency would read as jitter instead of a bend.
        ///
        /// _Params4 = (refraction as a fraction of the quad radius, crest gain, -, -).
        /// The refraction sits between the shockwave's 0.18 and a hard lens: strong
        /// enough to visibly displace the shield's ring, weak enough that a ripple on a
        /// 5-cell shield does not smear the pawns standing under it.
        /// </summary>
        private static readonly Vector4 RippleParams3 = new Vector4(0.012f, 2.4f, 6f, 0f);

        private static readonly Vector4 RippleParams4 = new Vector4(0.22f, 0.12f, 0f, 0f);

        private readonly List<ExplosionRippleInstance> ripples =
            new List<ExplosionRippleInstance>(MaxRipples);

        // Parallel to `ripples` (same append, trim and prune order): the extra
        // 3D-only fields (shell centre / radius / hit direction / tint) that the
        // 2D quad instance has no place for. Kept in lockstep even when no IsoRim
        // presenter is registered so the two lists can never drift apart.
        private readonly List<ShieldRippleSpawn> ripples3D =
            new List<ShieldRippleSpawn>(MaxRipples);

        private readonly List<ShieldRippleModel> models3D =
            new List<ShieldRippleModel>(MaxRipples);

        private readonly List<ShieldRippleModel> modelPool =
            new List<ShieldRippleModel>(MaxRipples);

        private ExplosionRippleRenderer? renderer;
        private bool errorLogged;

        // Same shield, same tick: collapse to one ripple. A burst that all resolves in
        // one tick would otherwise stack N identical rings on the same pixel, which
        // reads as a single brighter ring at N times the fill cost.
        private int lastSpawnShieldId = -1;
        private int lastSpawnTick = -1;

        /// <summary>
        /// True when shield ripples should appear. The shader belongs to the shockwave
        /// feature, so it has to be resolved and compiled — but the shockwave's own
        /// on/off switch is deliberately not part of this gate: turning off explosion
        /// shockwaves must not silently turn off shield feedback.
        /// </summary>
        internal static bool Active =>
            ExplosionRippleBridge.ShaderReady
            && VisualTweaksSettings.shieldRippleEnabled;

        /// <summary>
        /// Called from the interceptor patch. <paramref name="hitPos"/> is the
        /// projectile's position after the step that crossed the shield, and
        /// <paramref name="damage"/> is what that projectile was going to deal — the
        /// shield stopped it, so this is the only measure of how hard the hit was.
        ///
        /// The host and radius are passed rather than a CompProjectileInterceptor
        /// because the VEF repulsor reports the same event from a different comp. The
        /// ripple only needs the silhouette, its centre and its size; neither of the
        /// two comp types has to be known here.
        /// </summary>
        /// <param name="bubble">
        /// True when the shield is a personal bubble around <paramref name="host"/>
        /// (shield belt / VEF bubble / worn suit). The 3D presenter draws a full
        /// ellipsoid for those instead of the dome hemisphere; the 2D path is
        /// unaffected (both are ground circles there).
        /// </param>
        /// <param name="tint">
        /// Shell colour for the 3D crest glow. Null falls back to
        /// <see cref="DefaultTint"/>; the 2D ripple is purely refractive and
        /// does not use it.
        /// </param>
        internal void Spawn(Thing? host, float shieldRadius, Vector3 hitPos, float damage, bool bubble = false, Color? tint = null)
        {
            if (host == null || !host.Spawned)
            {
                return;
            }

            TickManager? tickManager = Find.TickManager;
            if (tickManager == null)
            {
                return;
            }

            if (!(shieldRadius > 0.01f))
            {
                return;
            }

            int now = tickManager.TicksGame;
            int shieldId = host.thingIDNumber;
            if (shieldId == lastSpawnShieldId && now == lastSpawnTick)
            {
                return;
            }

            Vector3 center = host.DrawPos;
            float dx = hitPos.x - center.x;
            float dz = hitPos.z - center.z;
            float distSq = dx * dx + dz * dz;
            if (distSq < 1e-6f)
            {
                // Dead centre: no direction to place the ripple along. Only reachable
                // when a projectile spawns inside the shield and the geometry gives us
                // nothing; one skipped frame of feedback is the right trade.
                return;
            }

            // Pin the ripple exactly on the silhouette. Two reasons, and the second one
            // is what makes the shader clip exact:
            //
            // 1. The segment that triggered this call crossed the circle outline, so the
            //    impact is within one tile-step of the rim. Pulling it onto the rim is a
            //    sub-tile correction, not a relocation.
            // 2. The clip term below assumes the impact point lies on the shield sphere.
            //    If it were allowed to sit inside, the local circle would need a second
            //    constant term and the ripple would be clipped into a sliver.
            //
            // A projectile stopped at the exact centre has no usable direction and was
            // rejected above, so there is no case left where pinning to the rim is wrong
            // by more than that one tile-step.
            float dist = Mathf.Sqrt(distSq);
            float dirX = dx / dist;
            float dirZ = dz / dist;

            float x = center.x + dirX * shieldRadius;
            float z = center.z + dirZ * shieldRadius;

            // Damage drives all three values. The ratio carries the player's damage
            // scale, so one slider moves size, strength and duration together; size is
            // resolved by the shared footprint so the flare at the same impact matches.
            float ratio = ShieldImpactFootprint.RippleDamageRatio(damage);
            float radius = ShieldImpactFootprint.RippleCells(damage, shieldRadius);

            float intensity = Mathf.Clamp(
                VisualTweaksSettings.shieldRippleIntensity
                    * Mathf.Pow(ratio, StrengthExponent),
                VisualTweaksSettings.MinShieldRippleIntensity,
                MaxRippleStrength);

            // Duration is capped by the settings maximum, not by the shield: a long
            // ripple is a readability question, not a geometry one.
            float life = Mathf.Clamp(
                VisualTweaksSettings.shieldRippleDuration
                    * Mathf.Pow(ratio, DurationExponent),
                VisualTweaksSettings.MinShieldRippleDuration,
                VisualTweaksSettings.MaxShieldRippleDuration);

            // Clip curvature in quad-local units: 1 / (2 * R_local) where
            // R_local = shieldRadius / quadRadius. Large shields converge on 0, which
            // degenerates to a straight cut — correct, since their edge is nearly flat
            // across a ripple this small.
            float quadRadius = radius * ExplosionRippleRenderer.QuadOvershoot;
            float clipCurvature = quadRadius / (2f * shieldRadius);

            float diameter = radius * 2f * ExplosionRippleRenderer.QuadOvershoot;

            Matrix4x4 matrix = default;
            matrix.m00 = diameter;
            matrix.m11 = 1f;
            matrix.m22 = diameter;
            matrix.m33 = 1f;
            matrix.m03 = x;
            matrix.m13 = ExplosionRippleRenderer.Altitude;
            matrix.m23 = z;

            float seed = Rand.Value;

            TrimToCap();
            ripples.Add(new ExplosionRippleInstance
            {
                X = x,
                Z = z,
                Radius = radius,
                Life = life,
                InvLife = 1f / life,
                Intensity = intensity,
                Seed = seed,
                AngleMin = 0f,
                AngleMax = -1f,
                // A thin band: the whole point is that it reads as a snap rather than a
                // wave. The shockwave's 0.13-0.17 is normalised against a quad several
                // tiles across; on a 1-cell quad the same number would be a thick blob,
                // so this goes the other way and stays tight. The tail is near zero for
                // the same reason — a rarefaction wake needs room to read as a wake.
                BandWidth = 0.16f,
                TailLength = 0.1f,
                ClipDirX = dirX,
                ClipDirZ = dirZ,
                ClipCurvature = clipCurvature,
                ClipEnabled = 1f,
                Matrix = matrix,
                StartTick = now,
                StartRealtime = Time.realtimeSinceStartup,
                UseTicks = true,
            });

            // 3D twin of the same spawn: the ripple is evaluated on the true shell
            // (centre of the shield, not the pinned rim point) and the hit direction
            // is lifted onto the shell wall the same way the M3 impact styles are:
            // dome shots hit a little above the equator, bubble shots at wearer height.
            float aspectY = 1f;
            float centerY = 0f;
            if (bubble)
            {
                Shield3DMath.PersonalBubbleGeometry(shieldRadius, out aspectY, out centerY);
            }

            float elevation = bubble ? 0.16f : Mathf.Clamp(0.55f / shieldRadius, 0.05f, 0.35f);
            ShieldRipple3DMath.Direction(dirX, dirZ, elevation, out float d3x, out float d3y, out float d3z);
            Color c = tint ?? DefaultTint;
            ripples3D.Add(new ShieldRippleSpawn
            {
                CenterX = center.x,
                CenterZ = center.z,
                CenterY = centerY,
                LiftY = Floor3DSeam.Lift(host),
                Radius = shieldRadius,
                AspectY = aspectY,
                Bubble = bubble,
                DirX = d3x,
                DirY = d3y,
                DirZ = d3z,
                ArcRadius = radius,
                Intensity = intensity,
                Life = life,
                Seed = seed,
                TintR = c.r,
                TintG = c.g,
                TintB = c.b,
                StartTick = now,
                StartRealtime = Time.realtimeSinceStartup,
                UseTicks = true,
            });

            lastSpawnShieldId = shieldId;
            lastSpawnTick = now;
        }

        public void Draw(Map map, in OverlayFrame frame)
        {
            if (!Active || ripples.Count == 0)
            {
                return;
            }

            TrimToCap();
            PruneExpired(frame.Tick);
            if (ripples.Count == 0)
            {
                return;
            }

            try
            {
                if (TryDraw3D(map, frame.Tick))
                {
                    return;
                }

                if (renderer == null)
                {
                    renderer = new ExplosionRippleRenderer(RippleParams3, RippleParams4);
                }

                renderer.Draw(frame.View, ripples, frame.Tick);
            }
            catch (Exception ex)
            {
                // Same policy as the shockwave layer: one broken effect disables itself
                // for the session instead of spamming the log or drawing garbage.
                if (!errorLogged)
                {
                    errorLogged = true;
                    Log.Error("[Visual Tweaks] Shield ripple draw failed: " + ex);
                }

                renderer?.Dispose();
                renderer = null;
                ripples.Clear();
                ripples3D.Clear();
            }
        }

        public void Dispose()
        {
            renderer?.Dispose();
            renderer = null;
            ripples.Clear();
            ripples3D.Clear();
            models3D.Clear();
            errorLogged = false;
            lastSpawnShieldId = -1;
            lastSpawnTick = -1;
        }

        /// <summary>
        /// Ages both lists once (same rule the 2D renderer applies: keep while
        /// age &lt; Life, oldest first). Pruning here as well as in the 2D
        /// renderer is harmless (it finds nothing left to remove) and keeps the
        /// parallel 3D list in lockstep by index.
        /// </summary>
        private void PruneExpired(int nowTick)
        {
            if (ripples3D.Count != ripples.Count)
            {
                // Defensive: should never happen, but never index past a shorter
                // twin list if a future edit desynchronises them.
                ripples3D.Clear();
                for (int i = 0; i < ripples.Count; i++)
                {
                    ripples3D.Add(default);
                }
            }

            for (int i = ripples.Count - 1; i >= 0; i--)
            {
                if (ripples[i].AgeSeconds(nowTick) >= ripples[i].Life)
                {
                    ripples.RemoveAt(i);
                    ripples3D.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Builds one model per live ripple and submits the whole set to the
        /// IsoRim 3D presenter. Returns false without touching the 2D renderer
        /// when no presenter is registered or the 3D view is not drawing, so the
        /// 2D path runs exactly as it did before.
        /// </summary>
        private bool TryDraw3D(Map map, int nowTick)
        {
            if (!ShieldRipple3DSeam.Registered || ripples3D.Count != ripples.Count)
            {
                return false;
            }

            models3D.Clear();
            for (int i = 0; i < ripples.Count; i++)
            {
                ShieldRippleSpawn s = ripples3D[i];
                ShieldRippleModel m;
                if (i < modelPool.Count)
                {
                    m = modelPool[i];
                }
                else
                {
                    m = new ShieldRippleModel();
                    modelPool.Add(m);
                }

                m.Bubble = s.Bubble;
                m.CenterX = s.CenterX;
                m.CenterZ = s.CenterZ;
                m.CenterY = s.CenterY;
                m.LiftY = s.LiftY;
                m.Radius = s.Radius;
                m.AspectY = s.AspectY;
                m.DirX = s.DirX;
                m.DirY = s.DirY;
                m.DirZ = s.DirZ;
                m.ArcRadius = s.ArcRadius;
                m.Age = AgeOf(in s, nowTick);
                m.Life = s.Life;
                m.Intensity = s.Intensity;
                m.Seed = s.Seed;
                m.TintR = s.TintR;
                m.TintG = s.TintG;
                m.TintB = s.TintB;
                models3D.Add(m);
            }

            return ShieldRipple3DRuntime.TryDraw(map, models3D);
        }

        private static float AgeOf(in ShieldRippleSpawn s, int nowTick)
        {
            // Same clock rule as ExplosionRippleInstance.AgeSeconds.
            float age = s.UseTicks
                ? (nowTick - s.StartTick) / 60f
                : Time.realtimeSinceStartup - s.StartRealtime;
            return age > 0f ? age : 0f;
        }

        private void TrimToCap()
        {
            if (ripples.Count > MaxRipples)
            {
                int drop = ripples.Count - MaxRipples;
                ripples.RemoveRange(0, drop);
                if (ripples3D.Count >= drop)
                {
                    ripples3D.RemoveRange(0, drop);
                }
                else
                {
                    ripples3D.Clear();
                }
            }
        }
    }

    /// <summary>3D-only fields of one shield ripple spawn (the 2D instance holds the ground-quad ones).</summary>
    internal struct ShieldRippleSpawn
    {
        public bool Bubble;
        public float CenterX;
        public float CenterZ;
        public float CenterY;
        public float LiftY;
        public float Radius;
        public float AspectY;
        public float DirX;
        public float DirY;
        public float DirZ;
        public float ArcRadius;
        public float Intensity;
        public float Life;
        public float Seed;
        public float TintR;
        public float TintG;
        public float TintB;
        public int StartTick;
        public float StartRealtime;
        public bool UseTicks;
    }
}
