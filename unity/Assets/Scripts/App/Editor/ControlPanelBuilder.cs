using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the assembly control panel: a world-space uGUI panel matching the reference
    /// layout (step counter + Navigation / View / Actions rows of 9 buttons), with a <see cref="ControlPanelView"/>
    /// added and ALL button + counter references auto-wired. Plain uGUI so it works without importing the Meta
    /// UISet sample — re-skin each button with a UISet prefab afterwards if you want the Meta look (the wiring
    /// is identical because ControlPanelView only needs Button / TextMeshProUGUI refs).
    ///
    /// After building: run Meta's PokeCanvasWizard / RayCanvasWizard on the panel's Canvas for VR interaction,
    /// and drag this ControlPanelView into the CompositionRoot's controlPanelView field.
    /// </summary>
    static class ControlPanelBuilder
    {
        static readonly Color PanelBg  = new Color(0.11f, 0.11f, 0.13f, 0.92f);
        static readonly Color Accent   = new Color(0.20f, 0.45f, 0.85f, 1f);
        static readonly Color Neutral  = new Color(1f, 1f, 1f, 0.10f);
        static readonly Color FgLight  = new Color(0.93f, 0.93f, 0.95f, 1f);
        static readonly Color FgMuted  = new Color(0.62f, 0.62f, 0.68f, 1f);

        [MenuItem("Tools/Lego/Build Control Panel (uGUI skeleton)")]
        static void Build()
        {
            var root = new GameObject("LegoControlPanel",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(Image));
            Undo.RegisterCreatedObjectUndo(root, "Build Control Panel");

            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            var rt = (RectTransform)root.transform;
            if (Selection.activeGameObject != null) rt.SetParent(Selection.activeGameObject.transform, false);
            rt.sizeDelta = new Vector2(360, 470);
            rt.localScale = Vector3.one * 0.001f;       // ~0.36m x 0.47m
            rt.anchoredPosition3D = Vector3.zero;
            rt.localRotation = Quaternion.identity;

            root.GetComponent<Image>().color = PanelBg;

            var vlg = root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(20, 20, 20, 20);
            vlg.spacing = 10;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;

            // ── Header: title + "step  <cur> / <tot>" + minimize ──
            var header = Row(rt, "Header", 40, 8);
            Text(header.transform, "Title", "Assembly controls", 18, FgLight, TextAlignmentOptions.Left, FontStyles.Bold);
            var counter = Row(header.transform, "Counter", 40, 4);
            Text(counter.transform, "Label", "step", 14, FgMuted, TextAlignmentOptions.Right);
            var current = Text(counter.transform, "CurrentStep", "1", 22, FgLight, TextAlignmentOptions.Right, FontStyles.Bold);
            Text(counter.transform, "Slash", "/", 16, FgMuted, TextAlignmentOptions.Center);
            var total = Text(counter.transform, "TotalSteps", "—", 16, FgMuted, TextAlignmentOptions.Left);
            var minBtn  = Btn(header.transform, "MinimizeButton", "–", Neutral, FgLight);
            var minLE   = minBtn.GetComponent<LayoutElement>();
            minLE.flexibleWidth = 0; minLE.minWidth = 40; minLE.preferredWidth = 40;
            var minIcon = minBtn.GetComponentInChildren<TextMeshProUGUI>();

            // ── Body (collapsible): everything below the header; PanelChrome hides it on minimize ──
            var body = Body(rt, "Body");

            // ── Model selector: ‹  <name>  › ──
            // NOTE: keep button glyphs within LiberationSans SDF's static atlas. Filled triangles
            // ◀ U+25C0 / ▶ U+25B6 are NOT in it (render as □ tofu + console warnings); the single
            // angle quotes ‹ › used here (and on the Nav row) are.
            SectionLabel(body.transform, "Model");
            var modelRow = Row(body.transform, "ModelRow", 46, 8);
            var prevModelBtn = Btn(modelRow.transform, "PrevModelButton", "‹", Neutral, FgLight);
            var modelName    = Text(modelRow.transform, "ModelName", "—", 16, FgLight, TextAlignmentOptions.Center, FontStyles.Bold);
            var nextModelBtn = Btn(modelRow.transform, "NextModelButton", "›", Neutral, FgLight);

            // ── Navigation ──
            SectionLabel(body.transform, "Navigation");
            var navRow = Row(body.transform, "NavRow", 46, 8);
            var prevBtn = Btn(navRow.transform, "PrevButton", "‹  Prev", Accent, Color.white);
            var nextBtn = Btn(navRow.transform, "NextButton", "Next  ›", Accent, Color.white);

            // ── View ──
            SectionLabel(body.transform, "View");
            var viewRow = Row(body.transform, "ViewRow", 46, 8);
            var zoomOutBtn = Btn(viewRow.transform, "ZoomOutButton", "Zoom −", Neutral, FgLight);
            var zoomInBtn  = Btn(viewRow.transform, "ZoomInButton",  "Zoom +", Neutral, FgLight);
            var rotLBtn    = Btn(viewRow.transform, "RotateLeftButton",  "Rot CCW", Neutral, FgLight);
            var rotRBtn    = Btn(viewRow.transform, "RotateRightButton", "Rot CW",  Neutral, FgLight);

            // ── Actions ──
            SectionLabel(body.transform, "Actions");
            var actRow = Row(body.transform, "ActionRow", 46, 8);
            var highlightBtn = Btn(actRow.transform, "HighlightButton", "Highlight", Neutral, FgLight);
            var checkBtn  = Btn(actRow.transform, "CheckButton",  "Check",     Accent,  Color.white);
            var replayBtn = Btn(actRow.transform, "ReplayButton", "Replay",    Neutral, FgLight);
            var reverseBtn = Btn(actRow.transform, "ReverseButton", "Reverse",  Neutral, FgLight);

            // ── Board (ArUco) ──
            SectionLabel(body.transform, "Board");
            var boardRow = Row(body.transform, "BoardRow", 46, 8);
            var recenterBtn = Btn(boardRow.transform, "RecenterButton", "Recenter", Neutral, FgLight);

            // ── Study (baseline mode toggle) — blinded label flips to "Set: B" while active ──
            SectionLabel(body.transform, "Study");
            var studyRow = Row(body.transform, "StudyRow", 46, 8);
            var baselineBtn = Btn(studyRow.transform, "BaselineButton", "Set: A", Neutral, FgLight);

            // ── ControlPanelView + auto-wire ──
            var view = root.AddComponent<ControlPanelView>();
            var so = new SerializedObject(view);
            Wire(so, "nextStepButton",            nextBtn);
            Wire(so, "prevStepButton",            prevBtn);
            Wire(so, "zoomInButton",              zoomInBtn);
            Wire(so, "zoomOutButton",             zoomOutBtn);
            Wire(so, "rotateLeftButton",          rotLBtn);
            Wire(so, "rotateRightButton",         rotRBtn);
            Wire(so, "highlightButton",           highlightBtn);
            Wire(so, "checkButton",               checkBtn);
            Wire(so, "replayLastAnimationButton", replayBtn);
            Wire(so, "reverseButton",             reverseBtn);
            Wire(so, "recenterButton",            recenterBtn);
            Wire(so, "baselineButton",            baselineBtn);
            Wire(so, "prevModelButton",           prevModelBtn);
            Wire(so, "nextModelButton",           nextModelBtn);
            Wire(so, "modelNameText",             modelName);
            Wire(so, "currentStepText",           current);
            Wire(so, "totalStepsText",            total);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(view);

            // ── PanelChrome (minimize) + auto-wire (ControlPanelView resolves it via GetComponent) ──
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
            Debug.Log("[Lego] Control panel built + wired (ControlPanelView + PanelChrome minimize). Next: run " +
                      "Meta's PokeCanvasWizard on its Canvas for VR interaction, and drag this object into " +
                      "CompositionRoot.controlPanelView. Re-skin buttons with UISet prefabs anytime — wiring is " +
                      "unaffected.");
        }

        // ─────────────────────── helpers ───────────────────────

        static void Wire(SerializedObject so, string field, UnityEngine.Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.objectReferenceValue = value;
            else Debug.LogWarning($"[ControlPanelBuilder] ControlPanelView field '{field}' not found.");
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

        // Collapsible body: a VerticalLayoutGroup that sizes to its content (so PanelChrome can hide it as one
        // unit). Mirrors MetaUiSetKit.Body — childForceExpandHeight=false so it reports its preferred height up
        // to the root layout.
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
