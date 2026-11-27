using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Capture source #2 — the server's adb metacam composited screenshot
/// (passthrough + virtual content, sharp). POSTs /capture-screenshot, pulls the
/// returned JPEG, decodes it, and emits it to the debug overlay. Trigger
/// Capture() from a button. Pure capture: it does not feed the VLM.
/// </summary>
public class ScreenshotCapture : MonoBehaviour
{
    [Tooltip("Shared server address. Create via Assets -> Create -> Lego -> Server Config.")]
    [SerializeField] private ServerConfig serverConfig;
    [Tooltip("Requested composited capture size (square) sent to /capture-screenshot. Default 1440 = " +
             "metacam native. metacam v197+ (2026-07) clamps requests PER-AXIS to 3840 wide × 2160 high, " +
             "so the largest SQUARE frame is 2160×2160 — anything bigger comes back 16:9 (3840×2160), " +
             "which breaks the square-frame geometry the viewfinder + fixed-crop calibration assume. " +
             "We therefore clamp to 2160 client-side. (Probed on-device 2026-07-04; pre-197 allowed 4096².)")]
    [SerializeField] private int captureWidth  = 1440;
    [SerializeField] private int captureHeight = 1440;

    /// <summary>Largest square the metacam screenshot service still honours. Its v197 update
    /// (2026-07) clamps per-axis at 3840×2160 (the 4K video frame), so any square request above
    /// 2160 comes back as a 16:9 3840×2160 frame instead — silently breaking the square-frame
    /// assumptions downstream (viewfinder aim box, CROP_FIXED_RECT). Clamping here keeps the
    /// frame square at the maximum the device still allows.</summary>
    private const int MetacamMaxScreenshot = 2160;
    [Tooltip("Seconds to wait for the (adb-backed, slow) capture before giving up.")]
    [SerializeField] private int timeoutSeconds = 30;

    [Tooltip("Master switch for the crop preview. When on, a Capture that REQUESTS the crop (the chat " +
             "screenshot button) also fetches the SERVER CROP (POST /crop-test on the just-stored frame, " +
             "no VLM call) into LastCrop — the exact cropped build a verify would send the model. Off = " +
             "LastCrop stays null everywhere (previews show the raw frame). Verify/upload paths never " +
             "request it, so they pay no extra round-trip regardless.")]
    [SerializeField] private bool fetchCropPreview = true;

    private Texture2D _tex;
    private Texture2D _cropTex;
    private bool _cropValid;   // does _cropTex belong to the CURRENT capture? (reset each Capture)
    private bool _busy;

    /// <summary>The most recent decoded capture (null until the first successful Capture). Lets a panel show
    /// a preview after <see cref="Capture(System.Action{bool})"/> reports success.</summary>
    public Texture2D LastCapture => _tex;

    /// <summary>The most recent SERVER CROP of the capture — exactly what a verify would send the VLM
    /// (POST /crop-test, no VLM call), populated after a successful Capture when
    /// <see cref="fetchCropPreview"/> is on. Null until the first crop succeeds (or if cropping missed /
    /// is disabled); callers should fall back to <see cref="LastCapture"/> when null.
    /// Reset to null at the START of every Capture, so a capture whose crop fetch fails never
    /// serves a STALE crop from a previous frame — the caller falls back to this frame's raw capture.</summary>
    public Texture2D LastCrop => _cropValid ? _cropTex : null;

    /// <summary>True while a capture is in flight (the adb metacam round-trip is slow).</summary>
    public bool IsCapturing => _busy;

    /// <summary>Trigger a server-side metacam capture. Safe to wire to a UI Button.</summary>
    public void Capture() => Capture(null, false);

    /// <summary>
    /// Trigger a capture and invoke <paramref name="onComplete"/> with success/failure
    /// when done. On success the server has already stored the screenshot as the latest
    /// image (the slot the VLM reads), so a caller can send a chat immediately after to
    /// have the VLM verify against the screenshot instead of an uploaded camera frame.
    /// Does NOT fetch the crop — verify/upload paths pay no extra round-trip.
    /// </summary>
    public void Capture(System.Action<bool> onComplete) => Capture(onComplete, false);

