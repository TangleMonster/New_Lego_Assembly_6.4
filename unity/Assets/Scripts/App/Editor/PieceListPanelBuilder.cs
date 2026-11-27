using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the PIECE-LIST panel + its independent 3D-preview popup. Builds two world-space
    /// uGUI objects and auto-wires everything:
    ///   • LegoPieceListPanel — minimize title row, filter bar (step / used / unused / colour / size), a
    ///     text+voice search row, the scrolling row list, and a row template — with PieceListPanel
    ///     (+ PieceThumbnailRenderer) + PanelChrome.
    ///   • LegoPiecePreviewPopup — a closable, resizable window with a live 3D piece (PiecePreview3D), a drag
    ///     surface for swipe-to-rotate, and a corner resize handle — with PiecePreviewPopup wired to the list.
    ///
    /// After building: run Meta's PokeCanvasWizard / RayCanvasWizard on BOTH canvases, drag the scene
    /// VoiceController onto the PieceListPanel (it auto-finds otherwise), and position the popup where you want
    /// it. (Grab-to-zoom/move of the 3D piece in VR additionally needs a Grabbable/collider on the spawned
    /// clone — swipe-to-rotate + ArUco-style reset work out of the box.)
    /// </summary>
    static class PieceListPanelBuilder
    {
        static readonly Color PanelBg = new Color(0.11f, 0.11f, 0.13f, 0.92f);
        static readonly Color Accent  = new Color(0.20f, 0.45f, 0.85f, 1f);
        static readonly Color Neutral = new Color(1f, 1f, 1f, 0.10f);
        static readonly Color Field   = new Color(1f, 1f, 1f, 0.06f);
        static readonly Color FgLight = new Color(0.93f, 0.93f, 0.95f, 1f);
        static readonly Color FgMuted = new Color(0.62f, 0.62f, 0.68f, 1f);
        static readonly Color RowBg   = new Color(0.10f, 0.10f, 0.13f, 0.90f);

        [MenuItem("Tools/Lego/Build Piece List Panel (uGUI skeleton)")]
        static void Build()
        {
            Transform parent = Selection.activeGameObject != null ? Selection.activeGameObject.transform : null;

            // ─────────────── 3D preview popup + tray (built first so the list can reference them) ───────────────
            var popup = BuildPopup(parent);
            var tray  = BuildTray(parent);

            // ─────────────── List panel ───────────────
            var listRoot = MakeCanvas("LegoPieceListPanel", new Vector2(380, 600), parent);
            Undo.RegisterCreatedObjectUndo(listRoot, "Build Piece List Panel");
            var listRT = (RectTransform)listRoot.transform;

            var vlg = listRoot.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 12, 14); vlg.spacing = 8;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;

            // Title row
            var header = Row(listRT, "Header", 42, 8);
            Text(header.transform, "Title", "Pieces", 18, FgLight, TextAlignmentOptions.Left, FontStyles.Bold);
            var minBtn = Btn(header.transform, "MinimizeButton", "-", Neutral, FgLight, 42);
            var minIcon = minBtn.GetComponentInChildren<TextMeshProUGUI>();

            // Body
            var body = Container(listRT, "Body", flexibleHeight: true);
            var bodyVlg = body.GetComponent<VerticalLayoutGroup>();
            bodyVlg.spacing = 8;

            // Filter bar (two rows so it fits the width)
            var fRow1 = Row(body.transform, "FilterRow1", 40, 6);
            var stepBtn   = Btn(fRow1.transform, "StepFilter",   "Step",   Neutral, FgLight);
            var usedBtn   = Btn(fRow1.transform, "UsedFilter",   "Used",   Neutral, FgLight);
            var unusedBtn = Btn(fRow1.transform, "UnusedFilter", "Unused", Neutral, FgLight);

            var fRow2 = Row(body.transform, "FilterRow2", 40, 6);
            var colorBtn = Btn(fRow2.transform, "ColorFilter", "Color: All", Neutral, FgLight);
            var colorLbl = colorBtn.GetComponentInChildren<TextMeshProUGUI>();
            var sizeBtn  = Btn(fRow2.transform, "SizeFilter",  "Size: All",  Neutral, FgLight);
            var sizeLbl  = sizeBtn.GetComponentInChildren<TextMeshProUGUI>();
            var idsBtn   = Btn(fRow2.transform, "IdsToggle",   "IDs",         Neutral, FgLight);

            // Search row
            var sRow = Row(body.transform, "SearchRow", 44, 8);
            var search = InputField(sRow.transform, "SearchField", "Search id / colour…");
            var searchVoice = Btn(sRow.transform, "SearchVoice", "Mic", Neutral, FgLight, 56);

            // Scroll list → returns the content transform (listContent)
            var scroll = ScrollList(body.transform, "List", out Transform listContentTr, out ScrollRect scrollRect);

            // Row template (inactive child cloned per piece)
            var rowTemplate = BuildRowTemplate(listRoot.transform);

            // PieceListPanel (+ PieceThumbnailRenderer via RequireComponent) + PanelChrome
            var panel = listRoot.AddComponent<PieceListPanel>();
            var pso = new SerializedObject(panel);
            Wire(pso, "scrollRect",         scrollRect);
            Wire(pso, "listContent",        listContentTr);
            Wire(pso, "rowTemplate",        rowTemplate);
            Wire(pso, "previewPopup",       popup);
            Wire(pso, "previewTray",        tray);
            Wire(pso, "stepFilterButton",   stepBtn);
            Wire(pso, "usedFilterButton",   usedBtn);
            Wire(pso, "unusedFilterButton", unusedBtn);
            Wire(pso, "colorFilterButton",  colorBtn);
            Wire(pso, "colorFilterLabel",   colorLbl);
            Wire(pso, "sizeFilterButton",   sizeBtn);
            Wire(pso, "sizeFilterLabel",    sizeLbl);
            Wire(pso, "searchField",        search);
            Wire(pso, "searchVoiceButton",  searchVoice);
            Wire(pso, "idsButton",          idsBtn);
            pso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(panel);

            var chrome = listRoot.AddComponent<PanelChrome>();
            var cso = new SerializedObject(chrome);
            Wire(cso, "panel", listRT);
            Wire(cso, "content", body);
            Wire(cso, "toggleButton", minBtn);
            Wire(cso, "toggleIcon", minIcon);
            var tb = cso.FindProperty("titleBarHeight");
            if (tb != null) tb.floatValue = 68f;   // header (42) + 12+14 vertical padding
            cso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(chrome);

            Selection.activeGameObject = listRoot;
            EditorGUIUtility.PingObject(listRoot);
            Debug.Log("[Lego] Piece-list panel + 3D preview popup built + wired. Next: run Meta's PokeCanvasWizard " +
                      "on both canvases, position the popup, and (optional) assign the scene VoiceController on the " +
                      "PieceListPanel. The list auto-resolves its steps-root from CompositionRoot at runtime.");
        }

        // ─────────────────────── Popup ───────────────────────

        static PiecePreviewPopup BuildPopup(Transform parent)
        {
            var rootGO = new GameObject("LegoPiecePreviewPopup", typeof(RectTransform));
            if (parent != null) rootGO.transform.SetParent(parent, false);
            rootGO.transform.localPosition = new Vector3(0.5f, 0f, 0f);   // sit to the right of the list
            rootGO.transform.localRotation = Quaternion.identity;
            rootGO.transform.localScale = Vector3.one;
            Undo.RegisterCreatedObjectUndo(rootGO, "Build Piece Preview Popup");

            // Window canvas (the flat UI)
            var window = MakeCanvas("Window", new Vector2(340, 400), rootGO.transform);
            var windowRT = (RectTransform)window.transform;
            window.AddComponent<CanvasGroup>();
            var wvlg = window.AddComponent<VerticalLayoutGroup>();
            wvlg.padding = new RectOffset(12, 12, 10, 12); wvlg.spacing = 8;
            wvlg.childControlWidth = true; wvlg.childControlHeight = true;
            wvlg.childForceExpandWidth = true; wvlg.childForceExpandHeight = false;
            wvlg.childAlignment = TextAnchor.UpperCenter;

            var hdr = Row(windowRT, "Header", 38, 8);
            var idText = Text(hdr.transform, "Id", "—", 16, FgLight, TextAlignmentOptions.Left, FontStyles.Bold);
            var closeBtn = Btn(hdr.transform, "CloseButton", "X", Neutral, FgLight, 38);

            var infoRow = Row(windowRT, "ColorRow", 24, 6);
            var swatch = Swatch(infoRow.transform, "Swatch", 18);
            var colorName = Text(infoRow.transform, "ColorName", "—", 13, FgMuted, TextAlignmentOptions.Left);

            // Drag surface (fills the rest) — swipe-to-rotate. Transparent raycast target.
            var dragGO = new GameObject("PreviewDragSurface", typeof(RectTransform), typeof(Image), typeof(PiecePreviewDragInput));
            dragGO.transform.SetParent(windowRT, false);
            var dragImg = dragGO.GetComponent<Image>();
            dragImg.color = new Color(1f, 1f, 1f, 0.02f); dragImg.raycastTarget = true;
            var dragLE = dragGO.AddComponent<LayoutElement>(); dragLE.flexibleHeight = 1; dragLE.minHeight = 220;
            Text(dragGO.transform, "Hint", "drag to rotate", 11, new Color(1,1,1,0.18f), TextAlignmentOptions.Bottom);

            // Resize handle (bottom-right corner of the window)
            var handle = new GameObject("ResizeHandle", typeof(RectTransform), typeof(Image), typeof(PiecePreviewResizeInput));
            handle.transform.SetParent(windowRT, false);
            var hRT = (RectTransform)handle.transform;
            hRT.anchorMin = new Vector2(1f, 0f); hRT.anchorMax = new Vector2(1f, 0f); hRT.pivot = new Vector2(1f, 0f);
            hRT.sizeDelta = new Vector2(28, 28); hRT.anchoredPosition = new Vector2(-2, 2);
            handle.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.22f);
            handle.AddComponent<LayoutElement>().ignoreLayout = true;   // free-anchored to the corner, not laid out

            // 3D anchor (world-scale 1, in front of the window centre)
            var anchorGO = new GameObject("PreviewAnchor", typeof(PiecePreview3D));
            anchorGO.transform.SetParent(rootGO.transform, false);
            anchorGO.transform.localPosition = new Vector3(0f, 0f, -0.08f);
            anchorGO.transform.localScale = Vector3.one;
            var preview = anchorGO.GetComponent<PiecePreview3D>();

            // Popup: no floating id on its model (per spec — ids are on the tray + the main body).
            var pvso = new SerializedObject(preview);
            var showIdProp = pvso.FindProperty("showId");
            if (showIdProp != null) showIdProp.boolValue = false;
            pvso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(preview);

            // PiecePreviewPopup on the root
            var popup = rootGO.AddComponent<PiecePreviewPopup>();
            var so = new SerializedObject(popup);
            Wire(so, "root", window);
            Wire(so, "windowRect", windowRT);
            Wire(so, "closeButton", closeBtn);
            Wire(so, "preview", preview);
            Wire(so, "idText", idText);
            Wire(so, "colorSwatch", swatch);
            Wire(so, "colorNameText", colorName);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(popup);

            // Wire the input forwarders to their targets.
            var dso = new SerializedObject(dragGO.GetComponent<PiecePreviewDragInput>());
            Wire(dso, "target", preview); dso.ApplyModifiedPropertiesWithoutUndo();
            var rso = new SerializedObject(handle.GetComponent<PiecePreviewResizeInput>());
            Wire(rso, "popup", popup); rso.ApplyModifiedPropertiesWithoutUndo();

            return popup;
        }

        // ─────────────────────── Tray (all-step-pieces popup) ───────────────────────

        static PiecePreviewTray BuildTray(Transform parent)
        {
            // A plain world-scale object (not a UI canvas) — the items are real 3D pieces in metres.
            var go = new GameObject("LegoPiecePreviewTray");
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, -0.32f, -0.05f);   // below the list, slightly in front
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            Undo.RegisterCreatedObjectUndo(go, "Build Piece Preview Tray");

            var items = new GameObject("Items");
            items.transform.SetParent(go.transform, false);
            items.transform.localPosition = Vector3.zero;
            items.transform.localScale = Vector3.one;

            var tray = go.AddComponent<PiecePreviewTray>();
            var so = new SerializedObject(tray);
            Wire(so, "root", items);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(tray);
            return tray;
        }

        // ─────────────────────── Row template ───────────────────────

        static GameObject BuildRowTemplate(Transform panelRoot)
        {
            var go = new GameObject("RowTemplate", typeof(RectTransform), typeof(Image), typeof(PieceRowItem));
            go.transform.SetParent(panelRoot, false);
            go.GetComponent<Image>().color = RowBg;
            var hlg = go.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(6, 6, 4, 4); hlg.spacing = 6;
            hlg.childControlWidth = true; hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false; hlg.childForceExpandHeight = true;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            var le = go.AddComponent<LayoutElement>(); le.minHeight = 56; le.preferredHeight = 56;

            var thumb = RawImageCell(go.transform, "Thumb", 52);
            var idText = TextCell(go.transform, "Id", "id", 13, FgLight, TextAlignmentOptions.Left, flexible: true);
            var swatch = Swatch(go.transform, "Swatch", 16);
            var colorName = TextCell(go.transform, "ColorName", "—", 12, FgMuted, TextAlignmentOptions.Left, width: 66);
            var total = TextCell(go.transform, "Total", "×0", 13, FgLight, TextAlignmentOptions.Center, width: 40);
            var remaining = TextCell(go.transform, "Remaining", "left 0", 12, FgMuted, TextAlignmentOptions.Center, width: 58);

            var row = go.GetComponent<PieceRowItem>();
            var so = new SerializedObject(row);
            Wire(so, "thumbnailImage", thumb);
            Wire(so, "idText", idText);
            Wire(so, "colorSwatch", swatch);
            Wire(so, "colorNameText", colorName);
            Wire(so, "totalText", total);
            Wire(so, "remainingText", remaining);
            Wire(so, "rowBackground", go.GetComponent<Image>());
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(row);

            go.SetActive(false);   // template — cloned per piece by PieceListPanel
            return go;
        }

        // ─────────────────────── helpers ───────────────────────

        static GameObject MakeCanvas(string name, Vector2 size, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler),
                                    typeof(GraphicRaycaster), typeof(Image));
            go.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var rt = (RectTransform)go.transform;
            if (parent != null) rt.SetParent(parent, false);
            rt.sizeDelta = size;
            rt.localScale = Vector3.one * 0.001f;
            rt.anchoredPosition3D = Vector3.zero;
            rt.localRotation = Quaternion.identity;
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
            else Debug.LogWarning($"[PieceListPanelBuilder] field '{field}' not found.");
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
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = 36;
            if (fixedWidth > 0f) { le.minWidth = fixedWidth; le.preferredWidth = fixedWidth; le.flexibleWidth = 0; }
            else le.flexibleWidth = 1;
            Text(go.transform, "Label", label, 13, fg, TextAlignmentOptions.Center, FontStyles.Bold);
            return go.GetComponent<Button>();
        }

        static RawImage RawImageCell(Transform parent, string name, float w)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minWidth = w; le.preferredWidth = w; le.minHeight = w; le.preferredHeight = w; le.flexibleWidth = 0;
            go.GetComponent<RawImage>().color = new Color(0.16f, 0.16f, 0.2f, 1f);
            return go.GetComponent<RawImage>();
        }

        static Image Swatch(Transform parent, string name, float w)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minWidth = w; le.preferredWidth = w; le.minHeight = w; le.preferredHeight = w; le.flexibleWidth = 0;
            go.GetComponent<Image>().color = Color.white;
            return go.GetComponent<Image>();
        }

        static TextMeshProUGUI TextCell(Transform parent, string name, string content, float size, Color color,
                                        TextAlignmentOptions align, bool flexible = false, float width = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = content; tmp.fontSize = size; tmp.color = color; tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.NoWrap; tmp.overflowMode = TextOverflowModes.Ellipsis;
            var le = go.AddComponent<LayoutElement>();
            if (flexible) le.flexibleWidth = 1;
            else if (width > 0f) { le.minWidth = width; le.preferredWidth = width; le.flexibleWidth = 0; }
            return tmp;
        }

        static ScrollRect ScrollList(Transform parent, string name, out Transform content, out ScrollRect scroll)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = Field;
            var le = go.AddComponent<LayoutElement>(); le.flexibleHeight = 1; le.minHeight = 200;

            scroll = go.GetComponent<ScrollRect>();
            scroll.horizontal = false; scroll.vertical = true; scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 26;

            var vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            vp.transform.SetParent(go.transform, false);
            var vpRT = (RectTransform)vp.transform;
            vpRT.anchorMin = Vector2.zero; vpRT.anchorMax = Vector2.one; vpRT.pivot = new Vector2(0f, 1f);
            vpRT.offsetMin = new Vector2(4, 4); vpRT.offsetMax = new Vector2(-4, -4);
            vp.GetComponent<Image>().color = new Color(0, 0, 0, 0.001f);

            var contentGO = new GameObject("Content", typeof(RectTransform));
            contentGO.transform.SetParent(vp.transform, false);
            var cRT = (RectTransform)contentGO.transform;
            cRT.anchorMin = new Vector2(0f, 1f); cRT.anchorMax = new Vector2(1f, 1f); cRT.pivot = new Vector2(0.5f, 1f);
            cRT.offsetMin = Vector2.zero; cRT.offsetMax = Vector2.zero;
            var clvg = contentGO.AddComponent<VerticalLayoutGroup>();
            clvg.spacing = 4; clvg.padding = new RectOffset(2, 2, 2, 2);
            clvg.childControlWidth = true; clvg.childControlHeight = true;
            clvg.childForceExpandWidth = true; clvg.childForceExpandHeight = false;
            clvg.childAlignment = TextAnchor.UpperCenter;
            var fitter = contentGO.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = vpRT; scroll.content = cRT;
            content = contentGO.transform;
            return scroll;
        }

        static TMP_InputField InputField(Transform parent, string name, string placeholder)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = Field;
            var le = go.AddComponent<LayoutElement>(); le.flexibleWidth = 1; le.minHeight = 40;
            // TMP_InputField's own ILayoutElement.preferredWidth tracks the typed text — pin the width
            // (layoutPriority beats the input field) so long queries can't squeeze row siblings to 0.
            le.minWidth = 160; le.preferredWidth = 160; le.layoutPriority = 2;

            var input = go.GetComponent<TMP_InputField>();

            var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
            area.transform.SetParent(go.transform, false);
            var areaRT = (RectTransform)area.transform;
            areaRT.anchorMin = Vector2.zero; areaRT.anchorMax = Vector2.one;
            areaRT.offsetMin = new Vector2(10, 6); areaRT.offsetMax = new Vector2(-10, -6);

            var ph = Text(area.transform, "Placeholder", placeholder, 13, FgMuted, TextAlignmentOptions.Left);
            ph.fontStyle = FontStyles.Italic;
            var txt = Text(area.transform, "Text", string.Empty, 13, FgLight, TextAlignmentOptions.Left);

            input.textViewport = areaRT; input.textComponent = txt; input.placeholder = ph;
            input.lineType = TMP_InputField.LineType.SingleLine;
            if (txt.font != null) input.fontAsset = txt.font;
            input.pointSize = 13; input.text = string.Empty;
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
            tmp.text = content; tmp.fontSize = size; tmp.color = color; tmp.alignment = align; tmp.fontStyle = style;
            return tmp;
        }
    }
}
