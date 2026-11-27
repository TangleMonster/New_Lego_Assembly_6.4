using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;
using TMPro;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Study;

/// <summary>
/// Server-side crop method. Names map 1:1 (lower-cased) to the server's
/// CROP_METHOD tokens (see server.py CROP_METHODS): white-paper crop = Paper,
/// ArUco-board crop = Aruco. The debug panel pushes the selection to
/// POST /crop-method, after which the server crops every verify frame this way.
/// </summary>
public enum CropMethod { Off, Fixed, Heuristic, Aruco, Paper }

/// <summary>
/// The one debug UI. Subscribes to <see cref="DebugLog"/> and surfaces everything
/// that crosses the wire so you can inspect transmission content + progress:
///
///   • CAMERA preview      — the PCA frame uploaded to the VLM
///   • SCREENSHOT preview  — the server metacam composited view
///   • Transmission log    — uploads, server results, status lines
///   • Request JSON        — last outgoing WebSocket payload
///   • Response JSON       — last incoming WebSocket payload
///
/// Drop onto a world-space UI panel, wire the fields, and toggle visibility via
/// the Inspector, a Button, or a hotkey. Producers need no reference to this —
/// they publish through DebugLog.
/// </summary>
public class DebugMonitor : MonoBehaviour
{
    [Header("Camera Preview (PCA frame sent to VLM)")]
    [SerializeField] private RawImage cameraImage;
    [SerializeField] private AspectRatioFitter cameraFitter;
    [SerializeField] private TMP_Text cameraCaption;

    [Header("Screenshot Preview (server metacam composited view)")]
    [SerializeField] private RawImage screenshotImage;
    [SerializeField] private AspectRatioFitter screenshotFitter;
    [SerializeField] private TMP_Text screenshotCaption;
    [Tooltip("Screenshot capture component triggered by the button below.")]
    [SerializeField] private ScreenshotCapture screenshotCapture;
    [SerializeField] private Button screenshotCaptureButton;

    [Header("Crop Preview (exact image sent to the VLM)")]
    [Tooltip("Shows GET /last-crop — the cropped (or full) frame the VLM actually received.")]
    [SerializeField] private RawImage cropImage;
    [SerializeField] private AspectRatioFitter cropFitter;
    [SerializeField] private TMP_Text cropCaption;
    [Tooltip("Server address, for fetching /last-crop. Assign the shared ServerConfig asset.")]
    [SerializeField] private ServerConfig serverConfig;
    [Tooltip("Optional manual refresh button for the crop preview.")]
    [SerializeField] private Button refreshCropButton;
    [Tooltip("Auto-fetch the crop preview whenever a server response arrives.")]
    [SerializeField] private bool autoFetchCropOnResponse = true;
    [Tooltip("Capture a metacam screenshot, run the server cropper on it (no VLM), and preview the returned crop.")]
    [SerializeField] private Button cropTestButton;
    [Tooltip("Override server CROP_METHOD for crop tests: off|fixed|heuristic|aruco|paper. Blank = server default.")]
    [SerializeField] private string cropTestMethod = "";

    [Header("Crop Mode (server-side CROP_METHOD, pushed to POST /crop-method)")]
    [Tooltip("Crop method the server applies to EVERY verify frame. Change this field directly — it is " +
             "pushed to the server on Start and whenever you edit it live in Play mode (no button needed). " +
             "White-paper mode = Paper, ArUco mode = Aruco.")]
    [FormerlySerializedAs("defaultCropMethod")]
    [SerializeField] private CropMethod cropMethod = CropMethod.Heuristic;
    [Tooltip("OPTIONAL button that cycles the crop mode. Leave unassigned to drive the mode from the Inspector field alone.")]
    [SerializeField] private Button cropModeButton;
    [Tooltip("Optional label showing the active crop mode. Blank → the button's own text is used.")]
    [SerializeField] private TMP_Text cropModeLabel;
    [Tooltip("Push the crop mode to the server on Start so production verifies match the Inspector choice.")]
    [SerializeField] private bool pushCropMethodOnStart = true;

    [Header("Transmission")]
    [Tooltip("Rolling log of uploads / server results / status.")]
    [SerializeField] private TMP_Text logText;
    [SerializeField] private int maxLogLines = 80;
    [Tooltip("Last outgoing WS request JSON.")]
    [SerializeField] private TMP_Text requestText;
    [Tooltip("Last incoming WS response JSON.")]
    [SerializeField] private TMP_Text responseText;

