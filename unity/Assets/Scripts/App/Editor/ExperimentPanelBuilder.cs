using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the standalone "Start Experiment" panel — same world-space design language as the
    /// assembly Control panel (dark card, Header title row + minimize, collapsible Body, shared Btn/Row/
    /// SectionLabel styling, <see cref="PanelChrome"/> minimize). It holds a single big button; a 2s LONG PRESS
    /// toggles the experiment marker (writes session/experiment_start / session/experiment_stop to the study
    /// log) — purely a timestamp, no app behaviour changes.
    ///
    /// The <see cref="ExperimentControlPanelView"/> self-initialises in Awake (it writes straight to the static
    /// StudyLog), so — unlike the other panels — there is NO CompositionRoot field to wire, and PanelChrome
    /// self-wires its own minimize button. After building: run Meta's PokeCanvasWizard / RayCanvasWizard on the
    /// panel's Canvas for VR interaction, then position it where the experimenter can reach it.
    /// </summary>
    static class ExperimentPanelBuilder
    {
        // Same palette as ControlPanelBuilder so the panel reads as part of the same suite.
        static readonly Color PanelBg = new Color(0.11f, 0.11f, 0.13f, 0.92f);
        static readonly Color Neutral = new Color(1f, 1f, 1f, 0.10f);
        static readonly Color FgLight = new Color(0.93f, 0.93f, 0.95f, 1f);
        static readonly Color FgMuted = new Color(0.62f, 0.62f, 0.68f, 1f);

        [MenuItem("Tools/Lego/Build Experiment Panel (Start/Stop marker)")]
        static void Build()
        {
            var root = new GameObject("LegoExperimentPanel",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(Image));
            Undo.RegisterCreatedObjectUndo(root, "Build Experiment Panel");

            root.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;

            var rt = (RectTransform)root.transform;
            if (Selection.activeGameObject != null) rt.SetParent(Selection.activeGameObject.transform, false);
            rt.sizeDelta = new Vector2(360, 220);
            rt.localScale = Vector3.one * 0.001f;       // ~0.36m x 0.22m — matches the Control panel's world scale
            rt.anchoredPosition3D = Vector3.zero;
            rt.localRotation = Quaternion.identity;

            root.GetComponent<Image>().color = PanelBg;

            var vlg = root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(20, 20, 20, 20);
            vlg.spacing = 10;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;

            // ── Header: title + minimize (mirrors the Control panel's header) ──
            var header = Row(rt, "Header", 40, 8);
            Text(header.transform, "Title", "Experiment", 18, FgLight, TextAlignmentOptions.Left, FontStyles.Bold);
            var minBtn = Btn(header.transform, "MinimizeButton", "-", Neutral, FgLight);
            var minLE  = minBtn.GetComponent<LayoutElement>();
            minLE.flexibleWidth = 0; minLE.minWidth = 40; minLE.preferredWidth = 40;
            var minIcon = minBtn.GetComponentInChildren<TextMeshProUGUI>();

            // ── Body (collapsible): section label + hint + the one big button ──
            var body = Body(rt, "Body");
            SectionLabel(body.transform, "Session marker");
            SectionLabel(body.transform, "Long-press 2s to start / stop");   // reuse the muted-label style as a hint line
            var btnRow = Row(body.transform, "ButtonRow", 56, 8);
            var expBtn = Btn(btnRow.transform, "ExperimentButton", "Start Experiment", Neutral, FgLight);

            // ── ExperimentControlPanelView + auto-wire the button ──
            var view = root.AddComponent<ExperimentControlPanelView>();
            var so = new SerializedObject(view);
            Wire(so, "experimentButton", expBtn);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(view);

            // ── PanelChrome (minimize) + auto-wire — self-handles the minimize button, like the other panels ──
            var chrome = root.AddComponent<PanelChrome>();
            var cso = new SerializedObject(chrome);
            Wire(cso, "panel",        rt);
            Wire(cso, "content",      body);
            Wire(cso, "toggleButton", minBtn);
            Wire(cso, "toggleIcon",   minIcon);
            var titleBarHeight = cso.FindProperty("titleBarHeight");
            if (titleBarHeight != null) titleBarHeight.floatValue = 80f;   // header (40) + 20+20 vertical padding
            cso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(chrome);

            Selection.activeGameObject = root;
            EditorGUIUtility.PingObject(root);
            Debug.Log("[Lego] Experiment panel built + wired (ExperimentControlPanelView + PanelChrome; self-" +
                      "initialising, NO CompositionRoot field needed). Next: run Meta's PokeCanvasWizard on its " +
                      "Canvas for VR interaction, then position it. A 2s long-press toggles session/experiment_" +
                      "start / session/experiment_stop in the study log.");
        }

        // ─────────────────────── helpers (mirror ControlPanelBuilder) ───────────────────────

        static void Wire(SerializedObject so, string field, UnityEngine.Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.objectReferenceValue = value;
            else Debug.LogWarning($"[ExperimentPanelBuilder] field '{field}' not found.");
        }

        static GameObject Row(Transform parent, string name, float height, float spacing)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var hlg = go.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            hlg.childControlWidth = true; hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true; hlg.childForceExpandHeight = true;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height; le.preferredHeight = height;
            return go;
        }

        static GameObject Body(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var vlg = go.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 10;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            go.AddComponent<LayoutElement>();
            return go;
        }

        static void SectionLabel(Transform parent, string text)
        {
            var t = Text(parent, text + "Label", text, 12, FgMuted, TextAlignmentOptions.Left);
            var le = t.gameObject.AddComponent<LayoutElement>();
            le.minHeight = 16; le.preferredHeight = 16;
        }

        static Button Btn(Transform parent, string name, string label, Color bg, Color fg)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = bg;
            var le = go.AddComponent<LayoutElement>();
            le.flexibleWidth = 1; le.minHeight = 40;
            Text(go.transform, "Label", label, 14, fg, TextAlignmentOptions.Center, FontStyles.Bold);
            return go.GetComponent<Button>();
        }

        static TextMeshProUGUI Text(Transform parent, string name, string content, float size, Color color,
                                    TextAlignmentOptions align, FontStyles style = FontStyles.Normal)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = content; tmp.fontSize = size; tmp.color = color;
            tmp.alignment = align; tmp.fontStyle = style;
            return tmp;
        }
    }
}
