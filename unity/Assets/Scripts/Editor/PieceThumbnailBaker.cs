#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEditor;
using Lego.Composition;
using Lego.Presentation;

/// <summary>
/// Editor tool — pre-render every model's piece thumbnails to PNGs under
/// Assets/Resources/PieceThumbnails/&lt;model&gt;/&lt;piece&gt;.png, so the runtime piece-list panels LOAD images
/// (Resources.Load) at startup instead of rendering all ~244 pieces through a camera every session — the
/// per-session hitch diagnosed on device. Thumbnails are static per model, so this is a one-time bake
/// (re-run only when a model's parts change). It uses the SAME framing / lighting / readback as the runtime
/// live fallback (<see cref="PieceThumbnailCapture"/>), so a piece missing a baked image renders live to match.
///
/// Usage: open the scene that holds the <see cref="ModelCatalog"/> (all model roots present — active or not),
/// then run Tools ▸ Lego ▸ Bake Piece Thumbnails. Keys match the runtime cache exactly: folder = steps-root
/// name, file = piece GameObject name (== PieceInfo.id), so <see cref="PieceThumbnailRenderer"/> finds them.
/// </summary>
public static class PieceThumbnailBaker
{
    // Mirror PieceThumbnailRenderer's serialized defaults so baked and live thumbnails are identical.
    const int   Resolution     = 256;
    const float Fov            = 35f;
    const float LightIntensity = 0.7f;
    const float StageY         = -9999f;

    [MenuItem("Tools/Lego/Bake Piece Thumbnails")]
    public static void Bake()
    {
        var catalog = Object.FindAnyObjectByType<ModelCatalog>(FindObjectsInactive.Include);
        if (catalog == null || catalog.Count == 0)
        {
            EditorUtility.DisplayDialog("Bake Piece Thumbnails",
                "No ModelCatalog (with entries) found in the open scene. Open the main scene first.", "OK");
            return;
        }

        GameObject rig = BuildRig(out Camera cam, out RenderTexture rt, out Light light);
        var written = new List<string>();
        int models = 0;
        bool cancelled = false;

        try
        {
            for (int m = 0; m < catalog.Count && !cancelled; m++)
            {
                ModelCatalog.Entry e = catalog.Get(m);
                if (e == null || e.stepsRoot == null) continue;
                models++;
                string modelKey = e.stepsRoot.name;

                List<GameObject> pieces = UniqueLeaves(e.stepsRoot.transform);
                string dirRel = $"Assets/Resources/{PieceThumbnailCapture.ResourceRoot}/{PieceThumbnailCapture.Sanitize(modelKey)}";
                Directory.CreateDirectory(Path.Combine(Directory.GetCurrentDirectory(), dirRel));

                for (int i = 0; i < pieces.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar(
                            $"Baking thumbnails · {modelKey}",
                            $"{pieces[i].name}   ({i + 1}/{pieces.Count})",
                            (i + 1) / (float)Mathf.Max(1, pieces.Count)))
                    { cancelled = true; break; }

                    Texture2D tex = PieceThumbnailCapture.Render(pieces[i], cam, rt, light,
                        Resolution, Fov, LightIntensity, new Vector3(0f, StageY, 0f));
                    if (tex == null) continue;

                    byte[] png = tex.EncodeToPNG();
                    Object.DestroyImmediate(tex);
                    if (png == null || png.Length == 0) continue;

                    string rel = $"{dirRel}/{PieceThumbnailCapture.Sanitize(pieces[i].name)}.png";
                    File.WriteAllBytes(Path.Combine(Directory.GetCurrentDirectory(), rel), png);
                    written.Add(rel);
                }
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
            if (rig != null) Object.DestroyImmediate(rig);
            AssetDatabase.Refresh();
            ApplyImportSettings(written);
        }

        Debug.Log($"[PieceThumbnailBaker] Baked {written.Count} thumbnails across {models} model(s) → " +
                  $"Assets/Resources/{PieceThumbnailCapture.ResourceRoot}/{(cancelled ? "  (CANCELLED — partial)" : "")}");
        EditorUtility.DisplayDialog("Bake Piece Thumbnails",
            (cancelled ? "Cancelled (partial bake).\n\n" : "") +
            $"Baked {written.Count} thumbnails across {models} model(s).\n\n" +
            "Runtime now loads these instead of rendering per session.", "OK");
    }

    static GameObject BuildRig(out Camera cam, out RenderTexture rt, out Light light)
    {
        var rig = new GameObject("_ThumbBakeRig") { hideFlags = HideFlags.HideAndDontSave };
        cam = rig.AddComponent<Camera>();
        cam.clearFlags      = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.white;
        cam.fieldOfView     = Fov;
        cam.nearClipPlane   = 0.001f;
        cam.farClipPlane    = 1000f;
        cam.enabled         = false;

        rt = new RenderTexture(Resolution, Resolution, 24, RenderTextureFormat.ARGB32);
        cam.targetTexture = rt;

        var lightGO = new GameObject("_ThumbBakeLight") { hideFlags = HideFlags.HideAndDontSave };
        lightGO.transform.SetParent(cam.transform, false);
        lightGO.transform.localRotation = Quaternion.Euler(20f, -12f, 0f);
        light = lightGO.AddComponent<Light>();
        light.type      = LightType.Directional;
        light.intensity = LightIntensity;
        light.color     = Color.white;
        light.enabled   = false;
        return rig;
    }

    /// <summary>Unique leaves by name, in the SAME DFS pre-order as PieceListPanel.ExtractPieces — so the file
    /// name (piece GameObject name) is exactly the runtime PieceInfo.id / cache key.</summary>
    static List<GameObject> UniqueLeaves(Transform stepsRoot)
    {
        var seen   = new HashSet<string>();
        var pieces = new List<GameObject>();
        var leaves = new List<GameObject>();
        for (int s = 0; s < stepsRoot.childCount; s++)
        {
            leaves.Clear();
            StepHierarchy.CollectLeaves(stepsRoot.GetChild(s), leaves);
            foreach (var go in leaves)
                if (go != null && seen.Add(go.name)) pieces.Add(go);
        }
        return pieces;
    }

    static void ApplyImportSettings(List<string> assetPaths)
    {
        foreach (string rel in assetPaths)
        {
            if (AssetImporter.GetAtPath(rel) is not TextureImporter ti) continue;
            ti.textureType        = TextureImporterType.Default;
            ti.alphaIsTransparency = false;   // opaque white background — no alpha to premultiply
            ti.mipmapEnabled      = false;    // UI thumbnails are shown ~1:1, mips waste memory
            ti.wrapMode           = TextureWrapMode.Clamp;
            ti.maxTextureSize     = Resolution;
            ti.SaveAndReimport();
        }
    }
}
#endif
