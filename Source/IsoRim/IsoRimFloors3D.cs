using System.Collections.Generic;
using UnityEngine;
using Verse;
using IsoRimFadeFloors = global::IsoRim.FadeFloors;
using IsoRimFloors = global::IsoRim.Floors;

namespace VisualTweaks.IsoRim3D
{
    /// <summary>
    /// Deep stacked-floor bridge for every 3D presenter (IsoRim's public
    /// <c>IsoRim.Floors</c> state as extended by IsoRimZ's <c>FloorLayout</c>).
    ///
    /// IsoRim's floor model (Source/Floors.cs): a map with floors owns extra
    /// row bands north of its ground rows. A raw map row z falls into
    /// <see cref="FloorOfZ"/>: 0 = ground, k = storey k (its rows are
    /// [shift_k, shift_k + groundRows)), -1 = between storeys. A point that
    /// stands on storey k at true height y over its floor is DRAWN at
    /// (x, heights[k] + y, z - shift_k) — truth moved down into the ground rows
    /// and up by the storey height. IsoRim's own <c>Floors.Drawn</c> does that
    /// for matrices handed to Graphics, but only when the matrix's row is still
    /// > groundRows; an effect that builds its geometry directly in drawn space
    /// (every presenter here does) must place it itself through this bridge:
    ///   * <see cref="Place"/> moves a raw true-space point onto its drawn
    ///     coordinates (y stays true cells — presenters divide by squash
    ///     themselves, exactly like the model math expects);
    ///   * hidden storeys (<see cref="Shown"/>) are skipped by the presenters
    ///     instead of drawing at a raw annex row north of the map;
    ///   * peeked storeys (IsoRimZ <c>P_PeekUpper</c> → IsoRim <c>FadeFloors</c>)
    ///     are drawn faded: the 3D shaders are additive/translucent, so the
    ///     screen-door "kept share" of the peek is applied as an energy scale
    ///     <see cref="FadeAlpha"/> (0.25 / 0.125 by default) — the same average
    ///     brightness over the same pixels, without a shader-side dither;
    ///   * layout lifts (stair steps, bridge decks, <c>Floors.ThingOffset</c>)
    ///     are exposed as <see cref="ThingLift"/> for the Base Floor3DSeam.
    ///
    /// Every query is a no-op without floors (<c>Floors.On == false</c>), so the
    /// ground-only path and the offline lab goldens stay bit-identical.
    /// </summary>
    internal static class IsoRimFloors3D
    {
        /// <summary>One raw-row slice of a floor band (horizontal volume pieces, heat-haze passes).</summary>
        internal struct FloorSlice
        {
            public int Floor;
            /// <summary>First raw row of the slice (inside the floor's band).</summary>
            public int RawZ;
            public int Rows;
            /// <summary>Storey height in true cells (0 for the ground).</summary>
            public float Height;
            /// <summary>Row shift of the floor (0 for the ground).</summary>
            public int Shift;
            /// <summary>Peek fade energy (1 solid; 0 skipped).</summary>
            public float Fade;
        }

        public static bool On => IsoRimFloors.On;

        /// <summary>Floor of a raw map row: 0 ground, k storey, -1 between storeys (0 without floors).</summary>
        public static int FloorOfZ(float rawZ)
        {
            if (!IsoRimFloors.On)
            {
                return 0;
            }

            return IsoRimFloors.FloorOfRow(Mathf.FloorToInt(rawZ));
        }

        /// <summary>
        /// Whether storey k is drawn this frame: the ground always is, hidden
        /// storeys are not, and rows between storeys / outside every band
        /// (k = -1, the void rows between IsoRimZ's band stride and groundRows)
        /// are NOT drawn — upstream IsoRim.Floors.Shown / RowMatrix drop them
        /// (Floors.cs Shown(-1) = false, Drawn only accepts k == 0), so an
        /// anchor there must be skipped instead of drawn at its raw annex row.
        /// </summary>
        public static bool Shown(int k)
        {
            if (k < 0)
            {
                return false;
            }

            if (k == 0)
            {
                return true;
            }

            return IsoRimFloors.Shown(k);
        }

        /// <summary>Peek-fade energy of storey k (1 solid, Keep[slot - 1] for a peeked storey, 0 in the void rows).</summary>
        public static float FadeAlpha(int k)
        {
            if (k < 0)
            {
                return 0f;
            }

            if (k == 0)
            {
                return 1f;
            }

            int slot = IsoRimFloors.FadeOf(k);
            if (slot <= 0)
            {
                return 1f;
            }

            float[] keep = IsoRimFadeFloors.Keep;
            if (keep == null || slot > keep.Length)
            {
                return 1f;
            }

            float v = keep[slot - 1];
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }

        /// <summary>True-space placement of a raw true-space point onto its floor's drawn rows.</summary>
        public static Vector3 Place(Vector3 truePos)
        {
            if (!IsoRimFloors.On)
            {
                return truePos;
            }

            Vector3 off = IsoRimFloors.RowOffset(Mathf.FloorToInt(truePos.z));
            return truePos + off;
        }

