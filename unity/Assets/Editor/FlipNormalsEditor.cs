using UnityEngine;
using UnityEditor;
using System.IO;

public class FlipNormalsEditor : EditorWindow
{
    [MenuItem("Tools/Flip Normals of Selected Meshes")]
    static void FlipNormals()
    {
        int count = 0;
        foreach (GameObject go in Selection.gameObjects)
        {
            MeshFilter[] filters = go.GetComponentsInChildren<MeshFilter>(true);
            foreach (MeshFilter mf in filters)
            {
                if (mf.sharedMesh == null) continue;

                Mesh original = mf.sharedMesh;
                Mesh flipped = Object.Instantiate(original);
                flipped.name = original.name + "_FlippedNormals";

                // Flip normal vectors
                Vector3[] normals = flipped.normals;
                for (int i = 0; i < normals.Length; i++)
                    normals[i] = -normals[i];
                flipped.normals = normals;

                // Reverse triangle winding so faces stay visible from the outside
                for (int sub = 0; sub < flipped.subMeshCount; sub++)
                {
                    int[] tris = flipped.GetTriangles(sub);
                    for (int j = 0; j < tris.Length; j += 3)
                    {
                        (tris[j], tris[j + 2]) = (tris[j + 2], tris[j]);
                    }
                    flipped.SetTriangles(tris, sub);
                }

                // Mark the asset as readable so runtime scripts (e.g. ExtremeVertexVisualizer)
                // can access mesh.vertices without "isReadable is false" errors.
                var so = new SerializedObject(flipped);
                so.FindProperty("m_IsReadable").boolValue = true;
                so.ApplyModifiedPropertiesWithoutUndo();

                // Save as new asset next to the original
                string savePath = GetSavePath(original);
                AssetDatabase.CreateAsset(flipped, savePath);
                mf.sharedMesh = flipped;
                count++;
            }
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[FlipNormals] Done — flipped {count} mesh(es). Select again to verify.");
        EditorUtility.DisplayDialog("Flip Normals", $"Done. Flipped normals on {count} mesh(es).", "OK");
    }

    static string GetSavePath(Mesh original)
    {
        string assetPath = AssetDatabase.GetAssetPath(original);
        string dir = string.IsNullOrEmpty(assetPath)
            ? "Assets/Lego_car_60399"
            : Path.GetDirectoryName(assetPath).Replace('\\', '/');

        string baseName = $"{dir}/{original.name}_FlippedNormals.asset";
        return AssetDatabase.GenerateUniqueAssetPath(baseName);
    }

    [MenuItem("Tools/Flip Normals of Selected Meshes", true)]
    static bool ValidateFlipNormals()
    {
        return Selection.gameObjects.Length > 0;
    }
}
