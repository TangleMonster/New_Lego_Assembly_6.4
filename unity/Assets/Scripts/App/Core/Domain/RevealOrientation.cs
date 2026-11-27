using System.Collections.Generic;
using UnityEngine;

namespace Lego.Core.Domain
{
    /// <summary>
    /// Pure decision + pose math for the "auto-rotate the WHOLE model to a fixed 35° top-down
    /// three-quarter bird's-eye before a step's fly-in" feature. Two responsibilities, both headless
    /// (no scene, no MonoBehaviour — unit-tested like <see cref="PlacementMath"/>):
    ///   1. <see cref="Choose"/> — pick WHICH three-quarter to present (right-front / right-rear /
    ///      left-front / left-rear) and whether the step builds bottom-to-up (→ a 180° roll about the
    ///      nose-tail axis), from the step's NEW pieces expressed in the model's own local frame.
    ///   2. <see cref="TargetWorldRotation"/> — turn that choice into the model's target WORLD rotation,
    ///      oriented so the chosen corner faces the headset at the requested pitch/azimuth.
    ///
    /// Spec (user, 2026-06-30): the ¾ angle is of the WHOLE model (a fixed showroom pose), not framed on
    /// the piece. Rules — symmetric pieces ⇒ view from the RIGHT (front-biased ⇒ right-front, back-biased
    /// ⇒ right-rear); pieces on ONE side ⇒ bring THAT side toward the viewer (left ⇒ left-front, right ⇒
    /// right-front); a from-below step (pieces added UNDER the body — building the underside) ⇒ pick the ¾
    /// then roll 180° about the nose-tail axis to reveal it (nose keeps its heading, left↔right swap — NOT a
    /// mirror). A piece merely landing on top is the common case and does NOT flip.
    /// </summary>
    public static class RevealOrientation
    {
        public enum Quarter { RightFront, RightRear, LeftFront, LeftRear }

        /// <summary>The model's body axes as UNIT vectors in its OWN local (steps-root) frame:
        /// <see cref="front"/> = nose heading, <see cref="right"/> = the car's right flank, <see cref="up"/>
        /// = roof. These differ per LEGO set (the 60399 easy car and 77243 hard car disagree on which local
        /// axis is length vs vertical, and the .dae import mirrors X), so they are authored per model on
        /// <c>LegoModelProfile</c>.</summary>
        public struct AxisMap
        {
            public Vector3 front, right, up;
            public AxisMap(Vector3 front, Vector3 right, Vector3 up) { this.front = front; this.right = right; this.up = up; }
            public bool IsValid =>
                front.sqrMagnitude > 1e-6f && right.sqrMagnitude > 1e-6f && up.sqrMagnitude > 1e-6f;
        }

        public struct Choice
        {
            public Quarter quarter;
            public bool flipBottomUp;   // step builds bottom→up ⇒ roll 180° about the nose-tail axis
            public Choice(Quarter q, bool flip) { quarter = q; flipBottomUp = flip; }
        }

        /// <summary>Parse an AUTHORED viewpoint token ("RightFront", "LeftRear+Flip", … — case / space /
        /// underscore / hyphen tolerant, "Rear"=="Back") into a <see cref="Choice"/>. False for an empty or
        /// unknown token (caller falls back to the geometric <see cref="Choose"/>).</summary>
        public static bool TryParseToken(string token, out Choice choice)
        {
            choice = new Choice(Quarter.RightFront, false);
            if (string.IsNullOrEmpty(token)) return false;
            string s = token.Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
            bool flip = false;
            if (s.EndsWith("+flip")) { flip = true; s = s.Substring(0, s.Length - 5); }
            else if (s.EndsWith("flip") && s.Length > 4) { flip = true; s = s.Substring(0, s.Length - 4); }
            Quarter q;
            switch (s)
            {
                case "rightfront": q = Quarter.RightFront; break;
                case "rightrear": case "rightback": q = Quarter.RightRear; break;
                case "leftfront":  q = Quarter.LeftFront;  break;
                case "leftrear":  case "leftback":  q = Quarter.LeftRear; break;
                default: return false;
            }
            choice = new Choice(q, flip);
            return true;
        }

        /// <summary>
        /// Choose the three-quarter view + bottom-up flip from the step's new-piece centroids, all in the
        /// model's LOCAL frame. <paramref name="bodyLocal"/> is the already-assembled body's centroid (the
        /// reference for front/back and below/above); for the first step pass the new-pieces' own centroid.
        /// <paramref name="lateralTol"/>/<paramref name="verticalTol"/> are dead-bands in LOCAL units: how
        /// far off the centreline a piece must sit to count as "to one side", and how far BELOW the body the
        /// new pieces must sit to count as a "from-below" build (⇒ flip). NOTE: "from below" means the step
        /// adds pieces UNDER the existing body (you flip the model to reveal the underside) — NOT the common
        /// case of a piece simply landing on top, which must NOT flip. <paramref name="allowBottomUpFlip"/>
        /// gates the flip entirely.
        /// </summary>
        public static Choice Choose(
            IReadOnlyList<Vector3> pieceLocal, Vector3 bodyLocal, in AxisMap map,
            float lateralTol, float verticalTol, bool allowBottomUpFlip = true)
        {
            Vector3 f = map.front.normalized, r = map.right.normalized, u = map.up.normalized;

            int n = pieceLocal != null ? pieceLocal.Count : 0;
            if (n == 0) return new Choice(Quarter.RightFront, false);

            float minR = float.PositiveInfinity, maxR = float.NegativeInfinity, sumF = 0f, sumU = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector3 d = pieceLocal[i] - bodyLocal;
                float ri = Vector3.Dot(d, r);
                if (ri < minR) minR = ri;
                if (ri > maxR) maxR = ri;
                sumF += Vector3.Dot(d, f);
                sumU += Vector3.Dot(d, u);
            }
            float meanF = sumF / n;
            float meanU = sumU / n;
            float eps = Mathf.Max(1e-5f, lateralTol);