    [Header("Test Send (drive a chat round-trip from the panel)")]
    [Tooltip("Submit path that captures a frame and sends the prompt → VLM " +
             "(LlmAgent → CustomBackendProvider). Required for the test button.")]
    [SerializeField] private ImageUploader imageUploader;
    [Tooltip("Optional input for a custom test message. Empty → uses Default Test Message.")]
    [SerializeField] private TMP_InputField testMessageInput;
    [Tooltip("Sent when the test button is clicked and the input field is empty.")]
    [SerializeField] private string defaultTestMessage = "next";
    [Tooltip("Click to fire a chat round-trip so Request/Response panels populate.")]
    [SerializeField] private Button sendTestButton;
    [Tooltip("ON = use the server metacam Screenshot as the VLM image; OFF = use the Camera frame.")]
    [SerializeField] private Toggle screenshotSourceToggle;

    [Header("Placement Verification (coords → VLM → reproduce + animate)")]
    [Tooltip("Filename of the FIXED server-side image used by Test-Verify (resolved under the server's debug_images/uploads).")]
    [SerializeField] private string debugVerifyImage = "test_metacam.jpg";
    [Tooltip("Click to upload current-step coordinates and run a coordinate-aware placement check.")]
    [SerializeField] private Button verifyPlacementButton;
    [Tooltip("Editor/desktop hotkey to run a placement check. Set to None to disable.")]
    [SerializeField] private Key verifyPlacementHotkey = Key.V;
    [Tooltip("Quest controller button that captures a metacam screenshot to the server (no VLM). Set to None to disable.")]
    [FormerlySerializedAs("verifyPlacementController")]
    [SerializeField] private OVRInput.Button screenshotController = OVRInput.Button.Two;
    [Tooltip("Run a verify against a FIXED server-side screenshot (no live capture) and reproduce the result. Image filename is the Debug Verify Image field above.")]
    [SerializeField] private Button testVerifyFixedButton;
    [Tooltip("Editor/desktop hotkey for the fixed-image verify. Set to None to disable.")]
    [SerializeField] private Key testVerifyFixedHotkey = Key.B;

    [Header("Visibility")]
    [Tooltip("Object toggled on/off. Defaults to this GameObject.")]
    [SerializeField] private GameObject panelRoot;
    [Tooltip("Interaction objects that live OUTSIDE panelRoot but must hide WITH it so the invisible " +
             "panel stops eating the controller ray — the Meta ISDK ray/poke/grab nodes set up on the " +
             "parent Canvas (e.g. ISDK_RayCanvasInteraction, ISDK_PokeCanvasInteraction, GrabBar, Surface). " +
             "Toggled together with panelRoot. Leave empty when panelRoot already contains every " +
             "collider/interactable.")]
    [SerializeField] private GameObject[] hideWithPanel;
    [SerializeField] private bool visibleOnStart = true;
    [Tooltip("Keep this button OUTSIDE panelRoot so it stays clickable while hidden.")]
    [SerializeField] private Button toggleButton;
    [Tooltip("Editor/desktop hotkey to toggle visibility. Set to None to disable.")]
    [SerializeField] private Key toggleHotkey = Key.F9;

    private readonly List<string> _log = new();
    private CropMethod _pushedCropMethod;

    private void Awake()
    {
        if (panelRoot == null) panelRoot = gameObject;
        if (cameraImage != null && cameraFitter == null)
            cameraFitter = cameraImage.GetComponent<AspectRatioFitter>();
        if (screenshotImage != null && screenshotFitter == null)
            screenshotFitter = screenshotImage.GetComponent<AspectRatioFitter>();
        if (cropImage != null && cropFitter == null)
            cropFitter = cropImage.GetComponent<AspectRatioFitter>();
    }

    private void OnEnable()
    {
        DebugLog.CameraFrame += OnCameraFrame;
        DebugLog.Screenshot  += OnScreenshot;
        DebugLog.Crop        += OnCrop;
        DebugLog.Line        += OnLine;
        DebugLog.Request     += OnRequest;
        DebugLog.Response    += OnResponse;
    }

    private void OnDisable()
    {
        DebugLog.CameraFrame -= OnCameraFrame;
        DebugLog.Screenshot  -= OnScreenshot;
        DebugLog.Crop        -= OnCrop;
        DebugLog.Line        -= OnLine;
        DebugLog.Request     -= OnRequest;
        DebugLog.Response    -= OnResponse;
    }

    private void OnDestroy()
    {
        if (_cropTestTex != null) Destroy(_cropTestTex);
    }

