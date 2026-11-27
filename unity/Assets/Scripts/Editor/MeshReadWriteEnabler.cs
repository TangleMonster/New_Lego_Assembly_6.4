using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// One-click enabling of Read/Write (CPU-readable mesh data) on model and mesh
/// assets, so runtime tools like EdgeOutlineRenderer can read their vertices.
///
/// Handles two asset kinds:
///   - Model importers (.dae / .fbx / .obj): sets ModelImporter.isReadable and reimports.
///   - Standalone Mesh .asset files: flips the serialized m_IsReadable flag.
///
/// Note: glTFast .glb files use a ScriptedImporter with NO per-importer Read/Write
/// toggle, and by default glTFast discards mesh CPU data after GPU upload (meshes
/// import NON-readable). The only way to keep glb meshes readable is the global
/// scripting define GLTFAST_KEEP_MESH_DATA — this menu cannot fix glb meshes.
/// (The scene model here is LEGO_60399_Car.dae, a ModelImporter asset, so the
/// menu items below cover it.)
/// </summary>
public static class MeshReadWriteEnabler
{
    private const string LegoFolder = "Assets/Lego_model/car_easy";

    [MenuItem("Tools/LEGO/Enable Read-Write on Selection")]
    public static void EnableOnSelection()
    {
        var paths = new HashSet<string>();
        foreach (var obj in Selection.objects)
        {
            var p = AssetDatabase.GetAssetPath(obj);
            if (!string.IsNullOrEmpty(p)) paths.Add(p);
        }

        if (paths.Count == 0)
        {
            EditorUtility.DisplayDialog("Enable Read/Write",
                "Select one or more model (.dae/.fbx/.obj) or mesh (.asset) files in the Project window first.",
                "OK");
            return;
        }

        Process(paths);
    }

    [MenuItem("Tools/LEGO/Enable Read-Write in car_easy Folder")]
    public static void EnableOnLegoFolder()
    {
        var guids = AssetDatabase.FindAssets("t:Model t:Mesh", new[] { LegoFolder });
        var paths = new HashSet<string>();
        foreach (var g in guids)
            paths.Add(AssetDatabase.GUIDToAssetPath(g));

        if (paths.Count == 0)
        {
            EditorUtility.DisplayDialog("Enable Read/Write",
                $"No model or mesh assets found under {LegoFolder}.", "OK");
            return;
        }

        Process(paths);
    }

    private static void Process(HashSet<string> paths)
    {
        int models = 0, meshes = 0;

        try
        {
            AssetDatabase.StartAssetEditing();
            foreach (var path in paths)
            {
                if (AssetImporter.GetAtPath(path) is ModelImporter mi)
                {
                    if (!mi.isReadable)
                    {
                        mi.isReadable = true;
                        mi.SaveAndReimport();
                        models++;
                    }
                    continue;
                }

                // Standalone mesh asset(s) — flip the serialized readable flag.
                foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (sub is Mesh mesh && TrySetMeshReadable(mesh))
                        meshes++;
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        Debug.Log($"[MeshReadWriteEnabler] Enabled Read/Write — {models} model importer(s), {meshes} mesh asset(s).");
        EditorUtility.DisplayDialog("Enable Read/Write",
            $"Done.\n\nModel importers updated: {models}\nMesh assets updated: {meshes}", "OK");
    }

    private static bool TrySetMeshReadable(Mesh mesh)
    {
        if (mesh == null || mesh.isReadable) return false;
        var so = new SerializedObject(mesh);
        var prop = so.FindProperty("m_IsReadable");
        if (prop == null) return false;
        prop.boolValue = true;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(mesh);
        return true;
    }
}
