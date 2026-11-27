using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace Lego.EditorTools
{
    /// <summary>
    /// Shared construction kit for the "(Meta UISet)" panel builders — the Meta-XR-Interaction-SDK styled
    /// re-skin of the Lego panels (the form used by <c>Assets/Resources/ContentRoot.prefab</c>).
    ///
    /// It instantiates Meta's UISet building-block prefabs <b>by GUID</b> (robust against the package-cache
    /// hash / path changing on upgrade) and hands back the inner <see cref="Button"/> / <see cref="TMP_Text"/>
    /// / <see cref="TMP_InputField"/> so a builder can wire them into a view exactly like the plain-uGUI
    /// builders did. The world-space panel container is Meta's <c>EmptyUIBackplateWithCanvas</c>, which already
    /// bundles a correctly-scaled (0.0005) world-space Canvas + a rounded <c>UIBackplate</c> + an
    /// <c>ISDK_PokeInteraction</c> — so the re-skinned panels get correct-scale VR poke for free (no separate
    /// PokeCanvasWizard run, and none of the oversized-surface pitfalls of hand-rolled canvases).
    ///
    /// Every Meta helper degrades to a plain-uGUI equivalent if its prefab can't be loaded, so a builder never
    /// hard-fails when the UISet sample isn't present — it just looks like the original skeleton instead.
    /// </summary>
    public static class MetaUiSetKit
    {
        // ── UISet prefab GUIDs (com.meta.xr.sdk.interaction v201 · Runtime/Sample/Objects/UISet/Prefabs) ──
        public const string GuidBackplate     = "6b196de96e7d16b4297c1980179ae439"; // Backplate/EmptyUIBackplateWithCanvas
        public const string GuidPrimaryBtn    = "708bb04189b8488418aa725e7f94bbe8"; // …/UnityUIButtonBased/PrimaryButton_IconAndLabel_UnityUIButton
        public const string GuidSecondaryBtn  = "b9b87f4caa5968745bb0a1ee2a51f575"; // SecondaryButton_IconAndLabel_UnityUIButton
        public const string GuidBorderlessBtn = "abce30a9cdfe4c94d807e69d718db55a"; // BorderlessButton_IconAndLabel_UnityUIButton
        public const string GuidDestructiveBtn= "7b4b3ab309753d842ba0a79751aa1fb8"; // DestructiveButton_IconAndLabel_UnityUIButton
        public const string GuidTextInput     = "ac2e09824bbe6da42bff68e86401d411"; // TextInputField/TextInputField
        public const string GuidSearchBar     = "5ddd833ecd00ce04f8de4e62992cab33"; // TextInputField/SearchBar

        // Child paths inside the pill-button prefabs (identical across Primary/Secondary/Borderless/Destructive).
        const string BtnLabelPath = "Content/Background/Elements/Text/Label";
        const string BtnIconPath  = "Content/Background/Elements/Icon";
        // The TMP_InputField lives on this child of the TextInputField / SearchBar prefabs.
        const string InputFieldChild = "TextField";

        // ── Look: ContentRoot's type ramp (white α 0.902) scaled for a hand-sized panel on the 0.0005 canvas ──
        public const float TitleSize   = 30f;
        public const float SectionSize = 22f;
        public const float LabelSize   = 16f;
        public const float BodySize    = 14f;
        public const float CaptionSize = 12f;

        public static readonly Color Fg      = new Color(1f, 1f, 1f, 0.902f);     // primary label
        public static readonly Color FgMuted = new Color(1f, 1f, 1f, 0.55f);      // captions / hints
        public static readonly Color LineCol = new Color(1f, 1f, 1f, 0.902f);     // HorizontalLine divider
        public static readonly Color Field   = new Color(1f, 1f, 1f, 0.06f);      // scroll / input backing
        public static readonly Color PanelBg = new Color(0.11f, 0.17f, 0.20f, 1f);// fallback backplate tint
        public static readonly Color BtnNeutral = new Color(1f, 1f, 1f, 0.10f);   // fallback button bg
        public static readonly Color BtnAccent  = new Color(0.20f, 0.45f, 0.85f, 1f);

        public enum BtnKind { Primary, Secondary, Borderless, Destructive }

        /// <summary>The pieces of a built backplate a builder needs: the world root, the RectTransform
        /// PanelChrome should resize on minimize (the rounded card), and the vertical content stack to add
        /// rows into.</summary>
        public struct Panel
        {
            public GameObject root;       // the world-space object to parent / position / select
            public RectTransform panel;   // the rounded card rect (PanelChrome.panel)
            public Transform stack;        // VerticalLayoutGroup content parent (add Header + Body here)
        }

        // ─────────────────────────── Backplate (world-space panel container) ───────────────────────────

        /// <summary>
        /// Instantiate Meta's <c>EmptyUIBackplateWithCanvas</c>, resize it to <paramref name="designSize"/>
        /// (design px on the 0.0005 canvas → metres), and inject a padded VerticalLayoutGroup content stack
        /// inside the rounded backplate. Falls back to a plain world-space canvas if the prefab is missing.
        /// </summary>
        public static Panel Backplate(string name, Vector2 designSize, Transform parent)
        {
            GameObject prefab = LoadPrefab(GuidBackplate);
            if (prefab == null) return FallbackBackplate(name, designSize, parent);

            var root = (GameObject)Object.Instantiate(prefab, parent, false);
            // Unpack so the whole hierarchy is plain, freely-editable scene objects (no prefab-override churn
            // when we restructure the inner layout) while keeping every ISDK component intact.
            root.name = name;

            Canvas canvas = root.GetComponentInChildren<Canvas>(true);
            if (canvas == null) { Object.DestroyImmediate(root); return FallbackBackplate(name, designSize, parent); }

            var canvasRoot = (RectTransform)canvas.transform;
            // Stop CanvasRoot's own layout group from re-positioning the backplate, then size it.
            StripLayout(canvasRoot.gameObject);
            canvasRoot.sizeDelta = designSize;

            Transform uiBackplate = canvasRoot.Find("UIBackplate");
            if (uiBackplate == null) { Object.DestroyImmediate(root); return FallbackBackplate(name, designSize, parent); }

            var cardRT = (RectTransform)uiBackplate;
            StripLayout(uiBackplate.gameObject);                 // drop the prefab's HorizontalLayoutGroup
            cardRT.anchorMin = cardRT.anchorMax = new Vector2(0.5f, 0.5f);
            cardRT.pivot = new Vector2(0.5f, 0.5f);
            cardRT.sizeDelta = designSize;
            cardRT.anchoredPosition = Vector2.zero;
            // Any pre-existing children (the gradient overlay) stay as free-anchored backing — make sure no
            // future layout group lays them out.
            for (int i = 0; i < cardRT.childCount; i++)
            {
                var le = Ensure<LayoutElement>(cardRT.GetChild(i).gameObject);
                le.ignoreLayout = true;
            }

            // Content stack: stretch-fills the card, carries the section-style VerticalLayoutGroup.
            var stackGO = new GameObject("Stack", typeof(RectTransform));
            var stackRT = (RectTransform)stackGO.transform;
            stackRT.SetParent(cardRT, false);
            stackRT.anchorMin = Vector2.zero; stackRT.anchorMax = Vector2.one;
            stackRT.offsetMin = Vector2.zero; stackRT.offsetMax = Vector2.zero;
            var vlg = stackGO.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(24, 24, 18, 18);
            vlg.spacing = 10;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;

            return new Panel { root = root, panel = cardRT, stack = stackGO.transform };
        }

        static Panel FallbackBackplate(string name, Vector2 designSize, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler),
                                    typeof(GraphicRaycaster), typeof(Image));
            go.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var rt = (RectTransform)go.transform;
            if (parent != null) rt.SetParent(parent, false);
            rt.sizeDelta = designSize;
            rt.localScale = Vector3.one * 0.001f;
            rt.anchoredPosition3D = Vector3.zero;
            rt.localRotation = Quaternion.identity;
            go.GetComponent<Image>().color = PanelBg;
            var vlg = go.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(16, 16, 14, 16); vlg.spacing = 8;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;
            return new Panel { root = go, panel = rt, stack = go.transform };
        }

        // ─────────────────────────── Buttons (UISet pill prefabs) ───────────────────────────

        /// <summary>Instantiate a UISet pill button, set its label, hide its icon, and add a row LayoutElement.
        /// Returns the root <see cref="Button"/> (onClick is empty on the prefab, ready for AddListener).</summary>
        public static Button MetaButton(Transform parent, string name, string label, BtnKind kind,
                                        out TMP_Text labelTmp, float fixedWidth = 0f, float minHeight = 40f)
        {
            GameObject prefab = LoadPrefab(GuidOf(kind));
            if (prefab == null)
            {
                Button fb = FallbackButton(parent, name, label, kind, out labelTmp, fixedWidth, minHeight);
                return fb;
            }

            var go = (GameObject)Object.Instantiate(prefab, parent, false);
            go.name = name;

            Button btn = go.GetComponent<Button>();
            labelTmp = FindTmp(go.transform, BtnLabelPath);
            if (labelTmp != null) labelTmp.text = label;

            Transform icon = go.transform.Find(BtnIconPath);
            if (icon != null) icon.gameObject.SetActive(false);   // labels-only buttons

            var le = Ensure<LayoutElement>(go);
            le.minHeight = minHeight; le.preferredHeight = minHeight;
            if (fixedWidth > 0f) { le.minWidth = fixedWidth; le.preferredWidth = fixedWidth; le.flexibleWidth = 0; }
            else le.flexibleWidth = 1;
            return btn;
        }

        /// <summary>Label-discarding overload.</summary>
        public static Button MetaButton(Transform parent, string name, string label, BtnKind kind,
                                        float fixedWidth = 0f, float minHeight = 40f)
            => MetaButton(parent, name, label, kind, out _, fixedWidth, minHeight);

        static Button FallbackButton(Transform parent, string name, string label, BtnKind kind,
                                     out TMP_Text labelTmp, float fixedWidth, float minHeight)
        {
            Color bg = kind == BtnKind.Primary ? BtnAccent
                     : kind == BtnKind.Destructive ? new Color(0.70f, 0.20f, 0.20f, 1f)
                     : BtnNeutral;
            Color fg = kind == BtnKind.Primary || kind == BtnKind.Destructive ? Color.white : Fg;
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = bg;
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = minHeight; le.preferredHeight = minHeight;
            if (fixedWidth > 0f) { le.minWidth = fixedWidth; le.preferredWidth = fixedWidth; le.flexibleWidth = 0; }
            else le.flexibleWidth = 1;
            labelTmp = Text(go.transform, "Label", label, BodySize, fg, TextAlignmentOptions.Center, FontStyles.Bold);
            return go.GetComponent<Button>();
        }

        static string GuidOf(BtnKind k) => k switch
        {
            BtnKind.Primary     => GuidPrimaryBtn,
            BtnKind.Secondary   => GuidSecondaryBtn,
            BtnKind.Borderless  => GuidBorderlessBtn,
            BtnKind.Destructive => GuidDestructiveBtn,
            _                   => GuidSecondaryBtn,
        };

        // ─────────────────────────── Text input / search ───────────────────────────

        /// <summary>Instantiate the UISet <c>TextInputField</c>, set its placeholder, and return the inner
        /// <see cref="TMP_InputField"/> (its text/placeholder/viewport are pre-wired in the prefab).</summary>
        public static TMP_InputField TextInput(Transform parent, string name, string placeholder, float minHeight = 56f)
            => InputFromPrefab(GuidTextInput, parent, name, placeholder, minHeight);

        /// <summary>Instantiate the UISet <c>SearchBar</c> (pill, search-glass icon) and return its
        /// <see cref="TMP_InputField"/>.</summary>
        public static TMP_InputField SearchBar(Transform parent, string name, string placeholder, float minHeight = 50f)
            => InputFromPrefab(GuidSearchBar, parent, name, placeholder, minHeight);

        static TMP_InputField InputFromPrefab(string guid, Transform parent, string name, string placeholder, float minHeight)
        {
            GameObject prefab = LoadPrefab(guid);
            if (prefab == null) return FallbackInput(parent, name, placeholder, minHeight);

            var go = (GameObject)Object.Instantiate(prefab, parent, false);
            go.name = name;

            TMP_InputField input = go.GetComponentInChildren<TMP_InputField>(true);
            Transform field = go.transform.Find(InputFieldChild);
            if (input == null && field != null) input = field.GetComponent<TMP_InputField>();

            if (input != null)
            {
                var ph = input.placeholder as TMP_Text;
                if (ph != null) ph.text = placeholder;
                input.text = string.Empty;
            }

            var le = Ensure<LayoutElement>(go);
            le.minHeight = minHeight; le.preferredHeight = minHeight; le.flexibleWidth = 1;
            // The UISet prefab's internal layout reports the (non-wrapping) text's width as its own
            // min/preferred width, so long input would widen the field and push row siblings off the
            // panel. Clamp both here (LayoutElement priority 1 beats the prefab's layout group) — the
            // field then sizes purely by flexibleWidth and the text scrolls inside its viewport.
            le.minWidth = 120; le.preferredWidth = 120; le.layoutPriority = 2;
            return input;
        }

        static TMP_InputField FallbackInput(Transform parent, string name, string placeholder, float minHeight)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = Field;
            var le = go.AddComponent<LayoutElement>(); le.flexibleWidth = 1; le.minHeight = minHeight;

            var input = go.GetComponent<TMP_InputField>();
            var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
            area.transform.SetParent(go.transform, false);
            var areaRT = (RectTransform)area.transform;
            areaRT.anchorMin = Vector2.zero; areaRT.anchorMax = Vector2.one;
            areaRT.offsetMin = new Vector2(10, 6); areaRT.offsetMax = new Vector2(-10, -6);
            var ph = Text(area.transform, "Placeholder", placeholder, BodySize, FgMuted, TextAlignmentOptions.Left);
            ph.fontStyle = FontStyles.Italic;
            var txt = Text(area.transform, "Text", string.Empty, BodySize, Fg, TextAlignmentOptions.Left);
            input.textViewport = areaRT; input.textComponent = txt; input.placeholder = ph;
            input.lineType = TMP_InputField.LineType.SingleLine;
            if (txt.font != null) input.fontAsset = txt.font;
            input.pointSize = BodySize; input.text = string.Empty;
            return input;
        }

        // ─────────────────────────── Layout / text primitives ───────────────────────────

        public static GameObject Row(Transform parent, string name, float height, float spacing)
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

        public static GameObject Body(Transform parent, string name, bool flexibleHeight)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var vlg = go.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 8;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;
            var le = go.AddComponent<LayoutElement>();
            if (flexibleHeight) le.flexibleHeight = 1;
            return go;
        }

        /// <summary>ContentRoot section header: a SectionTitleLabel (TMP @ SectionSize) + a 1-px HorizontalLine.</summary>
        public static void SectionLabel(Transform parent, string text)
        {
            var t = Text(parent, text + "Label", text, SectionSize, Fg, TextAlignmentOptions.Left);
            FixedHeight(t.gameObject, SectionSize + 6f);
            HorizontalLine(parent);
        }

        public static Image HorizontalLine(Transform parent)
        {
            var go = new GameObject("HorizontalLine", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = LineCol;
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = 1; le.preferredHeight = 1; le.flexibleWidth = 1;
            return go.GetComponent<Image>();
        }

        public static void FixedHeight(GameObject go, float h)
        {
            var le = Ensure<LayoutElement>(go);
            le.minHeight = h; le.preferredHeight = h;
        }

        /// <summary>A stretch-anchored TMP label (fills its slot). For free labels inside a layout, the parent
        /// layout group sizes the slot.</summary>
        public static TextMeshProUGUI Text(Transform parent, string name, string content, float size, Color color,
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
            tmp.raycastTarget = false;
            return tmp;
        }

        /// <summary>A fixed/flexible-width TMP cell (for row layouts), no-wrap with ellipsis.</summary>
        public static TextMeshProUGUI TextCell(Transform parent, string name, string content, float size, Color color,
                                               TextAlignmentOptions align, bool flexible = false, float width = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = content; tmp.fontSize = size; tmp.color = color; tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.NoWrap; tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            var le = go.AddComponent<LayoutElement>();
            if (flexible) le.flexibleWidth = 1;
            else if (width > 0f) { le.minWidth = width; le.preferredWidth = width; le.flexibleWidth = 0; }
            return tmp;
        }

        public static RawImage RawImagePanel(Transform parent, string name, float height)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height; le.preferredHeight = height;
            go.GetComponent<RawImage>().color = new Color(0.16f, 0.16f, 0.2f, 1f);
            return go.GetComponent<RawImage>();
        }

        public static RawImage RawImageCell(Transform parent, string name, float w)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minWidth = w; le.preferredWidth = w; le.minHeight = w; le.preferredHeight = w; le.flexibleWidth = 0;
            go.GetComponent<RawImage>().color = new Color(0.16f, 0.16f, 0.2f, 1f);
            return go.GetComponent<RawImage>();
        }

        public static Image Swatch(Transform parent, string name, float w)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minWidth = w; le.preferredWidth = w; le.minHeight = w; le.preferredHeight = w; le.flexibleWidth = 0;
            go.GetComponent<Image>().color = Color.white;
            return go.GetComponent<Image>();
        }

        // ─────────────────────────── Scrolling regions (plain uGUI, Field-tinted) ───────────────────────────

        /// <summary>A masked, vertically-scrolling TMP block (chat reply / instruction text). Returns the TMP.</summary>
        public static TextMeshProUGUI ScrollText(Transform parent, string name, string initial, float minHeight)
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
            vpRT.offsetMin = new Vector2(12, 10); vpRT.offsetMax = new Vector2(-12, -10);
            vp.GetComponent<Image>().color = new Color(0, 0, 0, 0.001f);

            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(vp.transform, false);
            var cRT = (RectTransform)content.transform;
            cRT.anchorMin = new Vector2(0f, 1f); cRT.anchorMax = new Vector2(1f, 1f); cRT.pivot = new Vector2(0.5f, 1f);
            cRT.offsetMin = Vector2.zero; cRT.offsetMax = Vector2.zero;
            content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var tmp = content.AddComponent<TextMeshProUGUI>();
            tmp.text = initial; tmp.fontSize = BodySize; tmp.color = Fg;
            tmp.alignment = TextAlignmentOptions.TopLeft; tmp.textWrappingMode = TextWrappingModes.Normal;

            scroll.viewport = vpRT; scroll.content = cRT;
            return tmp;
        }

        /// <summary>A masked, vertically-scrolling list with a VerticalLayoutGroup content (rows go here).</summary>
        public static ScrollRect ScrollList(Transform parent, string name, out Transform content, float minHeight)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = Field;
            var le = go.AddComponent<LayoutElement>(); le.flexibleHeight = 1; le.minHeight = minHeight;

            var scroll = go.GetComponent<ScrollRect>();
            scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 26;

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
            contentGO.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = vpRT; scroll.content = cRT;
            content = contentGO.transform;
            return scroll;
        }

        // ─────────────────────────── Wiring + asset helpers ───────────────────────────

        /// <summary>SerializedObject field-set with a clear warning if the field name drifted.</summary>
        public static void Wire(SerializedObject so, string field, UnityEngine.Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.objectReferenceValue = value;
            else Debug.LogWarning($"[MetaUiSetKit] serialized field '{field}' not found on {so.targetObject?.GetType().Name}.");
        }

        public static void WireBool(SerializedObject so, string field, bool value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.boolValue = value;
        }

        public static void WireFloat(SerializedObject so, string field, float value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.floatValue = value;
        }

        static GameObject LoadPrefab(string guid)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path)) return null;
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        /// <summary>GetComponent-or-AddComponent that respects Unity's overridden null (avoids the
        /// <c>?? AddComponent</c> fake-null footgun where a missing component slips through unwired).</summary>
        static T Ensure<T>(GameObject go) where T : Component
        {
            T c = go.GetComponent<T>();
            return c != null ? c : go.AddComponent<T>();
        }

        static void StripLayout(GameObject go)
        {
            var hlg = go.GetComponent<HorizontalLayoutGroup>(); if (hlg != null) Object.DestroyImmediate(hlg);
            var vlg = go.GetComponent<VerticalLayoutGroup>();   if (vlg != null) Object.DestroyImmediate(vlg);
        }

        static TMP_Text FindTmp(Transform root, string path)
        {
            Transform t = root.Find(path);
            if (t != null) { var tmp = t.GetComponent<TMP_Text>(); if (tmp != null) return tmp; }
            // Fallback: first active TMP (Subtitle is inactive in the prefabs, so this is the Label).
            return root.GetComponentInChildren<TMP_Text>(false);
        }
    }
}