    private void Start()
    {
        if (toggleButton != null)
            toggleButton.onClick.AddListener(Toggle);
        if (screenshotCaptureButton != null && screenshotCapture != null)
            screenshotCaptureButton.onClick.AddListener(screenshotCapture.Capture);
        if (sendTestButton != null)
            sendTestButton.onClick.AddListener(SendTestMessage);
        if (refreshCropButton != null)
            refreshCropButton.onClick.AddListener(RefreshCrop);
        if (cropTestButton != null)
            cropTestButton.onClick.AddListener(CropTest);
        _pushedCropMethod = cropMethod;
        if (cropModeButton != null)
            cropModeButton.onClick.AddListener(CycleCropMode);
        UpdateCropModeLabel();
        if (pushCropMethodOnStart)
            PushCropMethod();
        if (verifyPlacementButton != null)
            verifyPlacementButton.onClick.AddListener(VerifyPlacement);
        if (testVerifyFixedButton != null)
            testVerifyFixedButton.onClick.AddListener(TestVerifyFixed);
        if (screenshotSourceToggle != null && imageUploader != null)
        {
            screenshotSourceToggle.SetIsOnWithoutNotify(
                imageUploader.Source == ImageUploader.CaptureSource.Screenshot);
            screenshotSourceToggle.onValueChanged.AddListener(OnSourceToggleChanged);
        }
        SetVisible(visibleOnStart);
    }

    private void Update()
    {
        if (toggleHotkey > Key.None && (int)toggleHotkey <= Keyboard.KeyCount
            && Keyboard.current != null
            && Keyboard.current[toggleHotkey].wasPressedThisFrame)
            Toggle();

        bool verifyKey = verifyPlacementHotkey > Key.None
            && (int)verifyPlacementHotkey <= Keyboard.KeyCount
            && Keyboard.current != null
            && Keyboard.current[verifyPlacementHotkey].wasPressedThisFrame;
        bool screenshotButton = screenshotController != OVRInput.Button.None
            && OVRInput.GetDown(screenshotController);
        if (screenshotButton)
            ScreenshotFromController();
        if (verifyKey)
            VerifyPlacement();

        bool testVerifyKey = testVerifyFixedHotkey > Key.None
            && (int)testVerifyFixedHotkey <= Keyboard.KeyCount
            && Keyboard.current != null
            && Keyboard.current[testVerifyFixedHotkey].wasPressedThisFrame;
        if (testVerifyKey)
            TestVerifyFixed();

        // Inspector-driven: picks up a live edit of the Crop Method field (or a button cycle) and pushes it.
        if (cropMethod != _pushedCropMethod)
            PushCropMethod();
    }

    // ─────────────────────── DebugLog handlers ───────────────────────

    private void OnCameraFrame(Texture2D t) => Apply(cameraImage, cameraFitter, cameraCaption, "CAMERA", t);
    private void OnScreenshot(Texture2D t)  => Apply(screenshotImage, screenshotFitter, screenshotCaption, "SCREENSHOT", t);

    private void OnCrop(Texture2D t, string meta)
    {
        Apply(cropImage, cropFitter, cropCaption, "CROP", t);
        if (cropCaption != null && !string.IsNullOrEmpty(meta))
            cropCaption.text = $"CROP  {t.width}x{t.height}  {meta}";
    }

    private void OnLine(string line)
    {
        _log.Add(line);
        if (_log.Count > maxLogLines) _log.RemoveAt(0);
        if (logText != null) logText.text = string.Join("\n", _log);
    }

    private void OnRequest(string json)  { if (requestText  != null) requestText.text  = json; }

    private void OnResponse(string json)
    {
        if (responseText != null) responseText.text = json;
        // After a verify/compare reply the server has written the exact image it
        // sent to the VLM; pull it so the panel shows what the model actually saw.
        if (autoFetchCropOnResponse) RefreshCrop();
    }

    // ─────────────────────── Crop preview (GET /last-crop) ───────────────────────

    /// <summary>Fetch the exact image last sent to the VLM and show it on the panel.</summary>
    public void RefreshCrop()
    {
        if (cropImage == null) return;
        if (serverConfig == null) { DebugLog.Log("Crop preview: ServerConfig not assigned"); return; }
        if (isActiveAndEnabled) StartCoroutine(FetchCropRoutine());
    }

