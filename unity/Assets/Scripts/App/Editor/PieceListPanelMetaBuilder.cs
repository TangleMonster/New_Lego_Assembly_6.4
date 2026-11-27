using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the PIECE-LIST panel in the Meta UISet form: Meta's rounded backplate hosting a
    /// minimize title row, a filter bar (step / used / unused / colour / size), a UISet SearchBar + voice button,
    /// and the scrolling row list — wired to a <see cref="PieceListMetaPanel"/> (+ PieceThumbnailRenderer) +
    /// <see cref="PanelChrome"/>. Parallel to the plain-uGUI "(uGUI skeleton)" builder, left untouched.
    ///
    /// The independent 3D-preview popup + tray are built exactly like the original (they are real world-space 3D
    /// windows, not 2D UISet surfaces) and wired into the list. After building: position the list + popup. The
    /// list self-resolves its steps-root from CompositionRoot at runtime — no CompositionRoot wiring needed.
    /// Point its stepSummaryPanel field at a Meta StepSummaryMetaPanel if you want part thumbnails fed to it.
    /// </summary>
    static class PieceListPanelMetaBuilder
    {
        static readonly Color PanelBg = new Color(0.11f, 0.11f, 0.13f, 0.92f);
        static readonly Color RowBg   = new Color(0.10f, 0.10f, 0.13f, 0.90f);

        [MenuItem("Tools/Lego/Build Piece List Panel (Meta UISet)")]
        static void Build()
        {
            Transform parent = Selection.activeGameObject != null ? Selection.activeGameObject.transform : null;

            // ── 3D preview popup + tray (built first so the list can reference them) ──
            var popup = BuildPopup(parent);
            var tray  = BuildTray(parent);

            // ── List panel (Meta backplate) ──
            MetaUiSetKit.Panel P = MetaUiSetKit.Backplate("LegoPieceListPanelMeta", new Vector2(640, 1000), parent);
            Undo.RegisterCreatedObjectUndo(P.root, "Build Piece List Panel (Meta UISet)");
            Transform stack = P.stack;

            // Title row + minimize
            var header = MetaUiSetKit.Row(stack, "Header", 60, 8);
            MetaUiSetKit.Text(header.transform, "Title", "Pieces", MetaUiSetKit.TitleSize, MetaUiSetKit.Fg,
                              TextAlignmentOptions.Left, FontStyles.Bold);
            var minBtn = MetaUiSetKit.MetaButton(header.transform, "MinimizeButton", "–",
                              MetaUiSetKit.BtnKind.Borderless, out TMP_Text minIcon, fixedWidth: 64, minHeight: 52);

            // Body
            var body = MetaUiSetKit.Body(stack, "Body", flexibleHeight: true);

            // Filter bar (two rows so it fits the width)
            var fRow1 = MetaUiSetKit.Row(body.transform, "FilterRow1", 52, 6);
            var stepBtn   = MetaUiSetKit.MetaButton(fRow1.transform, "StepFilter",   "Step",   MetaUiSetKit.BtnKind.Secondary, minHeight: 48);
            var usedBtn   = MetaUiSetKit.MetaButton(fRow1.transform, "UsedFilter",   "Used",   MetaUiSetKit.BtnKind.Secondary, minHeight: 48);
            var unusedBtn = MetaUiSetKit.MetaButton(fRow1.transform, "UnusedFilter", "Unused", MetaUiSetKit.BtnKind.Secondary, minHeight: 48);

            var fRow2 = MetaUiSetKit.Row(body.transform, "FilterRow2", 52, 6);
            var colorBtn = MetaUiSetKit.MetaButton(fRow2.transform, "ColorFilter", "Color: All", MetaUiSetKit.BtnKind.Secondary, out TMP_Text colorLbl, minHeight: 48);
            var sizeBtn  = MetaUiSetKit.MetaButton(fRow2.transform, "SizeFilter",  "Size: All",  MetaUiSetKit.BtnKind.Secondary, out TMP_Text sizeLbl,  minHeight: 48);
            var idsBtn   = MetaUiSetKit.MetaButton(fRow2.transform, "IdsToggle",   "IDs",         MetaUiSetKit.BtnKind.Secondary, minHeight: 48);

            // Search row
            var sRow = MetaUiSetKit.Row(body.transform, "SearchRow", 56, 8);
            var search = MetaUiSetKit.SearchBar(sRow.transform, "SearchField", "Search id / colour…");
            var searchVoice = MetaUiSetKit.MetaButton(sRow.transform, "SearchVoice", "Mic", MetaUiSetKit.BtnKind.Secondary, fixedWidth: 96, minHeight: 52);

            // Scroll list → content transform (listContent)
            var scrollRect = MetaUiSetKit.ScrollList(body.transform, "List", out Transform listContentTr, 240);

            // Row template (inactive child cloned per piece)
            var rowTemplate = BuildRowTemplate(P.root.transform);

            // PieceListMetaPanel (+ PieceThumbnailRenderer via RequireComponent) + PanelChrome
            var panel = P.root.AddComponent<PieceListMetaPanel>();
            var pso = new SerializedObject(panel);
            MetaUiSetKit.Wire(pso, "scrollRect",         scrollRect);
            MetaUiSetKit.Wire(pso, "listContent",        listContentTr);
            MetaUiSetKit.Wire(pso, "rowTemplate",        rowTemplate);
            MetaUiSetKit.Wire(pso, "previewPopup",       popup);
            MetaUiSetKit.Wire(pso, "previewTray",        tray);
            MetaUiSetKit.Wire(pso, "stepFilterButton",   stepBtn);
            MetaUiSetKit.Wire(pso, "usedFilterButton",   usedBtn);
            MetaUiSetKit.Wire(pso, "unusedFilterButton", unusedBtn);
            MetaUiSetKit.Wire(pso, "colorFilterButton",  colorBtn);
            MetaUiSetKit.Wire(pso, "colorFilterLabel",   colorLbl);
            MetaUiSetKit.Wire(pso, "sizeFilterButton",   sizeBtn);
            MetaUiSetKit.Wire(pso, "sizeFilterLabel",    sizeLbl);
            MetaUiSetKit.Wire(pso, "searchField",        search);
            MetaUiSetKit.Wire(pso, "searchVoiceButton",  searchVoice);
            MetaUiSetKit.Wire(pso, "idsButton",          idsBtn);
            pso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(panel);

            var chrome = P.root.AddComponent<PanelChrome>();
            var cso = new SerializedObject(chrome);
            MetaUiSetKit.Wire(cso, "panel", P.panel);
            MetaUiSetKit.Wire(cso, "content", body);
            MetaUiSetKit.Wire(cso, "toggleButton", minBtn);
            MetaUiSetKit.Wire(cso, "toggleIcon", minIcon);
            MetaUiSetKit.WireFloat(cso, "titleBarHeight", 96f);
            cso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(chrome);

            Selection.activeGameObject = P.root;
            EditorGUIUtility.PingObject(P.root);
            Debug.Log("[Lego] Piece-list panel (Meta UISet) + 3D preview popup/tray built + wired " +
                      "(PieceListMetaPanel + PanelChrome). Position the list + popup. It self-resolves its " +
                      "steps-root from CompositionRoot at runtime; point its stepSummaryPanel field at a Meta " +
                      "StepSummaryMetaPanel if wanted.");
        }

        // ─────────────────────── Popup (3D-preview window — plain uGUI, as the original) ───────────────────────

        static PiecePreviewPopup BuildPopup(Transform parent)
        {
            var rootGO = new GameObject("LegoPiecePreviewPopupMeta", typeof(RectTransform));
            if (parent != null) rootGO.transform.SetParent(parent, false);
            rootGO.transform.localPosition = new Vector3(0.5f, 0f, 0f);   // sit to the right of the list
            rootGO.transform.localRotation = Quaternion.identity;
            rootGO.transform.localScale = Vector3.one;
            Undo.RegisterCreatedObjectUndo(rootGO, "Build Piece Preview Popup (Meta)");

            // Window canvas (the flat UI)
            var window = MakeCanvas("Window", new Vector2(340, 400), rootGO.transform);
            var windowRT = (RectTransform)window.transform;
            window.AddComponent<CanvasGroup>();
            var wvlg = window.AddComponent<VerticalLayoutGroup>();
            wvlg.padding = new RectOffset(12, 12, 10, 12); wvlg.spacing = 8;
            wvlg.childControlWidth = true; wvlg.childControlHeight = true;
            wvlg.childForceExpandWidth = true; wvlg.childForceExpandHeight = false;
            wvlg.childAlignment = TextAnchor.UpperCenter;

            var hdr = MetaUiSetKit.Row(windowRT, "Header", 40, 8);
            var idText = MetaUiSetKit.Text(hdr.transform, "Id", "—", 16, MetaUiSetKit.Fg, TextAlignmentOptions.Left, FontStyles.Bold);
            var closeBtn = MetaUiSetKit.MetaButton(hdr.transform, "CloseButton", "X", MetaUiSetKit.BtnKind.Borderless, fixedWidth: 52, minHeight: 38);

            var infoRow = MetaUiSetKit.Row(windowRT, "ColorRow", 26, 6);
            var swatch = MetaUiSetKit.Swatch(infoRow.transform, "Swatch", 18);
            var colorName = MetaUiSetKit.Text(infoRow.transform, "ColorName", "—", 13, MetaUiSetKit.FgMuted, TextAlignmentOptions.Left);

            // Drag surface (fills the rest) — swipe-to-rotate. Transparent raycast target.
            var dragGO = new GameObject("PreviewDragSurface", typeof(RectTransform), typeof(Image), typeof(PiecePreviewDragInput));
            dragGO.transform.SetParent(windowRT, false);
            var dragImg = dragGO.GetComponent<Image>();
            dragImg.color = new Color(1f, 1f, 1f, 0.02f); dragImg.raycastTarget = true;
            var dragLE = dragGO.AddComponent<LayoutElement>(); dragLE.flexibleHeight = 1; dragLE.minHeight = 220;
            MetaUiSetKit.Text(dragGO.transform, "Hint", "drag to rotate", 11, new Color(1, 1, 1, 0.18f), TextAlignmentOptions.Bottom);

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
            MetaUiSetKit.WireBool(pvso, "showId", false);
            pvso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(preview);

            // PiecePreviewPopup on the root
            var popup = rootGO.AddComponent<PiecePreviewPopup>();
            var so = new SerializedObject(popup);
            MetaUiSetKit.Wire(so, "root", window);
            MetaUiSetKit.Wire(so, "windowRect", windowRT);
            MetaUiSetKit.Wire(so, "closeButton", closeBtn);
            MetaUiSetKit.Wire(so, "preview", preview);
            MetaUiSetKit.Wire(so, "idText", idText);
            MetaUiSetKit.Wire(so, "colorSwatch", swatch);
            MetaUiSetKit.Wire(so, "colorNameText", colorName);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(popup);

            // Wire the input forwarders to their targets.
            var dso = new SerializedObject(dragGO.GetComponent<PiecePreviewDragInput>());
            MetaUiSetKit.Wire(dso, "target", preview); dso.ApplyModifiedPropertiesWithoutUndo();
            var rso = new SerializedObject(handle.GetComponent<PiecePreviewResizeInput>());
            MetaUiSetKit.Wire(rso, "popup", popup); rso.ApplyModifiedPropertiesWithoutUndo();

            return popup;
        }

        // ─────────────────────── Tray (all-step-pieces popup) ───────────────────────

        static PiecePreviewTray BuildTray(Transform parent)
        {
            // A plain world-scale object (not a UI canvas) — the items are real 3D pieces in metres.
            var go = new GameObject("LegoPiecePreviewTrayMeta");
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, -0.32f, -0.05f);   // below the list, slightly in front
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            Undo.RegisterCreatedObjectUndo(go, "Build Piece Preview Tray (Meta)");

            var items = new GameObject("Items");
            items.transform.SetParent(go.transform, false);
            items.transform.localPosition = Vector3.zero;
            items.transform.localScale = Vector3.one;

            var tray = go.AddComponent<PiecePreviewTray>();
            var so = new SerializedObject(tray);
            MetaUiSetKit.Wire(so, "root", items);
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

            var thumb     = MetaUiSetKit.RawImageCell(go.transform, "Thumb", 52);
            var idText    = MetaUiSetKit.TextCell(go.transform, "Id", "id", 13, MetaUiSetKit.Fg, TextAlignmentOptions.Left, flexible: true);
            var swatch    = MetaUiSetKit.Swatch(go.transform, "Swatch", 16);
            var colorName = MetaUiSetKit.TextCell(go.transform, "ColorName", "—", 12, MetaUiSetKit.FgMuted, TextAlignmentOptions.Left, width: 66);
            var total     = MetaUiSetKit.TextCell(go.transform, "Total", "×0", 13, MetaUiSetKit.Fg, TextAlignmentOptions.Center, width: 40);
            var remaining = MetaUiSetKit.TextCell(go.transform, "Remaining", "left 0", 12, MetaUiSetKit.FgMuted, TextAlignmentOptions.Center, width: 58);

            var row = go.GetComponent<PieceRowItem>();
            var so = new SerializedObject(row);
            MetaUiSetKit.Wire(so, "thumbnailImage", thumb);
            MetaUiSetKit.Wire(so, "idText", idText);
            MetaUiSetKit.Wire(so, "colorSwatch", swatch);
            MetaUiSetKit.Wire(so, "colorNameText", colorName);
            MetaUiSetKit.Wire(so, "totalText", total);
            MetaUiSetKit.Wire(so, "remainingText", remaining);
            MetaUiSetKit.Wire(so, "rowBackground", go.GetComponent<Image>());
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(row);

            go.SetActive(false);   // template — cloned per piece by PieceListMetaPanel
            return go;
        }

        // ─────────────────────── local helper (plain uGUI world canvas for the popup window) ───────────────────────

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
    }
}