        /// <summary>Places a raw true-space point and reports the storey its row belongs to.</summary>
        public static Vector3 Place(Vector3 truePos, out int floor)
        {
            floor = FloorOfZ(truePos.z);
            return Place(truePos);
        }

        /// <summary>Storey height (true cells) and row shift of storey k; zero for the ground / without floors.</summary>
        public static void Plane(int k, out float height, out int shift)
        {
            if (k <= 0)
            {
                height = 0f;
                shift = 0;
                return;
            }

            IsoRimFloors.FloorPlane(k, out height, out shift);
        }

        /// <summary>
        /// Layout/bridge lift of a thing in true cells above its own floor (stair
        /// steps, bridge decks). Matches upstream IsoRim.Floors.ThingOffset minus
        /// the row offset, which KEEPS the sign: a pawn descending a ladder,
        /// elevator or stair ramp has a negative rise (IsoRimZ Jumps.Rise), and a
        /// lift anchored on it must follow below its floor's plane too.
        /// </summary>
        public static float ThingLift(Thing? t)
        {
            if (t == null || !t.Spawned || !IsoRimFloors.On)
            {
                return 0f;
            }

            Vector3 off = IsoRimFloors.ThingOffset(t);
            Vector3 row = IsoRimFloors.RowOffset(t.Position.z);
            float lift = off.y - row.y;
            if (float.IsNaN(lift) || float.IsInfinity(lift))
            {
                return 0f;
            }

            return lift > 20f ? 20f : (lift < -20f ? -20f : lift);
        }

        /// <summary>
        /// Splits a raw-row interval [rawZ0, rawZ0 + rows) into drawn slices, one
        /// per SHOWN storey it overlaps (hidden storeys are dropped, peeked ones
        /// carry their fade energy). Without floors this is one ground slice
        /// covering the whole interval. Returns the number of slices written.
        /// </summary>
        public static int SliceByFloor(Map? map, int rawZ0, int rows, List<FloorSlice> outSlices)
        {
            outSlices.Clear();
            if (rows <= 0)
            {
                return 0;
            }

            int n = 0;
            int groundRows = 0;
            float[]? heights = null;
            int[]? shifts = null;
            if (map != null && IsoRimFloors.On)
            {
                // IsoRim's own Floors.Refresh wraps every layout query in try/catch
                // and degrades to "no floors" (Floors.cs Refresh). A failing Bands
                // call here must not bubble into the draw loop: fall back to the
                // single ground slice, which is exactly the no-floor path.
                try
                {
                    n = IsoRimFloors.Bands(map, out groundRows, out heights, out shifts);
                }
                catch (System.Exception)
                {
                    n = 0;
                    groundRows = 0;
                    heights = null;
                    shifts = null;
                }
            }

            if (n <= 0
                || groundRows <= 0
                || heights == null
                || shifts == null
                || heights.Length <= n
                || shifts.Length <= n)
            {
                outSlices.Add(new FloorSlice
                {
                    Floor = 0,
                    RawZ = rawZ0,
                    Rows = rows,
                    Height = 0f,
                    Shift = 0,
                    Fade = 1f,
                });
                return 1;
            }

            int zEnd = rawZ0 + rows;
            for (int k = 0; k <= n; k++)
            {
                int lo = k == 0 ? 0 : shifts[k];
                int hi = lo + groundRows;
                int a = rawZ0 > lo ? rawZ0 : lo;
                int b = zEnd < hi ? zEnd : hi;
                if (b <= a)
                {
                    continue;
                }

                if (!Shown(k))
                {
                    continue;
                }

                float fade = FadeAlpha(k);
                if (fade <= 0.001f)
                {
                    continue;
                }

                outSlices.Add(new FloorSlice
                {
                    Floor = k,
                    RawZ = a,
                    Rows = b - a,
                    Height = k == 0 ? 0f : heights[k],
                    Shift = k == 0 ? 0 : shifts[k],
                    Fade = fade,
                });
            }

            return outSlices.Count;
        }

        /// <summary>
        /// Number of storeys above the ground of a map (0 without floors); with
        /// the ground band's row count in <paramref name="groundRows"/>.
        /// </summary>
        public static int FloorCount(Map? map, out int groundRows)
        {
            groundRows = 0;
            if (map == null || !IsoRimFloors.On)
            {
                return 0;
            }

            // Same isolation as SliceByFloor: IsoRim's Bands calls the active
            // layout's Floor(...) without a catch, so a failing layout must
            // degrade to "no floors" instead of escaping into the draw loop.
            try
            {
                return IsoRimFloors.Bands(map, out groundRows, out _, out _);
            }
            catch (System.Exception)
            {
                groundRows = 0;
                return 0;
            }
        }
    }
}
