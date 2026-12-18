using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Optional compatibility with VEF's laser beam system, used by Vanilla
    /// Weapons Expanded - Laser (VWEL) and any other mod that spawns a
    /// VEF.Weapons.LaserBeamGraphic. VEF is never referenced: the graphic type,
    /// its fields and the beam def's fields are resolved by name at startup and
    /// read through compiled delegates (VefMemberAccess), so a missing or
    /// renamed member only disables this one feature.
    ///
    /// The graphic is a Thing, not a Mote: it ticks its own lifetime, computes
    /// its own Opacity envelope and draws itself with Graphics.DrawMesh in
    /// LaserBeamGraphic.DrawAt. The patch below feeds that live state into the
    /// procedural pulse layer. VWEL's colour lives in the beam def's texture
    /// (the def's graphicData points at a generic bullet sprite), so it is
    /// sampled once per def and cached; the sampled colour travels per instance
    /// to the shader via BeamInstance.CoreRGB.
    /// </summary>
    internal static class VwelBeamBridge
    {
        private const string GraphicTypeName = "VEF.Weapons.LaserBeamGraphic";
        private const string BeamDefTypeName = "VEF.Weapons.LaserBeamDef";

        // Visual convergence toward VEF's thin alpha-blended beam sprite. The
        // procedural pulse shader is additive and gain-boosted, so feeding it
        // the same width/intensity as the Beam Repeater makes a laser read far
        // fatter and brighter than the original texture. These two factors are
        // applied in the C# layer (TrackVwel) to the already-per-instance width
        // and intensity inputs — the shader itself is untouched, and native
        // pulse / VGE / Graser beams keep their exact look.
        internal const float VisualWidthFactor = 0.55f;
        internal const float VisualIntensityFactor = 0.55f;

        // Fallback only: a def whose texture is missing or not CPU-readable.
        private static readonly Color FallbackCore = new Color(0.55f, 0.85f, 1f, 1f);

        private static bool initialized;
        private static bool resolved;
        private static bool runtimeDisabled;

        private static Type? graphicType;
        private static MethodInfo? drawAtMethod;

        // LaserBeamGraphic: private Vector3 a/b, private int ticks,
        // public float Opacity, public LaserBeamDef LaserBeamDef.
        private static Func<object, Vector3>? readStart;
        private static Func<object, Vector3>? readEnd;
        private static Func<object, int>? readTicks;
        private static Func<object, float>? readOpacity;
        private static Func<object, object>? readBeamDef;

        // LaserBeamDef: public int lifetime, public float beamWidth,
        // public List<string> textures.
        private static Func<object, int>? readLifetime;
        private static Func<object, float>? readBeamWidth;
        private static Func<object, List<string>?>? readTextures;

        // One sample per def for the process lifetime. ThingDef is a stable key;
        // the cache is tiny (VWEL ships ten beam defs) and never grows per shot.
        private static readonly Dictionary<ThingDef, Color> tintCache =
            new Dictionary<ThingDef, Color>();

        // Defs whose beam is a flicker / random multi-frame sprite are not a
        // static laser: VWEL's Tesla gun is a 5-frame EMP lightning arc with a
        // 4-cell-wide flicker, which the straight pulse beam cannot represent.
        // Those keep VEF's native drawing. Cached per def like the tint.
        private static readonly Dictionary<ThingDef, bool> eligibilityCache =
            new Dictionary<ThingDef, bool>();

        internal static MethodInfo? DrawAtMethod => drawAtMethod;

        /// <summary>True once the VEF graphic type and every member it needs exist.</summary>
        internal static bool Available => initialized && resolved;

        /// <summary>
        /// True when VWEL graphics should be replaced. Uses the pulse beam's
        /// shader (the same look as the Beam Repeater) and its own switch, so a
        /// player can keep VWEL's native lasers while using procedural beams
        /// elsewhere.
        /// </summary>
        public static bool Active =>
            initialized
            && resolved
            && !runtimeDisabled
            && VisualTweaksSettings.vwelBeamEnabled
            && BeamBridge.ShaderReady;

        internal static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;

            graphicType = AccessTools.TypeByName(GraphicTypeName);
            if (graphicType == null)
            {
                return;
            }

            Type? beamDefType = AccessTools.TypeByName(BeamDefTypeName);

            drawAtMethod = AccessTools.Method(
                graphicType,
                "DrawAt",
                new[] { typeof(Vector3), typeof(bool) });

            readStart = VefMemberAccess.CompileField<Vector3>(
                AccessTools.Field(graphicType, "a"));
            readEnd = VefMemberAccess.CompileField<Vector3>(
                AccessTools.Field(graphicType, "b"));
            readTicks = VefMemberAccess.CompileField<int>(
                AccessTools.Field(graphicType, "ticks"));
            readOpacity = VefMemberAccess.CompileProperty<float>(
                AccessTools.Property(graphicType, "Opacity"));
            readBeamDef = VefMemberAccess.CompileProperty<object>(
                AccessTools.Property(graphicType, "LaserBeamDef"));

            if (beamDefType != null)
            {
                readLifetime = VefMemberAccess.CompileField<int>(
                    AccessTools.Field(beamDefType, "lifetime"));
                readBeamWidth = VefMemberAccess.CompileField<float>(
                    AccessTools.Field(beamDefType, "beamWidth"));
                readTextures = VefMemberAccess.CompileField<List<string>>(
                    AccessTools.Field(beamDefType, "textures"));
            }

            resolved =
                drawAtMethod != null
                && readStart != null
                && readEnd != null
                && readTicks != null
                && readOpacity != null
                && readBeamDef != null
                && readLifetime != null
                && readBeamWidth != null
                && readTextures != null;

            if (resolved)
            {
                VisualTweaksLog.Info(
                    "VEF laser compat resolved " + GraphicTypeName + ".");
            }
            else
            {
                Log.Warning("[Visual Tweaks] VEF laser compat incomplete; "
                    + "VWEL beams keep their native drawing.");
            }
        }

        internal static void DisableRuntime(string reason)
        {
            if (runtimeDisabled)
            {
                return;
            }

            runtimeDisabled = true;
            Log.Error("[Visual Tweaks] VEF laser beams disabled at runtime: " + reason);
        }

        /// <summary>Reads the graphic's private start/end anchors.</summary>
        internal static bool TryReadGeometry(
            object graphic,
            out Vector3 start,
            out Vector3 end)
        {
            start = Vector3.zero;
            end = Vector3.zero;
            if (!resolved || readStart == null || readEnd == null)
            {
                return false;
            }

            try
            {
                start = readStart(graphic);
                end = readEnd(graphic);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Reads (ticks, opacity, lifetime, beamWidth) from the graphic and its
        /// beam def. Opacity is VEF's own sin envelope, so the pulse shader
        /// holds at full strength (Sustain=1) and lets this value supply the
        /// fade. beamWidth is the per-weapon lateral factor from VEF's def.
        /// </summary>
        internal static bool TryReadClock(
            object graphic,
            out int ticks,
            out float alpha,
            out float lifespanSeconds,
            out float widthScale)
        {
            ticks = 0;
            alpha = 0f;
            lifespanSeconds = 0f;
            widthScale = 1f;
            if (!resolved
                || readTicks == null
                || readOpacity == null
                || readBeamDef == null
                || readLifetime == null
                || readBeamWidth == null)
            {
                return false;
            }

            try
            {
                object? beamDef = readBeamDef(graphic);
                if (beamDef == null)
                {
                    return false;
                }

                ticks = readTicks(graphic);
                alpha = Mathf.Clamp01(readOpacity(graphic));
                int lifetime = Mathf.Max(1, readLifetime(beamDef));
                lifespanSeconds = lifetime / 60f;
                // VEF scales the native beam quad's X by beamWidth per weapon
                // (rifle 1.0, shotgun 1.3, sniper 1.5, Tesla 4.0). Carry the
                // same factor so a wide native beam stays wide when replaced.
                widthScale = Mathf.Clamp(readBeamWidth(beamDef), 0.1f, 8f);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Rejects multi-frame flicker / random beams. VWEL's Tesla gun is a
        /// 5-frame EMP lightning arc with a wide flicker sprite, not a laser:
        /// replacing it with a straight pulse beam loses its whole look, so it
        /// keeps VEF's native drawing. Result is cached per def, one check ever.
        /// </summary>
        internal static bool IsEligible(object graphic)
        {
            if (!resolved || readBeamDef == null)
            {
                return false;
            }

            object? beamDef;
            try
            {
                beamDef = readBeamDef(graphic);
            }
            catch (Exception)
            {
                return false;
            }

            if (beamDef is not ThingDef thingDef)
            {
                return false;
            }

            if (eligibilityCache.TryGetValue(thingDef, out bool eligible))
            {
                return eligible;
            }

            Type? graphicClass = thingDef.graphicData?.graphicClass;
            eligible = graphicClass != typeof(Graphic_Flicker)
                       && graphicClass != typeof(Graphic_Random);

            eligibilityCache[thingDef] = eligible;
            return eligible;
        }

        /// <summary>
        /// Samples the beam def's first texture once and caches the saturated
        /// hue of its coloured fringe. No GPU readback on this engine:
        /// GetPixels32 reads Waylith's CPU-side pixel buffer. The call is
        /// guarded because a texture whose CPU data was released throws.
        /// </summary>
        internal static Color GetCoreColor(object graphic)
        {
            Color fallback = FallbackCore;
            if (!resolved || readBeamDef == null || readTextures == null)
            {
                return fallback;
            }

            object? beamDef;
            try
            {
                beamDef = readBeamDef(graphic);
            }
            catch (Exception)
            {
                return fallback;
            }

            if (beamDef is not ThingDef thingDef)
            {
                return fallback;
            }

            if (tintCache.TryGetValue(thingDef, out Color cached))
            {
                return cached;
            }

            Color sampled = fallback;
            try
            {
                List<string>? paths = readTextures(beamDef);
                if (paths != null && paths.Count > 0 && !paths[0].NullOrEmpty())
                {
                    // Normal lasers use one texture path. A flicker/random def
                    // stores a folder instead; those are excluded upstream, but
                    // handle it here too so a future def never samples to the
                    // fallback colour by accident.
                    Texture2D? texture = ContentFinder<Texture2D>.Get(paths[0], false);
                    if (texture != null)
                    {
                        sampled = AverageOpaque(texture);
                    }
                    else
                    {
                        sampled = AverageFolder(paths[0]);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.WarningOnce(
                    "[Visual Tweaks] Cannot sample VEF laser colour for '"
                        + thingDef.defName + "': " + ex.Message,
                    thingDef.defName.GetHashCode());
            }

            tintCache[thingDef] = sampled;
            return sampled;
        }

        /// <summary>Averages every frame in a flicker/random texture folder.</summary>
        private static Color AverageFolder(string folderPath)
        {
            long r = 0;
            long g = 0;
            long b = 0;
            int frames = 0;
            foreach (Texture2D frame in ContentFinder<Texture2D>.GetAllInFolder(folderPath))
            {
                if (frame == null)
                {
                    continue;
                }

                Color c = AverageOpaque(frame);
                r += (long)(c.r * 255f);
                g += (long)(c.g * 255f);
                b += (long)(c.b * 255f);
                frames++;
            }

            if (frames == 0)
            {
                return FallbackCore;
            }

            return new Color(
                r / (float)frames / 255f,
                g / (float)frames / 255f,
                b / (float)frames / 255f,
                1f);
        }

        // Beam sprites are white-hot at the core and coloured at the soft
        // edges. A plain average of opaque texels is nearly white (the core
        // dominates), which gives the shader no hue to work with. Sample the
        // saturated edge instead: that coloured fringe IS the beam's hue and
        // is what the halo must use. Pure-white sprites have no such fringe,
        // so fall back to their plain average.
        private static Color AverageOpaque(Texture2D texture)
        {
            Color32[] pixels = texture.GetPixels32();
            long plainR = 0, plainG = 0, plainB = 0;
            int plainCount = 0;
            double satR = 0, satG = 0, satB = 0, satWeight = 0;
            int satCount = 0;

            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 pixel = pixels[i];
                if (pixel.a < 32)
                {
                    continue;
                }

                plainR += pixel.r;
                plainG += pixel.g;
                plainB += pixel.b;
                plainCount++;

                float mx = Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b));
                float mn = Mathf.Min(pixel.r, Mathf.Min(pixel.g, pixel.b));
                float sat = (mx - mn) / Mathf.Max(mx, 1e-4f);
                if (sat <= 0.30f)
                {
                    continue;
                }

                // Weight by coverage and saturation: a solid, vivid edge
                // contributes most; a faint or washed-out tint contributes
                // least. This yields the hue the halo should glow with.
                float weight = (pixel.a / 255f) * sat;
                satR += pixel.r * weight;
                satG += pixel.g * weight;
                satB += pixel.b * weight;
                satWeight += weight;
                satCount++;
            }

            if (plainCount == 0)
            {
                return FallbackCore;
            }

            if (satCount >= 8 && satWeight > 0.0)
            {
                return new Color(
                    (float)(satR / satWeight) / 255f,
                    (float)(satG / satWeight) / 255f,
                    (float)(satB / satWeight) / 255f,
                    1f);
            }

            return new Color(
                plainR / (float)plainCount / 255f,
                plainG / (float)plainCount / 255f,
                plainB / (float)plainCount / 255f,
                1f);
        }
    }
}
