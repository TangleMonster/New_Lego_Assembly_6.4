using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Lego.Core.Config;
using Lego.Core.Domain;
using Lego.Composition;   // ModelCatalog

namespace Lego.EditorTools
{
    /// <summary>
    /// Editor-only importer that bakes a model's viewpoint table (viewpoint_*.txt — header
    /// <c>node&lt;TAB&gt;viewpoint_direction</c>, tokens RightFront/RightRear/LeftFront/LeftRear + optional
    /// <c>+Flip</c>) into its editable <see cref="ViewpointConfig"/> asset — the fly-in-CSV pattern applied
    /// to viewpoints. Unlike the fly-in importer this bake PRESERVES hand edits: an entry whose
    /// <see cref="ViewpointEntry.manualOverride"/> is ticked is kept EXACTLY as edited (direction, flip,
    /// pitch/yaw offsets) even when the txt row changes or disappears; unticked entries are refreshed from
    /// the txt (offsets reset to the txt's implicit 0). Lives in Editor/ → Assembly-CSharp-Editor.
    /// </summary>
    public sealed class ViewpointImportWindow : EditorWindow
    {
        // (Auto-sync on txt save is handled by ViewpointTxtAutoImporter; this window is the manual fallback.)
        ViewpointConfig _config;
        string _txtPath;

        [MenuItem("Tools/Lego/Import Viewpoint Table")]
        static void Open() => GetWindow<ViewpointImportWindow>("Import Viewpoints");

