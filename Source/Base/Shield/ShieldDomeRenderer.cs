using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using VisualTweaks.Shield3D;
using DrawProperty = Waylith.Rendering.DrawProperty;
using DrawPropertyBlock = Waylith.Rendering.DrawPropertyBlock;
using NVector4 = System.Numerics.Vector4;

namespace VisualTweaks
{
    /// <summary>
    /// Draws the custom shield dome, and one impact quad per recorded impact, in
    /// place of vanilla's two quads.
    ///
    /// Called from the <c>PostDraw</c> prefix, i.e. from inside the thing draw pass at
    /// the shield's own position. That is deliberate: it inherits vanilla's visibility
    /// gating (spawned, dynamic-draw list, altitude layer) instead of rebuilding it, and
    /// it keeps the shield's place in the transparent queue without a second
    /// registration path to keep in sync. The one exception is a shield whose host was
    /// destroyed: that host never gets another PostDraw, so the map overlay draws the
    /// same break surface through <see cref="DrawDetachedBreak"/>.
    ///
    /// One material per surface, one draw for the dome plus one per live impact.
    /// Everything that differs per draw (alpha, radius, colour, bearing) travels as
    /// a draw property; only the look constants live on the material, so the number
    /// of shields changes the number of draw calls and nothing else.
    ///
    /// No instancing. Vanilla already submits one quad per shield per frame and shields
    /// are counted in ones and twos per map; batching would cost a compute buffer, a
    /// per-instance parameter layout and a second code path for a saving that cannot be
    /// measured here. The ripple renderer batches because hits arrive in bursts of
    /// dozens, which is a different problem.
    /// </summary>
    internal static class ShieldDomeRenderer
    {
        // Reused shell snapshots: one for a live dome and one for a detached
        // break (separate instances so a break drawn while a dome is being built
        // can never alias the other's model). The 3D presenter copies everything
        // it needs out of the model synchronously inside TryDraw and never keeps
        // the reference, and the Base renderer only uses it for that one call,
        // so one instance per path removes a per-shield per-frame allocation.
        private static readonly ShieldShellModel DomeShellScratch = new ShieldShellModel();
        private static readonly ShieldShellModel BreakShellScratch = new ShieldShellModel();

        // ------------------------------------------------------------------
        // Flare look.
        // ------------------------------------------------------------------

        /// <summary>
        /// How far the flare reaches inward, as a fraction of the radius — a radial
        /// quantity, deliberately independent of the angular width.
        ///
        /// Deriving depth from the width was a mistake with a specific failure: depth
        /// then equals width times tan(half-angle), so the narrower the flare the shorter
        /// it gets, and on a large shield (5 degrees) it collapsed into a notch at the
        /// rim. Width answers "how wide is the beam", depth answers "how far into the
        /// dome does it reach"; nothing ties the two.
        ///
        /// There is no ceiling. One was tried — 6 cells, to stop the 25-cell gravship
        /// generator from laying a long wedge over everything standing under it — and it
        /// caused the mirror-image complaint: 6 cells is 24% of a 25-cell radius, so the
        /// streak sat at the rim looking like a nick. Proportion is the thing that reads
        /// consistently at every size, so the fraction is the whole rule; only the floor
        /// survives, because a 2-cell shield would otherwise get a sub-cell stub.
        /// </summary>
        private const float FlareDepthShare = 0.78f;

        private const float FlareMinDepthCells = 2.5f;

        /// <summary>
        /// Damage that maps to a damage factor of exactly 1.0 — a vanilla bullet in the
        /// 10-15 band, same reference the shield ripple uses.
        /// </summary>
        private const float FlareReferenceDamage = 12f;

        /// <summary>
        /// The two clamps that make the damage response safe. Without them a 200-damage
        /// charge blast is 17x a pistol round, which saturates the whole dome white and
        /// stops reading as a direction; and a 3-damage spit round rounds to nothing.
        /// The response is sub-linear via the influence exponent, then clamped.
        /// </summary>
        private const float FlareMinDamageFactor = 0.55f;

        private const float FlareMaxDamageFactor = 1.8f;

        // ------------------------------------------------------------------
        // Panel-style hit reaction.
        // ------------------------------------------------------------------


        /// <summary>Vanilla's own colour for an inactive shield that is selected.</summary>
        private static readonly Color InactiveColor = new Color(0.2f, 0.2f, 0.2f);

        /// <summary>
        /// The quad margin vanilla uses for Other/ForceField. Its soft rim is drawn
        /// past the radius the game blocks at, and the stock quad is enlarged by this
        /// factor to give that glow somewhere to land. The stock-like style needs the
        /// same room for the same reason; the crisp and panel styles must NOT use it,
        /// because their whole contract is that the silhouette sits on r == 1.
        ///
        /// Shared with <see cref="PersonalShieldRenderer"/>: it uses the same
        /// stock-like surface, so it needs the same margin for the same reason.
        /// </summary>
        internal const float VanillaQuadMargin = 1.1601562f;

        /// <summary>
        /// Vanilla's texture margin belongs to every surface whose soft rim runs
        /// past r == 1: the two stock-like profiles and the hex bubble, which is
        /// a bubble surface with a net clipped inside it. Crisp and panel sit
        /// exactly on the gameplay radius. Shared by the live dome and the
        /// detached break so the two cannot drift apart on a future style.
        /// </summary>
        private static float QuadMargin(ShieldDomeStyle surface) =>
            surface == ShieldDomeStyle.Vanilla
                || surface == ShieldDomeStyle.Bubble
                || surface == ShieldDomeStyle.HexBubble
                ? VanillaQuadMargin
                : 1f;

