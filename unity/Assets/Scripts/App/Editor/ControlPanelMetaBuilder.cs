using UnityEditor;
using UnityEngine;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the assembly CONTROL panel in the Meta UISet form: Meta's rounded backplate hosting
    /// the hierarchical step counter, a model selector, and Navigation / View / Actions sections of UISet
    /// buttons — with a <see cref="ControlPanelMetaView"/> + <see cref="PanelChrome"/> wired. Parallel to the
    /// plain-uGUI "(uGUI skeleton)" builder, which is left untouched.
    ///
    /// After building: position it. The view self-bootstraps off CompositionRoot.Active (publishes the same
    /// commands the original does) so NO CompositionRoot wiring is required. (The active model NAME fills in on
    /// the first model switch; the counter + everything else work immediately.)
    /// </summary>
    static class ControlPanelMetaBuilder
    {
        [MenuItem("Tools/Lego/Build Control Panel (Meta UISet)")]
        static void Build()
        {
            Transform parent = Selection.activeGameObject != null ? Selection.activeGameObject.transform : null;

            MetaUiSetKit.Panel P = MetaUiSetKit.Backplate("LegoControlPanelMeta", new Vector2(660, 900), parent);
            Undo.RegisterCreatedObjectUndo(P.root, "Build Control Panel (Meta UISet)");
            Transform stack = P.stack;

            // ── Title row + minimize ──
            var header = MetaUiSetKit.Row(stack, "Header", 60, 8);
            MetaUiSetKit.Text(header.transform, "Title", "Assembly controls", MetaUiSetKit.TitleSize,
                              MetaUiSetKit.Fg, TextAlignmentOptions.Left, FontStyles.Bold);
            var minBtn = MetaUiSetKit.MetaButton(header.transform, "MinimizeButton", "–",
                              MetaUiSetKit.BtnKind.Borderless, out TMP_Text minIcon, fixedWidth: 64, minHeight: 52);

            // ── Body (collapsible) ──
            var body = MetaUiSetKit.Body(stack, "Body", flexibleHeight: false);

            // Counter: "step  <cur> / <tot>"
            var counter = MetaUiSetKit.Row(body.transform, "Counter", 54, 6);
            MetaUiSetKit.Text(counter.transform, "StepWord", "step", MetaUiSetKit.CaptionSize,
                              MetaUiSetKit.FgMuted, TextAlignmentOptions.Right);
            var current = MetaUiSetKit.Text(counter.transform, "CurrentStep", "1", MetaUiSetKit.TitleSize,
                              MetaUiSetKit.Fg, TextAlignmentOptions.Center, FontStyles.Bold);
            MetaUiSetKit.Text(counter.transform, "Slash", "/", MetaUiSetKit.LabelSize,
                              MetaUiSetKit.FgMuted, TextAlignmentOptions.Center);
            var total = MetaUiSetKit.Text(counter.transform, "TotalSteps", "—", MetaUiSetKit.LabelSize,
                              MetaUiSetKit.FgMuted, TextAlignmentOptions.Left);

            // Model selector: ‹  <name>  ›   (single angle quotes are in the LiberationSans SDF static atlas)
            MetaUiSetKit.SectionLabel(body.transform, "Model");
            var modelRow = MetaUiSetKit.Row(body.transform, "ModelRow", 56, 8);
            var prevModelBtn = MetaUiSetKit.MetaButton(modelRow.transform, "PrevModelButton", "‹",
                              MetaUiSetKit.BtnKind.Secondary, fixedWidth: 90);
            var modelName    = MetaUiSetKit.Text(modelRow.transform, "ModelName", "—", MetaUiSetKit.LabelSize,
                              MetaUiSetKit.Fg, TextAlignmentOptions.Center, FontStyles.Bold);
            var nextModelBtn = MetaUiSetKit.MetaButton(modelRow.transform, "NextModelButton", "›",
                              MetaUiSetKit.BtnKind.Secondary, fixedWidth: 90);

            // Navigation
            MetaUiSetKit.SectionLabel(body.transform, "Navigation");
            var navRow = MetaUiSetKit.Row(body.transform, "NavRow", 56, 8);
            var prevBtn = MetaUiSetKit.MetaButton(navRow.transform, "PrevButton", "‹  Prev", MetaUiSetKit.BtnKind.Primary);
            var nextBtn = MetaUiSetKit.MetaButton(navRow.transform, "NextButton", "Next  ›", MetaUiSetKit.BtnKind.Primary);

            // View
            MetaUiSetKit.SectionLabel(body.transform, "View");
            var viewRow = MetaUiSetKit.Row(body.transform, "ViewRow", 56, 8);
            var zoomOutBtn = MetaUiSetKit.MetaButton(viewRow.transform, "ZoomOutButton", "Zoom −", MetaUiSetKit.BtnKind.Secondary);
            var zoomInBtn  = MetaUiSetKit.MetaButton(viewRow.transform, "ZoomInButton",  "Zoom +", MetaUiSetKit.BtnKind.Secondary);
            var rotLBtn    = MetaUiSetKit.MetaButton(viewRow.transform, "RotateLeftButton",  "Rot CCW", MetaUiSetKit.BtnKind.Secondary);
            var rotRBtn    = MetaUiSetKit.MetaButton(viewRow.transform, "RotateRightButton", "Rot CW",  MetaUiSetKit.BtnKind.Secondary);

            // Actions
            MetaUiSetKit.SectionLabel(body.transform, "Actions");
            var actRow = MetaUiSetKit.Row(body.transform, "ActionRow", 56, 8);
            var highlightBtn = MetaUiSetKit.MetaButton(actRow.transform, "HighlightButton", "Highlight", MetaUiSetKit.BtnKind.Secondary);
            var checkBtn  = MetaUiSetKit.MetaButton(actRow.transform, "CheckButton",  "Check",     MetaUiSetKit.BtnKind.Primary);
            var replayBtn = MetaUiSetKit.MetaButton(actRow.transform, "ReplayButton", "Replay",    MetaUiSetKit.BtnKind.Secondary);
            var reverseBtn = MetaUiSetKit.MetaButton(actRow.transform, "ReverseButton", "Reverse",  MetaUiSetKit.BtnKind.Secondary);

            // Board (ArUco)
            MetaUiSetKit.SectionLabel(body.transform, "Board");
            var boardRow = MetaUiSetKit.Row(body.transform, "BoardRow", 56, 8);
            var recenterBtn = MetaUiSetKit.MetaButton(boardRow.transform, "RecenterButton", "Recenter", MetaUiSetKit.BtnKind.Secondary);

            // Study (baseline mode toggle) — blinded label flips to "Set: B" while active
            MetaUiSetKit.SectionLabel(body.transform, "Study");
            var studyRow = MetaUiSetKit.Row(body.transform, "StudyRow", 56, 8);
            var baselineBtn = MetaUiSetKit.MetaButton(studyRow.transform, "BaselineButton", "Set: A", MetaUiSetKit.BtnKind.Secondary);

            // ── ControlPanelMetaView + auto-wire ──
            var view = P.root.AddComponent<ControlPanelMetaView>();
            var so = new SerializedObject(view);
            MetaUiSetKit.Wire(so, "nextStepButton",            nextBtn);
            MetaUiSetKit.Wire(so, "prevStepButton",            prevBtn);
            MetaUiSetKit.Wire(so, "zoomInButton",              zoomInBtn);
            MetaUiSetKit.Wire(so, "zoomOutButton",             zoomOutBtn);
            MetaUiSetKit.Wire(so, "rotateLeftButton",          rotLBtn);
            MetaUiSetKit.Wire(so, "rotateRightButton",         rotRBtn);
            MetaUiSetKit.Wire(so, "highlightButton",           highlightBtn);
            MetaUiSetKit.Wire(so, "checkButton",               checkBtn);
            MetaUiSetKit.Wire(so, "replayLastAnimationButton", replayBtn);
            MetaUiSetKit.Wire(so, "reverseButton",             reverseBtn);
            MetaUiSetKit.Wire(so, "recenterButton",            recenterBtn);
            MetaUiSetKit.Wire(so, "baselineButton",            baselineBtn);
            MetaUiSetKit.Wire(so, "prevModelButton",           prevModelBtn);
            MetaUiSetKit.Wire(so, "nextModelButton",           nextModelBtn);
            MetaUiSetKit.Wire(so, "modelNameText",             modelName);
            MetaUiSetKit.Wire(so, "currentStepText",           current);
            MetaUiSetKit.Wire(so, "totalStepsText",            total);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(view);

            // ── PanelChrome (minimize) + auto-wire ──
            var chrome = P.root.AddComponent<PanelChrome>();
            var cso = new SerializedObject(chrome);
            MetaUiSetKit.Wire(cso, "panel",        P.panel);
            MetaUiSetKit.Wire(cso, "content",      body);
            MetaUiSetKit.Wire(cso, "toggleButton", minBtn);
            MetaUiSetKit.Wire(cso, "toggleIcon",   minIcon);
            MetaUiSetKit.WireFloat(cso, "titleBarHeight", 96f);
            cso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(chrome);

            Selection.activeGameObject = P.root;
            EditorGUIUtility.PingObject(P.root);
            Debug.Log("[Lego] Control panel (Meta UISet) built + wired (ControlPanelMetaView + PanelChrome). It " +
                      "self-bootstraps off CompositionRoot.Active — no CompositionRoot wiring needed. Re-skin is " +
                      "independent of the original uGUI control panel.");
        }
    }
}
