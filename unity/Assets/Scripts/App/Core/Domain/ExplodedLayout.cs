using System.Collections.Generic;
using UnityEngine;

namespace Lego.Core.Domain
{
    /// <summary>
    /// Pure geometry for the EXPLODED-VIEW layout: given every assembled piece's axis-aligned box in one
    /// shared frame (the steps-root), compute a per-piece displacement that spreads the pieces radially
    /// from the build's centre AND guarantees a minimum gap between every pair. No scene, no tween —
    /// unit-testable like <see cref="PlacementMath"/>.
    ///
    /// Two phases:
    ///   1. Radial spread — every box centre is scaled about the union-bounds centre by
    ///      <c>spread</c> (2.0 = piece-to-centre distances double). This preserves the build's shape,
    ///      so the exploded cloud still reads as "the model, pulled apart".
    ///   2. Gap enforcement — deterministic Gauss-Seidel separation: any two boxes closer than
    ///      <c>gap</c> on ALL three axes are pushed apart along the axis of least penetration, half
    ///      each, until no pair overlaps (or the iteration cap is hit). This is what makes stacked /
    ///      nested pieces (whose centres almost coincide, so the radial phase barely separates them)
    ///      come apart.
    /// </summary>
    public static class ExplodedLayout
    {
        /// <summary>One piece's axis-aligned box in the shared layout frame.</summary>
        public readonly struct Box
        {
            public readonly Vector3 Center;
            public readonly Vector3 Extents;   // half-size, per axis
            public Box(Vector3 center, Vector3 extents) { Center = center; Extents = extents; }
        }

        /// <summary>
        /// Per-piece displacement (same frame and order as <paramref name="pieces"/>) that explodes the
        /// build: radial spread by <paramref name="spread"/> about the union centre, then pairwise
        /// separation until every pair of boxes clears <paramref name="gap"/> on at least one axis.
        /// Deterministic (no randomness): coincident centres tie-break by list order. An empty input
        /// returns an empty array; a single piece never moves.
        /// </summary>
        public static Vector3[] ComputeOffsets(IReadOnlyList<Box> pieces, float spread, float gap,
                                               int maxIterations = 128)
        {
            int n = pieces != null ? pieces.Count : 0;
            var offsets = new Vector3[n];
            if (n <= 1) return offsets;

            // Union-bounds centre — the fixed point of the spread (a piece at the centre stays put and
            // is separated from its neighbours by phase 2 instead).
            Vector3 min = pieces[0].Center - pieces[0].Extents;
            Vector3 max = pieces[0].Center + pieces[0].Extents;
            for (int i = 1; i < n; i++)
            {
                min = Vector3.Min(min, pieces[i].Center - pieces[i].Extents);
                max = Vector3.Max(max, pieces[i].Center + pieces[i].Extents);
            }
            Vector3 centre = (min + max) * 0.5f;

            float s = Mathf.Max(1f, spread) - 1f;
            for (int i = 0; i < n; i++)
                offsets[i] = (pieces[i].Center - centre) * s;

            float g = Mathf.Max(0f, gap);
            for (int iter = 0; iter < Mathf.Max(1, maxIterations); iter++)
            {
                bool anyOverlap = false;
                for (int i = 0; i < n; i++)
                {
                    Vector3 ci = pieces[i].Center + offsets[i];
                    Vector3 ei = pieces[i].Extents;
                    for (int j = i + 1; j < n; j++)
                    {
                        Vector3 cj = pieces[j].Center + offsets[j];
                        Vector3 d = cj - ci;

                        // Penetration per axis with the gap folded in: > 0 on ALL axes = the (gap-inflated)
                        // boxes overlap and this pair must separate.
                        float px = ei.x + pieces[j].Extents.x + g - Mathf.Abs(d.x);
                        if (px <= 0f) continue;
                        float py = ei.y + pieces[j].Extents.y + g - Mathf.Abs(d.y);
                        if (py <= 0f) continue;
                        float pz = ei.z + pieces[j].Extents.z + g - Mathf.Abs(d.z);
                        if (pz <= 0f) continue;

                        // Push apart along the least-penetrated axis (shortest way out), half each.
                        // Coincident centres on that axis push in list order (j positive) — deterministic.
                        anyOverlap = true;
                        float push; int axis;
                        if (px <= py && px <= pz) { push = px; axis = 0; }
                        else if (py <= pz)        { push = py; axis = 1; }
                        else                      { push = pz; axis = 2; }

                        float sign = d[axis] > 0f ? 1f : d[axis] < 0f ? -1f : 1f;
                        Vector3 shift = Vector3.zero;
                        shift[axis] = sign * push * 0.5f;
                        offsets[i] -= shift;
                        offsets[j] += shift;

                        ci = pieces[i].Center + offsets[i];   // i moved — later j's must see its new spot
                    }
                }
                if (!anyOverlap) break;
            }
            return offsets;
        }

        /// <summary>True when the two (gap-inflated) boxes are separated on at least one axis — the
        /// invariant <see cref="ComputeOffsets"/> converges toward. Exposed for tests.</summary>
        public static bool Separated(in Box a, Vector3 offA, in Box b, Vector3 offB, float gap)
        {
            Vector3 d = (b.Center + offB) - (a.Center + offA);
            return Mathf.Abs(d.x) >= a.Extents.x + b.Extents.x + gap
                || Mathf.Abs(d.y) >= a.Extents.y + b.Extents.y + gap
                || Mathf.Abs(d.z) >= a.Extents.z + b.Extents.z + gap;
        }
    }
}