        // Vanilla's ForceFieldCone is a fixed-width sector: only its alpha fades,
        // its angular extent does not follow damage. The brighten reaction keeps
        // that fixed width (the stock value is 30 degrees, adjustable in settings).
        // The painted flare still uses the damage-driven width, because a wedge that
        // has to point is a different cue.

        private static readonly float Altitude =
            Altitudes.AltitudeFor(AltitudeLayer.MoteOverhead);

        private static readonly int ParamsId = Shader.PropertyToID("_Params");
        private static readonly int Params3Id = Shader.PropertyToID("_Params3");
        private static readonly int Params4Id = Shader.PropertyToID("_Params4");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        // Reused every frame; DrawPropertyBlock wraps these arrays without allocating,
        // and the engine copies the span into its arena during the DrawMesh call, so
        // one array can back every draw in the loop.
        private static readonly DrawProperty[] properties = new DrawProperty[4];

        /// <summary>
        /// Returns false when nothing was drawn, so the caller can hand the frame back
        /// to vanilla instead of skipping it. Every early exit here is a reason the
        /// stock drawing is the better answer, and the calling patch treats false as
        /// exactly that — "I did not draw, so you draw".
        ///
        /// The vanilla projector adapter. Everything the draw needs is read from the
        /// interceptor here and handed to <see cref="DrawCore"/>; a second adapter
        /// (VefRepulsorShieldCompat) supplies the same numbers from VEF's shield-field
        /// comp, so the shader path itself has no knowledge of either comp type.
        /// </summary>
        internal static bool Draw(CompProjectileInterceptor comp, float alpha)
        {
            if (comp == null)
            {
                return false;
            }

            ThingWithComps? parent = comp.parent;
            if (parent == null)
            {
                return false;
            }

            return DrawCore(
                comp,
                parent,
                comp.Props.radius,
                comp.Props.color,
                alpha,
                comp.Active,
                Find.Selector.IsSelected(parent),
                ShieldStyle.For(ShieldHexTarget.Large, parent, comp.parent.def));
        }

        /// <summary>
        /// The VEF repulsor adapter. A repulsor is a building with its own shield
        /// comp, and VEF's own draw has no alpha of its own: opacity lives in the
        /// def's health colour. The adapter resolves that colour and alpha, and
        /// <paramref name="present"/> says whether the stock draw would be up at all
        /// (active and holding energy), because a dissolve must outlive that state.
        /// </summary>
        internal static bool Draw(
            ThingComp comp,
            Thing host,
            float radius,
            float alpha,
            Color color,
            bool present)
        {
            return DrawCore(
                comp,
                host,
                radius,
                color,
                alpha,
                present,
                selected: false,
                ShieldStyle.For(ShieldHexTarget.Large, host, comp.parent.def));
        }

