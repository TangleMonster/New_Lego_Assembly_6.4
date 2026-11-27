using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click fix for the panel minimize chrome already living in the scene:
    ///
    ///  1. RETROFIT the control panel — the scene's LegoControlPanel predates <see cref="PanelChrome"/>: its
    ///     Header already carries a MinimizeButton, but there is no chrome component and the rows below the
    ///     header are direct children of the root (nothing to collapse). This wraps every row below the Header
    ///     (except the ISDK interaction nodes, which must stay live so the minimize button keeps working) into
    ///     a "Body" container, adds a PanelChrome wired to the existing button, and points
    ///     <see cref="ControlPanelView"/>.chrome at it.
    ///
    ///  2. RECOMPUTE the collapsed bar height on EVERY PanelChrome in the scene. The plain-uGUI builders left
    ///     titleBarHeight at the 48 default, but the real bar is header row + the root layout's vertical
    ///     padding (chat 44+14+16=74, piece-list/summary 42+12+14=68) — so the collapsed bar clipped its own
    ///     title row. The height is measured from each panel's actual header + padding, not hardcoded.
    ///
    /// Idempotent: re-running skips the retrofit if the control panel already has a PanelChrome and only
    /// re-measures bar heights. Everything is Undo-able; save the scene afterwards.
    /// </summary>
    static class PanelMinimizeRetrofitTool
    {
        [MenuItem("Tools/Lego/Fix Panel Minimize (control panel + bar height)")]
        static void Run()
        {
            bool retrofitted = RetrofitControlPanel();
            int rebarred = FixBarHeights();
            Debug.Log($"[Lego] Panel minimize fix: control panel retrofit={(retrofitted ? "DONE" : "skipped (already has PanelChrome)")}, " +
                      $"bar height recomputed on {rebarred} PanelChrome(s). Save the scene (Ctrl+S).");
        }

        // ─────────────────────── control panel retrofit ───────────────────────

        static bool RetrofitControlPanel()
        {
            var view = Object.FindFirstObjectByType<ControlPanelView>(FindObjectsInactive.Include);
            if (view == null)
            {
                Debug.LogWarning("[Lego] No ControlPanelView in the scene — control panel retrofit skipped.");
                return false;
            }

            GameObject root = view.gameObject;
            if (root.GetComponent<PanelChrome>() != null) return false;   // already minimizable

            var rootRT = (RectTransform)root.transform;
            Transform header = rootRT.Find("Header");
            if (header == null)
            {
                Debug.LogError($"[Lego] {root.name} has no 'Header' child — retrofit aborted.");
                return false;
            }

            // The scene header already carries a (dead) MinimizeButton; fall back to building a plain one.
            Button minBtn = header.Find("MinimizeButton")?.GetComponent<Button>();
            if (minBtn == null) minBtn = MakeMinimizeButton(header);
            TMP_Text minIcon = minBtn.GetComponentInChildren<TMP_Text>(false);

            // Body container the chrome can hide as one unit (mirrors what the builders emit today).
            var rootVlg = root.GetComponent<VerticalLayoutGroup>();
            var body = new GameObject("Body", typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(body, "Retrofit Control Panel Minimize");
            var bodyRT = (RectTransform)body.transform;
            bodyRT.SetParent(rootRT, false);
            bodyRT.SetSiblingIndex(header.GetSiblingIndex() + 1);
            var vlg = body.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = rootVlg != null ? rootVlg.spacing : 10f;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            body.AddComponent<LayoutElement>();

            // Everything below the header collapses; the ISDK ray/poke nodes stay at the root so the
            // minimize button itself remains interactable while collapsed.
            var toMove = new List<Transform>();
            foreach (Transform child in rootRT)
            {
                if (child == header || child == bodyRT) continue;
                if (child.name.StartsWith("ISDK")) continue;
                toMove.Add(child);
            }
            foreach (Transform child in toMove)
                Undo.SetTransformParent(child, bodyRT, "Retrofit Control Panel Minimize");

            var chrome = Undo.AddComponent<PanelChrome>(root);
            var cso = new SerializedObject(chrome);
            cso.FindProperty("panel").objectReferenceValue = rootRT;
            cso.FindProperty("content").objectReferenceValue = body;
            cso.FindProperty("toggleButton").objectReferenceValue = minBtn;
            cso.FindProperty("toggleIcon").objectReferenceValue = minIcon;
            cso.FindProperty("titleBarHeight").floatValue = MeasureBarHeight(body, minBtn);
            cso.ApplyModifiedProperties();

            var vso = new SerializedObject(view);
            var chromeProp = vso.FindProperty("chrome");
            if (chromeProp != null) { chromeProp.objectReferenceValue = chrome; vso.ApplyModifiedProperties(); }

            EditorSceneManager.MarkSceneDirty(root.scene);
            Debug.Log($"[Lego] {root.name}: wrapped {toMove.Count} rows into Body, added PanelChrome on the " +
                      "existing MinimizeButton, wired ControlPanelView.chrome.");
            return true;
        }

        static Button MakeMinimizeButton(Transform header)
        {
            var go = new GameObject("MinimizeButton", typeof(RectTransform), typeof(Image), typeof(Button));
            Undo.RegisterCreatedObjectUndo(go, "Retrofit Control Panel Minimize");
            go.transform.SetParent(header, false);
            go.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.10f);
            var le = go.AddComponent<LayoutElement>();
            le.flexibleWidth = 0; le.minWidth = 40; le.preferredWidth = 40; le.minHeight = 40;
            var label = new GameObject("Label", typeof(RectTransform));
            label.transform.SetParent(go.transform, false);
            var lrt = (RectTransform)label.transform;
            lrt.anchorMin = Vector2.zero; lrt.anchorMax = Vector2.one;
            lrt.offsetMin = Vector2.zero; lrt.offsetMax = Vector2.zero;
            var tmp = label.AddComponent<TextMeshProUGUI>();
            tmp.text = "-"; tmp.fontSize = 18; tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.93f, 0.93f, 0.95f, 1f); tmp.fontStyle = FontStyles.Bold;
            return go.GetComponent<Button>();
        }

        // ─────────────────────── bar height recompute ───────────────────────

        static int FixBarHeights()
        {
            int changed = 0;
            foreach (PanelChrome chrome in Object.FindObjectsByType<PanelChrome>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var so = new SerializedObject(chrome);
                var content = so.FindProperty("content").objectReferenceValue as GameObject;
                var toggle = so.FindProperty("toggleButton").objectReferenceValue as Button;
                if (content == null) continue;

                float h = MeasureBarHeight(content, toggle);
                var prop = so.FindProperty("titleBarHeight");
                if (Mathf.Approximately(prop.floatValue, h)) continue;

                float old = prop.floatValue;
                prop.floatValue = h;
                so.ApplyModifiedProperties();
                EditorSceneManager.MarkSceneDirty(chrome.gameObject.scene);
                changed++;
                Debug.Log($"[Lego] {chrome.gameObject.name}: titleBarHeight {old} → {h} (header + stack padding).");
            }
            return changed;
        }

        /// <summary>Collapsed height = the header row (the toggle button's ancestor that is a sibling of
        /// <paramref name="content"/>) plus the surrounding layout group's vertical padding — measured from
        /// the panel as it actually is, so it works for both the plain-uGUI and Meta-UISet skins.</summary>
        static float MeasureBarHeight(GameObject content, Button toggle)
        {
            Transform stack = content.transform.parent;

            Transform headerRow = toggle != null ? toggle.transform : null;
            while (headerRow != null && headerRow.parent != stack) headerRow = headerRow.parent;
            if (headerRow == null) headerRow = stack != null ? stack.Find("Header") : null;

            float h = 40f;
            if (headerRow != null)
            {
                var le = headerRow.GetComponent<LayoutElement>();
                if (le != null && le.preferredHeight > 0f) h = le.preferredHeight;
                else if (le != null && le.minHeight > 0f) h = le.minHeight;
                else h = ((RectTransform)headerRow).rect.height;
            }

            var vlg = stack != null ? stack.GetComponent<VerticalLayoutGroup>() : null;
            if (vlg != null) h += vlg.padding.top + vlg.padding.bottom;
            return Mathf.Ceil(h);
        }
    }
}
