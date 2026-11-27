using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using Lego.Core.Config;
using Lego.Core.Domain;     // StepState.StepOffset
using Lego.Presentation;    // StepView

namespace Lego.EditorTools
{
    /// <summary>
    /// Editor-only geometry tool (Approach 3 — contact / coordinate-delta): for every new piece, find the
    /// already-placed piece it CONTACTS with the largest mating face, then fly the piece IN from the side of
    /// that contact — i.e. opposite its support. Vertically stacked → from above (Top); side-attached → from
    /// that side. The guesses are written into a <see cref="FlyInConfig"/> asset for hand-correction.
    ///
    /// IMPORTANT — the scene's AssemblySteps hierarchy is NON-cumulative: each step_NN holds ONLY its own new
    /// pieces. So the obstacle set MUST be gathered across ALL earlier steps (comparing only against step i-1
    /// finds almost nothing — that was the bug that made the old corridor-sweep version mostly wrong). Same-step
    /// siblings are included too, since a piece can rest on one. Lives in Editor/ → Assembly-CSharp-Editor.
    /// </summary>
    public sealed class FlyInAutoDetectWindow : EditorWindow
    {
        StepView _stepView;
        FlyInConfig _config;
        GameObject _stepsRootOverride;   // optional: point StepView at a DIFFERENT model's steps-root (multi-model)
        float _contactEps = 4f;   // faces "touch" within this many step-local units (~20 = one stud)
        float _crossEps   = 2f;   // min mating-face overlap required on each of the other two axes

        static readonly (FlyInDirection dir, int axis, int sign)[] kCardinalDirs =
        {
            (FlyInDirection.Right, 0, +1), (FlyInDirection.Left,   0, -1),
            (FlyInDirection.Top,   1, +1), (FlyInDirection.Bottom, 1, -1),
            (FlyInDirection.Front, 2, +1), (FlyInDirection.Back,   2, -1),
        };

        static FlyInDirection Map(int axis, int sign)
        {
            foreach ((FlyInDirection dir, int axis, int sign) d in kCardinalDirs)
                if (d.axis == axis && d.sign == sign) return d.dir;
            return FlyInDirection.Top;
        }

        [MenuItem("Tools/Lego/Fly-In Auto-Detect")]
        static void Open() => GetWindow<FlyInAutoDetectWindow>("Fly-In Auto-Detect");

        void OnGUI()
        {
            if (_stepView == null) _stepView = FindAnyObjectByType<StepView>();

            _stepView = (StepView)EditorGUILayout.ObjectField("Step View", _stepView, typeof(StepView), true);
            _config   = (FlyInConfig)EditorGUILayout.ObjectField("Fly-In Config", _config, typeof(FlyInConfig), false);
            _stepsRootOverride = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Steps Root Override", "Optional: point the Step View at a DIFFERENT model's " +
                    "steps-root before detecting (to author a non-default model's fly-in). Leave empty to use " +
                    "the Step View's own stepsRoot."), _stepsRootOverride, typeof(GameObject), true);
            _contactEps = EditorGUILayout.FloatField(new GUIContent("Contact Eps", "Faces touch within this many step-local units. ~20 = one stud."), _contactEps);
            _crossEps   = EditorGUILayout.FloatField(new GUIContent("Cross Eps", "Min mating-face overlap required on each of the other two axes."), _crossEps);

            EditorGUILayout.HelpBox("Guesses each new piece's fly-in direction from the largest contact face " +
                "against the whole build so far (vertically stacked → Top, side-attached → that side) and writes " +
                "it into the Fly-In Config. Review and hand-correct afterwards. 'Fill empty' keeps existing entries.",
                MessageType.Info);