    /// <summary>
    /// As <see cref="Capture(System.Action{bool})"/>, but when <paramref name="fetchCrop"/> is set
    /// (and the <see cref="fetchCropPreview"/> master switch is on) ALSO fetch the server crop into
    /// <see cref="LastCrop"/> before the callback fires — so a preview can show the exact cropped build
    /// the VLM will read. Only the chat preview requests this; everyone else uses the crop-free overloads.
    /// </summary>
    public void Capture(System.Action<bool> onComplete, bool fetchCrop)
    {
        if (_busy) { LogWarn("Screenshot: capture already in progress"); onComplete?.Invoke(false); return; }
        StartCoroutine(CaptureCoroutine(onComplete, fetchCrop && fetchCropPreview));
    }

    private IEnumerator CaptureCoroutine(System.Action<bool> onComplete, bool fetchCrop)
    {
        _busy = true;
        _cropValid = false;   // invalidate any previous frame's crop up-front (avoid showing a stale crop)
        bool success = false;

        if (serverConfig == null)
        {
            LogError("Screenshot: ServerConfig not assigned");
            _busy = false;
            onComplete?.Invoke(false);
            yield break;
        }

        int reqW = Mathf.Clamp(captureWidth,  1, MetacamMaxScreenshot);
        int reqH = Mathf.Clamp(captureHeight, 1, MetacamMaxScreenshot);
        string url = $"{serverConfig.HttpUrl}/capture-screenshot" +
                     $"?width={reqW}&height={reqH}";

        LogInfo($"Screenshot: requesting {reqW}x{reqH} via /capture-screenshot…");

        // Auto-hide the on-screen viewfinder so its frame is NOT baked into the metacam
        // capture the VLM/cropper reads. The capture runs server-side (adb) hundreds of ms
        // after we POST, so dropping the frame for one render now suffices; restored in the
        // finally so it always comes back, success or fail.
        var viewfinder = ScreenshotViewfinder.Active;
        if (viewfinder != null)
        {
            viewfinder.SuppressForCapture(true);
            yield return null;   // render one frame without the viewfinder before capturing
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var req = UnityWebRequest.PostWwwForm(url, string.Empty);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.timeout = timeoutSeconds;

            yield return req.SendWebRequest();

            sw.Stop();
            float secs = sw.ElapsedMilliseconds / 1000f;

            if (req.result != UnityWebRequest.Result.Success)
            {
                LogError($"Screenshot FAILED: {req.error} (code {req.responseCode}) after {secs:0.0}s — " +
                         $"is the server running and the headset awake?");
            }
            else
            {
                byte[] data = req.downloadHandler.data;
                if (data == null || data.Length == 0)
                {
                    LogError($"Screenshot: empty response after {secs:0.0}s — metacam returned a 0-byte file " +
                             $"(requested {reqW}x{reqH}; >8128 yields empty, or the headset is asleep/off-head).");
                }
                else
                {
                    if (_tex == null) _tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (_tex.LoadImage(data))   // resizes the texture to fit
                    {
                        int kb = data.Length / 1024;
                        LogInfo($"Screenshot OK: {_tex.width}x{_tex.height} (requested {reqW}x{reqH}, {kb} KB) in {secs:0.0}s");

                        // With the client-side 2160 square clamp above, request==result on a healthy
                        // pipeline — so any mismatch is a REAL anomaly: a 16:9 3840×2160 here means the
                        // device-side clamp shrank again (metacam update) or a stale server ignored our
                        // size; a 1440 fallback means the old wrong --ei keys (restart the server).
                        if (_tex.width != reqW || _tex.height != reqH)
                            LogWarn($"Screenshot size mismatch: requested {reqW}x{reqH} but got {_tex.width}x{_tex.height}. " +
                                    $"16:9 result = metacam clamped the size again (device update? re-probe the cap); " +
                                    $"1440 fallback = stale server sending wrong --ei keys (restart the server).");

                        DebugLog.EmitScreenshot(_tex);
                        success = true;
                    }
                    else
                    {
                        LogError($"Screenshot: JPEG decode failed ({data.Length / 1024} KB) after {secs:0.0}s");
                    }
                }
            }
        }
        finally
        {
            if (viewfinder != null) viewfinder.SuppressForCapture(false);
        }

        // On success (crop requested), pull the server crop of the frame we just stored so the caller can
        // preview the exact cropped build the VLM will read (not the full desk). Best-effort: a miss leaves
        // LastCrop null and the caller falls back to LastCapture. Runs before onComplete so LastCrop is ready.
        if (success && fetchCrop)
            yield return FetchCropRoutine();

        _busy = false;
        onComplete?.Invoke(success);
    }

