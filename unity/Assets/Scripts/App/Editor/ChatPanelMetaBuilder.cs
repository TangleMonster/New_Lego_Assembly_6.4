using UnityEditor;
using UnityEngine;
using TMPro;
using Lego.Presentation;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the CHAT panel in the Meta UISet form (the <c>ContentRoot.prefab</c> look): Meta's
    /// rounded <c>EmptyUIBackplateWithCanvas</c> (world-space canvas + ISDK poke baked in) hosting a minimize
    /// title row, a screenshot preview, a scrollable reply, a UISet text input + voice/screenshot/send buttons —
    /// with a <see cref="ChatPanelMetaView"/> + <see cref="PanelChrome"/> wired. Parallel to the plain-uGUI
    /// "(uGUI skeleton)" builder, which is left untouched.
    ///
    /// After building: position it where you want. The view self-resolves the VLM gateway / ScreenshotCapture /
    /// VoiceController at runtime, so NO CompositionRoot wiring is required.
    /// </summary>
    static class ChatPanelMetaBuilder
    {
        [MenuItem("Tools/Lego/Build Chat Panel (Meta UISet)")]
        static void Build()
        {
            Transform parent = Selection.activeGameObject != null ? Selection.activeGameObject.transform : null;

            MetaUiSetKit.Panel P = MetaUiSetKit.Backplate("LegoChatPanelMeta", new Vector2(620, 860), parent);
            Undo.RegisterCreatedObjectUndo(P.root, "Build Chat Panel (Meta UISet)");
            Transform stack = P.stack;

            // ── Title row (always visible; PanelChrome collapses the Body below it) ──
            // The listen toggle lives here so the always-on wake-word switch stays reachable even when the
            // chat body is minimized.
            var header = MetaUiSetKit.Row(stack, "Header", 60, 8);
            MetaUiSetKit.Text(header.transform, "Title", "Chat", MetaUiSetKit.TitleSize, MetaUiSetKit.Fg,
                              TextAlignmentOptions.Left, FontStyles.Bold);
            var listenBtn = MetaUiSetKit.MetaButton(header.transform, "ListenToggleButton", "Listen ON",
                              MetaUiSetKit.BtnKind.Primary, out TMP_Text listenLbl, fixedWidth: 160, minHeight: 52);
            var minBtn = MetaUiSetKit.MetaButton(header.transform, "MinimizeButton", "–",
                              MetaUiSetKit.BtnKind.Borderless, out TMP_Text minIcon, fixedWidth: 64, minHeight: 52);

            // ── Body (the collapsible content) ──
            var body = MetaUiSetKit.Body(stack, "Body", flexibleHeight: true);
            var preview  = MetaUiSetKit.RawImagePanel(body.transform, "ScreenshotPreview", 180);
            var response = MetaUiSetKit.ScrollText(body.transform, "Response", "AI replies appear here.", 200);
            var status   = MetaUiSetKit.Text(body.transform, "Status", "Ready", MetaUiSetKit.CaptionSize,
                              MetaUiSetKit.FgMuted, TextAlignmentOptions.Left);
            MetaUiSetKit.FixedHeight(status.gameObject, 22);

            var inputRow = MetaUiSetKit.Row(body.transform, "InputRow", 64, 8);
            var input    = MetaUiSetKit.TextInput(inputRow.transform, "ChatInput", "Ask about this step…");
            var voiceBtn = MetaUiSetKit.MetaButton(inputRow.transform, "VoiceButton", "Voice",
                              MetaUiSetKit.BtnKind.Secondary, out TMP_Text voiceLbl, fixedWidth: 120, minHeight: 56);

            var actionRow = MetaUiSetKit.Row(body.transform, "ActionRow", 60, 8);
            var shotBtn   = MetaUiSetKit.MetaButton(actionRow.transform, "ScreenshotButton", "Screenshot",
                              MetaUiSetKit.BtnKind.Secondary, minHeight: 52);
            var sendBtn   = MetaUiSetKit.MetaButton(actionRow.transform, "SendButton", "Send",
                              MetaUiSetKit.BtnKind.Primary, minHeight: 52);

            // ── ChatPanelMetaView + auto-wire ──
            var view = P.root.AddComponent<ChatPanelMetaView>();
            var vso = new SerializedObject(view);
            MetaUiSetKit.Wire(vso, "chatInputField",    input);
            MetaUiSetKit.Wire(vso, "chatOutputText",    response);
            MetaUiSetKit.Wire(vso, "sendChatButton",    sendBtn);
            MetaUiSetKit.Wire(vso, "screenshotButton",  shotBtn);
            MetaUiSetKit.Wire(vso, "screenshotPreview", preview);
            MetaUiSetKit.Wire(vso, "voiceButton",       voiceBtn);
            MetaUiSetKit.Wire(vso, "voiceButtonLabel",  voiceLbl);
            MetaUiSetKit.Wire(vso, "listenToggleButton", listenBtn);
            MetaUiSetKit.Wire(vso, "listenToggleLabel",  listenLbl);
            MetaUiSetKit.Wire(vso, "statusText",        status);
            vso.ApplyModifiedPropertiesWithoutUndo();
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
            Debug.Log("[Lego] Chat panel (Meta UISet) built + wired (ChatPanelMetaView + PanelChrome). It " +
                      "self-resolves the VLM gateway / ScreenshotCapture / VoiceController at runtime — just " +
                      "position it. No CompositionRoot wiring needed.");
        }
    }
}
