using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the STEP-SUMMARY panel: a world-space uGUI window with a minimize title row and a
    /// scrollable per-step instruction text block (fetched from GET /instructions/{step}) — with a persistent
    /// <see cref="StepSummaryPanel"/> + a <see cref="PanelChrome"/> added and wired. Hyperlinks are intentionally
    /// deferred (read-only text first). The per-step pieces list was removed (PieceListPanel already shows the
    /// current step's pieces), so this panel is instruction-only.
    ///
    /// After building: run Meta's PokeCanvasWizard on its Canvas and position it. Instruction text needs a
    /// server with the new /instructions route — restart the server after pulling.
    /// </summary>
    static class StepSummaryPanelBuilder
    {
        static readonly Color PanelBg = new Color(0.11f, 0.11f, 0.13f, 0.92f);
        static readonly Color Neutral = new Color(1f, 1f, 1f, 0.10f);
        static readonly Color Field   = new Color(1f, 1f, 1f, 0.05f);
        static readonly Color FgLight = new Color(0.93f, 0.93f, 0.95f, 1f);

        [MenuItem("Tools/Lego/Build Step Summary Panel (uGUI skeleton)")]
        static void Build()
        {
            Transform parent = Selection.activeGameObject != null ? Selection.activeGameObject.transform : null;

            var root = MakeCanvas("LegoStepSummaryPanel", new Vector2(360, 480), parent);
            Undo.RegisterCreatedObjectUndo(root, "Build Step Summary Panel");
            var rt = (RectTransform)root.transform;
            root.AddComponent<CanvasGroup>();

            var vlg = root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 12, 14); vlg.spacing = 8;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;

            // Title row: step label + minimize
            var header = Row(rt, "Header", 42, 8);
            var stepLabel = Text(header.transform, "StepLabel", "Step 1", 18, FgLight, TextAlignmentOptions.Left, FontStyles.Bold);
            var minBtn = Btn(header.transform, "MinimizeButton", "-", Neutral, FgLight, 42);
            var minIcon = minBtn.GetComponentInChildren<TextMeshProUGUI>();

            // Body
            var body = Container(rt, "Body", flexibleHeight: true);
            var bodyVlg = body.GetComponent<VerticalLayoutGroup>(); bodyVlg.spacing = 8;

            var instruction = ScrollText(body.transform, "Instruction", "Step instructions appear here.", 150);

            // StepSummaryPanel
            var panel = root.AddComponent<StepSummaryPanel>();
            var pso = new SerializedObject(panel);
            Wire(pso, "canvasGroup",     root.GetComponent<CanvasGroup>());
            Wire(pso, "stepLabel",       stepLabel);
            Wire(pso, "instructionText", instruction);
            var persistent = pso.FindProperty("persistent");        if (persistent != null) persistent.boolValue = true;
            var disp = pso.FindProperty("displayDuration");          if (disp != null) disp.floatValue = 0f;
            pso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(panel);

            // PanelChrome
            var chrome = root.AddComponent<PanelChrome>();
            var cso = new SerializedObject(chrome);
            Wire(cso, "panel", rt);
            Wire(cso, "content", body);
            Wire(cso, "toggleButton", minBtn);
            Wire(cso, "toggleIcon", minIcon);
            var tb = cso.FindProperty("titleBarHeight");
            if (tb != null) tb.floatValue = 68f;   // header (42) + 12+14 vertical padding
            cso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(chrome);

            Selection.activeGameObject = root;
            EditorGUIUtility.PingObject(root);
            Debug.Log("[Lego] Step-summary panel built + wired (StepSummaryPanel + PanelChrome). Next: run Meta's " +
                      "PokeCanvasWizard on its Canvas, position it, and restart the server (new /instructions route).");
        }

        // ─────────────────────── helpers ───────────────────────

        static GameObject MakeCanvas(string name, Vector2 size, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler),
                                    typeof(GraphicRaycaster), typeof(Image));
            go.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var rt = (RectTransform)go.transform;
            if (parent != null) rt.SetParent(parent, false);
            rt.sizeDelta = size; rt.localScale = Vector3.one * 0.001f;
            rt.anchoredPosition3D = Vector3.zero; rt.localRotation = Quaternion.identity;
            go.GetComponent<Image>().color = PanelBg;
            return go;
        }

        static GameObject Container(Transform parent, string name, bool flexibleHeight)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var vlg = go.AddComponent<VerticalLayoutGroup>();
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;
            var le = go.AddComponent<LayoutElement>();
            if (flexibleHeight) le.flexibleHeight = 1;
            return go;
        }

        static void Wire(SerializedObject so, string field, UnityEngine.Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.objectReferenceValue = value;
            else Debug.LogWarning($"[StepSummaryPanelBuilder] field '{field}' not found.");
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

        static Button Btn(Transform parent, string name, string label, Color bg, Color fg, float fixedWidth = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = bg;
            var le = go.AddComponent<LayoutElement>(); le.minHeight = 36;
            if (fixedWidth > 0f) { le.minWidth = fixedWidth; le.preferredWidth = fixedWidth; le.flexibleWidth = 0; }
            else le.flexibleWidth = 1;
            Text(go.transform, "Label", label, 14, fg, TextAlignmentOptions.Center, FontStyles.Bold);
            return go.GetComponent<Button>();
        }

        static TextMeshProUGUI ScrollText(Transform parent, string name, string initial, float minHeight)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = Field;
            var le = go.AddComponent<LayoutElement>(); le.flexibleHeight = 1; le.minHeight = minHeight;

            var scroll = go.GetComponent<ScrollRect>();
            scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 24;

            var vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            vp.transform.SetParent(go.transform, false);
            var vpRT = (RectTransform)vp.transform;
            vpRT.anchorMin = Vector2.zero; vpRT.anchorMax = Vector2.one; vpRT.pivot = new Vector2(0f, 1f);
            vpRT.offsetMin = new Vector2(10, 8); vpRT.offsetMax = new Vector2(-10, -8);
            vp.GetComponent<Image>().color = new Color(0, 0, 0, 0.001f);

            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(vp.transform, false);
            var cRT = (RectTransform)content.transform;
            cRT.anchorMin = new Vector2(0f, 1f); cRT.anchorMax = new Vector2(1f, 1f); cRT.pivot = new Vector2(0.5f, 1f);
            cRT.offsetMin = Vector2.zero; cRT.offsetMax = Vector2.zero;
            content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var tmp = content.AddComponent<TextMeshProUGUI>();
            tmp.text = initial; tmp.fontSize = 14; tmp.color = FgLight;
            tmp.alignment = TextAlignmentOptions.TopLeft; tmp.textWrappingMode = TextWrappingModes.Normal;

            scroll.viewport = vpRT; scroll.content = cRT;
            return tmp;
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
            tmp.text = content; tmp.fontSize = size; tmp.color = color; tmp.alignment = align; tmp.fontStyle = style;
            return tmp;
        }
    }
}
