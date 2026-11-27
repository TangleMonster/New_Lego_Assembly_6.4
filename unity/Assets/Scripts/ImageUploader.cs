using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;
using Meta.XR.BuildingBlocks.AIBlocks;

/// <summary>
/// The single submit path for sending the camera frame onward. It captures the
/// current frame (via CameraCapture) and then either:
///
///   • sends it to the VLM through the Meta SDK (LlmAgent → CustomBackendProvider,
///     which uploads to /upload-image and chats over WS) — the default, or
///   • only uploads it to /upload-image and skips the VLM round-trip, when the
///     VLM is interrupted.
///
/// Both upload-to-server and send-to-VLM live here so there is one place that
/// owns "what leaves the headset".
/// </summary>
public class ImageUploader : MonoBehaviour
{
    /// <summary>Which image the VLM verifies against on Submit.</summary>
    public enum CaptureSource
    {
        /// <summary>Upload the PCA passthrough camera frame (blurry, fast, on-device).</summary>
        Camera,
        /// <summary>Trigger the server's metacam composited screenshot (sharp, slower, adb).</summary>
        Screenshot,
    }

    [Header("Capture Source")]
    [Tooltip("Camera = upload the on-device passthrough frame. Screenshot = trigger the " +
             "server metacam composited view (sharper) and let the VLM read that instead.")]
    [SerializeField] private CaptureSource captureSource = CaptureSource.Camera;

    [Header("Sources")]
    [Tooltip("Camera capture component that produces the frame to submit (Camera source).")]
    [SerializeField] private CameraCapture cameraCapture;
    [Tooltip("Server metacam screenshot component (required for Screenshot source).")]
    [SerializeField] private ScreenshotCapture screenshotCapture;
    [Tooltip("Meta AI agent used to send the prompt + frame to the VLM.")]
    [SerializeField] private LlmAgent llmAgent;

    [Header("Server")]
    [Tooltip("Shared server address. Create via Assets -> Create -> Lego -> Server Config.")]
    [SerializeField] private ServerConfig serverConfig;
    [Range(1, 100)]
    [Tooltip("JPEG quality used when encoding the frame for upload-only.")]
    [SerializeField] private int jpegQuality = 90;
    [SerializeField] private int timeoutSeconds = 30;

    [Header("VLM")]
    [Tooltip("Default OFF = upload + send to VLM. Tick to INTERRUPT: only upload " +
             "the frame to the server and skip the VLM round-trip.")]
    [SerializeField] private bool interruptVlm = false;

    /// <summary>True when the next Submit() will reach the VLM.</summary>
    public bool WillSendToVlm => !interruptVlm && llmAgent != null;

    /// <summary>Which capture source Submit() uses. Switchable at runtime (e.g. debug panel).</summary>
    public CaptureSource Source
    {
        get => captureSource;
        set => captureSource = value;
    }

    /// <summary>Whether the VLM round-trip is currently interrupted (upload-only).</summary>
    public bool InterruptVlm
    {
        get => interruptVlm;
        set => interruptVlm = value;
    }

    /// <summary>Capture the current frame and submit it with the given prompt.</summary>
    public void Submit(string prompt)
    {
        DebugLog.Log($"Submit source = {captureSource} (\"{prompt}\")");
        if (captureSource == CaptureSource.Screenshot)
        {
            SubmitScreenshot(prompt);
            return;
        }

        Texture2D frame = cameraCapture != null ? cameraCapture.Capture() : null;

        if (WillSendToVlm)
        {
            DebugLog.Log($"Submit → VLM: \"{prompt}\"");
            // TEMP: route everything through the server-side metacam screenshot.
            // Always null 2-arg so NO client frame is uploaded (never the single-arg
            // overload, which would auto-capture a passthrough frame). The VLM reads
            // the metacam image the server holds.
            CustomBackendProvider.UseServerScreenshot = true;
            _ = llmAgent.SendPromptAsync(prompt, (Texture2D)null);
        }
        else
        {
            if (frame == null)
            {
                DebugLog.Log("Upload-only: no frame (camera not ready)");
                return;
            }
            DebugLog.Log($"Submit → upload-only (VLM interrupted): \"{prompt}\"");
            StartCoroutine(UploadOnly(frame));
        }
    }

    /// <summary>
    /// Screenshot source: trigger the server metacam capture (which stores the screenshot
    /// in the VLM image slot server-side), then send the prompt with NO client frame so
    /// the VLM reads that screenshot instead of an uploaded camera frame.
    /// </summary>
    private void SubmitScreenshot(string prompt)
    {
        if (screenshotCapture == null)
        {
            DebugLog.Log("Screenshot submit: ScreenshotCapture not assigned");
            return;
        }

        screenshotCapture.Capture(ok =>
        {
            if (!ok)
            {
                DebugLog.Log("Screenshot submit: capture failed, not sending to VLM");
                return;
            }
            if (WillSendToVlm)
            {
                DebugLog.Log($"Submit → VLM (screenshot): \"{prompt}\"");
                // Use the TWO-arg overload with null: the single-arg
                // SendPromptAsync(string) auto-captures a passthrough frame
                // (LlmAgent.TryCapturePassthroughImage) which would POST
                // /upload-image and OVERWRITE the metacam screenshot we just
                // stored. Passing image=null bypasses the capture entirely, so the
                // VLM reads the server-side screenshot. UseServerScreenshot stays
                // as a backstop in case a frame slips in some other way.
                CustomBackendProvider.UseServerScreenshot = true;
                _ = llmAgent.SendPromptAsync(prompt, (Texture2D)null);
            }
            else
            {
                DebugLog.Log("Screenshot stored on server (VLM interrupted)");
            }
        });
    }

    private IEnumerator UploadOnly(Texture2D frame)
    {
        if (serverConfig == null)
        {
            DebugLog.Log("Upload-only: ServerConfig not assigned");
            yield break;
        }

        byte[] data = frame.EncodeToJPG(jpegQuality);

        var form = new WWWForm();
        form.AddBinaryData("file", data, $"quest3_{DateTime.UtcNow:yyyyMMdd_HHmmss}.jpg", "image/jpeg");
        form.AddField("source",    "quest3_upload_only");
        form.AddField("timestamp", DateTime.UtcNow.ToString("o"));

        using var req = UnityWebRequest.Post($"{serverConfig.HttpUrl}/upload-image", form);
        req.timeout = timeoutSeconds;

        DebugLog.Log($"Uploading {data.Length / 1024} KB → /upload-image");
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
            DebugLog.Log($"Upload FAILED: {req.error} (code {req.responseCode})");
        else
            DebugLog.Log($"Upload OK: {req.downloadHandler.text}");
    }
}