    private IEnumerator FetchCropRoutine()
    {
        // brief delay so the server has finished writing _last_crop.jpg for this run
        yield return new WaitForSeconds(0.2f);
        using var req = UnityWebRequestTexture.GetTexture(serverConfig.HttpUrl + "/last-crop");
        yield return req.SendWebRequest();
        if (req.result != UnityWebRequest.Result.Success)
        {
            if (req.responseCode != 404)   // 404 = no crop yet this session
                DebugLog.Log($"Crop preview fetch failed: {req.responseCode} {req.error}");
            yield break;
        }
        var tex = DownloadHandlerTexture.GetContent(req);
        Apply(cropImage, cropFitter, cropCaption, "CROP", tex);
        var meta = req.GetResponseHeader("X-Crop-Meta");
        if (cropCaption != null && !string.IsNullOrEmpty(meta))
            cropCaption.text = $"CROP  {tex.width}x{tex.height}  {meta}";
    }

    // ─────────────────────── Crop test (screenshot → /crop-test) ───────────────────────

    private Texture2D _cropTestTex;

    /// <summary>
    /// Capture a metacam screenshot (the image a real verify would use), have the
    /// server run the cropper on it WITHOUT invoking the VLM, and preview the
    /// returned crop. Production-parity crop debugging in one click.
    /// </summary>
    public void CropTest()
    {
        if (screenshotCapture == null) { DebugLog.Log("Crop test: ScreenshotCapture not assigned"); return; }
        if (serverConfig == null)      { DebugLog.Log("Crop test: ServerConfig not assigned");      return; }

        DebugLog.Log("Crop test → capturing screenshot, then /crop-test"
                     + (string.IsNullOrEmpty(cropTestMethod) ? "" : $" (method={cropTestMethod})"));
        screenshotCapture.Capture(ok =>
        {
            if (!ok) { DebugLog.Log("Crop test: screenshot capture failed"); return; }
            if (isActiveAndEnabled) StartCoroutine(CropTestRoutine());
        });
    }

    private IEnumerator CropTestRoutine()
    {
        // No file part: the server crops the screenshot it just stored in the verify slot.
        var form = new WWWForm();
        form.AddField("source", "debug_panel");
        form.AddField("method", cropTestMethod ?? string.Empty);

        using var req = UnityWebRequest.Post(serverConfig.HttpUrl + "/crop-test", form);
        req.timeout = 30;
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            DebugLog.Log($"Crop test FAILED: {req.error} (code {req.responseCode})");
            yield break;
        }

        byte[] data = req.downloadHandler.data;
        if (data == null || data.Length == 0)
        {
            DebugLog.Log("Crop test: empty response");
            yield break;
        }

