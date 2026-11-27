using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Core.Ports;
using Lego.Composition;
using Lego.Infrastructure;
using Lego.Study;

namespace Lego.Presentation
{
    /// <summary>
    /// META-UISET re-skin of <see cref="ChatPanelView"/> — a parallel, fully independent copy so the original
    /// (and its CompositionRoot wiring) stays untouched. Same low-latency chat model: a screenshot button stores
    /// a metacam frame server-side, then a text-only Send lets the VLM read that stored frame; plus tap-to-toggle
    /// voice dictation.
    ///
    /// Unlike the original (which is Init'd by CompositionRoot), this copy ALSO SELF-BOOTSTRAPS: if no
    /// <see cref="Init"/> call arrives it finds the scene VLM gateway itself and tracks the current server step
    /// from the bus — so it can be dropped into the scene with ZERO CompositionRoot changes. (Init is still
    /// honoured for parity if you prefer to wire it explicitly.)
    /// </summary>
    public sealed class ChatPanelMetaView : MonoBehaviour
    {
        [Header("Chat")]
        [SerializeField] private TMP_InputField chatInputField;
        [SerializeField] private TMP_Text chatOutputText;
        [SerializeField] private Button sendChatButton;

        [Header("Screenshot")]
        [Tooltip("TOGGLES screenshot mode — the SAME modal aiming state the two-hand fist enters (viewfinder " +
                 "shows; then capture/verify/exit). Press again to leave. It no longer grabs a frame on the spot.")]
        [SerializeField] private Button screenshotButton;
        [Tooltip("Shows the most recent capture so the user can see what the VLM will read.")]
        [SerializeField] private RawImage screenshotPreview;
        [Tooltip("Centered hint shown OVER the preview before the first capture (auto-created at runtime if left " +
                 "empty). Explains a screenshot is needed to verify; hidden once any frame is captured.")]
        [SerializeField] private TMP_Text screenshotPreviewPlaceholder;
        [Tooltip("Scene ScreenshotCapture component. Auto-found at Init if left empty.")]
        [SerializeField] private ScreenshotCapture screenshotCapture;
        [Tooltip("Gesture router — the screenshot button toggles screenshot mode through it (the same mode the " +
                 "two-hand fist enters), so button and gesture drive ONE state. Auto-found at Init if left empty.")]
        [SerializeField] private MicrogestureCommandRouter screenshotRouter;

        [Header("Verify")]
        [Tooltip("Sends the ALREADY-CAPTURED screenshot straight to the placement check — no aim, no viewfinder, " +
                 "does NOT open screenshot mode. Requires a capture first (Screenshot button or a gesture), so it " +
                 "stays disabled until a frame exists and while a request is in flight.")]
        [SerializeField] private Button verifyButton;

        [Header("Voice")]
        [Tooltip("Tap to start dictation, tap again to stop — the transcript is appended to the input field.")]
        [SerializeField] private Button voiceButton;
        [Tooltip("Optional label on the voice button (toggles Voice ↔ Stop).")]
        [SerializeField] private TMP_Text voiceButtonLabel;
        [Tooltip("Scene VoiceController. Auto-found at Init if left empty.")]
        [SerializeField] private VoiceController voiceController;
        [Tooltip("Toggles the always-on wake-word listener on/off (global \"Hey lego\" listening).")]
        [SerializeField] private Button listenToggleButton;
        [Tooltip("Label on the listen toggle — shows Listen ON / Listen OFF.")]
        [SerializeField] private TMP_Text listenToggleLabel;

        [Header("Status")]
        [SerializeField] private TMP_Text statusText;

        IVlmGateway _vlm;
        StepState _step;
        int _serverStep = 1;          // tracked from the bus when self-bootstrapped (no StepState handed in)
        IDisposable _stepSub;
        IDisposable _busySub;
        bool _inited;
        bool _busy;              // last AssistantBusyChanged — combined with the text/frame checks to gate the buttons
        // True while an UNCONSUMED capture is stored server-side (mirrors VerifyAimController): set on any successful
        // capture, cleared when a VLM round-trip finishes (server drops last_image_bytes) or the step changes (the
        // held frame shows a different step's build). Gates the Verify button — Verify needs a frame, never aims.
        bool _hasFreshFrame;

        // Shown in the reply box while ANY VLM round-trip is awaited (chat OR image verify) — see OnBusyChanged.
        const string ThinkingText = "Thinking …";