        private static bool DrawCore(
            ThingComp comp,
            Thing host,
            float radius,
            Color baseColor,
            float alpha,
            bool present,
            bool selected,
            in ShieldStyle style)
        {
            if (!ShieldDomeBridge.ShaderReady)
            {
                return false;
            }

            if (host == null || !host.Spawned)
            {
                return false;
            }

            if (radius <= 0.01f)
            {
                return false;
            }

            Vector3 center = host.DrawPos;

            // ------------------------------------------------------------------
            // Dissolve.
            //
            // A broken shield has no alpha of its own: vanilla's GetCurrentAlpha()
            // falls to zero with Active, so the surface has to carry its own clock
            // and its own brightness for the few ticks it takes to fall apart. The
            // patch starts that clock at the four real shutdown points; here it is
            // only read. Progress advances on TicksGame, so it freezes on pause and
            // speeds up with game speed like a vanilla mote.
            // ------------------------------------------------------------------
            // The break animation is per surface now. Vanilla means "do not draw a
            // custom break at all", which restores the one-frame disappearance;
            // Dissolve is the continuous tear; HexDissipate is the panel loss and
            // needs the baked lattice, so a missing texture falls back to the tear.
            ShieldBreakStyle breakStyle = style.Break;
            bool customBreak = breakStyle != ShieldBreakStyle.Vanilla;
            ShieldRestoreStyle restoreStyle = style.Restore;
            bool hexActive = style.HasLattice(ShieldHexTarget.Large);
            float dissolveMode = breakStyle
                == ShieldBreakStyle.HexDissipate && hexActive
                ? 5f
                : 2f;

            ShieldDissolveLog.State? dissolve = null;
            ShieldDissolveLog.State? dissolveState = null;
            float dissolveProgress = 0f;
            if (customBreak)
            {
                dissolve = ShieldDissolveLog.Progress(
                    comp,
                    out dissolveProgress,
                    out dissolveState);
            }

            int now = Find.TickManager?.TicksGame ?? 0;

            // The up edge owns the restore animation. Observed here rather than from a
            // tick patch because this is the one place that already knows what "up"
            // means for both adapters: Active for an interceptor, active plus charge
            // for a repulsor. See ShieldRestoreLog.
            int restoreTicks = Mathf.RoundToInt(
                VisualTweaksSettings.largeShieldRestoreTicks);

            // The down edge owns the vanish animation, and it is observed *before* the
            // restore edge on purpose: a shield that goes away and comes back inside
            // the instant window has to take its fade-in down with it, otherwise the
            // player sees a fade-out stacked on a fade-in for a shield that never
            // really left.
            ShieldVanishStyle vanishStyle = style.Vanish;
            ShieldVanishLog.State? vanish = null;
            float vanishProgress = 0f;
            bool vanishWanted = vanishStyle != ShieldVanishStyle.None;
            if (vanishWanted)
            {
                vanish = ShieldVanishLog.Observe(
                    comp,
                    present,
                    alpha > 0f,
                    alpha,
                    radius,
                    Mathf.RoundToInt(VisualTweaksSettings.largeShieldVanishTicks),
                    dissolve == null,
                    out bool instantReturn,
                    out vanishProgress);
                if (instantReturn)
                {
                    ShieldRestoreLog.Cancel(comp);
                }
            }

            ShieldRestoreLog.State? restoreState = ShieldRestoreLog.Observe(
                comp,
                present,
                restoreTicks,
                VisualTweaksSettings.shieldRestoreOnFirstSight);

            // A tear that started underneath a fade — an EMP landing while the dome is
            // already powering down — takes the frame over and drops the fade. Break
            // wins; the two never play together.
            if (dissolve != null && vanish != null)
            {
                ShieldVanishLog.Cancel(comp);
                vanish = null;
            }

            // A break is only ever *drawn* while the shield is down. On the tick a
            // Deactivate() begins, Active can still be true for the rest of that tick;
            // that tick is skipped, not canceled, and the tear starts on the next one.
            //
            // On any later tick, present means the shield is back. If it returned
            // within InstantRecoveryTicks the whole thing happened too fast to read —
            // several mods break and restore a shield in one motion — so neither the
            // tear nor the restore may play. Beyond that window the shield really was
            // down: end the tear and fade it back in.
            if (dissolve != null && present)
            {
                int age = now - dissolve.StartTick;
                if (age > 0)
                {
                    ShieldDissolveLog.Cancel(comp);
                    dissolve = null;
                    dissolveState = null;

                    if (age > ShieldRestoreLog.InstantRecoveryTicks
                        && restoreStyle != ShieldRestoreStyle.None)
                    {
                        ShieldRestoreLog.Begin(comp, restoreTicks);
                    }
                    else
                    {
                        // Observe() may have stamped this frame's up edge already.
                        // An instant break-and-restore must leave no trace.
                        ShieldRestoreLog.Cancel(comp);
                    }
                }
            }

            // A disable and re-enable that both land between two draws never gives
            // Observe() a false sample, so its up edge cannot fire. The break state is
            // proof that the shield did go down; once that break has played out while
            // the shield is present again, use it as the reactivation signal.
            if (dissolve == null
                && present
                && customBreak
                && restoreStyle != ShieldRestoreStyle.None
                && ShieldDissolveLog.TryConsumeFinished(comp, dissolveState))
            {
                ShieldRestoreLog.Begin(comp, restoreTicks);
            }

            // A break surface is submitted only while the shield is actually down, and
            // only after it has outlived the instant-recovery window. Holding the first
            // few frames back is what makes a sub-frame break invisible: nothing has
            // been painted yet when the reactivation cancels it above.
            bool breaking = dissolve != null
                && !present
                && now - dissolve.StartTick > ShieldRestoreLog.InstantRecoveryTicks;

            if (breaking && dissolve != null)
            {
                // The delay is not part of the animation: remap the clock so the
                // first visible frame is the untouched dome (progress 0) and the tear
                // still finishes on the original end tick.
                int visibleSpan = Mathf.Max(
                    1,
                    dissolve.DurationTicks - ShieldRestoreLog.InstantRecoveryTicks);
                dissolveProgress = Mathf.Clamp01(
                    (float)(now - dissolve.StartTick
                        - ShieldRestoreLog.InstantRecoveryTicks)
                    / visibleSpan);
            }

            // ------------------------------------------------------------------
            // Restore.
            //
            // The opposite edge of the dissolve: a shield that just became available
            // again fades in, and Grow additionally inflates it from a fraction of
            // its radius. The alpha still comes from vanilla, so this only scales a
            // surface that vanilla would already show — an unselected player shield
            // stays hidden through its own alpha rather than being forced visible.
            // A break in flight owns the frame, so no restore is applied to it.
            // ------------------------------------------------------------------
            float restoreProgress = -1f;
            if (dissolve == null && restoreStyle != ShieldRestoreStyle.None)
            {
                float? progress = ShieldRestoreLog.Progress(restoreState);
                if (progress.HasValue)
                {
                    restoreProgress = progress.Value;
                }
            }

            float restoreAlpha = 1f;
            float drawnRadius = radius;
            if (restoreProgress >= 0f)
            {
                float eased = ShieldRestoreLog.Ease(restoreProgress);
                restoreAlpha = eased;
                if (restoreStyle == ShieldRestoreStyle.Grow)
                {
                    drawnRadius = radius * Mathf.Lerp(
                        ShieldRestoreLog.GrowStartScale,
                        1f,
                        eased);
                }
            }

            // ------------------------------------------------------------------
            // Vanish.
            //
            // A shield that goes away without breaking has no event to hang on and,
            // for the same reason the dissolve has none, no alpha of its own: whatever
            // ended it — a charge cycle starting, a timed activation running out, a
            // stun, dormancy, VEF switching a repulsor off — only ever changes a
            // condition that vanilla reads while drawing. ShieldVanishLog watches that
            // read and keeps the brightness the surface had on its last shown frame,
            // which is the only value a fade can start from: by the time the state is
            // false, vanilla's alpha is already zero.
            //
            // Fade runs from that frozen value to the surface's *current* steady alpha
            // rather than to zero. A def with minAlpha > 0 keeps a dim dome on screen
            // when it is down; fading below that would dip and then pop back up.
            // ------------------------------------------------------------------
            float vanishAlpha = -1f;
            if (vanish != null && !breaking)
            {
                float eased = ShieldVanishLog.Ease(vanishProgress);
                vanishAlpha = Mathf.Lerp(vanish.StartAlpha, alpha, eased);

                // Shrink is Grow backwards. Only applied when the surface really is
                // going dark: a minAlpha dome stays on screen at full radius, and
                // shrinking it would snap back at the end of the fade.
                if (vanishStyle == ShieldVanishStyle.Shrink && alpha <= 0.01f)
                {
                    drawnRadius = Mathf.Lerp(
                        vanish.StartSize,
                        vanish.StartSize * ShieldVanishLog.ShrinkEndScale,
                        eased);
                }
            }
            else
            {
                // Not running (finished, cancelled, or suppressed by a break): drop the
                // reference so no later branch thinks a fade still owns the frame.
                vanish = null;
            }

            // 2 * radius normally, with no texture-margin factor: the shader puts the
            // silhouette on r == 1.0, so the quad edge and the gameplay radius are the
            // same circle. The stock-like style is the exception — its soft rim is
            // supposed to fade through r == 1 the way vanilla's does, so it gets the
            // same 1.1601562 margin vanilla uses for Other/ForceField.
            float quadMargin = QuadMargin(style.Surface);
            Matrix4x4 matrix = default;
            matrix.SetTRS(
                new Vector3(center.x, Altitude, center.z),
                Quaternion.identity,
                new Vector3(
                    drawnRadius * 2f * quadMargin,
                    1f,
                    drawnRadius * 2f * quadMargin));

            // Nothing is submitted while the surface is fully transparent, no break
            // is in flight and the last recorded hit has already faded. Deciding that
            // before touching the material keeps a hidden shield down to a few field
            // reads and one lookup per frame instead of an Ensure/ApplyLook pass. A
            // fading shield is the exception: its alpha is zero by definition, and the
            // surface has to outlive it for the length of the fade.
            if (dissolve == null
                && vanish == null
                && alpha <= 0f
                && !ShieldImpactLog.HasLive(comp))
            {
                return false;
            }

            ShieldDomeMaterial surface =
                ShieldMaterials.Get(ShieldHexTarget.Large, style.Surface);
            Material? mat = surface.Ensure();
            if (mat == null)
            {
                return false;
            }

            surface.ApplyLook();

            // Vanilla paints a selected-but-inactive shield dark grey so "this is off"
            // is visible at a glance. A shield that is actively tearing itself apart is
            // emitting light, not sitting idle, so it keeps the def's colour. A shield
            // that is powering down is still the thing the player selected, so it keeps
            // its colour too; the grey arrives with the idle frame after the fade. The
            // VEF adapter never asks for this dimming: a repulsor that is off is not
            // drawn by VEF at all, so there is no "selected but idle" surface to
            // recolour. The per-object color override replaces the def's tint only
            // while the shield is actually drawn as itself. Vanilla's
            // selected-but-inactive grey still wins: that state is a status cue, not a
            // surface choice.
            Color drawnColor = style.Tint ?? baseColor;
            Color color = dissolve == null && vanish == null && !present && selected
                ? InactiveColor
                : drawnColor;

            bool hexBubble = style.IsHexBubble;

            // The net's hold is per shield and per frame, so it rides in
            // _Params4.z alongside the centre, which had two spare components.
            // Break draws overwrite it with their own hold inside DrawBreak.
            float hitHold = hexBubble ? CurrentHitHold(comp) : 0f;

            NVector4 tint = new NVector4(color.r, color.g, color.b, 1f);
            // _Params4.w is free; it carries the per-object hex color flags so a
            // material shared by shields with different overrides can still draw
            // different line / face colors.
            NVector4 centerParam = new NVector4(
                center.x,
                center.z,
                hitHold,
                style.HexColorFlags);
            float time = ShieldAnimationClock.Time;

            // Every shield reads one clock, so without a per-shield offset every scan
            // band on the map sweeps in lockstep — which reads worst right after a
            // load, when they all start from the same t. The offset is a hash of the
            // thing id: no save data, and the same shield gets the same phase on every
            // load. Only the HexBubble surface has a scan, and its t reaches nothing
            // else (the lattice is sampled with a fixed t), so the shift cannot move
            // any other animation on this or on another style.
            if (hexBubble)
            {
                time += ShieldHexBubble.ScanPhase(
                    host.thingIDNumber,
                    VisualTweaksSettings.hexBubbleScanPeriod);
            }

            // Pulse off replaces vanilla's GetCurrentAlpha() entirely: one fixed,
            // lower value, with no sin term left anywhere in the surface. Pulse on
            // keeps vanilla's own pulsing alpha as-is. A fade overrides both: it
            // carries its own value, because vanilla's has already reached the
            // surface's steady state by the time the fade starts.
            float alphaForDraw = vanishAlpha >= 0f ? vanishAlpha : alpha;
            float drawnAlpha = hexBubble
                ? ShieldHexBubble.Alpha(
                    alphaForDraw,
                    time,
                    VisualTweaksSettings.hexBubblePulse,
                    rawAlphaPulses: true)
                : alphaForDraw;

            bool drew = false;
            bool restoring = dissolve == null && restoreProgress >= 0f;

            // M3: while IsoRim's 3D view is live, the same shell state goes to the
            // 3D presenter (hemisphere mesh, fresnel, hex panels, geodesic impacts and
            // break). A false answer (no presenter, 3D view off, or a draw failure)
            // falls through to the original 2D path unchanged. In 3D the hex lattice
            // is procedural, so a HexWave hit never has to fall back to the flare.
            if (Shield3DRuntime.Active)
            {
                ShieldShellModel shell = BuildShell3D(
                    host,
                    center,
                    breaking ? radius : drawnRadius,
                    drawnAlpha * restoreAlpha * style.OpacityMultiplier,
                    style,
                    color,
                    time,
                    breaking ? dissolve : null,
                    dissolveProgress,
                    dissolveMode > 4.5f || breakStyle == ShieldBreakStyle.HexDissipate,
                    dissolve == null && vanish == null && !restoring ? comp : null);
                if (Shield3DRuntime.TryDraw(host.Map, shell))
                {
                    return true;
                }
            }

            try
            {
                // Hit reactions belong to a shield that is still standing. Once a
                // dissolve is in flight the break animation owns the frame: the hex
                // wave in particular can still be mid-spread when the shield fails,
                // and letting it run over the tear reads as a second, longer animation.
                // The personal belt already behaves this way (its dissolve returns
                // before DrawImpact), so this also keeps the two families aligned.
                // A restoring dome suppresses them for the same reason: a full-strength
                // flare on a surface that is still fading in reads as a second object.
                // A fading dome is the same story the other way round.
                if (dissolve == null && vanish == null && !restoring)
                {
                    // Which reaction is a player choice now, but not every surface can
                    // draw every one: the lattice wave needs the baked hex map, while the
                    // flare and the sector brightening are analytic. Each dome style keeps
                    // its own choice in the settings. A hex wave selected while the map is
                    // unavailable falls back to the flare, matching the dome's own fallback
                    // to the crisp surface in that case.
                    ShieldImpactStyle impactStyle = style.Impact;
                    if (impactStyle == ShieldImpactStyle.HexWave && !hexActive)
                    {
                        impactStyle = ShieldImpactStyle.Flare;
                    }

                    if (impactStyle == ShieldImpactStyle.HexWave)
                    {
                        drew |= DrawHexImpacts(
                            comp, mat, matrix, tint, centerParam, drawnRadius, time);
                    }
                    else
                    {
                        drew |= DrawFlares(
                            comp,
                            mat,
                            matrix,
                            tint,
                            centerParam,
                            drawnRadius,
                            time,
                            impactStyle == ShieldImpactStyle.Brighten);
                    }
                }

                if (breaking && dissolve != null)
                {
                    // Mode 2 or 5. Both break animations are driven by the same
                    // clock: _Params3 switches meaning from an impact's direction to
                    // the break's origin / progress / seed, so no extra uniform is
                    // needed for the choice between them.
                    drew = DrawBreak(
                        mat,
                        matrix,
                        tint,
                        centerParam,
                        radius,
                        dissolveMode,
                        dissolveProgress,
                        dissolve.OriginX,
                        dissolve.OriginZ,
                        dissolve.Seed,
                        hexBubble,
                        time);
                }
                else if (alphaForDraw > 0f)
                {
                    properties[0] = DrawProperty.Vector(
                        ParamsId,
                        new NVector4(
                            0f,
                            drawnAlpha * restoreAlpha * style.OpacityMultiplier,
                            time,
                            drawnRadius));
                    properties[1] = DrawProperty.Vector(Params4Id, centerParam);
                    properties[2] = DrawProperty.Color(ColorId, tint);

                    Graphics.DrawMesh(
                        MeshPool.plane10,
                        matrix,
                        mat,
                        0,
                        null,
                        0,
                        new DrawPropertyBlock(properties.AsSpan(0, 3)));
                    drew = true;
                }
            }
            catch (Exception ex)
            {
                // Hands the frame back to vanilla permanently: the bridge gate is read
                // by the patch before it decides to skip the original.
                ShieldDomeBridge.DisableRuntime(ex.ToString());
                return false;
            }

            return drew;
        }

