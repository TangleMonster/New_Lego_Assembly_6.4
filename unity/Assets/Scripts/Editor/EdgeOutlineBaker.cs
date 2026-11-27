using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Bakes EdgeOutlineRenderer's line-drawing outlines into persistent assets + ordinary scene
/// children, so nothing is extracted at runtime (the runtime path cost the app a 244-piece
/// startup extraction on the hard model, and forced every model mesh to stay Read/Write).
///
/// For every enabled EdgeOutlineRenderer in the open scene(s), "Tools/Lego/Bake Edge Outlines":
///   1. deletes any previous "_EdgeOutlineBaked" children under its root,
///   2. extracts the outline of every MeshFilter with the component's own settings
///      (EdgeOutlineRenderer.BuildEdgeMesh — byte-identical to the runtime result),
///      DEDUPLICATED by sharedMesh: repeated bricks share one line-mesh asset,
///   3. saves the line meshes + one line material under Assets/BakedOutlines/&lt;root name&gt;/,
///   4. adds a "_EdgeOutlineBaked" child (MeshFilter + MeshRenderer) beneath each piece — it
///      activates/moves with the piece exactly like the runtime-generated outline did,
///   5. flips the component to usePrebaked and clears any live runtime outline.
///
/// Re-run after changing creaseAngle / includeBoundaryEdges / lineColor or the model geometry.
/// </summary>
public static class EdgeOutlineBaker
{
    const string RootFolder = "Assets/BakedOutlines";

    [MenuItem("Tools/Lego/Bake Edge Outlines (Scene)")]
    public static void BakeScene()
    {
        var components = Object.FindObjectsByType<EdgeOutlineRenderer>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (components.Length == 0)
        {
            Debug.LogWarning("[EdgeOutlineBaker] no EdgeOutlineRenderer found in the open scene(s).");
            return;
        }
        foreach (var c in components) Bake(c);
        AssetDatabase.SaveAssets();
    }

    public static void Bake(EdgeOutlineRenderer component)
    {
        Transform root = component.targetRoot != null ? component.targetRoot : component.transform;

        // 0. Tear down a live runtime outline first so its temporary "_EdgeOutline" objects don't
        // get swept up below (they are HideAndDontSave; Rebuild() at the end restores a clean state).
        bool wasPrebaked = component.usePrebaked;
        component.usePrebaked = true;   // makes Rebuild() a pure teardown
        component.Rebuild();

        // 1. Remove previous baked children under this root.
        var stale = new List<GameObject>();
        foreach (var t in root.GetComponentsInChildren<Transform>(includeInactive: true))
            if (t != null && t.name == EdgeOutlineRenderer.BakedChildName)
                stale.Add(t.gameObject);
        foreach (var go in stale) Object.DestroyImmediate(go);

        // 2. Fresh asset folder per model root.
        string folder = $"{RootFolder}/{Sanitize(root.name)}";
        if (!AssetDatabase.IsValidFolder(RootFolder))
            AssetDatabase.CreateFolder("Assets", "BakedOutlines");
        if (AssetDatabase.IsValidFolder(folder))
            AssetDatabase.DeleteAsset(folder);
        AssetDatabase.CreateFolder(RootFolder, Sanitize(root.name));

        // 3. Shared line material (same look as the runtime CreateLineMaterial).
        var shader = Shader.Find("Universal Render Pipeline/Unlit")
                  ?? Shader.Find("Unlit/Color")
                  ?? Shader.Find("Sprites/Default");
        var lineMat = new Material(shader) { name = "EdgeOutlineLine" };
        if (lineMat.HasProperty("_BaseColor")) lineMat.SetColor("_BaseColor", component.lineColor);
        if (lineMat.HasProperty("_Color"))     lineMat.SetColor("_Color", component.lineColor);
        AssetDatabase.CreateAsset(lineMat, $"{folder}/EdgeOutlineLine.mat");

        // 4. Extract per unique sharedMesh, attach a baked child per MeshFilter.
        var lineMeshOf = new Dictionary<Mesh, Mesh>();   // sharedMesh → saved line mesh (null = no edges)
        int children = 0, uniqueMeshes = 0, skippedUnreadable = 0;

        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(includeInactive: true))
        {
            if (mf == null) continue;
            if (mf.gameObject.name == "_EdgeOutline" ||
                mf.gameObject.name == EdgeOutlineRenderer.BakedChildName) continue;

            var mesh = mf.sharedMesh;
            if (mesh == null || mesh.name.Contains("FlippedNormals")) continue;
            if (!mesh.isReadable)
            {
                // The editor can technically read it, but the runtime fallback couldn't — surface it
                // the same way the runtime does so the import setting gets fixed.
                Debug.LogWarning($"[EdgeOutlineBaker] mesh '{mesh.name}' is not Read/Write enabled; skipped.", mf);
                skippedUnreadable++;
                continue;
            }

            if (!lineMeshOf.TryGetValue(mesh, out var lineMesh))
            {
                lineMesh = EdgeOutlineRenderer.BuildEdgeMesh(
                    mesh, component.creaseAngle, component.includeBoundaryEdges);
                if (lineMesh != null)
                {
                    lineMesh.name = $"{mesh.name}_Edges";
                    AssetDatabase.CreateAsset(lineMesh,
                        $"{folder}/{Sanitize(mesh.name)}_{uniqueMeshes:D3}_Edges.asset");
                    uniqueMeshes++;
                }
                lineMeshOf.Add(mesh, lineMesh);
            }
            if (lineMesh == null) continue;   // mesh produced no feature edges

            var go = new GameObject(EdgeOutlineRenderer.BakedChildName);
            go.transform.SetParent(mf.transform, worldPositionStays: false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale    = Vector3.one;
            go.layer = mf.gameObject.layer;

            go.AddComponent<MeshFilter>().sharedMesh = lineMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial    = lineMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows    = false;
            mr.lightProbeUsage   = UnityEngine.Rendering.LightProbeUsage.Off;
            children++;
        }

        // 5. Persist the mode flip on the component.
        EditorUtility.SetDirty(component);
        EditorSceneManager.MarkSceneDirty(component.gameObject.scene);

        Debug.Log($"[EdgeOutlineBaker] '{root.name}': {children} outline children " +
                  $"({uniqueMeshes} unique line meshes, {stale.Count} stale removed" +
                  (skippedUnreadable > 0 ? $", {skippedUnreadable} unreadable skipped" : "") +
                  $") → {folder}  (usePrebaked: {wasPrebaked} → true)", component);
    }

    static string Sanitize(string name)
    {
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Replace(' ', '_');
    }
}