        // Centered over the preview until the first capture: states a screenshot is required to verify and that the
        // recognised model crop will appear there. English per request.
        const string PreviewPlaceholderText =
            "Take a screenshot to verify.\nThe recognized model will appear here.";

        // ─────────────────────── init paths ───────────────────────

        /// <summary>Explicit init (parity with the original; optional — Start self-bootstraps otherwise).</summary>
        public void Init(IVlmGateway vlm, StepState step)
        {
            if (_inited) return;   // AddListener / += are not idempotent — wiring runs exactly once
            _inited = true;
            _vlm = vlm;
            _step = step;
            Wire();
        }

        void Start()
        {
            // Subscribe to the coalesced busy fact regardless of whether Init already ran — by Start the
            // CompositionRoot's static Active is live (it's set after every View.Init but before any Start).
            // One signal (AssistantBusyChanged) covers EVERY path that hits the VLM — chat text, image verify,
            // voice — so the reply box shows "Thinking …" for all of them, not just this panel's Send button.
            _busySub = CompositionRoot.Active?.Subscribe<AssistantBusyChanged>(e => OnBusyChanged(e.Busy));
            // Track the server step off the bus in BOTH paths (Init or self-bootstrap): a held capture shows the
            // PREVIOUS step's build, so drop it on step navigation → Verify requires a fresh capture for the new
            // step. Subscribed BEFORE the _inited early-out so the (advertised) Init path isn't left without step
            // invalidation — matches the ChatPanelView twin, which subscribes unconditionally.
            _stepSub = CompositionRoot.Active?.Subscribe<StepChanged>(e =>
            {
                _serverStep = e.ServerStep;
                _hasFreshFrame = false;
                UpdateVerifyInteractable();
            });

            if (_inited) return;   // Init() may have run first
            _inited = true;
            // Self-resolve the VLM gateway (the scene CustomBackendVlmGateway IS an IVlmGateway) so we work without
            // a CompositionRoot Init call.
            if (_vlm == null) _vlm = FindAnyObjectByType<CustomBackendVlmGateway>();
            Wire();
        }

        void Wire()
        {
            if (screenshotCapture == null) screenshotCapture = FindAnyObjectByType<ScreenshotCapture>();
            if (screenshotRouter == null)  screenshotRouter  = FindAnyObjectByType<MicrogestureCommandRouter>();
            if (voiceController == null)   voiceController   = FindAnyObjectByType<VoiceController>();

            // Study logging: tag each button's action as Button so nested events inherit the source.
            if (sendChatButton != null)   sendChatButton.onClick.AddListener(() => { using (StudyInput.With(StudySource.Button)) Send(); });
            if (screenshotButton != null) screenshotButton.onClick.AddListener(() => { using (StudyInput.With(StudySource.Button)) ToggleScreenshotMode(); });
            if (verifyButton != null)     verifyButton.onClick.AddListener(() => { using (StudyInput.With(StudySource.Button)) Verify(); });
            if (voiceButton != null)      voiceButton.onClick.AddListener(() => { using (StudyInput.With(StudySource.Button)) ToggleVoice(); });
            if (listenToggleButton != null) listenToggleButton.onClick.AddListener(() => { using (StudyInput.With(StudySource.Button)) ToggleGlobalListen(); });

            // Send needs typed text — keep the button in sync with the field so it enables only when there's a message.
            if (chatInputField != null) chatInputField.onValueChanged.AddListener(_ => UpdateSendInteractable());

            // Button-side recording feedback (red glow on the label or the icon + scale pulse + amber "…") —
            // attach-and-forget. Icon-only buttons (no visible label) get the mic icon itself tinted red.
            VoiceButtonRecordingFx.Attach(voiceButton, voiceController, voiceButtonLabel);

            if (_vlm != null) { _vlm.ChatDelta += OnDelta; _vlm.ChatCompleted += OnCompleted; _vlm.AssemblyActionReceived += OnActionFeedback; }

            // A capture from ANY path that produced a server crop broadcasts it on DebugLog.Crop — mirror it
            // into the preview so a hands-free gesture (screenshot-mode capture) or controller snapshot shows
            // the exact cropped build the VLM will read, not just the on-panel button. The button path also
            // sets the preview directly in CaptureScreenshot's callback (redundant but harmless — same texture).
            DebugLog.Crop += OnCropCaptured;
            // Every successful /capture-screenshot (grip trigger, screenshot-mode gesture, verify-aim) stores a fresh
            // frame server-side and fires this — flip the flag so the Verify button enables and the hint disappears.
            DebugLog.Screenshot += OnAnyCapture;

            if (voiceController != null)
            {
                // Dictation has its own signal (Recording → Transcribing → Done/Empty/Failed). We use it
                // instead of RecordingChanged, which also fires for the always-on listener's mic and would
                // wrongly flip the Voice button to "Stop" when the user isn't dictating.
                voiceController.DictationStatusChanged += OnDictationStatus;
                voiceController.GlobalListeningChanged += OnGlobalListeningChanged;
                OnGlobalListeningChanged(voiceController.IsGlobalListening);   // initial label
            }

            // Keep the preview box visible from the start and show the centered hint over it until the first capture
            // (auto-create the hint if the scene didn't wire one, so this works with zero scene/prefab changes).
            EnsurePreviewPlaceholder();
            RefreshPreviewPlaceholder();

            // Both action buttons start disabled: Send until text is typed, Verify until a frame is captured.
            UpdateSendInteractable();
            UpdateVerifyInteractable();

            SetStatus(_vlm != null ? "Ready" : "No VLM gateway in scene");
        }