        /// <summary>
        /// Builds the pure M3 shell snapshot for one dome frame. Everything the 3D
        /// presenter needs is already decided here: the same radius, alpha, tint,
        /// clock, dissolve state and live hits the 2D path below would have drawn.
        /// </summary>
        private static ShieldShellModel BuildShell3D(
            Thing host,
            Vector3 center,
            float radius,
            float alpha,
            in ShieldStyle style,
            Color color,
            float time,
            ShieldDissolveLog.State? dissolve,
            float dissolveProgress,
            bool breakHex,
            ThingComp? impactComp)
        {
            ShieldShellModel shell = DomeShellScratch;
            shell.Reset();
            shell.Bubble = false;
            shell.CenterX = center.x;
            shell.CenterZ = center.z;
            shell.CenterY = 0f;
            shell.LiftY = Floor3DSeam.Lift(host);
            shell.Radius = radius;
            shell.AspectY = 1f;
            shell.Surface = (int)style.Surface;
            shell.Alpha = alpha;
            shell.Time = time;
            shell.Seed = SeedOf(host.thingIDNumber);
            shell.TintR = color.r;
            shell.TintG = color.g;
            shell.TintB = color.b;

            if (dissolve != null)
            {
                shell.Breaking = true;
                shell.BreakProgress = dissolveProgress;
                shell.BreakHex = breakHex;
                ShieldShellModel.BreakOrigin(
                    dissolve.OriginX,
                    dissolve.OriginZ,
                    0.12f,
                    out float ox,
                    out float oy,
                    out float oz);
                shell.BreakOriginX = ox;
                shell.BreakOriginY = oy;
                shell.BreakOriginZ = oz;
                shell.BreakSeed = dissolve.Seed;
                shell.BreakBrightness = VisualTweaksSettings.largeShieldDissolveBrightness;
            }

            if (impactComp != null)
            {
                FillDomeImpacts3D(shell, impactComp, radius, style.Impact);
            }

            return shell;
        }

