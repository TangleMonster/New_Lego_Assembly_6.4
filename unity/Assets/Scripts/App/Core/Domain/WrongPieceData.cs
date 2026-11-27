using UnityEngine;

namespace Lego.Core.Domain
{
    /// <summary>
    /// One reported misplacement as plain data (Vector3 is a value struct, allocation-free and
    /// test-harness-safe — no MonoBehaviour, no scene). Mapped from the backend's WrongPiece DTO in
    /// the Infrastructure gateway so the domain never depends on the provider type.
    /// </summary>
    public sealed class WrongPieceData
    {
        /// <summary>Authoritative link to coordinates.json (the floating id the VLM read).</summary>
        public int PieceId = -1;
        public string PieceName;
        public Vector3 CorrectCoord;
        public Vector3 WrongCoord;
        public int RotationErrorDeg;

        /// <summary>False when the gateway received null/short coord arrays — skip such reports.</summary>
        public bool HasValidCoords = true;

        /// <summary>Resolvable (by id or name) and carrying usable coordinates.</summary>
        public bool IsWellFormed => HasValidCoords && (PieceId >= 0 || !string.IsNullOrEmpty(PieceName));

        /// <summary>Rotation error snapped to a quarter turn and normalized to [0,360).</summary>
        public int SnappedRotationDeg => (((Mathf.RoundToInt(RotationErrorDeg / 90f) * 90) % 360) + 360) % 360;
    }
}
