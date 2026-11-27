using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lego.Presentation
{
    /// <summary>
    /// THE single source of truth for the step-hierarchy nesting rule, shared by the layered
    /// <see cref="StepView"/> and the legacy VFX scripts (EdgeOutlineRenderer, PieceListPanel,
    /// LastPieceRedFlash). Keeping the rule in one place is the whole point: those legacy scripts each
    /// re-implemented "iterate a step's direct children", which silently broke on the nested "hard" model
    /// (a submodel step's direct children are <c>step_NN_MM</c> GROUP nodes, not parts).
    ///
    /// The rule: a node whose name starts with "step_" is a submodel GROUP node; everything else is a LEAF
    /// part. Leaves are enumerated DFS pre-order (recursing through group nodes), so ids/order stay aligned
    /// with the server and the authored CSV piece order. (Verified against model 77243: no real part name
    /// starts with "step_".)
    /// </summary>
    public static class StepHierarchy
    {
        /// <summary>A submodel grouping node in the step hierarchy is named "step_…"; everything else is a
        /// LEAF part.</summary>
        public static bool IsGroupNode(Transform t) => t.name.StartsWith("step_", StringComparison.Ordinal);

        /// <summary>DFS pre-order leaf collection: recurse through group nodes, emit parts. Sibling order =
        /// child order, so this matches the authored piece order (CSV piece_index / coordinates.json ids).
        /// Null-root safe.</summary>
        public static void CollectLeaves(Transform root, List<GameObject> outLeaves)
        {
            if (root == null) return;
            foreach (Transform c in root)
                if (IsGroupNode(c)) CollectLeaves(c, outLeaves);
                else outLeaves.Add(c.gameObject);
        }

        public static void CollectLeafNames(Transform root, List<string> outNames)
        {
            if (root == null) return;
            foreach (Transform c in root)
                if (IsGroupNode(c)) CollectLeafNames(c, outNames);
                else outNames.Add(c.name);
        }

        public static void CollectLeafNames(Transform root, HashSet<string> outNames)
        {
            if (root == null) return;
            foreach (Transform c in root)
                if (IsGroupNode(c)) CollectLeafNames(c, outNames);
                else outNames.Add(c.name);
        }

        /// <summary>True if <paramref name="t"/> has at least one "step_"-named (group) child — i.e. it is a
        /// submodel boundary rather than a flat leaf-only step.</summary>
        public static bool HasGroupChild(Transform t)
        {
            if (t == null) return false;
            foreach (Transform c in t) if (IsGroupNode(c)) return true;
            return false;
        }

        // ─────────────── step-indexed convenience helpers (for the legacy VFX scripts) ───────────────
        // These take a RAW steps-root Transform (whose direct children are the per-step groups) rather than a
        // cached array, so a peripheral panel can call them straight off CompositionRoot.Active.ActiveStepsRoot.

        /// <summary>The LEAF parts that are NEW at step <paramref name="index"/> — leaves not present (by name)
        /// in step <c>index-1</c> (every leaf counts as new at step 0), recursing through submodel group
        /// nodes. Mirrors <see cref="StepView.NewPieces"/>. Empty for an out-of-range index or null root.</summary>
        public static List<GameObject> NewLeafPieces(Transform stepsRoot, int index)
        {
            var list = new List<GameObject>();
            if (stepsRoot == null || index < 0 || index >= stepsRoot.childCount) return list;

            Transform step = stepsRoot.GetChild(index);
            if (index == 0) { CollectLeaves(step, list); return list; }

            var prevNames = new HashSet<string>();
            CollectLeafNames(stepsRoot.GetChild(index - 1), prevNames);

            var cur = new List<GameObject>();
            CollectLeaves(step, cur);
            foreach (GameObject g in cur)
                if (!prevNames.Contains(g.name)) list.Add(g);
            return list;
        }

        /// <summary>Every LEAF part assembled BEFORE step <paramref name="index"/> — the union of leaves in
        /// step containers <c>0 .. index-1</c>, recursing through submodel group nodes. Empty for step 0 or a
        /// null root. (A leaf that recurs across steps appears once per containing step, matching the
        /// monolith's direct-child behavior.)</summary>
        public static List<GameObject> OldLeafPieces(Transform stepsRoot, int index)
        {
            var list = new List<GameObject>();
            if (stepsRoot == null) return list;
            int upper = Mathf.Min(index, stepsRoot.childCount); // steps 0 .. index-1
            for (int s = 0; s < upper; s++)
                CollectLeaves(stepsRoot.GetChild(s), list);
            return list;
        }

        /// <summary>The LAST leaf part in DFS pre-order under <paramref name="root"/> (e.g. the final piece of
        /// a step), recursing through submodel group nodes. Null if there are no leaves.</summary>
        public static GameObject LastLeaf(Transform root)
        {
            if (root == null) return null;
            var leaves = new List<GameObject>();
            CollectLeaves(root, leaves);
            return leaves.Count > 0 ? leaves[leaves.Count - 1] : null;
        }
    }
}
