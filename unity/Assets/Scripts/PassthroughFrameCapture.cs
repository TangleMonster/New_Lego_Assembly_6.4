using UnityEngine;
using Meta.XR;

/// <summary>
/// Shared GPU→CPU readback of the Passthrough camera frame, so the readback
/// logic lives in one place for every caller (e.g. CameraCapture).
/// </summary>
public static class PassthroughFrameCapture
{
    /// <summary>
    /// Reads the current Passthrough frame into <paramref name="buffer"/>
    /// (reallocated only when the source size changes) and returns it.
    /// Returns null if the camera is unavailable or has no frame yet.
    /// </summary>
    public static Texture2D Capture(PassthroughCameraAccess cameraAccess, ref Texture2D buffer)
    {
        if (cameraAccess == null || !cameraAccess.IsPlaying) return null;

        var source = cameraAccess.GetTexture();
        if (source == null) return null;

        if (buffer == null || buffer.width != source.width || buffer.height != source.height)
        {
            if (buffer != null) Object.Destroy(buffer);
            buffer = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
        }

        var prevRT = RenderTexture.active;
        var tempRT = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(source, tempRT);
        RenderTexture.active = tempRT;
        buffer.ReadPixels(new Rect(0, 0, tempRT.width, tempRT.height), 0, 0);
        buffer.Apply();
        RenderTexture.active = prevRT;
        RenderTexture.ReleaseTemporary(tempRT);

        return buffer;
    }
}
