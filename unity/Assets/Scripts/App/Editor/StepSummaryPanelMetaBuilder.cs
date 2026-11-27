using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the STEP-SUMMARY panel in the Meta UISet form: Meta's rounded backplate hosting a
    /// minimize title row and a scrollable per-step instruction block (GET /instructions/{step}) — with a
    /// persistent <see cref="StepSummaryMetaPanel"/> + a <see cref="PanelChrome"/> wired. Parallel to the
    /// plain-uGUI "(uGUI skeleton)" builder, left untouched. The per-step pieces list was removed (the piece
    /// list panel already shows the current step's pieces), so this panel is instruction-only.
    ///
    /// After building: position it and make sure the server has the /instructions route. No CompositionRoot
    /// wiring is needed — it self-subscribes via CompositionRoot.Active.
    /// </summary>
    static class StepSummaryPanelMetaBuilder
    {
        [MenuItem("Tools/Lego/Build Step Summary Panel (Meta UISet)")]
        static void Build()
        {
            Transform parent = Selection.activeGameObject != null ? Selection.activeGameObject.transform : null;

            MetaUiSetKit.Panel P = MetaUiSetKit.Backplate("LegoStepSummaryPanelMeta", new Vector2(580, 780), parent);
            Undo.RegisterCreatedObjectUndo(P.root, "Build Step Summary Panel (Meta UISet)");
            Transform stack = P.stack;

            // Explicit null check (NOT ??): GetComponent can return a Unity "fake-null" that the ?? operator
            // treats as non-null, leaving canvasGroup unwired.
            var canvasGroup = P.root.GetComponent<CanvasGroup>();
            if (canvasGroup == null) canvasGroup = P.root.AddComponent<CanvasGroup>();

            // Title row: step label + minimize
            var header = MetaUiSetKit.Row(stack, "Header", 60, 8);
            var stepLabel = MetaUiSetKit.Text(header.transform, "StepLabel", "Step 1", MetaUiSetKit.TitleSize,
                              MetaUiSetKit.Fg, TextAlignmentOptions.Left, FontStyles.Bold);
            var minBtn = MetaUiSetKit.MetaButton(header.transform, "MinimizeButton", "–",
                              MetaUiSetKit.BtnKind.Borderless, out TMP_Text minIcon, fixedWidth: 64, minHeight: 52);

            // Body
            var body = MetaUiSetKit.Body(stack, "Body", flexibleHeight: true);
            var instruction = MetaUiSetKit.ScrollText(body.transform, "Instruction", "Step instructions appear here.", 200);

            // StepSummaryMetaPanel (persistent)
            var panel = P.root.AddComponent<StepSummaryMetaPanel>();
            var pso = new SerializedObject(panel);
            MetaUiSetKit.Wire(pso, "canvasGroup",     canvasGroup);
            MetaUiSetKit.Wire(pso, "stepLabel",       stepLabel);
            MetaUiSetKit.Wire(pso, "instructionText", instruction);
            MetaUiSetKit.WireBool(pso, "persistent", true);
            MetaUiSetKit.WireFloat(pso, "displayDuration", 0f);
            pso.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(panel);

            // PanelChrome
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
            Debug.Log("[Lego] Step-summary panel (Meta UISet) built + wired (StepSummaryMetaPanel + PanelChrome). " +
                      "Next: position it and ensure the server's /instructions route is up.");
        }
    }
}