            bool bothSides = minR < -eps && maxR > eps;          // straddles the centreline ⇒ symmetric
            bool onRight   = !bothSides && (minR + maxR) * 0.5f >  eps;
            bool onLeft    = !bothSides && (minR + maxR) * 0.5f < -eps;
            bool front     = meanF >= 0f;                        // front-biased relative to the body
            // "From below" = the new pieces sit UNDER the body (building the underside ⇒ flip to reveal it).
            // A piece merely landing on top (meanU > 0) is the COMMON case and must NOT flip.
            bool bottomUp  = allowBottomUpFlip && meanU < -Mathf.Max(1e-5f, verticalTol);

            Quarter q;
            if (onLeft)        q = front ? Quarter.LeftFront  : Quarter.LeftRear;   // populated side → toward viewer
            else if (onRight)  q = front ? Quarter.RightFront : Quarter.RightRear;
            else               q = front ? Quarter.RightFront : Quarter.RightRear;  // symmetric/centred → from the RIGHT
            return new Choice(q, bottomUp);
        }

        /// <summary>
        /// The model's target WORLD rotation for <paramref name="choice"/>: oriented so the chosen corner
        /// faces the headset, tilted <paramref name="pitchDeg"/> top-toward-viewer (the "35° bird's-eye"),
        /// with <paramref name="yawDeg"/> the azimuth blend (45 = a true corner). <paramref name="camDirWorld"/>
        /// is the world direction from the model pivot to the headset; <paramref name="worldUp"/> is the
        /// roll reference (normally global up). A bottom-up choice rolls a further 180° about the nose-tail
        /// axis AFTER the ¾ is set (nose heading preserved).
        /// </summary>
        public static Quaternion TargetWorldRotation(
            in Choice choice, in AxisMap map, Vector3 camDirWorld, Vector3 worldUp,
            float pitchDeg, float yawDeg)
        {
            Vector3 f = map.front.normalized, r = map.right.normalized, u = map.up.normalized;

            float side  = (choice.quarter == Quarter.RightFront || choice.quarter == Quarter.RightRear) ? 1f : -1f;
            float depth = (choice.quarter == Quarter.RightFront || choice.quarter == Quarter.LeftFront)  ? 1f : -1f;

            float yr = yawDeg * Mathf.Deg2Rad, pr = pitchDeg * Mathf.Deg2Rad;
            // Where the headset should sit, in the model's local frame: a front/side blend lifted by the pitch.
            Vector3 horizLocal = (depth * Mathf.Cos(yr)) * f + (side * Mathf.Sin(yr)) * r;
            if (horizLocal.sqrMagnitude < 1e-8f) horizLocal = f;
            horizLocal.Normalize();
            Vector3 camDirLocal = (Mathf.Cos(pr) * horizLocal + Mathf.Sin(pr) * u).normalized;

            // Rotate the model so camDirLocal points at the real headset, keeping the model's up near world up.
            Quaternion R = MapPair(camDirLocal, u, camDirWorld.normalized, worldUp.normalized);
            if (choice.flipBottomUp) R = R * Quaternion.AngleAxis(180f, f);   // roll about the nose-tail axis
            return R;
        }

        /// <summary>World rotation mapping the local pair (<paramref name="a1"/> primary, <paramref name="a2"/>
        /// up-hint) onto the world pair (<paramref name="A1"/> primary, <paramref name="A2"/> up-hint):
        /// R·a1 == A1 exactly, and R·a2 is as close to A2 as the first constraint allows (Gram-Schmidt).</summary>
        static Quaternion MapPair(Vector3 a1, Vector3 a2, Vector3 A1, Vector3 A2)
        {
            Vector3 e1 = A1.normalized;
            Vector3 e2 = A2 - Vector3.Dot(A2, e1) * e1;
            e2 = e2.sqrMagnitude < 1e-8f ? AnyPerpendicular(e1) : e2.normalized;
            Vector3 e3 = Vector3.Cross(e1, e2);

            Vector3 f1 = a1.normalized;
            Vector3 f2 = a2 - Vector3.Dot(a2, f1) * f1;
            f2 = f2.sqrMagnitude < 1e-8f ? AnyPerpendicular(f1) : f2.normalized;
            Vector3 f3 = Vector3.Cross(f1, f2);

            // LookRotation(fwd=e3, up=e2) yields the rotation whose basis columns are (e1,e2,e3).
            Quaternion qWorld = Quaternion.LookRotation(e3, e2);
            Quaternion qLocal = Quaternion.LookRotation(f3, f2);
            return qWorld * Quaternion.Inverse(qLocal);
        }

        static Vector3 AnyPerpendicular(Vector3 v)
        {
            Vector3 t = Mathf.Abs(v.x) < 0.9f ? Vector3.right : Vector3.up;
            return Vector3.Cross(v, t).normalized;
        }
    }
}