        // ─────────────────────── Send (text-only; VLM reads the stored frame) ───────────────────────

        public void Send()
        {
            if (_vlm == null || chatInputField == null) return;
            string text = chatInputField.text != null ? chatInputField.text.Trim() : null;
            // Send now REQUIRES typed text. An empty box no longer routes to Verify — that leaked the aim/viewfinder
            // "screenshot mode" onto Send. Image-only checks belong to the Verify button (which owns the frame).
            if (string.IsNullOrEmpty(text)) { SetStatus("Type a message to send"); return; }

            StudyLog.Event("ui/chat_send", data: StudyLog.Kv(
                "text", text.Length > 300 ? text.Substring(0, 300) : text, "via", "button"));

            chatInputField.text = string.Empty;   // onValueChanged → UpdateSendInteractable disables the button
            if (chatOutputText != null) chatOutputText.text = ThinkingText;   // busy fact re-asserts this too
            SetStatus("Sent — waiting for reply…");

            _vlm.SendChat(text, _step != null ? _step.ServerStep : _serverStep);
        }

        void OnDelta(string text)
        {
            if (chatOutputText != null) chatOutputText.text = text;
        }

        void OnCompleted(string text)
        {
            if (chatOutputText != null) chatOutputText.text = text;
            UpdateSendInteractable();   // re-enable only if text is present (box is usually empty after a send)
            SetStatus("Reply received");
        }

        // A VLM round-trip (chat text OR image verify/upload, from button / gesture / voice) started or ended.
        // Show "Thinking …" while busy; on idle clear it ONLY if it's still the placeholder — a chat reply has
        // already overwritten the box via OnDelta/OnCompleted, whereas a verify has no text reply so we clear it.
        void OnBusyChanged(bool busy)
        {
            _busy = busy;
            // A finished round-trip consumed the stored frame (server drops last_image_bytes after every call), so
            // the next Verify needs a fresh capture — clear on the trailing (idle) edge, then re-evaluate the buttons.
            if (!busy) _hasFreshFrame = false;
            UpdateVerifyInteractable();   // also disabled WHILE busy — no second verify until the current one resolves
            UpdateSendInteractable();     // no double-send while a reply is in flight
            if (chatOutputText == null) return;
            if (busy) chatOutputText.text = ThinkingText;
            else if (chatOutputText.text == ThinkingText) chatOutputText.text = string.Empty;
        }

        // A verify/action reply carries human-readable feedback (wrong pieces, "all correct", "need a photo").
        // Show it in the reply box so it REPLACES the "Thinking …" placeholder when the round-trip returns.
        // Chat text replies don't come through here — they stream via OnDelta and finish via OnCompleted — so
        // these two paths never fight over the box. A busy=false with no feedback still clears the spinner.
        void OnActionFeedback(ParsedAction a)
        {
            if (a == null || chatOutputText == null) return;
            if (!string.IsNullOrEmpty(a.Feedback)) chatOutputText.text = a.Feedback;
        }

        // ─────────────────────── Screenshot mode (button ↔ two-hand fist: one shared state) ───────────────────────

