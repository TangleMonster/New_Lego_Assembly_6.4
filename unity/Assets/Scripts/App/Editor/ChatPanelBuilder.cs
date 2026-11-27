using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the CHAT panel: a world-space uGUI window with a minimize title row, a screenshot
    /// button + preview, a scrollable response area, a text input + voice button, and a send button — with a
    /// <see cref="ChatPanelView"/> + <see cref="PanelChrome"/> added and every ref auto-wired. Plain uGUI so it
    /// works without the Meta UISet sample; re-skin afterwards if desired (the wiring only needs Button /
    /// TMP_Text / TMP_InputField / RawImage refs).
    ///
    /// After building: run Meta's PokeCanvasWizard / RayCanvasWizard on the panel's Canvas for VR interaction,
    /// drag this object into the CompositionRoot's chatPanelView field, and (optionally) drag the scene's
    /// ScreenshotCapture + VoiceController into the ChatPanelView — it auto-finds them at runtime if left empty.
    /// </summary>
    static class ChatPanelBuilder
    {
        static readonly Color PanelBg = new Color(0.11f, 0.11f, 0.13f, 0.92f);
        static readonly Color Accent  = new Color(0.20f, 0.45f, 0.85f, 1f);
        static readonly Color Neutral = new Color(1f, 1f, 1f, 0.10f);
        static readonly Color Field   = new Color(1f, 1f, 1f, 0.06f);
        static readonly Color FgLight = new Color(0.93f, 0.93f, 0.95f, 1f);
        static readonly Color FgMuted = new Color(0.62f, 0.62f, 0.68f, 1f);

        [MenuItem("Tools/Lego/Build Chat Panel (uGUI skeleton)")]
        static void Build()
        {
            var root = new GameObject("LegoChatPanel",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(Image));
            Undo.RegisterCreatedObjectUndo(root, "Build Chat Panel");

            root.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;

            var rt = (RectTransform)root.transform;
            if (Selection.activeGameObject != null) rt.SetParent(Selection.activeGameObject.transform, false);
            rt.sizeDelta = new Vector2(380, 560);
            rt.localScale = Vector3.one * 0.001f;       // ~0.38m x 0.56m
            rt.anchoredPosition3D = Vector3.zero;
            rt.localRotation = Quaternion.identity;
            root.GetComponent<Image>().color = PanelBg;

            var vlg = root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(16, 16, 14, 16);
            vlg.spacing = 8;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;

            // ── Title row (always visible; PanelChrome collapses everything below it) ──
            // The listen toggle lives here so the always-on wake-word switch stays reachable even when the
            // chat body is minimized.
            var header = Row(rt, "Header", 44, 8);
            Text(header.transform, "Title", "Chat", 18, FgLight, TextAlignmentOptions.Left, FontStyles.Bold);
            var listenBtn = Btn(header.transform, "ListenToggleButton", "Listen ON", Accent, Color.white, fixedWidth: 110);
            var listenLbl = listenBtn.GetComponentInChildren<TextMeshProUGUI>();
            var minBtn = Btn(header.transform, "MinimizeButton", "-", Neutral, FgLight, fixedWidth: 44);
            var minIcon = minBtn.GetComponentInChildren<TextMeshProUGUI>();

            // ── Body (the collapsible content) ──
            var body = new GameObject("Body", typeof(RectTransform));
            body.transform.SetParent(rt, false);
            var bodyVlg = body.AddComponent<VerticalLayoutGroup>();
            bodyVlg.padding = new RectOffset(0, 0, 0, 0);
            bodyVlg.spacing = 8;
            bodyVlg.childControlWidth = true; bodyVlg.childControlHeight = true;
            bodyVlg.childForceExpandWidth = true; bodyVlg.childForceExpandHeight = false;
            var bodyLE = body.AddComponent<LayoutElement>();
            bodyLE.flexibleHeight = 1;

            var preview  = RawImagePanel(body.transform, "ScreenshotPreview", 130);
            var response = ScrollText(body.transform, "Response", "AI replies appear here.", 150);
            var status   = Text(body.transform, "Status", "Ready", 12, FgMuted, TextAlignmentOptions.Left);
            FixedHeight(status.gameObject, 18);

            var inputRow = Row(body.transform, "InputRow", 48, 8);
            var input    = InputField(inputRow.transform, "ChatInput", "Ask about this step…");
            var voiceBtn = Btn(inputRow.transform, "VoiceButton", "Voice", Neutral, FgLight, fixedWidth: 84);
            var voiceLbl = voiceBtn.GetComponentInChildren<TextMeshProUGUI>();

            var actionRow  = Row(body.transform, "ActionRow", 48, 8);
            var shotBtn    = Btn(actionRow.transform, "ScreenshotButton", "Screenshot", Neutral, FgLight);
            var sendBtn    = Btn(actionRow.transform, "SendButton", "Send", Accent, Color.white);

            // ── ChatPanelView + auto-wire ──
            var view = root.AddComponent<ChatPanelView>();
            var vso = new SerializedObject(view);
            Wire(vso, "chatInputField",    input);
            Wire(vso, "chatOutputText",    response);
            Wire(vso, "sendChatButton",    sendBtn);
            Wire(vso, "screenshotButton",  shotBtn);
            Wire(vso, "screenshotPreview", preview);
            Wire(vso, "voiceButton",       voiceBtn);
            Wire(vso, "voiceButtonLabel",  voiceLbl);
            Wire(vso, "listenToggleButton", listenBtn);
            Wire(vso, "listenToggleLabel",  listenLbl);
            Wire(vso, "statusText",        status);
            vso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(view);

            // ── PanelChrome (minimize) + auto-wire ──
            var chrome = root.AddComponent<PanelChrome>();
            var cso = new SerializedObject(chrome);
            Wire(cso, "panel",        rt);
            Wire(cso, "content",      body);
            Wire(cso, "toggleButton", minBtn);
            Wire(cso, "toggleIcon",   minIcon);
            var tb = cso.FindProperty("titleBarHeight");
            if (tb != null) tb.floatValue = 74f;   // header (44) + 14+16 vertical padding
            cso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(chrome);

            Selection.activeGameObject = root;
            EditorGUIUtility.PingObject(root);
            Debug.Log("[Lego] Chat panel built + wired (ChatPanelView + PanelChrome). Next: run Meta's " +
                      "PokeCanvasWizard on its Canvas for VR, drag it into CompositionRoot.chatPanelView, and " +
                      "(optionally) assign the scene ScreenshotCapture + VoiceController on the ChatPanelView.");
        }

        // ─────────────────────── helpers ───────────────────────

        static void Wire(SerializedObject so, string field, UnityEngine.Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.objectReferenceValue = value;
            else Debug.LogWarning($"[ChatPanelBuilder] field '{field}' not found.");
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

        static void FixedHeight(GameObject go, float h)
        {
            var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.minHeight = h; le.preferredHeight = h;
        }

        static Button Btn(Transform parent, string name, string label, Color bg, Color fg, float fixedWidth = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = bg;
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = 40;
            if (fixedWidth > 0f) { le.minWidth = fixedWidth; le.preferredWidth = fixedWidth; le.flexibleWidth = 0; }
            else le.flexibleWidth = 1;
            Text(go.transform, "Label", label, 14, fg, TextAlignmentOptions.Center, FontStyles.Bold);
            return go.GetComponent<Button>();
        }

        static RawImage RawImagePanel(Transform parent, string name, float height)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height; le.preferredHeight = height;
            var ri = go.GetComponent<RawImage>();
            ri.color = new Color(0.16f, 0.16f, 0.2f, 1f);   // placeholder tint until a capture replaces it
            return ri;
        }

        /// <summary>A masked, vertically-scrolling TMP block (for the AI response). Returns the content TMP.</summary>
        static TextMeshProUGUI ScrollText(Transform parent, string name, string initial, float minHeight)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = Field;
            var le = go.AddComponent<LayoutElement>();
            le.flexibleHeight = 1; le.minHeight = minHeight;

            var scroll = go.GetComponent<ScrollRect>();
            scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 24;

            var vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            vp.transform.SetParent(go.transform, false);
            var vpRT = (RectTransform)vp.transform;
            vpRT.anchorMin = Vector2.zero; vpRT.anchorMax = Vector2.one;
            vpRT.pivot = new Vector2(0f, 1f);
            vpRT.offsetMin = new Vector2(10, 8); vpRT.offsetMax = new Vector2(-10, -8);

            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(vp.transform, false);
            var cRT = (RectTransform)content.transform;
            cRT.anchorMin = new Vector2(0f, 1f); cRT.anchorMax = new Vector2(1f, 1f); cRT.pivot = new Vector2(0.5f, 1f);
            cRT.offsetMin = new Vector2(0, 0); cRT.offsetMax = new Vector2(0, 0);
            var fitter = content.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var tmp = content.AddComponent<TextMeshProUGUI>();
            tmp.text = initial; tmp.fontSize = 14; tmp.color = FgLight;
            tmp.alignment = TextAlignmentOptions.TopLeft; tmp.textWrappingMode = TextWrappingModes.Normal;

            scroll.viewport = vpRT; scroll.content = cRT;
            return tmp;
        }

        /// <summary>A TMP_InputField with the required Text Area / Placeholder / Text children wired up.</summary>
        static TMP_InputField InputField(Transform parent, string name, string placeholder)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = Field;
            var le = go.AddComponent<LayoutElement>();
            le.flexibleWidth = 1; le.minHeight = 44;
            // TMP_InputField is itself an ILayoutElement whose preferredWidth tracks the typed text
            // (single-line, no wrap), so long input would widen the field and squeeze row siblings to 0.
            // Pin the width here and out-prioritise the input field's own report; the text then scrolls
            // inside its viewport instead of stretching the row.
            le.minWidth = 160; le.preferredWidth = 160; le.layoutPriority = 2;

            var input = go.GetComponent<TMP_InputField>();

            var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
            area.transform.SetParent(go.transform, false);
            var areaRT = (RectTransform)area.transform;
            areaRT.anchorMin = Vector2.zero; areaRT.anchorMax = Vector2.one;
            areaRT.offsetMin = new Vector2(10, 6); areaRT.offsetMax = new Vector2(-10, -6);

            var ph = Text(area.transform, "Placeholder", placeholder, 14, FgMuted, TextAlignmentOptions.Left);
            ph.fontStyle = FontStyles.Italic;
            var txt = Text(area.transform, "Text", string.Empty, 14, FgLight, TextAlignmentOptions.Left);

            input.textViewport = areaRT;
            input.textComponent = txt;
            input.placeholder = ph;
            input.lineType = TMP_InputField.LineType.SingleLine;
            if (txt.font != null) input.fontAsset = txt.font;
            input.pointSize = 14;
            input.text = string.Empty;
            return input;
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