        void OnEnable()
        {
            if (string.IsNullOrEmpty(_txtPath))
                _txtPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "Settings", "Config", "viewpoint_77243.txt"));
        }

        void OnGUI()
        {
            _config = (ViewpointConfig)EditorGUILayout.ObjectField("Viewpoint Config", _config, typeof(ViewpointConfig), false);

            EditorGUILayout.LabelField("Viewpoint table path (.txt)");
            using (new EditorGUILayout.HorizontalScope())
            {
                _txtPath = EditorGUILayout.TextField(_txtPath);
                if (GUILayout.Button("…", GUILayout.Width(28)))
                {
                    string p = EditorUtility.OpenFilePanel("viewpoint table", Path.GetDirectoryName(_txtPath) ?? "", "txt");
                    if (!string.IsNullOrEmpty(p)) _txtPath = p;
                }
            }

            EditorGUILayout.HelpBox("Refreshes the config's entries from the table. Entries with MANUAL " +
                "OVERRIDE ticked are preserved verbatim (direction, flip, pitch/yaw offsets) — everything " +
                "else is rewritten from the txt.", MessageType.Info);

            using (new EditorGUI.DisabledScope(_config == null))
                if (GUILayout.Button("Import (refresh non-overridden)")) Debug.Log(RunImport(_config, _txtPath));
        }

        /// <summary>Bakes <paramref name="txtPath"/> into <paramref name="config"/>, preserving entries
        /// flagged <see cref="ViewpointEntry.manualOverride"/>. Entry ORDER follows the txt (overridden
        /// entries stay at their txt row; overridden entries whose node left the txt are appended at the
        /// end). Returns a human-readable log. Public + static so it can be driven headlessly.</summary>
        public static string RunImport(ViewpointConfig config, string txtPath)
        {
            if (config == null) return "[ViewpointImport] No config.";
            if (!File.Exists(txtPath)) return $"[ViewpointImport] Table not found: {txtPath}";

            // Existing MANUAL entries, keyed by node — kept verbatim. NON-manual entries feed the THREE-WAY
            // MERGE: pitch/yaw offsets are never in the txt so they always carry over, and a quarter/flip
            // differing from the entry's LAST BAKED values is a hand edit and survives too — no re-bake ever
            // silently drops an Inspector tweak.
            var overrides = new Dictionary<string, ViewpointEntry>();
            var oldEntries = new Dictionary<string, ViewpointEntry>();
            foreach (ViewpointEntry e in config.entries)
            {
                if (e == null || string.IsNullOrEmpty(e.node)) continue;
                if (e.manualOverride) overrides[e.node] = e;
                else oldEntries[e.node] = e;
            }

            Undo.RecordObject(config, "Import Viewpoint Table");

            var sb = new StringBuilder();
            var fresh = new List<ViewpointEntry>();
            var seen = new HashSet<string>();
            int parsed = 0, kept = 0, skippedRows = 0;

            string text;
            using (var fs = new FileStream(txtPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var rd = new StreamReader(fs))
                text = rd.ReadToEnd();

            foreach (string raw in text.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string line = raw.Trim();
                int tab = line.IndexOf('\t');
                if (tab <= 0 && line.IndexOf(',') > 0) tab = line.IndexOf(',');   // tolerate comma-separated
                if (tab <= 0) { skippedRows++; continue; }
                string node = line.Substring(0, tab).Trim();
                string token = line.Substring(tab + 1).Trim();
                if (node.Length == 0 || node.Equals("node", System.StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(node)) { sb.AppendLine($"  WARN duplicate node '{node}' — first row wins"); continue; }

                if (overrides.TryGetValue(node, out ViewpointEntry ov))
                {
                    fresh.Add(ov); kept++;   // hand-edited — preserved verbatim at its txt position
                    continue;
                }
                if (!RevealOrientation.TryParseToken(token, out RevealOrientation.Choice c))
                {
                    sb.AppendLine($"  WARN node '{node}': unparsable token '{token}' — row dropped");
                    skippedRows++;
                    continue;
                }
                bool hadOld = oldEntries.TryGetValue(node, out ViewpointEntry prev);
                bool hand = hadOld && (prev.quarter != prev.bakedQuarter || prev.flip != prev.bakedFlip);
                fresh.Add(new ViewpointEntry
                {
                    node = node,
                    quarter = hand ? prev.quarter : c.quarter,
                    flip = hand ? prev.flip : c.flipBottomUp,
                    bakedQuarter = c.quarter,
                    bakedFlip = c.flipBottomUp,
                    pitchOffsetDeg = hadOld ? prev.pitchOffsetDeg : 0f,
                    yawOffsetDeg = hadOld ? prev.yawOffsetDeg : 0f,
                });
                parsed++;
            }

            // Manual overrides whose node is no longer in the txt: keep them anyway (explicit user intent).
            int orphans = 0;
            foreach (KeyValuePair<string, ViewpointEntry> kv in overrides)
                if (!seen.Contains(kv.Key)) { fresh.Add(kv.Value); orphans++; }

            config.entries = fresh;
            config.RebuildMap();
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();

            sb.Insert(0, $"[ViewpointImport] {Path.GetFileName(txtPath)} → '{config.name}': {parsed} baked, " +
                         $"{kept} manual overrides preserved{(orphans > 0 ? $" (+{orphans} not in txt, kept)" : "")}, " +
                         $"{skippedRows} rows skipped.\n");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Auto-bakes a model's <see cref="ViewpointConfig"/> from the viewpoint txt assigned to its
    /// <see cref="ModelCatalog"/> entry (<c>viewpointCsv</c>) whenever that txt is saved/re-imported — so
    /// bulk edits go in the txt and per-step hand tweaks (Manual Override) live safely in the asset. The
    /// bake targets the entry's <c>profile.viewpointConfig</c>; a profile without one is skipped with a
    /// warning (create via Assets → Create → Lego → Viewpoint Config, or run the menu item below which
    /// auto-creates it next to the txt). Mirrors <see cref="FlyInCsvAutoImporter"/>.
    /// </summary>
    public sealed class ViewpointTxtAutoImporter : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported == null || imported.Length == 0) return;
            ModelCatalog catalog = Object.FindAnyObjectByType<ModelCatalog>();
            if (catalog == null) return;

            var importedSet = new HashSet<string>();
            foreach (string p in imported) importedSet.Add(p.Replace('\\', '/'));

            for (int i = 0; i < catalog.Count; i++)
            {
                ModelCatalog.Entry e = catalog.Get(i);
                if (e == null || e.viewpointCsv == null) continue;
                string txtPath = AssetDatabase.GetAssetPath(e.viewpointCsv);
                if (!string.IsNullOrEmpty(txtPath) && importedSet.Contains(txtPath))
                {
                    int idx = i;   // capture for the deferred call
                    EditorApplication.delayCall += () => BakeEntry(catalog, idx, autoCreate: false);
                }
            }
        }

        /// <summary>Re-bake EVERY catalog entry that has a viewpoint txt assigned; auto-creates + assigns a
        /// missing profile.viewpointConfig asset (next to the txt) on first run.</summary>
        [MenuItem("Tools/Lego/Reimport Viewpoints")]
        public static void ReimportAll()
        {
            ModelCatalog catalog = Object.FindAnyObjectByType<ModelCatalog>();
            if (catalog == null) { Debug.LogWarning("[ViewpointAutoImport] No ModelCatalog in the open scene."); return; }
            int baked = 0;
            for (int i = 0; i < catalog.Count; i++)
                if (catalog.Get(i)?.viewpointCsv != null) { BakeEntry(catalog, i, autoCreate: true); baked++; }
            if (baked == 0)
                Debug.LogWarning("[ViewpointAutoImport] No catalog entry has a viewpoint table assigned.");
        }

        static void BakeEntry(ModelCatalog catalog, int index, bool autoCreate)
        {
            if (catalog == null) return;
            ModelCatalog.Entry e = catalog.Get(index);
            if (e == null || e.viewpointCsv == null) return;
            if (e.profile == null)
            { Debug.LogWarning($"[ViewpointAutoImport] Catalog entry {index}: no profile — bake skipped."); return; }

            string txtPath = AssetDatabase.GetAssetPath(e.viewpointCsv);
            if (e.profile.viewpointConfig == null)
            {
                if (!autoCreate)
                {
                    Debug.LogWarning($"[ViewpointAutoImport] '{e.profile.name}' has no viewpointConfig asset — " +
                                     "run Tools/Lego/Reimport Viewpoints once to create it.");
                    return;
                }
                var cfg = ScriptableObject.CreateInstance<ViewpointConfig>();
                string assetPath = Path.Combine(Path.GetDirectoryName(txtPath) ?? "Assets",
                                                $"ViewpointConfig_{e.viewpointCsv.name}.asset").Replace('\\', '/');
                AssetDatabase.CreateAsset(cfg, AssetDatabase.GenerateUniqueAssetPath(assetPath));
                e.profile.viewpointConfig = cfg;
                EditorUtility.SetDirty(e.profile);
                Debug.Log($"[ViewpointAutoImport] Created '{assetPath}' and assigned it to '{e.profile.name}'.");
            }

            Debug.Log(ViewpointImportWindow.RunImport(e.profile.viewpointConfig, Path.GetFullPath(txtPath)));
        }
    }
}
