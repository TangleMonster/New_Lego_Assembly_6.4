using UnityEngine;

namespace Lego.Core.Domain
{
    /// <summary>
    /// Pure pose math for placement correction — the highest-value unit-test target. Reproduces the
    /// WRONG pose of a misplaced piece and nothing else (no tween, no scene). Lifted verbatim from
    /// AssemblyStepController.ReproduceRoutine so behavior is identical.
    /// </summary>
    public static class PlacementMath
    {
        /// <summary>
        /// Reproduce the displaced (wrong) pose: rotate by <paramref name="rotDeg"/> about the
        /// step-local <paramref name="spinAxisLocal"/>, PIVOTING about the piece centroid
        /// (<paramref name="correctLocal"/>) so the centroid stays put, then shift the centroid from its
        /// correct spot to <paramref name="wrongLocal"/>. In step-local space:
        ///   x_displaced = R·(x_home − center) + wrongCenter.
        /// With rotDeg == 0 this reduces to pure translation (homePos + (wrong − correct)).
        /// </summary>
        public static void ComputeDisplacedPose(
            Vector3 homePos, Quaternion homeRot,
            Vector3 correctLocal, Vector3 wrongLocal, int rotDeg, Vector3 spinAxisLocal,
            out Vector3 displacedPos, out Quaternion displacedRot)
        {
            Vector3 axis = spinAxisLocal.sqrMagnitude > 1e-6f ? spinAxisLocal.normalized : Vector3.forward;
            Quaternion r = Quaternion.AngleAxis(rotDeg, axis);
            displacedPos = r * (homePos - correctLocal) + wrongLocal;
            displacedRot = r * homeRot;
        }

        /// <summary>Snap a degree value to the nearest quarter turn, normalized to [0,360).</summary>
        public static int SnapQuarterTurn(int deg) => (((Mathf.RoundToInt(deg / 90f) * 90) % 360) + 360) % 360;
    }
}