        /// <summary>Toggle screenshot mode — the SAME modal aiming state the two-hand fist enters (viewfinder
        /// shows; then capture / verify / exit via the in-mode gestures or buttons). Routed through the shared
        /// <see cref="MicrogestureCommandRouter"/> so the button and the gesture drive ONE state. First press
        /// enters, second press exits. Replaces the old capture-on-press behaviour (kept as <see cref="CaptureScreenshot"/>).</summary>
        public void ToggleScreenshotMode()
        {
            if (screenshotRouter == null) screenshotRouter = FindAnyObjectByType<MicrogestureCommandRouter>();
            if (screenshotRouter == null) { SetStatus("No gesture router in scene"); return; }
            screenshotRouter.ToggleScreenshotMode();
            SetStatus(screenshotRouter.Mode == MicrogestureCommandRouter.GestureMode.Screenshot
                ? "Screenshot mode — aim, then capture/verify" : "Screenshot mode off");
        }

        // ─────────────────────── Screenshot (capture → store server-side → preview) ───────────────────────

        public void CaptureScreenshot()
        {
            StudyLog.Event("ui/chat_screenshot");
            if (screenshotCapture == null) { SetStatus("No ScreenshotCapture in scene"); return; }
            if (screenshotButton != null) screenshotButton.interactable = false;
            SetStatus("Capturing…");

            screenshotCapture.Capture(success =>
            {
                if (screenshotButton != null) screenshotButton.interactable = true;
                if (success)
                {
                    // fetchCrop:true → LastCrop holds the server crop by the time this callback runs.
                    // Prefer the SERVER CROP (the exact cropped build the VLM will read) over the raw
                    // full frame; fall back to the raw capture if cropping missed / is disabled.
                    bool cropped = screenshotCapture.LastCrop != null;
                    Texture2D tex = cropped ? screenshotCapture.LastCrop : screenshotCapture.LastCapture;
                    ShowPreview(tex);
                    SetStatus(cropped ? "Cropped — Verify to check, or type & Send"
                                      : "Screenshot ready — Verify to check, or type & Send");
                }
                else SetStatus("Capture failed (see log)");
            }, true);
        }

        // Crop broadcast from any capture path (gesture / controller / button). Show it in the preview.
        void OnCropCaptured(Texture2D tex, string meta)
        {
            if (tex == null) return;
            ShowPreview(tex);
            SetStatus("Cropped — Verify to check, or type & Send");
        }

        // Any successful capture (grip / gesture / screenshot button / verify-aim) stored a fresh frame server-side
        // → Verify now has something to check. Show the RAW frame (tex, the just-captured full frame) immediately so
        // the box is never blank: the crop broadcast upgrades it to the server crop when it arrives, and if the crop
        // fetch fails the raw frame stays instead of leaving a blank box with the hint already gone. Enable Verify.
        void OnAnyCapture(Texture2D tex)
        {
            _hasFreshFrame = true;
            ShowPreview(tex);   // also hides the "take a screenshot" hint
            UpdateVerifyInteractable();
        }

        // Put a captured texture into the preview and hide the hint (the box stays visible; the hint only shows
        // before the very first capture). Null-safe so the crop/screenshot paths can call it unconditionally.
        void ShowPreview(Texture2D tex)
        {
            if (screenshotPreview == null || tex == null) return;
            screenshotPreview.texture = tex;
            screenshotPreview.color   = Color.white;   // clear the dark placeholder tint (it multiplies the texture)
            screenshotPreview.gameObject.SetActive(true);
            if (screenshotPreviewPlaceholder != null) screenshotPreviewPlaceholder.gameObject.SetActive(false);
        }

        // ─────────────────────── Verify (aim → head-still auto-capture → check; no typing) ───────────────────────

        /// <summary>Verify the ALREADY-CAPTURED screenshot. Requires a fresh frame (the button is disabled without
        /// one); it publishes <see cref="VerifyStoredFrameCommand"/> directly so VerificationModule checks the
        /// stored frame (SendVerify capture:false) — it never opens the aim/viewfinder "screenshot mode". Only the
        /// Screenshot button and gestures do that.</summary>
        public void Verify()
        {
            if (!_hasFreshFrame) { SetStatus("Take a screenshot to verify first"); return; }
            CompositionRoot.Active?.Send(new VerifyStoredFrameCommand());
            SetStatus("Verifying the screenshot…");
        }

        // ─────────────────────── Voice dictation (tap to start, tap to stop → fill input) ───────────────────────

        public void ToggleVoice()
        {
            if (voiceController == null) { SetStatus("No VoiceController in scene"); return; }
            voiceController.ToggleDictation(OnDictation);
            StudyLog.Event("ui/chat_voice_toggle", data: StudyLog.Kv(
                "on", voiceController.IsCaptureWindowOpen, "kind", "dictation"));
        }

