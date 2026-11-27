using System.Collections.Generic;
using UnityEngine;

/// <summary>Coarse size bucket for the piece-list size filter, derived from the piece's mesh bounds
/// relative to the rest of the model (per-model terciles), so it adapts to each set.</summary>
public enum PieceSize { Small, Medium, Large }

/// <summary>
/// Describes one unique piece type extracted from the step hierarchy.
/// Populated by PieceListPanel at startup; thumbnail filled by PieceThumbnailRenderer.
/// </summary>
[System.Serializable]
public class PieceInfo
{
    public string       id;           // GameObject name used as unique key
    public string       colorName;    // e.g. "Red", parsed from name or "—"
    public Color        color;        // sampled from material
    public GameObject   sourceGO;     // first instance found in scene (used for thumbnail + 3D preview)
    public Texture2D    thumbnail;    // generated at runtime by PieceThumbnailRenderer
    public List<int>    stepIndices;  // DISTINCT step indices that contain this piece (filters / highlight)

    // ── Quantity (total count / remaining count) ──
    // One entry per PHYSICAL occurrence of this piece, giving the step it belongs to (a piece used twice
    // in one step appears twice). totalCount = occurrenceSteps.Count; remainingCount is recomputed per step.
    public List<int>    occurrenceSteps = new List<int>();
    public int          totalCount;       // total instances across the whole build
    public int          remainingCount;   // instances NOT yet placed (in steps after the current one)

    // ── Size (size filter) ──
    public float        sizeMetric;   // largest mesh-bounds dimension (world units) — raw value for bucketing
    public PieceSize    size;         // bucketed Small/Medium/Large
}