        /// <summary>
        /// Copies the live hits of a dome onto the 3D shell. The strength rules are
        /// the 2D ones (same settings, same damage curve); the fade itself is applied
        /// by the shader from progress^FadePow, so strength here is the un-decayed
        /// amplitude. The hit direction keeps the 2D bearing convention and gains a
        /// small elevation, so a shot lands on the shell wall a shot's height above
        /// the ground instead of on the equator line.
        /// </summary>
        private static void FillDomeImpacts3D(
            ShieldShellModel shell,
            ThingComp comp,
            float radius,
            ShieldImpactStyle impactStyle)
        {
            List<ShieldImpactLog.Impact>? impacts = ShieldImpactLog.Peek(comp);
            TickManager? tickManager = Find.TickManager;
            if (impacts == null || impacts.Count == 0 || tickManager == null)
            {
                return;
            }

            int now = tickManager.TicksGame;
            int lifetime = ShieldImpactLog.LifetimeTicks;
            float elevation = Mathf.Clamp(0.55f / Mathf.Max(radius, 0.5f), 0.05f, 0.35f);

            for (int i = impacts.Count - 1; i >= 0; i--)
            {
                int age = now - impacts[i].Tick;
                if (age < 0 || age >= lifetime || shell.ImpactCount >= ShieldShellModel.MaxImpacts)
                {
                    continue;
                }

                float progress = (float)age / lifetime;
                float strength;
                int style3D;
                float param;
                float fadePow;

                switch (impactStyle)
                {
                    case ShieldImpactStyle.Brighten:
                        strength = VisualTweaksSettings.shieldFlareAlpha * DamageFactor(impacts[i].Damage);
                        style3D = 1;
                        param = Mathf.Cos(0.5f * VisualTweaksSettings.shieldBrightenAngle * Mathf.Deg2Rad);
                        fadePow = 2f;
                        break;
                    case ShieldImpactStyle.HexWave:
                        strength = Mathf.Clamp01(
                            VisualTweaksSettings.shieldHexImpactStrength * DamageFactor(impacts[i].Damage));
                        style3D = 2;
                        param = VisualTweaksSettings.shieldHexImpactShare;
                        fadePow = 1f;
                        break;
                    default:
                        strength = VisualTweaksSettings.shieldFlareAlpha * DamageFactor(impacts[i].Damage);
                        style3D = 0;
                        param = 0f;
                        fadePow = 2f;
                        break;
                }

                float life = 1f - progress;
                if (strength * Mathf.Pow(Mathf.Max(life, 0f), fadePow) < 0.004f)
                {
                    continue;
                }

                ShieldShellModel.ImpactDirection(
                    impacts[i].Angle,
                    elevation,
                    out float dx,
                    out float dy,
                    out float dz);
                shell.AddImpact(new ShieldImpact3D
                {
                    DirX = dx,
                    DirY = dy,
                    DirZ = dz,
                    Progress = progress,
                    Strength = strength,
                    Style = style3D,
                    Param = param,
                    FadePow = fadePow,
                });
            }
        }

