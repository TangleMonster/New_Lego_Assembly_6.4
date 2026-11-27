using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Shared, render-pipeline-correct piece-thumbnail capture used by BOTH the runtime
/// <see cref="PieceThumbnailRenderer"/> and the editor baker (Tools/Lego/Bake Piece Thumbnails), so a
/// pre-baked PNG and a live-rendered fallback are pixel-identical (same framing, light and readback path).
/// Also owns the Resources-path convention that keys a baked image by model + piece.
///
/// The runtime renderer normally LOADS these baked PNGs (Resources.Load) instead of rendering every piece
/// through a camera each session — the source of the "244 Camera.Render calls / frame hitch" on the piece
/// list. Bake once per model (parts are static); a piece with no baked image falls back to a live render
/// that matches, so a partial/absent bake never breaks the list.
/// </summary>
public static class PieceThumbnailCapture
{
    /// <summary>Resources sub-folder holding baked piece thumbnails (Assets/Resources/&lt;this&gt;/…).</summary>
    public const string ResourceRoot = "PieceThumbnails";

    /// <summary>Resources.Load path (NO extension, forward slashes) for a piece's baked thumbnail. The baker
    /// writes to Assets/Resources/&lt;this&gt;.png. modelKey == steps-root name; pieceId == piece GameObject
    /// name (PieceInfo.id).</summary>
    public static string ResourcePath(string modelKey, string pieceId)
        => $"{ResourceRoot}/{Sanitize(modelKey)}/{Sanitize(pieceId)}";

    /// <summary>File-safe form of a model/piece name. The IDENTICAL rule runs on both the bake side (file name)
    /// and the load side (Resources key), so a baked file resolves back to its runtime key. Keeps
    /// [A-Za-z0-9_-]; every other character (spaces, dots, slashes, …) becomes '_'.</summary>
    public static string Sanitize(string s)
    {
        if (string.IsNullOrEmpty(s)) return "_";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
            sb.Append(ok ? c : '_');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Render <paramref name="source"/> to a fresh RGBA32 <see cref="Texture2D"/> using the supplied,
    /// pre-configured camera / render texture / light. Clones the source into a staging origin, frames it in a
    /// 3/4 view, renders through the active Scriptable Render Pipeline via the render-REQUEST path (the legacy
    /// <c>Camera.Render</c> returns a black image under URP at runtime), reads the pixels back, and destroys
    /// the clone. Works in play mode AND edit mode (the baker). Returns null if the source/cam/rt is null.
    /// </summary>
    public static Texture2D Render(GameObject source, Camera cam, RenderTexture rt, Light light,
                                   int resolution, float fov, float lightIntensity, Vector3 origin)
    {
        if (source == null || cam == null || rt == null) return null;

        var clone = Object.Instantiate(source);
        clone.name = "_ThumbClone";
        clone.hideFlags = HideFlags.HideAndDontSave;
        clone.SetActive(true);
        foreach (var r in clone.GetComponentsInChildren<Renderer>()) r.enabled = true;

        Bounds b = ComputeBounds(clone);
        clone.transform.position = origin - b.center + clone.transform.position;

        // 3/4 view: slightly above and to the right, framed so the piece's largest half-extent fits the FOV.
        float halfDiag = Mathf.Max(b.extents.x, Mathf.Max(b.extents.y, b.extents.z));
        float dist     = Mathf.Max(halfDiag / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) * 1.6f, 0.05f);
        cam.transform.position = origin + new Vector3(dist * 0.5f, dist * 0.45f, -dist);
        cam.transform.LookAt(origin);

        bool prevLightOn = light != null && light.enabled;
        if (light != null) { light.intensity = lightIntensity; light.enabled = true; }
        RenderToTarget(cam, rt);
        if (light != null) light.enabled = prevLightOn;

        RenderTexture prevActive = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, resolution, resolution), 0, 0);
        tex.Apply();
        RenderTexture.active = prevActive;

        if (Application.isPlaying) Object.Destroy(clone); else Object.DestroyImmediate(clone);
        return tex;
    }

    static void RenderToTarget(Camera cam, RenderTexture rt)
    {
        if (GraphicsSettings.currentRenderPipeline != null)
        {
            var request = new RenderPipeline.StandardRequest { destination = rt };
            if (RenderPipeline.SupportsRenderRequest(cam, request))
            {
                RenderPipeline.SubmitRenderRequest(cam, request);
                return;
            }
        }
        // Built-in pipeline (or unsupported request): the legacy synchronous render. Reliable in edit mode.
        bool was = cam.enabled;
        cam.targetTexture = rt;
        cam.enabled = true;
        cam.Render();
        cam.enabled = was;
    }

    static Bounds ComputeBounds(GameObject go)
    {
        var renderers = go.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.one * 0.05f);
        var b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
        return b;
    }
}