        if (_cropTestTex == null)
            _cropTestTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!_cropTestTex.LoadImage(data))
        {
            DebugLog.Log($"Crop test: JPEG decode failed ({data.Length / 1024} KB)");
            yield break;
        }

        string meta = req.GetResponseHeader("X-Crop-Meta");
        DebugLog.EmitCrop(_cropTestTex, meta);
        DebugLog.Log($"Crop test OK: {_cropTestTex.width}x{_cropTestTex.height} ({data.Length / 1024} KB) {meta}");
    }

    // ─────────────────────── Crop mode (POST /crop-method) ───────────────────────

    /// <summary>
    /// OPTIONAL button helper: advance the Crop Method field to the next value.
    /// Update() detects the change and pushes it — same path as a live Inspector edit.
    /// </summary>
    public void CycleCropMode()
    {
        var values = (CropMethod[])Enum.GetValues(typeof(CropMethod));
        cropMethod = values[((int)cropMethod + 1) % values.Length];
        UpdateCropModeLabel();   // snappy feedback; Update() does the actual push
    }

    /// <summary>POST the current crop method to /crop-method; the server applies it to every verify.</summary>
    public void PushCropMethod()
    {
        _pushedCropMethod = cropMethod;   // optimistic — mark synced now so a failed push won't retry every frame
        UpdateCropModeLabel();
        if (serverConfig == null) { DebugLog.Log("Crop mode: ServerConfig not assigned"); return; }
        if (isActiveAndEnabled) StartCoroutine(PushCropMethodRoutine(cropMethod));
    }

    private IEnumerator PushCropMethodRoutine(CropMethod method)
    {
        var token = method.ToString().ToLowerInvariant();
        var form = new WWWForm();
        form.AddField("method", token);
        using var req = UnityWebRequest.Post(serverConfig.HttpUrl + "/crop-method", form);
        req.timeout = 10;
        yield return req.SendWebRequest();
        if (req.result != UnityWebRequest.Result.Success)
            DebugLog.Log($"Crop mode push FAILED: {req.error} (code {req.responseCode})");
        else
            DebugLog.Log($"Crop mode set on server → {token}");
    }

    private void UpdateCropModeLabel()
    {
        var text = $"Crop: {cropMethod}";
        if (cropModeLabel != null) cropModeLabel.text = text;
        else if (cropModeButton != null)
        {
            var t = cropModeButton.GetComponentInChildren<TMP_Text>();
            if (t != null) t.text = text;
        }
    }

    // ─────────────────────── Shared ───────────────────────

    private static void Apply(RawImage img, AspectRatioFitter fit, TMP_Text cap, string label, Texture tex)
    {
        if (tex == null || img == null) return;
        img.texture = tex;
        if (fit != null && tex.height > 0)
            fit.aspectRatio = (float)tex.width / tex.height;
        if (cap != null)
            cap.text = $"{label}  {tex.width}x{tex.height}  {DateTime.Now:HH:mm:ss}";
    }

    /// <summary>
    /// Fire a chat round-trip straight from the debug panel: captures a frame and
    /// sends the test message through the normal VLM pipeline (ImageUploader →
    /// LlmAgent → CustomBackendProvider) so the Request / Response panels
    /// populate. Uses the input field text when present, else <see cref="defaultTestMessage"/>.
    /// </summary>
    public void SendTestMessage()
    {
        if (imageUploader == null) { DebugLog.Log("Test send: ImageUploader not assigned"); return; }
        var msg = testMessageInput != null && !string.IsNullOrWhiteSpace(testMessageInput.text)
            ? testMessageInput.text.Trim()
            : defaultTestMessage;
        DebugLog.Log($"Test send → \"{msg}\"");
        imageUploader.Submit(msg);
    }

    /// <summary>
    /// Upload the current step's piece coordinates and run a coordinate-aware
    /// placement check. The controller handles the full upload → VLM → reproduce
    /// → animate flow; the Request/Response panels populate as usual.
    /// </summary>
    public void VerifyPlacement()
    {
        DebugLog.Log("Verify placement → command");
        using (StudyInput.With(StudySource.Debug))
            CompositionRoot.Active?.Send(new VerifyPlacementCommand());
    }

    /// <summary>
    /// Controller B-button shortcut: capture a metacam screenshot to the server and STOP —
    /// the server stores the frame (the slot a verify would read) but no VLM call, no verify,
    /// no reproduce runs. The press is still logged for the study's per-modality counts.
    /// </summary>
    private void ScreenshotFromController()
    {
        StudyLog.Event("input/controller", data: StudyLog.Kv("control", "B", "action", "screenshot"));
        if (screenshotCapture == null) { DebugLog.Log("Screenshot (controller B): ScreenshotCapture not assigned"); return; }
        DebugLog.Log("Screenshot → capture (controller B)");
        screenshotCapture.Capture();
    }

    /// <summary>
    /// DEBUG: like <see cref="VerifyPlacement"/>, but verifies against a FIXED
    /// server-side screenshot via POST /debug/verify-placement (no headset capture),
    /// then drives the same reproduce animation. The image filename is configured on
    /// the AssemblyStepController. Verifies the step Unity is currently showing.
    /// </summary>
    public void TestVerifyFixed()
    {
        DebugLog.Log("Test verify (fixed image) → /debug/verify-placement");
        using (StudyInput.With(StudySource.Debug))
            CompositionRoot.Active?.Send(new DebugVerifyFixedImageCommand(debugVerifyImage));
    }

    private void OnSourceToggleChanged(bool screenshot)
    {
        if (imageUploader == null) return;
        imageUploader.Source = screenshot
            ? ImageUploader.CaptureSource.Screenshot
            : ImageUploader.CaptureSource.Camera;
        DebugLog.Log($"Capture source → {(screenshot ? "Screenshot" : "Camera")}");
    }

    public void SetVisible(bool on)
    {
        if (panelRoot != null) panelRoot.SetActive(on);
        // ISDK ray/poke/grab interactables sit on the parent Canvas, OUTSIDE panelRoot, so deactivating
        // panelRoot alone leaves their full-canvas surface eating the ray. Toggle them with the panel.
        if (hideWithPanel != null)
            foreach (var go in hideWithPanel)
                if (go != null) go.SetActive(on);
    }
    public void Toggle()
    {
        if (panelRoot == null) return;
        SetVisible(!panelRoot.activeSelf);
        // Experimenter surface — allowed mid-session (not kiosk-gated), but recorded so the analysis can
        // bracket the stretches where the debug panel was up.
        StudyLog.Event("experimenter/debug_panel", data: StudyLog.Kv("visible", panelRoot.activeSelf));
    }
}