        /// <summary>Stable small seed (0..4) per shield so two domes never share a flow phase.</summary>
        internal static float SeedOf(int id)
        {
            int hash = Gen.HashCombineInt(id, 31);
            return (hash & 0xFFFF) / 65535f * 4f;
        }

        /// <summary>
        /// The HexBubble net hold for this dome's live hits. Several impacts can
        /// overlap; the strongest wins, so a second shot during an existing
        /// reaction keeps the net opaque instead of dropping it mid-animation.
        /// Progress is measured on the same tick clock as the flare / brighten
        /// quads, so the hold always ends with the hit animation it belongs to.
        /// </summary>
        private static float CurrentHitHold(ThingComp comp)
        {
            var impacts = ShieldImpactLog.Peek(comp);
            if (impacts == null)
            {
                return 0f;
            }

            TickManager? tickManager = Find.TickManager;
            if (tickManager == null)
            {
                return 0f;
            }

            int now = tickManager.TicksGame;
            int lifetime = ShieldImpactLog.LifetimeTicks;
            float hold = 0f;
            for (int i = 0; i < impacts.Count; i++)
            {
                int age = now - impacts[i].Tick;
                if (age < 0 || age >= lifetime)
                {
                    continue;
                }

                hold = Mathf.Max(hold, ShieldHexBubble.HitHold((float)age / lifetime));
            }

            return hold;
        }