    /// <summary>
    /// Ask the server to crop the just-captured frame and decode it into <see cref="LastCrop"/>.
    /// POSTs /crop-test with NO file part, so the server crops the metacam screenshot the preceding
    /// /capture-screenshot stored (the verify slot) using the live CROP_METHOD — WITHOUT invoking the
    /// VLM. This is production-parity: the same bytes a real verify would send the model. Best-effort;
    /// any failure just leaves LastCrop unchanged (the caller shows the raw capture instead).
    /// </summary>
    private IEnumerator FetchCropRoutine()
    {
        var form = new WWWForm();
        form.AddField("source", "chat_preview");   // no file → crop the stored frame; blank method → CROP_METHOD

        using var req = UnityWebRequest.Post($"{serverConfig.HttpUrl}/crop-test", form);
        req.timeout = timeoutSeconds;
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            LogWarn($"Crop preview: /crop-test failed ({req.error}, code {req.responseCode}) — preview will show the raw frame");
            yield break;
        }

        byte[] data = req.downloadHandler.data;
        if (data == null || data.Length == 0)
        {
            LogWarn("Crop preview: empty /crop-test response — preview will show the raw frame");
            yield break;
        }

        if (_cropTex == null) _cropTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (_cropTex.LoadImage(data))   // resizes to fit
        {
            _cropValid = true;   // this crop belongs to the current capture → LastCrop now serves it
            string meta = req.GetResponseHeader("X-Crop-Meta");
            LogInfo($"Crop preview OK: {_cropTex.width}x{_cropTex.height} ({data.Length / 1024} KB) {meta}");
            // Broadcast the crop so ANY panel that shows "what the VLM sees" (the chat preview, the debug
            // overlay) updates regardless of which path triggered this capture — chat button, hand gesture
            // in screenshot mode, or controller. Without this the crop only reaches the caller's onComplete,
            // so a hands-free gesture capture never lands in the chat panel.
            DebugLog.EmitCrop(_cropTex, meta);
        }
        else
        {
            LogWarn($"Crop preview: JPEG decode failed ({data.Length / 1024} KB) — preview will show the raw frame");
        }
    }

    // ─────────────────────── Logging ───────────────────────
    // Mirror every outcome to BOTH the Unity Console (Debug.*, visible to
    // developers / in editor) and the in-headset debug panel (DebugLog). Until
    // now ScreenshotCapture only published to the panel, so metacam failures were
    // invisible in the Console.

    private static void LogInfo(string msg)  { Debug.Log($"[ScreenshotCapture] {msg}");        DebugLog.Log(msg); }
    private static void LogWarn(string msg)  { Debug.LogWarning($"[ScreenshotCapture] {msg}");  DebugLog.Log(msg); }
    private static void LogError(string msg) { Debug.LogError($"[ScreenshotCapture] {msg}");    DebugLog.Log(msg); }

    private void OnDestroy()
    {
        if (_tex != null) Destroy(_tex);
        if (_cropTex != null) Destroy(_cropTex);
    }
}