        void OnDictation(string transcript)
        {
            if (string.IsNullOrEmpty(transcript)) { SetStatus("Heard nothing"); return; }
            if (chatInputField != null)
            {
                string cur = chatInputField.text ?? string.Empty;
                chatInputField.text = string.IsNullOrEmpty(cur) ? transcript : cur.TrimEnd() + " " + transcript;
                chatInputField.caretPosition = chatInputField.text.Length;
            }
            SetStatus("Voice added — edit or Send");
        }

        // Status-line feedback for text-field voice input. The BUTTON's own visuals (red "● Stop" +
        // pulse + amber "…") are owned by the VoiceButtonRecordingFx attached at Wire().
        void OnDictationStatus(VoiceController.DictationStatus s)
        {
            switch (s)
            {
                case VoiceController.DictationStatus.Recording:
                    SetStatus("Listening… (tap again to stop)");
                    break;
                case VoiceController.DictationStatus.Transcribing:
                    SetStatus("Transcribing…");
                    break;
                case VoiceController.DictationStatus.Failed:
                    SetStatus("Voice failed — try again");
                    break;
                default:   // Done / Empty — OnDictation already set the status + filled the field
                    break;
            }
        }

        // ─────────────────────── Global voice listening (always-on wake word) ───────────────────────

        public void ToggleGlobalListen()
        {
            if (voiceController == null) { SetStatus("No VoiceController in scene"); return; }
            voiceController.ToggleGlobalListening();
            StudyLog.Event("ui/chat_voice_toggle", data: StudyLog.Kv(
                "on", voiceController.IsGlobalListening, "kind", "listen"));
        }

        void OnGlobalListeningChanged(bool on)
        {
            if (listenToggleLabel != null) listenToggleLabel.text = on ? "Listen ON" : "Listen OFF";
        }

        // ─────────────────────── button gating + preview hint ───────────────────────

        bool HasText => chatInputField != null && !string.IsNullOrWhiteSpace(chatInputField.text);

        // Send is available only with typed text and no request in flight.
        void UpdateSendInteractable()
        {
            if (sendChatButton != null) sendChatButton.interactable = HasText && !_busy;
        }

        // Verify is available only with an unconsumed captured frame and no request in flight.
        void UpdateVerifyInteractable()
        {
            if (verifyButton != null) verifyButton.interactable = _hasFreshFrame && !_busy;
        }

        // Create the centered "take a screenshot" hint over the preview if the scene didn't wire one, so the
        // feature needs zero scene/prefab changes. Uses the default TMP font; stretches to fill the preview box.
        void EnsurePreviewPlaceholder()
        {
            if (screenshotPreviewPlaceholder != null || screenshotPreview == null) return;
            var go = new GameObject("PreviewPlaceholder", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(screenshotPreview.transform, false);
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(14, 14); rt.offsetMax = new Vector2(-14, -14);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = PreviewPlaceholderText;
            tmp.fontSize = 15;
            tmp.color = new Color(0.80f, 0.82f, 0.88f, 1f);
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.raycastTarget = false;
            // Match the panel's font so we don't depend on TMP's default font asset being set.
            TMP_Text fontSrc = statusText ?? chatOutputText;
            if (fontSrc != null && fontSrc.font != null) tmp.font = fontSrc.font;
            screenshotPreviewPlaceholder = tmp;
        }

        // Hint shows only before the first capture (no texture yet); the preview box itself stays visible.
        void RefreshPreviewPlaceholder()
        {
            if (screenshotPreview != null) screenshotPreview.gameObject.SetActive(true);
            if (screenshotPreviewPlaceholder != null)
                screenshotPreviewPlaceholder.gameObject.SetActive(
                    screenshotPreview == null || screenshotPreview.texture == null);
        }

        // ─────────────────────── helpers / teardown ───────────────────────

        void SetStatus(string s) { if (statusText != null) statusText.text = s; }

        void OnDestroy()
        {
            DebugLog.Crop -= OnCropCaptured;
            DebugLog.Screenshot -= OnAnyCapture;
            if (_vlm != null) { _vlm.ChatDelta -= OnDelta; _vlm.ChatCompleted -= OnCompleted; _vlm.AssemblyActionReceived -= OnActionFeedback; }
            if (voiceController != null)
            {
                voiceController.DictationStatusChanged -= OnDictationStatus;
                voiceController.GlobalListeningChanged -= OnGlobalListeningChanged;
            }
            _stepSub?.Dispose(); _stepSub = null;
            _busySub?.Dispose(); _busySub = null;
        }
    }
}
