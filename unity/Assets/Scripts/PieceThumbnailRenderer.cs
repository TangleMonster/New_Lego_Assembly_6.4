using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Renders each unique piece to a Texture2D by:
///   1. Cloning the piece GameObject to a staging area far below the scene (Y = -9999)
///   2. Pointing a dedicated off-screen Camera at it
///   3. Reading the rendered pixels into a Texture2D and caching it on PieceInfo.thumbnail
///
/// No extra Unity layers required — the staging area is outside every AR camera frustum.
/// </summary>
public class PieceThumbnailRenderer : MonoBehaviour
{
    [SerializeField] private int   resolution  = 256;
    [SerializeField] private Color bgColor     = Color.white; // white background behind the captured piece
    [SerializeField] private float fov         = 35f;
    [SerializeField] private float stageY      = -9999f; // well below any AR scene content
    [Tooltip("Brightness of the capture-only light that lights the piece (the AR scene has near-black ambient, " +
             "so without this the cloned bricks render almost black).")]
    [SerializeField] private float lightIntensity = 0.7f;

    [Header("Baked thumbnails")]
    [Tooltip("Load pre-baked PNGs from Resources/PieceThumbnails/<model>/<piece> (built by Tools/Lego/Bake " +
             "Piece Thumbnails) INSTEAD of rendering each piece through a camera at runtime — this removes the " +
             "per-session 244× Camera.Render hitch on the piece list. A piece with no baked image falls back to " +
             "a live render that matches. Turn OFF to always render at runtime (old behaviour).")]
    [SerializeField] private bool useBakedThumbnails = true;

    private Camera        _cam;
    private RenderTexture _rt;
    private Light         _light;   // enabled ONLY during each synchronous capture render (no scene pollution)

    // Persistent thumbnail cache, keyed "{modelKey}/{pieceId}". This component is NOT recreated on model switch,
    // so the cache survives switches — a switch-back reuses the cached texture (no clone / ReadPixels / Apply),
    // which is what makes switching between already-seen models instant. The cache OWNS these textures (they are
    // reused across rebuilds and never Destroyed on rebuild), so they are freed only in OnDestroy.
    private readonly Dictionary<string, Texture2D> _cache = new();

    // Baked (Resources-owned) textures loaded from disk — SHARED assets, so unlike _cache they are NEVER
    // Destroyed here. _bakedMissing remembers keys with no baked image so we don't Resources.Load them again.
    private readonly Dictionary<string, Texture2D> _baked        = new();
    private readonly HashSet<string>               _bakedMissing = new();

    // ── Lifecycle ────────────────────────────────────────────────

    void Awake()
    {
        var camGO = new GameObject("_ThumbnailCamera");
        camGO.transform.SetParent(transform);

        _cam = camGO.AddComponent<Camera>();
        _cam.clearFlags      = CameraClearFlags.SolidColor;
        _cam.backgroundColor = bgColor;
        _cam.fieldOfView     = fov;
        _cam.nearClipPlane   = 0.001f;
        _cam.farClipPlane    = 1000f;
        _cam.enabled         = false; // only activated during capture

        _rt = new RenderTexture(resolution, resolution, 24, RenderTextureFormat.ARGB32);
        _cam.targetTexture = _rt;

        // A directional light parented to the camera (lights the faces the camera sees). Kept DISABLED and
        // flicked on only around the synchronous _cam.Render() below, so the live AR scene never sees it.
        var lightGO = new GameObject("_ThumbnailLight");
        lightGO.transform.SetParent(camGO.transform, false);
        lightGO.transform.localRotation = Quaternion.Euler(20f, -12f, 0f);   // slight 3/4 angle for form
        _light = lightGO.AddComponent<Light>();
        _light.type      = LightType.Directional;
        _light.intensity = lightIntensity;
        _light.color     = Color.white;
        _light.enabled   = false;
    }

    void OnDestroy()
    {
        if (_rt) _rt.Release();

        // The cache owns its textures — free them here (they are never Destroyed on rebuild).
        foreach (var tex in _cache.Values)
            if (tex != null) Destroy(tex);
        _cache.Clear();
    }

    // ── Public API ───────────────────────────────────────────────

    /// <summary>
    /// Captures thumbnails for all pieces sequentially.
    /// Yields one frame between each capture so the main thread stays responsive.
    /// onProgress(done, total) is called after each capture.
    /// modelKey identifies the active model so the cache distinguishes pieces across models.
    /// </summary>
    public IEnumerator CaptureAll(List<PieceInfo> pieces,
                                  string modelKey,
                                  System.Action<int, int> onProgress = null)
    {
        for (int i = 0; i < pieces.Count; i++)
        {
            yield return StartCoroutine(CaptureSingle(pieces[i], modelKey));
            onProgress?.Invoke(i + 1, pieces.Count);
        }
    }

    /// <summary>Back-compat overload for callers with no model key — uses an empty key (no cross-model
    /// separation). The piece-list panels MUST use the keyed overload above so switch-back stays instant.</summary>
    public IEnumerator CaptureAll(List<PieceInfo> pieces,
                                  System.Action<int, int> onProgress = null)
        => CaptureAll(pieces, "", onProgress);

    // ── Internal ─────────────────────────────────────────────────

    IEnumerator CaptureSingle(PieceInfo info, string modelKey)
    {
        // --- Cache hit: reuse the persisted texture (no clone / ReadPixels / Apply). This is what makes
        //     switching back to an already-rendered model instant. -----------------------------------------
        string key = modelKey + "/" + info.id;
        if (_cache.TryGetValue(key, out var cached) && cached != null)
        {
            info.thumbnail = cached;
            yield break;
        }

        // --- Baked PNG (Tools/Lego/Bake Piece Thumbnails): just LOAD it — no clone / render / ReadPixels.
        //     This is the fast path that removes the per-session 244× Camera.Render hitch. Completes
        //     synchronously (no frame gap), so a fully-baked model builds its whole list in ~one frame.
        if (useBakedThumbnails)
        {
            Texture2D baked = LoadBaked(modelKey, info.id);
            if (baked != null) { info.thumbnail = baked; yield break; }
        }

        // --- No cache and no baked image: render the piece live (identical framing to the baker). ---------
        Texture2D tex = PieceThumbnailCapture.Render(info.sourceGO, _cam, _rt, _light,
                                                     resolution, fov, lightIntensity, new Vector3(0f, stageY, 0f));
        if (tex == null) yield break;

        // Cache OWNS the texture (persists across rebuilds; freed only in OnDestroy).
        _cache[key]    = tex;
        info.thumbnail = tex;

        yield return null; // one frame gap — keeps frame rate smooth on the (now rare) live-render path
    }

    /// <summary>Load a piece's pre-baked thumbnail from Resources, remembering hits (shared, never freed) and
    /// misses so each key is Resources.Load-ed at most once. Null when no baked image exists (→ live render).</summary>
    Texture2D LoadBaked(string modelKey, string pieceId)
    {
        string key = modelKey + "/" + pieceId;
        if (_baked.TryGetValue(key, out var t)) return t;
        if (_bakedMissing.Contains(key)) return null;

        var loaded = Resources.Load<Texture2D>(PieceThumbnailCapture.ResourcePath(modelKey, pieceId));
        if (loaded != null) _baked[key] = loaded;
        else                _bakedMissing.Add(key);
        return loaded;
    }
}
