using UnityEngine;
using Meta.XR;

/// <summary>
/// Capture source #1 — the PCA passthrough camera frame (the blurry in-headset
/// view that gets uploaded to the VLM). Wraps the shared PassthroughFrameCapture
/// readback and owns the reusable buffer. Pure capture: returns the frame and
/// mirrors it to the debug overlay; it does not upload or send anything.
/// </summary>
public class CameraCapture : MonoBehaviour
{
    [Tooltip("Official Meta Passthrough Camera component (com.meta.xr.mrutilitykit).")]
    [SerializeField] private PassthroughCameraAccess cameraAccess;

    private Texture2D _buffer;

    public bool IsReady => cameraAccess != null && cameraAccess.IsPlaying;

    /// <summary>
    /// GPU→CPU readback of the current passthrough frame. Returns null if the
    /// camera is unavailable or has no frame yet.
    /// </summary>
    public Texture2D Capture()
    {
        // The ArUco coordinator gates the camera stream OFF while tracking doesn't need it, so the
        // component may be disabled here. Kick it back on and report "no frame" — the stream takes
        // ~0.5s to restart, so the caller (or the user pressing again) retries once it's up. The
        // coordinator's gate will switch it off again a couple of seconds later.
        if (cameraAccess != null && !cameraAccess.isActiveAndEnabled)
        {
            cameraAccess.enabled = true;
            DebugLog.Log("CameraCapture: passthrough camera stream was gated off — restarting, retry shortly");
            return null;
        }
        var frame = PassthroughFrameCapture.Capture(cameraAccess, ref _buffer);
        DebugLog.EmitCameraFrame(frame);
        return frame;
    }

    private void OnDestroy()
    {
        if (_buffer != null) Destroy(_buffer);
    }
}
