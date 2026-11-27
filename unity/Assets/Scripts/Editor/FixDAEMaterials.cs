using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Fixes pink/magenta materials on imported DAE files in a URP project.
/// Unity 6 removed ModelImporter.sourceMaterials; this version parses
/// material names directly from the DAE XML instead.
/// </summary>
public static class FixDAEMaterials
{
    private const string MaterialsFolder = "Assets/Lego_car_60399/Materials";

    [MenuItem("Tools/LEGO/Fix DAE Materials (URP)")]
    public static void FixAll()
    {
        string[] daeGuids = AssetDatabase.FindAssets("t:Model", new[] { "Assets" });
        int fixed_ = 0;

        foreach (string guid in daeGuids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!path.EndsWith(".dae", System.StringComparison.OrdinalIgnoreCase))
                continue;

            if (FixImporter(path))
                fixed_++;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[FixDAEMaterials] Done. Fixed {fixed_} DAE file(s).");
    }

    private static bool FixImporter(string assetPath)
    {
        var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
        if (importer == null) return false;

        // Unity 6: sourceMaterials removed — parse material names from the DAE file directly
        var matNames = ParseMaterialNamesFromDAE(assetPath);
        if (matNames.Count == 0) return false;

        var existingMap = importer.GetExternalObjectMap();
        bool changed = false;

        foreach (string matName in matNames)
        {
            // Skip if already remapped
            bool alreadyMapped = existingMap.Any(kv =>
                kv.Key.type == typeof(Material) && kv.Key.name == matName && kv.Value != null);
            if (alreadyMapped) continue;

            Material mat = FindOrCreateURPMaterial(matName);
            if (mat == null) continue;

            var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), matName);
            importer.AddRemap(id, mat);
            changed = true;
        }

        if (changed)
        {
            AssetDatabase.WriteImportSettingsIfDirty(assetPath);
            importer.SaveAndReimport();
        }

        return changed;
    }

    // Reads the DAE file and returns all unique material names from <library_materials>
    private static HashSet<string> ParseMaterialNamesFromDAE(string assetPath)
    {
        var names = new HashSet<string>();
        try
        {
            string text = File.ReadAllText(assetPath);
            foreach (Match m in Regex.Matches(text, @"<material\s[^>]*name=""([^""]+)"""))
                names.Add(m.Groups[1].Value);
        }
        catch { /* unreadable file — skip */ }
        return names;
    }

    private static Material FindOrCreateURPMaterial(string materialName)
    {
        // 1. Search in the dedicated materials folder first
        string[] guids = AssetDatabase.FindAssets($"t:Material {materialName}", new[] { MaterialsFolder });
        foreach (string g in guids)
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            var candidate = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (candidate != null && candidate.name == materialName)
                return candidate;
        }

        // 2. Search project-wide
        guids = AssetDatabase.FindAssets($"t:Material {materialName}");
        foreach (string g in guids)
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            var candidate = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (candidate != null && candidate.name == materialName)
                return candidate;
        }

        // 3. Create a new URP Lit material with a neutral color
        return CreateURPLitMaterial(materialName);
    }

    private static Material CreateURPLitMaterial(string materialName)
    {
        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
        if (urpLit == null)
        {
            Debug.LogWarning($"[FixDAEMaterials] URP Lit shader not found. Cannot create material '{materialName}'.");
            return null;
        }

        if (!AssetDatabase.IsValidFolder(MaterialsFolder))
            AssetDatabase.CreateFolder(Path.GetDirectoryName(MaterialsFolder), Path.GetFileName(MaterialsFolder));

        var mat = new Material(urpLit) { name = materialName };
        mat.SetColor("_BaseColor", GuessColorFromName(materialName));

        string savePath = $"{MaterialsFolder}/{materialName}.mat";
        AssetDatabase.CreateAsset(mat, savePath);
        Debug.Log($"[FixDAEMaterials] Created new material: {savePath}");
        return mat;
    }

    private static Color GuessColorFromName(string name)
    {
        string upper = name.ToUpperInvariant();
        if (upper.Contains("BLACK"))   return new Color(0.02f, 0.02f, 0.02f);
        if (upper.Contains("WHITE"))   return Color.white;
        if (upper.Contains("RED"))     return new Color(0.80f, 0.10f, 0.10f);
        if (upper.Contains("ORANGE"))  return new Color(1.00f, 0.50f, 0.05f);
        if (upper.Contains("YELLOW"))  return new Color(1.00f, 0.85f, 0.00f);
        if (upper.Contains("LIME"))    return new Color(0.40f, 0.90f, 0.10f);
        if (upper.Contains("GREEN"))   return new Color(0.00f, 0.50f, 0.10f);
        if (upper.Contains("BLUE"))    return new Color(0.05f, 0.25f, 0.75f);
        if (upper.Contains("SILVER") || upper.Contains("FLAT_SILVER"))
                                       return new Color(0.60f, 0.60f, 0.62f);
        if (upper.Contains("LIGHT_BLUISH_GRAY")) return new Color(0.60f, 0.62f, 0.64f);
        if (upper.Contains("LIGHT_GRAY") || upper.Contains("LIGHT GRAY"))
                                       return new Color(0.58f, 0.59f, 0.58f);
        if (upper.Contains("DARK_GRAY") || upper.Contains("DARK GRAY"))
                                       return new Color(0.22f, 0.22f, 0.22f);
        if (upper.Contains("BROWN"))   return new Color(0.35f, 0.18f, 0.05f);
        if (upper.Contains("TAN"))     return new Color(0.80f, 0.70f, 0.50f);
        if (upper.Contains("TRANS"))   return new Color(0.50f, 0.50f, 0.50f, 0.50f);
        return new Color(0.5f, 0.5f, 0.5f); // neutral gray fallback
    }
}
