using RimWorld;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    /// <summary>
    /// Shared virtual map-edge math for every procedural beam layer (pulse /
    /// VGE, Graser sweep and orbital strike). A beam end that would continue
    /// past the map border is extended past it and faded to zero along the beam
    /// axis, so maps without an edge cover (space / orbit) see a gradual
    /// dissolve instead of a hard cutoff, while maps with the vanilla edge
    /// cover hide the extension outside the map as before.
    /// </summary>
    internal static class BeamEdgeFade
    {
        // Minimum fade-out (and extension) distance at a virtual map-edge end,
        // in cells. A short ~1.5x pad tail looked abrupt once the space maps had
        // no edge cover to hide it; 10 cells gives the beam a long, gradual
        // dissolve past the border. The pad multiple is kept as a floor for
        // beams whose geometry is wider than this.
        private const float EdgeFadeScale = 1.5f;
        private const float EdgeFadeCells = 10f;

        internal static float EdgeFadeLength(float pad, float widthScale)
        {
            float width = widthScale > 0f ? widthScale : 1f;
            return Mathf.Max(Mathf.Max(pad * EdgeFadeScale, width), EdgeFadeCells);
        }

        /// <summary>
        /// Geometry for a virtual map-edge endpoint (cross-map VGE beams):
        /// extends the beam past the map border and reports the length of the
        /// along-axis fade on that side.
        ///   outbound (endOutside): end anchor is outside the map. The beam is
        ///     extended so the tip sits at least fadeLen beyond the border;
        ///     endFade runs from full at the border to zero at the tip.
        ///   inbound: start anchor is an in-bounds edge cell. The beam is
        ///     extended backwards so the tip sits fadeLen beyond the border;
        ///     startFade runs from zero at the tip to full at the border.
        /// The shader suppresses the endpoint flare (muzzle or impact / arc) on
        /// the faded side, because that endpoint is not a real emitter / hit.
        /// A fade of 0 means no virtual edge on that side.
        /// </summary>
        internal static void ComputeEdgeFade(
            Map? map,
            float startX,
            float startZ,
            float dirX,
            float dirZ,
            float length,
            bool endOutside,
            bool inbound,
            float fadeLen,
            out float extendStart,
            out float extendEnd,
            out float startFade,
            out float endFade)
        {
            extendStart = 0f;
            extendEnd = 0f;
            startFade = 0f;
            endFade = 0f;
            if (map == null || map.Size.x <= 0 || map.Size.z <= 0)
            {
                return;
            }

            float mapW = map.Size.x;
            float mapH = map.Size.z;
            float fade = Mathf.Max(fadeLen, 0.01f);
            if (endOutside)
            {
                float border = RayExitDistance(
                    startX, startZ, dirX, dirZ, 0f, mapW, 0f, mapH);
                if (border <= 1e-4f || border >= length)
                {
                    return;
                }

                float tip = border + fade;
                if (tip > length)
                {
                    extendEnd = tip - length;
                }

                endFade = length + extendEnd - border;
            }
            else if (inbound)
            {
                float back = RayExitDistance(
                    startX, startZ, -dirX, -dirZ, 0f, mapW, 0f, mapH);
                if (back <= 1e-4f)
                {
                    return;
                }

                extendStart = back + fade;
                startFade = extendStart - back;
            }
        }

        /// <summary>
        /// Start-side (sky-side) edge fade for a beam whose impact / in-map
        /// anchor sits inside the map and whose start point may already lie
        /// past a border (orbital strike: the vanilla beam runs from the sky
        /// edge down to the impact). Finds where the axis leaves the map
        /// rectangle on the start side; <paramref name="extendStart"/> lengthens
        /// the quad behind the original start so the fade tail fits, and
        /// <paramref name="startFade"/> is the along-axis distance over which
        /// the beam rises from zero at the (possibly extended) tip to full
        /// brightness at the border. Both 0 mean no virtual edge.
        /// </summary>
        internal static void ComputeStartFadeFromImpact(
            Map? map,
            float impactX,
            float impactZ,
            float dirX,
            float dirZ,
            float length,
            float fadeLen,
            out float extendStart,
            out float startFade)
        {
            extendStart = 0f;
            startFade = 0f;
            if (map == null || map.Size.x <= 0 || map.Size.z <= 0)
            {
                return;
            }

            float border = RayExitDistance(
                impactX,
                impactZ,
                -dirX,
                -dirZ,
                0f,
                map.Size.x,
                0f,
                map.Size.z);
            if (border <= 1e-4f || border >= length)
            {
                return;
            }

            // border is measured from the impact toward the sky, while the
            // shader's along axis starts at the sky-side tip and ends at the
            // impact (along drawLength). The border therefore sits at along
            // drawLength - border. Keep the vanilla length when it already
            // reaches fadeLen past the border; otherwise extend the sky side
            // so the fade tail fits inside the quad.
            float fade = Mathf.Max(fadeLen, 0.01f);
            float drawLength = Mathf.Max(length, border + fade);
            extendStart = drawLength - length;
            startFade = drawLength - border;
        }

        /// <summary>
        /// Distance along a unit direction from a point to leave an axis-aligned
        /// rectangle. Returns 0 when the point is already outside; directions
        /// parallel to both axes return infinity (caller drops the extension).
        /// </summary>
        internal static float RayExitDistance(
            float px,
            float pz,
            float dx,
            float dz,
            float minX,
            float maxX,
            float minZ,
            float maxZ)
        {
            if (px < minX || px > maxX || pz < minZ || pz > maxZ)
            {
                return 0f;
            }

            float tx = float.PositiveInfinity;
            float tz = float.PositiveInfinity;
            if (dx > 1e-6f)
            {
                tx = (maxX - px) / dx;
            }
            else if (dx < -1e-6f)
            {
                tx = (minX - px) / dx;
            }

            if (dz > 1e-6f)
            {
                tz = (maxZ - pz) / dz;
            }
            else if (dz < -1e-6f)
            {
                tz = (minZ - pz) / dz;
            }

            float t = Mathf.Min(tx, tz);
            if (float.IsInfinity(t) || t < 0f)
            {
                return 0f;
            }

            return t;
        }
    }
}