            using (new EditorGUI.DisabledScope(_stepView == null || _config == null))
            {
                if (GUILayout.Button("Auto-Detect Fly-In Directions (fill empty)")) Run(false);
                if (GUILayout.Button("Auto-Detect Fly-In Directions (OVERWRITE all)")) Run(true);
            }
        }

        void Run(bool overwrite)
        {
            // Multi-model: temporarily re-point the Step View at the chosen model's steps-root so the same
            // contact-delta detection authors a non-default model's FlyInConfig. CompositionRoot.LoadModel
            // restores the correct root at the next Play.
            if (_stepsRootOverride != null) _stepView.SetStepsRoot(_stepsRootOverride);

            _stepView.BuildSteps();
            int n = _stepView.StepCount;
            if (n == 0) { Debug.LogWarning("[FlyInAuto] No steps found on the Step View (is stepsRoot assigned?)."); return; }

            // Known overrides (so 'fill empty' preserves hand corrections).
            var map = new Dictionary<string, FlyInPieceOverride>();
            _config.overrides ??= new List<FlyInPieceOverride>();
            foreach (FlyInPieceOverride ov in _config.overrides)
                if (ov != null && !string.IsNullOrEmpty(ov.pieceName)) map[ov.pieceName] = ov;

            Undo.RecordObject(_config, "Auto-Detect Fly-In Directions");

            var sb = new StringBuilder();
            sb.AppendLine($"[FlyInAuto] mode={(overwrite ? "OVERWRITE all" : "fill empty")} — step / piece → direction [why]:");
            int written = 0, kept = 0;

            for (int i = 0; i < n; i++)
            {
                Transform stepTr = _stepView.StepTransform(i);
                List<GameObject> newPieces = _stepView.NewPieces(i);
                if (stepTr == null || newPieces.Count == 0) continue;

                // Obstacles = the whole build so far = every piece in ALL earlier steps, expressed in THIS
                // step's local frame (the scene is non-cumulative, so step i-1 alone is not enough).
                var prior = new List<(string name, Bounds b)>();
                for (int s = 0; s < i; s++)
                {
                    GameObject so = _stepView.StepObject(s);
                    if (so == null) continue;
                    foreach (Transform c in so.transform)
                        if (TryLocalBounds(c.gameObject, stepTr, out Bounds b)) prior.Add((c.name, b));
                }

                // Same-step siblings can also be the support.
                var sibB = new Dictionary<GameObject, Bounds>();
                foreach (GameObject pc in newPieces)
                    if (TryLocalBounds(pc, stepTr, out Bounds b)) sibB[pc] = b;

                foreach (GameObject piece in newPieces)
                {
                    if (piece == null) continue;
                    if (!sibB.TryGetValue(piece, out Bounds p))
                    {
                        sb.AppendLine($"  {i + StepState.StepOffset} / {piece.name} → (no mesh — skipped)");
                        continue;
                    }

                    FlyInDirection best = ChooseFlyInDirection(p, prior, sibB, piece, out string why);

                    bool exists = map.TryGetValue(piece.name, out FlyInPieceOverride entry) && entry != null;
                    if (exists && !overwrite)
                    {
                        sb.AppendLine($"  {i + StepState.StepOffset} / {piece.name} → {best} [{why}] (kept {entry.direction})");
                        kept++;
                        continue;
                    }
                    if (exists) entry.direction = best;
                    else
                    {
                        var added = new FlyInPieceOverride { pieceName = piece.name, direction = best };
                        _config.overrides.Add(added);
                        map[piece.name] = added;
                    }
                    written++;
                    sb.AppendLine($"  {i + StepState.StepOffset} / {piece.name} → {best} [{why}]");
                }
            }

            EditorUtility.SetDirty(_config);
            AssetDatabase.SaveAssets();
            _config.RebuildMap();

            sb.AppendLine($"[FlyInAuto] Done — wrote {written}, kept {kept}. Review the Fly In Overrides list and hand-correct any wrong guesses.");
            Debug.Log(sb.ToString());
        }

        /// <summary>
        /// Approach 3: the fly-in direction is OPPOSITE the largest contact face. Among all candidates (the whole
        /// prior build + same-step siblings), pick the one sharing the biggest mating face with the piece; the
        /// piece flies in from the side it sits on relative to that support (stacked → Top, beside → that side).
        /// Returns Top when nothing is in contact (e.g. the base piece).
        /// </summary>
        FlyInDirection ChooseFlyInDirection(Bounds p, List<(string name, Bounds b)> prior,
            Dictionary<GameObject, Bounds> siblings, GameObject self, out string why)
        {
            string bestName = null;
            float bestArea = 0f;
            int bestAxis = -1, bestSign = 0;

            void Consider(string name, Bounds o)
            {
                // Per-axis signed gap: negative = overlap, positive = separation distance.
                float[] gap =
                {
                    Mathf.Max(p.min.x - o.max.x, o.min.x - p.max.x),
                    Mathf.Max(p.min.y - o.max.y, o.min.y - p.max.y),
                    Mathf.Max(p.min.z - o.max.z, o.min.z - p.max.z),
                };
                int sep = 0;                                   // contact axis = the LEAST-overlapping axis
                for (int a = 1; a < 3; a++) if (gap[a] > gap[sep]) sep = a;
                if (gap[sep] > _contactEps) return;            // not touching on the mating axis
                int b1 = (sep + 1) % 3, b2 = (sep + 2) % 3;
                float ov1 = -gap[b1], ov2 = -gap[b2];
                if (ov1 <= _crossEps || ov2 <= _crossEps) return;   // faces don't actually overlap
                float area = ov1 * ov2;
                if (area > bestArea)
                {
                    bestArea = area;
                    bestName = name;
                    bestAxis = sep;
                    bestSign = p.center[sep] >= o.center[sep] ? +1 : -1;   // which side of the support p sits on
                }
            }

            foreach ((string name, Bounds b) c in prior) Consider(c.name, c.b);
            foreach (KeyValuePair<GameObject, Bounds> kv in siblings)
                if (kv.Key != self) Consider(kv.Key.name, kv.Value);

            if (bestName != null)
            {
                why = $"contact '{bestName}' {(bestSign > 0 ? "+" : "-")}{"XYZ"[bestAxis]} area {bestArea:F0}";
                return Map(bestAxis, bestSign);
            }
            why = "no contact → Top (from above)";
            return FlyInDirection.Top;
        }

        /// <summary>Axis-aligned bounds of a piece (all its mesh filters) in <paramref name="frame"/>'s local
        /// space. Goes mesh-local → world → frame-local on the 8 corners, so it works on inactive objects and
        /// non-readable meshes (bounds are metadata).</summary>
        static bool TryLocalBounds(GameObject piece, Transform frame, out Bounds b)
        {
            b = default; bool has = false;
            foreach (MeshFilter mf in piece.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                Vector3 c = mf.sharedMesh.bounds.center, e = mf.sharedMesh.bounds.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 world = mf.transform.TransformPoint(c + new Vector3(sx * e.x, sy * e.y, sz * e.z));
                    Vector3 local = frame.InverseTransformPoint(world);
                    if (!has) { b = new Bounds(local, Vector3.zero); has = true; }
                    else b.Encapsulate(local);
                }
            }
            return has;
        }
    }
}