        /// <summary>
        /// Draws a break whose host no longer exists, from the map overlay pass.
        ///
        /// A destroyed building has already been deregistered from dynamic drawing by
        /// the time the next frame is built, so its PostDraw — and with it the normal
        /// dissolve path above — is gone. The surface, the matrix and the uniforms are
        /// the same as an ordinary break; only the caller and the source of the clock
        /// differ. The layer owns the clock and passes progress in.
        /// </summary>
        internal static bool DrawDetachedBreak(
            Vector3 center,
            float radius,
            Color color,
            float mode,
            float progress,
            float originX,
            float originZ,
            float seed,
            ShieldDomeStyle surfaceStyle,
            float colorFlags,
            float liftY = 0f)
        {
            if (!(radius > 0.01f))
            {
                return false;
            }

            // M3: a detached break (host already destroyed) draws through the same
            // 3D hemisphere shell; live hits are gone with the host, so only the
            // tear / hex dissipate is carried over.
            if (Shield3DRuntime.Active)
            {
                ShieldShellModel shell = BreakShellScratch;
                shell.Reset();
                shell.Bubble = false;
                shell.CenterX = center.x;
                shell.CenterZ = center.z;
                shell.CenterY = 0f;
                shell.Radius = radius;
                shell.AspectY = 1f;
                shell.Surface = (int)surfaceStyle;
                shell.Alpha = 1f;
                shell.LiftY = liftY;
                shell.Time = ShieldAnimationClock.Time;
                shell.Seed = seed * 4f;
                shell.TintR = color.r;
                shell.TintG = color.g;
                shell.TintB = color.b;
                shell.Breaking = true;
                shell.BreakProgress = progress;
                shell.BreakHex = mode > 4.5f;
                shell.BreakSeed = seed;
                shell.BreakBrightness = VisualTweaksSettings.largeShieldDissolveBrightness;
                ShieldShellModel.BreakOrigin(originX, originZ, 0.12f, out float ox, out float oy, out float oz);
                shell.BreakOriginX = ox;
                shell.BreakOriginY = oy;
                shell.BreakOriginZ = oz;
                if (Shield3DRuntime.TryDraw(Find.CurrentMap, shell))
                {
                    return true;
                }
            }

            if (!ShieldDomeBridge.ShaderReady)
            {
                return false;
            }

            ShieldDomeMaterial surface =
                ShieldMaterials.Get(ShieldHexTarget.Large, surfaceStyle);
            Material? mat = surface.Ensure();
            if (mat == null)
            {
                return false;
            }

            try
            {
                surface.ApplyLook();

                // Same rule as the live dome: the stock-like profiles need vanilla's
                // texture margin for their soft rim, the crisp and panel silhouettes
                // sit exactly on the gameplay radius.
                float quadMargin = QuadMargin(surfaceStyle);

                Matrix4x4 matrix = default;
                matrix.SetTRS(
                    new Vector3(center.x, Altitude, center.z),
                    Quaternion.identity,
                    new Vector3(
                        radius * 2f * quadMargin,
                        1f,
                        radius * 2f * quadMargin));

                NVector4 tint = new NVector4(color.r, color.g, color.b, 1f);
                NVector4 centerParam = new NVector4(
                    center.x,
                    center.z,
                    0f,
                    colorFlags);

                return DrawBreak(
                    mat,
                    matrix,
                    tint,
                    centerParam,
                    radius,
                    mode,
                    progress,
                    originX,
                    originZ,
                    seed,
                    surfaceStyle == ShieldDomeStyle.HexBubble,
                    ShieldAnimationClock.Time);
            }
            catch (Exception ex)
            {
                ShieldDomeBridge.DisableRuntime(ex.ToString());
                return false;
            }
        }

        /// <summary>
        /// The one break draw, shared by a live shield and a destroyed one. Both modes
        /// read the same uniforms: _Params3 carries an impact direction in the normal
        /// surface modes and the break's origin / progress / seed in modes 2 and 5.
        /// </summary>
        private static bool DrawBreak(
            Material material,
            in Matrix4x4 matrix,
            in NVector4 tint,
            in NVector4 centerParam,
            float radius,
            float mode,
            float progress,
            float originX,
            float originZ,
            float seed,
            bool hexBubble,
            float time)
        {
            properties[0] = DrawProperty.Vector(
                ParamsId,
                new NVector4(
                    mode,
                    VisualTweaksSettings.largeShieldDissolveBrightness,
                    time,
                    radius));
            properties[1] = DrawProperty.Vector(
                Params3Id,
                new NVector4(originX, originZ, progress, seed));

            // A break owns the frame: the net fades in over the first quarter of
            // the tear and then stays fully visible until the surface is gone.
            // Overwriting the centre's spare z keeps every break path — the live
            // dome and the detached break — on exactly the same clock.
            NVector4 breakCenter = new NVector4(
                centerParam.X,
                centerParam.Y,
                hexBubble ? ShieldHexBubble.BreakHold(progress) : 0f,
                centerParam.W);
            properties[2] = DrawProperty.Vector(Params4Id, breakCenter);
            properties[3] = DrawProperty.Color(ColorId, tint);

            Graphics.DrawMesh(
                MeshPool.plane10,
                matrix,
                material,
                0,
                null,
                0,
                new DrawPropertyBlock(properties));

            return true;
        }

        /// <summary>
        /// Mode 3: the panel style's hit reaction. One quad per impact, exactly like the
        /// flare it replaces — the shader turns each into a wave across the lattice using
        /// the per-cell identity already baked into the hex map.
        ///
        /// Everything the shader needs is already a uniform: the direction arrives the
        /// same way as for a flare, and the age is normalised to 0..1 here so the
        /// lifetime can be tuned on the CPU without touching the shader.
        /// </summary>
        private static bool DrawHexImpacts(
            ThingComp comp,
            Material material,
            Matrix4x4 matrix,
            NVector4 tint,
            NVector4 centerParam,
            float radius,
            float time)
        {
            List<ShieldImpactLog.Impact>? impacts = ShieldImpactLog.Peek(comp);
            TickManager? tickManager = Find.TickManager;
            if (impacts == null || impacts.Count == 0 || tickManager == null)
            {
                return false;
            }

            int now = tickManager.TicksGame;
            bool drew = false;

            for (int i = impacts.Count - 1; i >= 0; i--)
            {
                int age = now - impacts[i].Tick;
                if (age < 0 || age >= ShieldImpactLog.LifetimeTicks)
                {
                    continue;
                }

                // Its own strength, not the flare's: the two effects have no common
                // scale, and a shared slider meant a value tuned for a wedge had to be
                // multiplied by a fudge factor to look right on a lit tile.
                float strength = Mathf.Clamp01(
                    VisualTweaksSettings.shieldHexImpactStrength
                    * DamageFactor(impacts[i].Damage));
                if (strength < 0.004f)
                {
                    continue;
                }

                float progress = (float)age / ShieldImpactLog.LifetimeTicks;

                // Same convention as the flare: the stored angle points from the
                // projectile towards the shield, so the reaction has to look the other
                // way to sit where the round actually hit.
                Vector3 toward = Vector3Utility.FromAngleFlat(impacts[i].Angle);
                NVector4 direction = new NVector4(
                    -toward.x,
                    -toward.z,
                    progress,
                    VisualTweaksSettings.shieldHexImpactShare);

                properties[0] = DrawProperty.Vector(
                    ParamsId, new NVector4(3f, strength, time, radius));
                properties[1] = DrawProperty.Vector(Params3Id, direction);
                properties[2] = DrawProperty.Vector(Params4Id, centerParam);
                properties[3] = DrawProperty.Color(ColorId, tint);

                Graphics.DrawMesh(
                    MeshPool.plane10,
                    matrix,
                    material,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(properties));

                drew = true;
            }

            return drew;
        }

