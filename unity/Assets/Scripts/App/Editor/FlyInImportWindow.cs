using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Lego.Core.Config;
using Lego.Presentation;   // StepHierarchy
using Lego.Composition;    // ModelCatalog

namespace Lego.EditorTools
{
    /// <summary>
    /// Editor-only importer that fills a <see cref="FlyInConfig"/> from the authored fly-in CSV
    /// (columns: model,step,substep,piece_index_in_step,piece_name,pieces_in_step,fly_direction,sub-direction,
    /// subsub-direction). It writes BOTH lists the runtime fly-in needs:
    ///   • per-piece <c>fly_direction</c> → <see cref="FlyInConfig.overrides"/> (keyed by piece name),
    ///   • per-(sub)submodel entry direction → <see cref="FlyInConfig.submodels"/> (keyed by group node name).
    ///
    /// SUBMODEL boundaries are derived from the live SCENE hierarchy (the model's steps-root) via the shared
    /// <see cref="StepHierarchy"/> rule — NOT from the CSV's substep column, whose numbering can drift from the
    /// imported model (e.g. an updated CSV may call a sub-submodel <c>step_69_07</c> while the scene node is
    /// <c>step_69_06</c>). Each scene boundary's entry direction is read from the CSV by PIECE NAME: the
    /// sub-/subsub-direction on one of the boundary's OWN leaves (piece names are stable across CSV revisions).
    /// Lives in Editor/ → Assembly-CSharp-Editor.
    /// </summary>
    public sealed class FlyInImportWindow : EditorWindow
    {
        // (Auto-sync on CSV save is handled by FlyInCsvAutoImporter; this window is the manual fallback.)
        FlyInConfig _config;
        GameObject _stepsRoot;
        string _csvPath;
        LegoModelProfile _profile;

        [MenuItem("Tools/Lego/Import Fly-In CSV")]
        static void Open() => GetWindow<FlyInImportWindow>("Import Fly-In CSV");

