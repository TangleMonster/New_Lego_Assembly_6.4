using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Tools > LEGO > Flatten LEGO Prefab
/// Collapses the 3-level DAE import hierarchy (Root > ParentNode > ChildNode)
/// into a flat list of GameObjects directly under the root.
/// Each resulting GameObject has the MeshFilter + MeshRenderer from the
/// original depth-2 child and the depth-2 child's local transform baked in.
/// </summary>
public static class FlattenLegoPrefab
{
    [MenuItem("Tools/LEGO/Flatten LEGO Prefab")]
    static void Flatten()
    {
        var root = Selection.activeGameObject;
        if (root == null)
        {
            EditorUtility.DisplayDialog("Flatten LEGO Prefab", "Select the root GameObject in the Hierarchy first.", "OK");
            return;
        }

        var partCounts = new Dictionary<string, int>();
        int flattened = 0;
        int skipped = 0;

        // Snapshot children so modifying the hierarchy mid-loop is safe.
        var depth1Nodes = new List<Transform>();
        foreach (Transform t in root.transform)
            depth1Nodes.Add(t);

        Undo.RegisterFullObjectHierarchyUndo(root, "Flatten LEGO Prefab");

        foreach (var parent in depth1Nodes)
        {
            // ── 2. Extract part ID ────────────────────────────────────────────
            // Step 1: strip Unity's auto-appended duplicate suffix " 1", " 2", etc.
            // Step 2: strip the DAE suffix "_dot_dat".
            string partID = Regex.Replace(parent.name, @" \d+$", "");
            const string suffix = "_dot_dat";
            if (partID.EndsWith(suffix))
                partID = partID.Substring(0, partID.Length - suffix.Length);

            // ── 8. Edge cases ─────────────────────────────────────────────────
            int childCount = parent.childCount;
            if (childCount == 0)
            {
                // Just rename and move on — no mesh to promote.
                if (!partCounts.ContainsKey(partID)) partCounts[partID] = 1;
                int idx = partCounts[partID]++;
                parent.name = $"{partID}_{idx}";
                skipped++;
                continue;
            }

            if (childCount > 1)
            {
                Debug.LogWarning($"[FlattenLegoPrefab] '{parent.name}' has {childCount} children (expected 1). Skipping.", parent);
                skipped++;
                continue;
            }

            // ── 3. Numbering ──────────────────────────────────────────────────
            if (!partCounts.ContainsKey(partID)) partCounts[partID] = 1;
            int index = partCounts[partID]++;

            // ── 4. Flatten ────────────────────────────────────────────────────
            Transform child = parent.GetChild(0);

            // Copy depth-2 local transform onto depth-1 parent.
            parent.localPosition = child.localPosition;
            parent.localRotation = child.localRotation;
            parent.localScale    = child.localScale;

            // Move every component from the child to the parent.
            // Unity doesn't support Component.Move, so we copy each one.
            foreach (var comp in child.GetComponents<Component>())
            {
                if (comp is Transform) continue; // Transform is not copyable

                // UnityEditorInternal.ComponentUtility copies all serialized fields.
                if (UnityEditorInternal.ComponentUtility.CopyComponent(comp))
                {
                    UnityEditorInternal.ComponentUtility.PasteComponentAsNew(parent.gameObject);
                }
                else
                {
                    Debug.LogWarning($"[FlattenLegoPrefab] Could not copy component {comp.GetType().Name} from '{child.name}'.", comp);
                }
            }

            // ── 5. Rename mesh ────────────────────────────────────────────────
            var mf = parent.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
                mf.sharedMesh.name = partID;

            // Destroy the now-redundant depth-2 child.
            Undo.DestroyObjectImmediate(child.gameObject);

            // ── 5. Rename parent ──────────────────────────────────────────────
            parent.name = $"{partID}_{index}";

            flattened++;
        }

        // ── 6. Mark dirty ─────────────────────────────────────────────────────
        EditorUtility.SetDirty(root);

        Debug.Log($"[FlattenLegoPrefab] Done. Flattened: {flattened}, Skipped: {skipped}.");
        EditorUtility.DisplayDialog(
            "Flatten LEGO Prefab",
            $"Done.\nFlattened: {flattened}\nSkipped: {skipped}",
            "OK");
    }
}