        /// <summary>
        /// Draws one quad per live impact. Mode 1 is the painted flare; mode 4 brightens
        /// the dome itself in the impact's angular sector. The geometry, the per-impact
        /// alpha and the angular width are identical, so the two reactions spend the
        /// same amount of light — only the shader's interpretation differs. Both are
        /// available to the crisp and stock-like surfaces; the panel shell uses this
        /// path only when the player selects Brighten there.
        /// </summary>
        private static bool DrawFlares(
            ThingComp comp,
            Material material,
            Matrix4x4 matrix,
            NVector4 tint,
            NVector4 centerParam,
            float radius,
            float time,
            bool brighten)
        {
            List<ShieldImpactLog.Impact>? impacts = ShieldImpactLog.Peek(comp);
            TickManager? tickManager = Find.TickManager;
            if (impacts == null || impacts.Count == 0 || tickManager == null)
            {
                return false;
            }

            int now = tickManager.TicksGame;
            bool drew = false;

            // Depth depends only on the shield, so it is resolved once. Width does not:
            // it follows each impact's damage.
            float depth = Mathf.Max(radius * FlareDepthShare, FlareMinDepthCells);
            float innerRadius = Mathf.Clamp(1f - depth / radius, 0.05f, 0.9f);

            for (int i = impacts.Count - 1; i >= 0; i--)
            {
                int age = now - impacts[i].Tick;
                if (age < 0 || age >= ShieldImpactLog.LifetimeTicks)
                {
                    continue;
                }

                // Squared falloff: the flare snaps on at full strength and gives up
                // most of its brightness in the first third, which is how a flash
                // behaves. A linear fade reads as a slow dimming slice.
                float life = 1f - (float)age / ShieldImpactLog.LifetimeTicks;
                float flareAlpha = VisualTweaksSettings.shieldFlareAlpha
                    * DamageFactor(impacts[i].Damage)
                    * life
                    * life;
                if (flareAlpha < 0.004f)
                {
                    continue;
                }

                // Brighten is vanilla's fixed cone: 30 degrees regardless of damage.
                // The painted flare keeps the damage-driven width, resolved per impact
                // through the same curve the rim ripple uses, so a heavy hit is visibly
                // wider than a pistol round while both stay inside the clamps.
                float cosHalfAngle;
                if (brighten)
                {
                    cosHalfAngle = Mathf.Cos(
                        0.5f * VisualTweaksSettings.shieldBrightenAngle * Mathf.Deg2Rad);
                }
                else
                {
                    float footprint = ShieldImpactFootprint.FlareCells(
                        impacts[i].Damage,
                        radius);
                    cosHalfAngle = Mathf.Cos(Mathf.Atan2(footprint, radius));
                }

                // The stored angle is the bearing from the projectile towards the
                // shield centre, so the flare has to look the other way to point at
                // the shooter.
                Vector3 toward = Vector3Utility.FromAngleFlat(impacts[i].Angle);
                NVector4 direction = new NVector4(
                    -toward.x,
                    -toward.z,
                    cosHalfAngle,
                    innerRadius);

                properties[0] = DrawProperty.Vector(
                    ParamsId,
                    new NVector4(
                        brighten ? 4f : 1f,
                        flareAlpha,
                        time,
                        radius));
                properties[1] = DrawProperty.Vector(Params3Id, direction);
                properties[2] = DrawProperty.Vector(Params4Id, centerParam);
                properties[3] = DrawProperty.Color(ColorId, tint);

                Graphics.DrawMesh(
                    MeshPool.plane10,
                    matrix,
                    material,
                    0,
                    null,
                    0,
                    new DrawPropertyBlock(properties));

                drew = true;
            }

            return drew;
        }

        /// <summary>
        /// How much harder a hit looks, from the damage it would have dealt.
        ///
        /// Sub-linear on purpose: damage spans two orders of magnitude, so a linear
        /// response would make small arms invisible and turn one charge blast into a
        /// screen-filling wedge. The exponent is the player's "damage influence" slider
        /// — 0 makes every hit identical, 1 is linear before the clamps — and the
        /// clamps are absolute: 0.55x to 1.8x, whatever the weapon.
        /// </summary>
        private static float DamageFactor(float damage)
        {
            float influence = Mathf.Clamp01(VisualTweaksSettings.shieldFlareDamageInfluence);
            if (influence <= 0f)
            {
                return 1f;
            }

            // Floor at 1 damage so a zero-damage projectile (EMP carries none of its
            // own) cannot collapse the response or produce pow(0, x).
            float ratio = Mathf.Max(damage, 1f) / FlareReferenceDamage;
            return Mathf.Clamp(
                Mathf.Pow(ratio, influence),
                FlareMinDamageFactor,
                FlareMaxDamageFactor);
        }

    }
}