        void OnEnable()
        {
            if (string.IsNullOrEmpty(_csvPath))
                _csvPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "Settings", "Config", "steps_fly_in_77243.csv"));
            if (_stepsRoot == null) _stepsRoot = AutoFindStepsRoot();
        }

        void OnGUI()
        {
            _config = (FlyInConfig)EditorGUILayout.ObjectField("Fly-In Config", _config, typeof(FlyInConfig), false);
            _stepsRoot = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Model Steps-Root", "The model whose direct children are step_NN groups (e.g. Lego_77243_car). " +
                               "Submodel boundaries + names are read from THIS hierarchy."), _stepsRoot, typeof(GameObject), true);

            EditorGUILayout.LabelField("CSV path");
            using (new EditorGUILayout.HorizontalScope())
            {
                _csvPath = EditorGUILayout.TextField(_csvPath);
                if (GUILayout.Button("…", GUILayout.Width(28)))
                {
                    string p = EditorUtility.OpenFilePanel("fly-in CSV", Path.GetDirectoryName(_csvPath) ?? "", "csv");
                    if (!string.IsNullOrEmpty(p)) _csvPath = p;
                }
            }

            _profile = (LegoModelProfile)EditorGUILayout.ObjectField(
                new GUIContent("Model Profile (physical-frame axes)",
                               "Optional. When assigned AND its flyInCsvPhysicalFrame is on, the CSV is treated as " +
                               "PHYSICAL-frame and each direction is converted to Unity via the profile's body axes " +
                               "(modelFront/Right/Up) — so left↔right and front↔back swap as the model needs. Leave " +
                               "empty to import the CSV verbatim (Unity frame). The auto-importer uses each catalog " +
                               "entry's profile automatically."),
                _profile, typeof(LegoModelProfile), false);

            EditorGUILayout.HelpBox("Refreshes the config's per-piece overrides and submodel entries from the CSV. " +
                "Entries with MANUAL OVERRIDE ticked are preserved verbatim (direction, custom vector, distance) — " +
                "everything else is rewritten. Per-piece fly_direction → overrides (by piece name). Submodel " +
                "boundaries come from the Model Steps-Root hierarchy; each boundary's direction = the " +
                "sub/subsub-direction on one of its own pieces. Review the log for any boundary with no direction.",
                MessageType.Info);

            using (new EditorGUI.DisabledScope(_config == null || _stepsRoot == null))
                if (GUILayout.Button("Import (overwrite)")) Debug.Log(RunImport(_config, _csvPath, _stepsRoot, _profile));
        }

        struct Row { public string pieceName, fly, sub, subsub, kind, node; }

        /// <summary>Imports <paramref name="csvPath"/> into <paramref name="config"/> (overwrite), deriving
        /// submodel boundaries from <paramref name="stepsRoot"/>'s scene hierarchy. Returns a human-readable
        /// log. Public + static so it can be driven headlessly (editor automation / tests).
        /// <paramref name="axesProfile"/> (optional): when assigned AND its <c>flyInCsvPhysicalFrame</c> is on,
        /// the CSV is treated as PHYSICAL-frame and every baked direction is converted to Unity through the
        /// model's body axes (<c>modelFront/Right/Up</c>) — so left↔right and front↔back swap exactly as the
        /// model needs (identity for a model whose axes are the positive Unity axes, e.g. the easy car). Null /
        /// opt-out = the CSV is imported verbatim (Unity frame, legacy behavior).</summary>
        public static string RunImport(FlyInConfig config, string csvPath, GameObject stepsRoot, LegoModelProfile axesProfile = null)
        {
            if (config == null) return "[FlyInImport] No config.";
            if (stepsRoot == null) return "[FlyInImport] No model steps-root (needed to derive submodel boundaries).";
            if (!File.Exists(csvPath)) return $"[FlyInImport] CSV not found: {csvPath}";

            List<Row> rows = ParseRows(csvPath, out int skipped);
            if (rows.Count == 0) return "[FlyInImport] No data rows parsed.";

            // Physical-frame → Unity-frame direction conversion (opt-in per model via the profile).
            bool physicalFrame = axesProfile != null && axesProfile.flyInCsvPhysicalFrame;
            Vector3 axF = axesProfile != null ? axesProfile.modelFrontLocal : Vector3.forward;
            Vector3 axR = axesProfile != null ? axesProfile.modelRightLocal : Vector3.right;
            Vector3 axU = axesProfile != null ? axesProfile.modelUpLocal    : Vector3.up;
            if (physicalFrame && (axF.sqrMagnitude < 1e-6f || axR.sqrMagnitude < 1e-6f || axU.sqrMagnitude < 1e-6f))
            {
                Debug.LogWarning($"[FlyInImport] flyInCsvPhysicalFrame is on but '{axesProfile.name}' has a zero body " +
                                 "axis (modelFront/Right/Up) — importing verbatim (no conversion).");
                physicalFrame = false;
            }

            // Existing MANUAL entries, keyed by name — kept verbatim at their CSV/scene position; manual
            // entries whose key left the CSV/hierarchy are appended at the end. NON-manual entries feed the
            // THREE-WAY MERGE below: fields the CSV doesn't author (distance, customDirection, toggles,
            // pitch-like tweaks) always carry over, and a direction differing from the entry's LAST BAKED
            // value is a hand edit and survives too — no re-bake ever silently drops an Inspector change.
            var manualPieces = new Dictionary<string, FlyInPieceOverride>();
            var oldPieces = new Dictionary<string, FlyInPieceOverride>();
            if (config.overrides != null)
                foreach (FlyInPieceOverride ov in config.overrides)
                {
                    if (ov == null || string.IsNullOrEmpty(ov.pieceName)) continue;
                    if (ov.manualOverride) manualPieces[ov.pieceName] = ov;
                    else oldPieces[ov.pieceName] = ov;
                }
            var manualGroups = new Dictionary<string, FlyInSubmodelEntry>();
            var oldGroups = new Dictionary<string, FlyInSubmodelEntry>();
            if (config.submodels != null)
                foreach (FlyInSubmodelEntry s in config.submodels)
                {
                    if (s == null || string.IsNullOrEmpty(s.groupName)) continue;
                    if (s.manualOverride) manualGroups[s.groupName] = s;
                    else oldGroups[s.groupName] = s;
                }

            Undo.RecordObject(config, "Import Fly-In CSV");

            var sb = new StringBuilder();
            sb.AppendLine($"[FlyInImport] {Path.GetFileName(csvPath)} — {rows.Count} rows ({skipped} skipped)" +
                          (physicalFrame ? $", PHYSICAL frame → Unity via axes F{axF} R{axR} U{axU}" : "") + ":");

            // ── per-piece fly-in overrides (keyed by piece name) ──
            var pieceOverrides = new List<FlyInPieceOverride>(rows.Count);
            var seenPieces = new HashSet<string>();
            int dupPieces = 0, keptPieces = 0;
            foreach (Row r in rows)
            {
                if (string.IsNullOrEmpty(r.pieceName)) continue;
                if (!seenPieces.Add(r.pieceName)) { dupPieces++; continue; }   // first occurrence wins
                if (manualPieces.TryGetValue(r.pieceName, out FlyInPieceOverride manual))
                { pieceOverrides.Add(manual); keptPieces++; continue; }        // flagged — preserved verbatim
                if (!TryParseDir(r.fly, out FlyInDirection dir))
                    sb.AppendLine($"  WARN piece '{r.pieceName}': unparsable fly_direction '{r.fly}' → Top");
                FlyInDirection bakedPieceDir = ToUnityFrame(dir, physicalFrame, axF, axR, axU);
                oldPieces.TryGetValue(r.pieceName, out FlyInPieceOverride prevP);
                bool handP = prevP != null && prevP.direction != prevP.bakedDirection;   // edited since last bake
                if (handP) keptPieces++;
                pieceOverrides.Add(new FlyInPieceOverride
                {
                    pieceName = r.pieceName,
                    direction = handP ? prevP.direction : bakedPieceDir,
                    bakedDirection = bakedPieceDir,
                    customDirection = prevP != null ? prevP.customDirection : Vector3.up,
                    distance = prevP != null ? prevP.distance : 0f,
                });
            }
            int orphanPieces = 0;
            foreach (KeyValuePair<string, FlyInPieceOverride> kv in manualPieces)
                if (!seenPieces.Contains(kv.Key)) { pieceOverrides.Add(kv.Value); orphanPieces++; }

            // ── submodel boundaries from the SCENE; direction from the table ──
            // NEW format: the slide rows (kind=="slide") carry the submodel node + its slide direction directly,
            // so a boundary's direction is nodeDir[boundary.name]. OLD format (no node/kind column): fall back to
            // the per-piece sub/subsub direction authored on one of the boundary's own leaves.
            var nodeDir = new Dictionary<string, string>();
            foreach (Row r in rows)
                if (string.Equals(r.kind, "slide", System.StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(r.node) && !string.IsNullOrEmpty(r.fly))
                    nodeDir[r.node] = r.fly;
            bool byNode = nodeDir.Count > 0;

            var csvDir = new Dictionary<string, string>();   // legacy per-piece sub/subsub fallback
            if (!byNode)
                foreach (Row r in rows)
                {
                    if (string.IsNullOrEmpty(r.pieceName)) continue;
                    string v = !string.IsNullOrEmpty(r.sub) ? r.sub : r.subsub;
                    if (!string.IsNullOrEmpty(v)) csvDir[r.pieceName] = v;
                }

            // NEW-format fallback: a boundary whose slide row is MISSING (or has an empty direction — e.g. the
            // node only gained a boundary because of a loose direct part) borrows the reveal fly_direction of
            // one of its OWN leaves, instead of silently defaulting to Top.
            var pieceFly = new Dictionary<string, string>();
            foreach (Row r in rows)
                if (!string.IsNullOrEmpty(r.pieceName) && !string.IsNullOrEmpty(r.fly) && !pieceFly.ContainsKey(r.pieceName))
                    pieceFly[r.pieceName] = r.fly;

            var boundaries = new List<(string name, int depth, List<GameObject> own)>();
            foreach (Transform step in stepsRoot.transform)
                CollectBoundaries(step, 1, boundaries);

            var submodels = new List<FlyInSubmodelEntry>();
            var seenGroups = new HashSet<string>();
            int keptGroups = 0;
            foreach ((string name, int depth, List<GameObject> own) b in boundaries)
            {
                seenGroups.Add(b.name);
                if (manualGroups.TryGetValue(b.name, out FlyInSubmodelEntry manual))
                {
                    submodels.Add(manual); keptGroups++;   // hand-edited — preserved verbatim
                    sb.AppendLine($"  submodel {b.name} (d{b.depth}) → {manual.direction} (MANUAL, kept)");
                    continue;
                }

                string raw = null, from = null;
                if (byNode)
                {
                    if (nodeDir.TryGetValue(b.name, out string v)) { raw = v; from = "slide row"; }
                    if (string.IsNullOrEmpty(raw))
                        foreach (GameObject g in b.own)
                            if (g != null && pieceFly.TryGetValue(g.name, out string pv)) { raw = pv; from = $"own leaf '{g.name}'"; break; }
                }
                else
                {
                    foreach (GameObject g in b.own)
                        if (g != null && csvDir.TryGetValue(g.name, out string v)) { raw = v; from = $"'{g.name}'"; break; }
                }

                bool ok = TryParseDir(raw, out FlyInDirection dir);
                FlyInDirection baked = ToUnityFrame(dir, physicalFrame, axF, axR, axU);
                bool hadOld = oldGroups.TryGetValue(b.name, out FlyInSubmodelEntry prevS);
                bool handS = hadOld && prevS.direction != prevS.bakedDirection;   // edited since last bake
                submodels.Add(new FlyInSubmodelEntry
                {
                    groupName = b.name,
                    direction = handS ? prevS.direction : baked,
                    bakedDirection = baked,
                    customDirection = hadOld ? prevS.customDirection : Vector3.up,
                    distance = hadOld ? prevS.distance : 0f,
                    autoSlide = hadOld ? prevS.autoSlide : AutoSlideMode.Global,
                    siblingSlide = hadOld ? prevS.siblingSlide : SiblingSlideMode.Global,
                    lockstepSiblings = hadOld && prevS.lockstepSiblings,
                    buildFlipped = hadOld && prevS.buildFlipped,
                    flipAxis = hadOld ? prevS.flipAxis : FlyInDirection.Front,
                });
                sb.AppendLine(ok
                    ? $"  submodel {b.name} (d{b.depth}, from {from}) → {baked}" +
                      (physicalFrame && baked != dir ? $" (from physical {dir})" : "")
                    : $"  submodel {b.name} (d{b.depth}) → NO DIRECTION ({(byNode ? "no slide row for this node" : "no sub/subsub on any own piece")}) → default Top — REVIEW");
            }
            int orphanGroups = 0;
            foreach (KeyValuePair<string, FlyInSubmodelEntry> kv in manualGroups)
                if (!seenGroups.Contains(kv.Key)) { submodels.Add(kv.Value); orphanGroups++; }

            config.overrides = pieceOverrides;
            config.submodels = submodels;
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
            config.RebuildMap();

            sb.AppendLine($"[FlyInImport] Done — {pieceOverrides.Count} piece overrides ({dupPieces} dup names dropped, " +
                          $"{keptPieces} manual kept{(orphanPieces > 0 ? $", +{orphanPieces} not in CSV, kept" : "")}), " +
                          $"{submodels.Count} submodel entries from '{stepsRoot.name}' " +
                          $"({keptGroups} manual kept{(orphanGroups > 0 ? $", +{orphanGroups} not in hierarchy, kept" : "")}).");
            return sb.ToString();
        }

        // ─────────────── scene boundary derivation (via the shared StepHierarchy rule) ───────────────

        /// <summary>Records every submodel BOUNDARY under <paramref name="node"/> (a "step_" group with OWN
        /// leaves — parts from its leaf-only sub-step groups + any direct parts, NOT descending into deeper
        /// boundaries) with its submodel-nesting depth, then recurses into deeper boundaries. A node with group
        /// children but NO own leaves is a PASSIVE build-step container (e.g. a top-level step that just holds
        /// its submodel(s)); it doesn't stage/slide, so it is skipped (no phantom entry) and does NOT advance
        /// the depth — keeping every real submodel's depth uniform. A MIXED node (direct parts AND group
        /// children, e.g. 77243 step_69 = loose 20482 + submodel step_69_01) is a boundary like any other —
        /// author a slide row for it in the table (matches <see cref="StepView"/>.Walk).</summary>
        static void CollectBoundaries(Transform node, int depth, List<(string, int, List<GameObject>)> outB)
        {
            if (!StepHierarchy.HasGroupChild(node)) return;   // flat leaf-only step → not a fly-in unit

            var own = new List<GameObject>();
            foreach (Transform c in node)
            {
                if (!StepHierarchy.IsGroupNode(c)) { own.Add(c.gameObject); continue; }   // direct part
                if (!StepHierarchy.HasGroupChild(c)) StepHierarchy.CollectLeaves(c, own);  // leaf-only sub-step → own
                // else: deeper boundary → handled by the recursion below, not part of THIS boundary's own leaves
            }

            bool isBoundary = own.Count > 0;                  // own leaves ⇒ a real submodel; else passive container
            if (isBoundary) outB.Add((node.name, depth, own));
            int childDepth = isBoundary ? depth + 1 : depth;  // passive levels don't inflate submodel depth

            foreach (Transform c in node)
                if (StepHierarchy.IsGroupNode(c) && StepHierarchy.HasGroupChild(c))
                    CollectBoundaries(c, childDepth, outB);
        }

        static GameObject AutoFindStepsRoot() => FindStepsRootByName("Lego_77243_car");

        /// <summary>Find a scene GameObject by exact name (includes INACTIVE — the hard model root is inactive
        /// when easy is the default). Public so the auto-importer (FlyInCsvAutoImporter) reuses it.</summary>
        public static GameObject FindStepsRootByName(string name)
        {
            foreach (Transform t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.name == name && t.hideFlags == HideFlags.None && t.gameObject.scene.IsValid())
                    return t.gameObject;
            return null;
        }

        // ─────────────── CSV parsing ───────────────

        /// <summary>Parses the fly-in table by HEADER NAME (not column position), auto-detecting the delimiter
        /// (tab or comma). Required columns: <c>piece_name</c>, <c>fly_direction</c>. Optional:
        /// <c>sub-direction</c>, <c>subsub-direction</c>. Accepts BOTH the lean 4-column TSV/.txt and the old
        /// 9-column CSV (any extra structural columns are ignored). FileShare.ReadWrite tolerates the file
        /// being open in Excel/another editor.</summary>
        static List<Row> ParseRows(string path, out int skipped)
        {
            skipped = 0;
            var rows = new List<Row>();
            string text;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var rd = new StreamReader(fs))
                text = rd.ReadToEnd();
            string[] lines = text.Split('\n');
            if (lines.Length < 2) return rows;

            char delim = lines[0].Contains('\t') ? '\t' : ',';
            string[] header = lines[0].Split(delim);
            int iName = -1, iFly = -1, iSub = -1, iSubsub = -1, iKind = -1, iNode = -1;
            for (int c = 0; c < header.Length; c++)
                switch (header[c].Trim().ToLowerInvariant())
                {
                    case "piece_name":       iName = c;   break;
                    case "fly_direction":    iFly = c;    break;
                    case "sub-direction":
                    case "sub_direction":    iSub = c;    break;
                    case "subsub-direction":
                    case "subsub_direction": iSubsub = c; break;
                    case "kind":             iKind = c;   break;
                    case "node":             iNode = c;   break;
                }

            if (iName < 0 || iFly < 0)
            {
                Debug.LogError($"[FlyInImport] header must contain 'piece_name' and 'fly_direction' columns. Got: {lines[0].Trim()}");
                return rows;
            }

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] f = line.Split(delim);
                // A slide row has an empty piece_name but still carries a node + fly_direction, so require only
                // the fly column to be present (piece rows have both).
                if (f.Length <= iFly) { skipped++; continue; }
                rows.Add(new Row
                {
                    pieceName = iName   >= 0 && f.Length > iName   ? f[iName].Trim()   : "",
                    fly       = f[iFly].Trim(),
                    sub       = iSub    >= 0 && f.Length > iSub    ? f[iSub].Trim()    : "",
                    subsub    = iSubsub >= 0 && f.Length > iSubsub ? f[iSubsub].Trim() : "",
                    kind      = iKind   >= 0 && f.Length > iKind   ? f[iKind].Trim()   : "",
                    node      = iNode   >= 0 && f.Length > iNode   ? f[iNode].Trim()   : "",
                });
            }
            return rows;
        }

        /// <summary>Convert a PHYSICAL-frame fly-in direction to the model's Unity step-local direction using its
        /// body axes: physical Top/Bottom → ±<paramref name="up"/>, Right/Left → ±<paramref name="right"/>,
        /// Front/Back → ±<paramref name="front"/>; the result is the <see cref="FlyInDirection"/> whose raw Unity
        /// axis best matches. Identity when the axes are the positive Unity axes (e.g. the easy car); for the
        /// X-mirrored, −Z-nosed hard car it swaps Left↔Right and Front↔Back. <paramref name="on"/> = false (or a
        /// direction with no axis, i.e. Custom) is the identity. Uses the SAME axis map the reveal/viewpoint
        /// uses, so both features share one physical convention.</summary>
        static FlyInDirection ToUnityFrame(FlyInDirection d, bool on, Vector3 front, Vector3 right, Vector3 up)
        {
            if (!on) return d;
            Vector3 v;
            switch (d)
            {
                case FlyInDirection.Top:    v = up;     break;
                case FlyInDirection.Bottom: v = -up;    break;
                case FlyInDirection.Right:  v = right;  break;
                case FlyInDirection.Left:   v = -right; break;
                case FlyInDirection.Front:  v = front;  break;
                case FlyInDirection.Back:   v = -front; break;
                default: return d;   // Custom — the importer never emits it; leave untouched
            }
            return NearestAxisDirection(v);
        }

        static readonly FlyInDirection[] k_cardinals =
        {
            FlyInDirection.Top, FlyInDirection.Bottom, FlyInDirection.Left,
            FlyInDirection.Right, FlyInDirection.Front, FlyInDirection.Back,
        };

        /// <summary>The cardinal <see cref="FlyInDirection"/> whose raw Unity axis (<see cref="FlyInConfig.DirectionToVector"/>)
        /// is most aligned with <paramref name="v"/> — an exact match when v is axis-aligned (both cars' body axes are).</summary>
        static FlyInDirection NearestAxisDirection(Vector3 v)
        {
            FlyInDirection best = FlyInDirection.Top;
            float bestDot = float.NegativeInfinity;
            foreach (FlyInDirection d in k_cardinals)
            {
                float dot = Vector3.Dot(v, FlyInConfig.DirectionToVector(d, Vector3.up));
                if (dot > bestDot) { bestDot = dot; best = d; }
            }
            return best;
        }

        // ─────────────── direction parsing ───────────────

        static bool TryParseDir(string s, out FlyInDirection dir)
        {
            dir = FlyInDirection.Top;
            if (string.IsNullOrEmpty(s)) return false;
            switch (s.Trim().ToLowerInvariant())
            {
                case "top":    dir = FlyInDirection.Top;    return true;
                case "bottom": dir = FlyInDirection.Bottom; return true;
                case "left":   dir = FlyInDirection.Left;   return true;
                case "right":  dir = FlyInDirection.Right;  return true;
                case "front":  dir = FlyInDirection.Front;  return true;
                case "back":   dir = FlyInDirection.Back;   return true;
                case "no":
                case "none":   dir = FlyInDirection.None;   return true;   // no fly-in — appear at the end position
                default:       return false;
            }
        }
    }

    /// <summary>
    /// Custom inspector for <see cref="FlyInConfig"/>: adds a SEARCH box over the two big name-keyed lists
    /// (per-piece overrides, submodel entries). Empty search = the stock inspector, unchanged. With a query,
    /// the scalar fields stay editable and each list shows ONLY the entries whose piece/group name contains
    /// the query (case-insensitive), fully editable in place (undo works — it's the same serialized data).
    /// Lives in THIS file (not its own) so Unity reliably compiles it into Assembly-CSharp-Editor.
    /// </summary>
    [CustomEditor(typeof(FlyInConfig))]
    public sealed class FlyInConfigEditor : UnityEditor.Editor
    {
        string _search = "";

        public override void OnInspectorGUI()
        {
            _search = EditorGUILayout.TextField(
                new GUIContent("Search", "Filter Overrides + Submodels by piece/group name (case-insensitive). " +
                               "Clear to get the normal full inspector."), _search);

            if (string.IsNullOrWhiteSpace(_search)) { DrawDefaultInspector(); return; }

            serializedObject.Update();
            string q = _search.Trim();

            SerializedProperty prop = serializedObject.GetIterator();
            bool enterChildren = true;
            while (prop.NextVisible(enterChildren))
            {
                enterChildren = false;
                switch (prop.name)
                {
                    case "m_Script":
                        using (new EditorGUI.DisabledScope(true)) EditorGUILayout.PropertyField(prop);
                        break;
                    case "overrides":       DrawFiltered(prop, "pieceName", q); break;
                    case "submodels":       DrawFiltered(prop, "groupName", q); break;
                    case "partialInserts":  DrawFiltered(prop, "pieceName", q); break;
                    default:           EditorGUILayout.PropertyField(prop, true); break;
                }
            }
            serializedObject.ApplyModifiedProperties();
        }

        static void DrawFiltered(SerializedProperty list, string keyField, string query)
        {
            var hits = new List<int>();
            for (int i = 0; i < list.arraySize; i++)
            {
                SerializedProperty key = list.GetArrayElementAtIndex(i).FindPropertyRelative(keyField);
                string name = key != null ? key.stringValue : "";
                if (!string.IsNullOrEmpty(name) && name.IndexOf(query, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    hits.Add(i);
            }

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField($"{list.displayName} — {hits.Count} / {list.arraySize} match", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            foreach (int i in hits)
            {
                SerializedProperty el = list.GetArrayElementAtIndex(i);
                string name = el.FindPropertyRelative(keyField).stringValue;
                EditorGUILayout.PropertyField(el, new GUIContent($"[{i}] {name}"), true);
            }
            if (hits.Count == 0) EditorGUILayout.HelpBox("no match", MessageType.None);
            EditorGUI.indentLevel--;
        }
    }

    /// <summary>
    /// Auto-bakes a model's <see cref="FlyInConfig"/> from the CSV assigned to its <see cref="ModelCatalog"/>
    /// entry (the entry's <c>flyInCsv</c> TextAsset) whenever that CSV is saved/re-imported. So the ONLY thing
    /// you edit is the structured CSV per model — the baked config (what ships in builds) stays in sync.
    /// Each entry's submodel boundary NAMES are resolved from that entry's own <c>stepsRoot</c> hierarchy, so
    /// the scene must be open. An entry with no CSV (e.g. a hand-authored model) is left alone. Lives in THIS
    /// file (not its own) so Unity reliably compiles it into Assembly-CSharp-Editor.
    /// </summary>
    public sealed class FlyInCsvAutoImporter : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported == null || imported.Length == 0) return;
            ModelCatalog catalog = Object.FindAnyObjectByType<ModelCatalog>();
            if (catalog == null) return;   // no catalog in the open scene — nothing to map the CSV to

            var importedSet = new HashSet<string>();
            foreach (string p in imported) importedSet.Add(p.Replace('\\', '/'));

            for (int i = 0; i < catalog.Count; i++)
            {
                ModelCatalog.Entry e = catalog.Get(i);
                if (e == null || e.flyInCsv == null) continue;
                string csvPath = AssetDatabase.GetAssetPath(e.flyInCsv);
                if (!string.IsNullOrEmpty(csvPath) && importedSet.Contains(csvPath))
                {
                    int idx = i;   // capture for the deferred call
                    EditorApplication.delayCall += () => BakeEntry(catalog, idx);
                }
            }
        }

        /// <summary>Re-bake EVERY catalog entry that has a CSV assigned (manual fallback / first-time bake).</summary>
        [MenuItem("Tools/Lego/Reimport Fly-In Directions")]
        public static void ReimportAll()
        {
            ModelCatalog catalog = Object.FindAnyObjectByType<ModelCatalog>();
            if (catalog == null) { Debug.LogWarning("[FlyInAutoImport] No ModelCatalog in the open scene."); return; }
            int baked = 0;
            for (int i = 0; i < catalog.Count; i++)
                if (catalog.Get(i)?.flyInCsv != null) { BakeEntry(catalog, i); baked++; }
            if (baked == 0)
                Debug.LogWarning("[FlyInAutoImport] No catalog entry has a Fly-In CSV assigned — drag a CSV into an entry's 'Fly In Csv' field.");
        }

        static void BakeEntry(ModelCatalog catalog, int index)
        {
            if (catalog == null) return;
            ModelCatalog.Entry e = catalog.Get(index);
            if (e == null || e.flyInCsv == null) return;
            if (e.profile == null || e.profile.flyInConfig == null)
            { Debug.LogWarning($"[FlyInAutoImport] Catalog entry {index}: no profile.flyInConfig to bake into."); return; }
            if (e.stepsRoot == null)
            { Debug.LogWarning($"[FlyInAutoImport] Catalog entry {index}: no stepsRoot (needed to resolve submodel names) — bake skipped."); return; }

            string full = Path.GetFullPath(AssetDatabase.GetAssetPath(e.flyInCsv));
            // The profile carries the opt-in (flyInCsvPhysicalFrame) AND the body axes used to convert a
            // physical-frame CSV to Unity directions (left↔right, front↔back as the model needs).
            Debug.Log(FlyInImportWindow.RunImport(e.profile.flyInConfig, full, e.stepsRoot, e.profile));
        }
    }
}
