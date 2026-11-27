using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Study;

/// <summary>
/// The independent piece-preview window that pops up beside the piece list. Hosts a live <see cref="PiecePreview3D"/>
/// plus the piece's id / colour, a close button, and a corner resize handle. Resizing the window scales the 3D
/// piece in sync (<see cref="ResizeBy"/> → <see cref="PiecePreview3D.SetDisplayScale"/>). Initial size + 3D fit
/// are script-configurable. Closable; reopening loads a fresh clone.
/// </summary>
public class PiecePreviewPopup : MonoBehaviour
{
    [Header("Window")]
    [Tooltip("The window object toggled on Show/Hide (its CanvasGroup blocks raycasts while open).")]
    [SerializeField] private GameObject root;
    [Tooltip("The window RectTransform resized by the handle.")]
    [SerializeField] private RectTransform windowRect;
    [SerializeField] private Button closeButton;
    [Tooltip("ISDK ray/poke interaction nodes (ISDK_RayCanvasInteraction / ISDK_PokeCanvasInteraction). " +
             "Each carries a full-canvas ray/poke surface, so leaving them active while the popup is hidden " +
             "keeps the controller ray blocked. Toggled together with the window. Currently they sit UNDER " +
             "the window so root.SetActive already cascades them off — wiring them here is a belt-and-suspenders " +
             "guard that survives any future re-parenting (mirrors DebugMonitor.hideWithPanel).")]
    [SerializeField] private GameObject[] hideWithWindow;

    [Header("Content")]
    [SerializeField] private PiecePreview3D preview;
    [SerializeField] private TMP_Text idText;
    [SerializeField] private Image colorSwatch;
    [SerializeField] private TMP_Text colorNameText;

    [Header("Size (script-configurable)")]
    [SerializeField] private Vector2 initialSize = new Vector2(340f, 400f);
    [SerializeField] private Vector2 minSize = new Vector2(220f, 260f);
    [SerializeField] private Vector2 maxSize = new Vector2(680f, 760f);

    Vector2 _baseSize;
    PieceInfo _current;
    int _currentId = -1;

    // Resize logging: ResizeBy runs every drag frame, so one ui/popup_resize is logged once the size settles.
    Coroutine _resizeLogCo;
    float _resizeLogAt;

    public bool IsOpen => root != null && root.activeSelf;
    public PieceInfo Current => _current;

    /// <summary>Fired when the window is shown (true) or hidden (false). <c>PieceListPanel</c> wires this so the
    /// piece tray can suppress its current-leaf highlight while the popup covers it (the outline would otherwise
    /// bleed over the window). Fired on every Show/Hide, including the initial Awake hide.</summary>
    public System.Action<bool> VisibilityChanged;

    /// <summary>The 3D piece anchor's transform — wire this into <c>AnimationView.flyInLeadInPoint</c> so new
    /// pieces appear to fly out of this popup into the model.</summary>
    public Transform PreviewAnchor => preview != null ? preview.transform : null;

    void Awake()
    {
        if (closeButton != null) closeButton.onClick.AddListener(Hide);
        _baseSize = initialSize;
        ApplySize(initialSize);
        Hide();
    }

    /// <summary>Open the window on <paramref name="info"/> (loads a fresh 3D clone). <paramref name="id"/> is
    /// the piece's step-local id (matching the main-body labels); -1 = no floating id.</summary>
    public void Show(PieceInfo info, int id = -1)
    {
        if (info == null) return;
        StudyLog.Event("ui/popup_show", data: StudyLog.Kv("piece", info.id));
        _current = info; _currentId = id;
        SetWindowActive(true);
        if (preview != null) preview.SetPiece(info.sourceGO, id);
        if (idText != null)        idText.text = info.id;
        if (colorSwatch != null)   colorSwatch.color = info.color;
        if (colorNameText != null) colorNameText.text = info.colorName;
    }

    public void Hide()
    {
        // Only a real close is logged — Awake and repeated Hide calls (rebuilds) have no piece up.
        if (IsOpen && _current != null)
            StudyLog.Event("ui/popup_hide", data: StudyLog.Kv("piece", _current.id));
        if (preview != null) preview.ClearPiece();
        _current = null;
        SetWindowActive(false);
    }

    /// <summary>Toggle the window AND its sibling ISDK ray/poke nodes together, so a hidden popup stops
    /// eating the controller ray. The interaction surfaces normally live under <see cref="root"/> (so this
    /// is redundant with the parent cascade today), but routing through here guarantees they go inactive
    /// even if they get re-parented outside the window later. Mirrors DebugMonitor.SetVisible/hideWithPanel.</summary>
    void SetWindowActive(bool on)
    {
        if (root != null) root.SetActive(on);
        if (hideWithWindow != null)
            foreach (var go in hideWithWindow)
                if (go != null) go.SetActive(on);
        VisibilityChanged?.Invoke(on);
    }

    public void Toggle(PieceInfo info, int id = -1)
    {
        if (IsOpen && _current == info) Hide();
        else Show(info, id);
    }

    // ─────────────────────── Resize (handle → window + 3D piece) ───────────────────────

    /// <summary>Grow/shrink the window by a screen-space drag delta, clamped, and scale the piece to match.</summary>
    public void ResizeBy(Vector2 deltaPixels)
    {
        if (windowRect == null) return;
        Vector2 s = windowRect.sizeDelta + new Vector2(deltaPixels.x, -deltaPixels.y);
        ApplySize(new Vector2(Mathf.Clamp(s.x, minSize.x, maxSize.x),
                              Mathf.Clamp(s.y, minSize.y, maxSize.y)));

        // OnDrag calls this every frame — settle-debounced so one gesture logs one event.
        _resizeLogAt = Time.unscaledTime + 0.5f;
        if (_resizeLogCo == null && isActiveAndEnabled) _resizeLogCo = StartCoroutine(LogResizeSettled());
    }

    IEnumerator LogResizeSettled()
    {
        while (Time.unscaledTime < _resizeLogAt) yield return null;
        _resizeLogCo = null;
        float scale = windowRect != null && _baseSize.x > 1f ? windowRect.sizeDelta.x / _baseSize.x : 1f;
        StudyLog.Event("ui/popup_resize", data: StudyLog.Kv("scale", Mathf.Round(scale * 100f) / 100f));
    }

    void ApplySize(Vector2 s)
    {
        if (windowRect != null) windowRect.sizeDelta = s;
        if (preview != null)
        {
            float k = _baseSize.x > 1f ? s.x / _baseSize.x : 1f;
            preview.SetDisplayScale(k);
        }
    }

    /// <summary>Override the starting window size + piece scale baseline from script.</summary>
    public void SetInitialSize(Vector2 s)
    {
        initialSize = s;
        _baseSize = s;
        ApplySize(s);
    }
}
