using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using HighlightPlus;
using Oculus.Interaction;   // IInteractableView / PointableElement — ray-click for the minimize button
using Lego.Composition;     // CompositionRoot.Active — baseline (Set B) flag + bus subscription
using Lego.Core.Messaging;  // BaselineModeChanged
using Lego.Study;

/// <summary>
/// Pops up ALL of the current step's new pieces at once as a tray of live, auto-rotating 3D previews. Each
/// item is a <see cref="PiecePreview3D"/> (a real world-space clone, NOT a RenderTexture — so a handful of
/// pieces is cheap), laid out in a centered grid. Driven by <c>PieceListPanel</c> on step change.
///
/// Each item auto-rotates and can be GRABBED to rotate/inspect in place (grab rig + grabRotationRate) — the
/// manipulation that used to live in the detail popup now runs directly on the tray pieces (the popup is
/// retired). A grabbed item eases home on release so the grid stays tidy. Items are pooled across steps
/// (clones freed on Hide).
///
/// Backplate: behind the pieces sits a dark panel styled exactly like the piece-preview popup (same PanelBg +
/// header bar), built at RUNTIME and auto-fitted to the grid. Its header carries a MINIMIZE button (collapses
/// to the title bar instead of closing). When no backplate prefab is assigned, the built-in panel's minimize
/// button reuses <see cref="itemGrabRigPrefab"/> as its ray-click target (only the rig's RayInteractable is
/// wired, so the grab side stays inert); with a prefab (default), the prefab's own uGUI button is used instead.
/// Style only — no colour info / drag surface / resize handle.
/// </summary>
public class PiecePreviewTray : MonoBehaviour
{
    [Tooltip("Container that items are parented to and that toggles on Show/Hide. Defaults to this object.")]
    [SerializeField] private GameObject root;

    [Header("Layout (metres)")]
    [Tooltip("Display size (largest dimension) of each tray item.")]
    [SerializeField] private float itemFitSize = 0.07f;
    [Tooltip("Horizontal gap between item centres.")]
    [SerializeField] private float spacing = 0.12f;
    [Tooltip("Vertical gap between rows.")]
    [SerializeField] private float rowSpacing = 0.13f;
    [Tooltip("Max items per ROW = number of columns. In row fill (default) the row wraps after this many; in " +
             "column fill it caps the number of columns.")]
    [SerializeField] private int maxPerRow = 5;
    [Tooltip("Max items per COLUMN = number of rows. 0 = unlimited (rows grow as needed). In column fill the " +
             "column wraps after this many; in row fill it caps the number of rows.")]
    [SerializeField] private int maxPerColumn = 0;
    [Tooltip("OFF = fill row by row (left→right, wrap at maxPerRow). ON = fill column by column (top→bottom, " +
             "wrap at maxPerColumn).")]
    [SerializeField] private bool fillByColumn = false;

    [Header("Spin")]
    [Tooltip("Axis each item spins around (direction = sign).")]
    [SerializeField] private Vector3 autoRotateAxis = Vector3.up;
    [SerializeField] private float autoRotateSpeed = 30f;

    [Header("ID label (same as the popup — floats the piece id over each item)")]
    [Tooltip("Show the floating piece id (PieceIdVisualizer) over each tray item.")]
    [SerializeField] private bool showIds = true;
    [Tooltip("World font size of each item's id.")]
    [SerializeField] private float idFontSize = 0.03f;
    [Tooltip("How high above each item the id floats (world metres) — pinned, does not spin with the piece.")]
    [SerializeField] private float idHeight = 0.05f;

    [Header("Grab → rotate in place (VR)")]
    [Tooltip("ISDK GRAB rig prefab applied to EVERY item (grabRigPrefab: Grabbable + GrabFreeTransformer + " +
             "RayInteractable). A ray-grab lets you rotate/inspect the piece IN PLACE — the manipulation logic " +
             "that used to live in the detail popup now runs here (the popup is retired). Null = display-only. " +
             "For a display-only tray, point this at the ray-only rig instead.")]
    [SerializeField] private GameObject itemGrabRigPrefab;
    [Tooltip("Rotation-rate multiplier while a tray item is grabbed (degrees the piece turns per degree of hand " +
             "rotation). Matches the retired popup's feel (2 = double speed). Move/zoom stay 1:1.")]
    [SerializeField] private float grabRotationRate = 2f;
    [Tooltip("ON = uniform FIXED-size click colliders (colliderSize) so they don't overlap — control the gap " +
             "with spacing/rowSpacing, NOT the model. OFF = auto-fit each piece × colliderPadding.")]
    [SerializeField] private bool useFixedColliderSize = true;
    [Tooltip("World side length of each fixed click collider (when useFixedColliderSize is ON). Keep < spacing.")]
    [SerializeField] private float colliderSize = 0.05f;
    [Tooltip("Used only when useFixedColliderSize is OFF (auto-fit × this factor).")]
    [SerializeField] private float colliderPadding = 2f;
    [Tooltip("Grow each item slightly while a ray hovers it (eases back on unhover). OFF = no hover grow. " +
             "Keep the multiplier modest so a hovered item doesn't overlap its neighbours in a tight grid.")]
    [SerializeField] private bool hoverScale = true;
    [Tooltip("Hover grow multiplier for tray items (e.g. 1.15 = 15% bigger).")]
    [SerializeField] private float hoverScaleMultiplier = 1.15f;

    [Header("Current-leaf highlight (mark the CURRENT sub-step's pieces)")]
    [Tooltip("HighlightPlus profile on the tray items whose piece belongs to the CURRENT sub-step (leaf) — the " +
             "pieces to place right now. Wire this to the SAME HighlightProfile the main body uses (the one on " +
             "HighlightView's HighlightConfig) so the tray highlight matches the model. Empty = default outline. " +
             "Driven by the piece-list panel on step change.")]
    [SerializeField] private HighlightProfile leafHighlightProfile;

    [Header("Scale")]
    [Tooltip("Show tray pieces at their REAL size (fixed world scale) instead of fitting to itemFitSize.")]
    [SerializeField] private bool useActualScale = true;
    [Tooltip("The model's actual world scale (e.g. 0.0005).")]
    [SerializeField] private float actualScale = 0.0005f;

    [Header("Limits")]
    [Tooltip("Hard cap on simultaneous items (perf). Excess is dropped with a log. Ignored while scrolling is " +
             "active (see below) — the scroll window bounds the ACTIVE clones instead.")]
    [SerializeField] private int maxItems = 16;

    [Header("Scrolling (overflow window — row fill only)")]
    [Tooltip("ON = when the step has more rows than maxVisibleRows, the tray becomes a scrollable WINDOW instead " +
             "of dropping the excess: every piece gets a clone, but only the rows inside the window are active; " +
             "▲/▼ header buttons page the window and the current-leaf highlight auto-scrolls into view. Only " +
             "applies to row fill (fillByColumn OFF).")]
    [SerializeField] private bool scrollable = true;
    [Tooltip("Rows shown at once when scrolling. More rows than this → the tray scrolls.")]
    [SerializeField] private int maxVisibleRows = 3;
    [Tooltip("Absolute cap on TOTAL clones while scrolling (perf backstop — out-of-window clones are inactive " +
             "and cost nothing to render, but they still exist).")]
    [SerializeField] private int scrollHardCap = 60;

    [Header("Backplate (popup-style panel + minimize)")]
    [Tooltip("Show a dark backplate panel behind the tray pieces, styled like the piece-preview popup, with a " +
             "MINIMIZE button (collapses to the title bar instead of closing). Built at runtime; reuses " +
             "itemGrabRigPrefab for the minimize button's ray click — no extra scene wiring needed.")]
    [SerializeField] private bool showBackplate = true;
    [Tooltip("OPTIONAL: your OWN backplate visual instead of the built-in panel. A World-Space Canvas prefab with " +
             "a TrayBackplateView on its ROOT (wire its panel / minimize button / icon / title). The tray only " +
             "RESIZES + positions it to fit the pieces, flips the icon, and overlays the ray click on your " +
             "minimize button — you style everything else (colours, sprite, fonts, corners) in the prefab. " +
             "Empty = the built-in popup-styled panel.")]
    [SerializeField] private GameObject backplatePrefab;
    [Tooltip("Text shown in the backplate's header bar (left). Blank = no title.")]
    [SerializeField] private string title = "Pieces";
    [Tooltip("Local-Z offset of the backplate BEHIND the pieces (metres). Larger = further back.")]
    [SerializeField] private float backplateZ = 0.03f;
    [Tooltip("World margin (metres) added around the piece grid on all sides.")]
    [SerializeField] private float backplateMargin = 0.06f;
    [Tooltip("Minimum backplate width (metres) so the header bar always fits.")]
    [SerializeField] private float minPanelWidth = 0.2f;
    [Tooltip("World side length (metres) of the minimize button's ray-click collider.")]
    [SerializeField] private float handleColliderSize = 0.045f;
    [Tooltip("With a prefab that has a PreviewSurface: how far in FRONT of the surface the pieces sit (metres).")]
    [SerializeField] private float previewFrontGap = 0.02f;

    // Popup-matching palette (mirrors PieceListPanelBuilder so the tray reads as the same window).
    static readonly Color kPanelBg = new Color(0.11f, 0.11f, 0.13f, 0.92f);
    static readonly Color kNeutral = new Color(1f, 1f, 1f, 0.10f);
    static readonly Color kFgLight = new Color(0.93f, 0.93f, 0.95f, 1f);
    const float kCanvasScale = 0.001f;   // world-space canvas scale (matches the popup) — 1 uGUI unit = 1 mm
    const float kHeaderPx = 38f;         // header-bar height (popup uses a 38-tall header row)
    const float kBtnPx = 30f;            // minimize-button side
    const float kPadX = 8f;              // button inset from the right edge

    readonly List<PiecePreview3D> _items = new List<PiecePreview3D>();
    readonly List<PieceInfo> _itemInfos = new List<PieceInfo>();   // parallel to _items: the piece each shows
    readonly List<int> _itemIds = new List<int>();
    bool _idsVisible = true;   // runtime show/hide (editor-only by default; no device button per spec)

    // Dedup guard: navigating between SUB-STEPS of the same top-level step re-Shows the IDENTICAL piece set, but
    // each Show() destroys + re-Instantiates every 3D clone and ForceUpdateCanvases — a per-step hitch. Cache a
    // signature of the last shown set (ordered piece names + the parallel ids) and skip the rebuild when it's
    // unchanged AND the tray is still up. Hide() clears it so a re-Show after a hide always rebuilds.
    string _shownSig;

    // Baseline study mode (Set B): tray pieces hold their STATIC 3/4 rest tilt (PiecePreview3D.restEuler —
    // the same informative angle the prebaked thumbnails read as) instead of turntable-spinning, so the
    // control condition has no guidance motion but every piece stays recognisable. Grab-to-inspect still works.
    bool _baseline;
    System.IDisposable _baselineSub;

    // The current sub-step's leaf piece ids (== names). Cached so the highlight can be re-applied whenever the
    // items rebuild (a new Show()) — and it must be applied SEPARATELY from Show() anyway, since Show() skips its
    // rebuild on a dedup hit. Driven by the piece-list panel each step change via HighlightLeafPieces.
    readonly HashSet<string> _leafIds = new HashSet<string>();

    // While the detail popup is open it sits IN FRONT of the tray. Both the current-leaf OUTLINE (a HighlightPlus
    // command-buffer pass) AND each item's floating ID label (a ZTest-Always occlusion-bypass overlay, renderQueue
    // 5000) draw ON TOP of everything and aren't occluded by the world-space UI panel — which writes no depth — so
    // they bleed over the popup window. The panel drives this flag over the popup's lifetime to hold BOTH off; the
    // leaf set + the id toggle are kept so they restore on close.
    bool _overlaySuppressed;

    // Backplate / minimize state.
    bool _minimized;
    bool _hasPieces;
    GameObject _backplate;
    RectTransform _backplateRect;
    RectTransform _minBtnRect;                   // button the ray handle sits on (built-in btn or the prefab's)
    TMP_Text _titleTmp;
    TMP_Text _minIcon;
    GameObject _minHandle;                       // ISDK rig overlaid on the minimize button (built-in path)
    Vector2 _expandedSizePx;                     // full panel size (px) before minimize collapses it
    float _canvasScale = kCanvasScale;           // px → metres for the active backplate (built-in or prefab)
    float _collapsedHeightPx = kHeaderPx;        // height the panel collapses to on minimize (px)
    RectTransform _previewSurface;               // prefab's preview area; the real-size piece grid centres on it
    bool _usingPrefab;                           // a user backplatePrefab is in use (vs the built-in panel)
    Vector2 _prefabAuthoredSizePx;               // the prefab's authored size — a floor when the panel auto-grows
    IInteractableView _minView; bool _minViewSub;
    PointableElement _minGrab; bool _minGrabSub, _minGrabbed;

    // Scroll-window state. The GRID never changes shape on scroll — every item keeps its (col,row); the window
    // (_scrollPos .. _scrollPos+_rowsVisible) decides which rows are active and where they sit vertically.
    // _scrollPos is CONTINUOUS (fractional rows) so ray-DRAGGING the tray scrolls smoothly, popup-style; the
    // buttons and the auto-scroll land on whole rows, and a released drag snaps to the nearest row.
    int _count;          // items shown this step (n)
    int _cols;           // grid columns (row fill)
    int _rowsTotal;      // total grid rows for _count items
    int _rowsVisible;    // rows in the window (== _rowsTotal when not scrolling)
    float _scrollPos;    // first visible row (fractional while dragging; whole at rest)
    RectTransform _upBtnRect, _downBtnRect;
    TMP_Text _upIcon, _downIcon;
    RayHandle _upHandle, _downHandle;    // ISDK ray-click targets over the scroll buttons

    // Drag-to-scroll: an invisible ray surface BEHIND the pieces (in front of the backplate). Selecting empty
    // tray space and moving the hand scrolls the window 1:1 with the pointer (rowSpacing metres = 1 row);
    // pointing at a piece still hits the piece's (nearer) collider, so item click/grab is untouched.
    GameObject _dragGo;
    IPointable _dragPointable; bool _dragSub;
    Vector3 _dragHome;                    // the surface's authored local pose — re-pinned every event, so the
                                          // rig's own Grabbable can never actually move it
    bool _dragging; int _dragId;
    float _dragStartY, _dragStartScroll;

    /// <summary>Invisible ISDK ray-click target overlaid on a runtime-built button — the same mechanism as the
    /// minimize handle, packaged so the two scroll buttons don't triplicate it.</summary>
    class RayHandle
    {
        public readonly GameObject Go;
        readonly IInteractableView _view;
        readonly PointableElement _grab;
        readonly System.Action _click;
        bool _grabbed;

        public RayHandle(GameObject rigPrefab, Transform parent, string name, float colliderSize, System.Action click)
        {
            _click = click;
            Go = Instantiate(rigPrefab);
            Go.name = name;
            Go.transform.SetParent(parent, false);
            Go.transform.localRotation = Quaternion.identity;
            Go.transform.localScale = Vector3.one;
            var box = Go.GetComponentInChildren<BoxCollider>(true);
            if (box != null) { box.center = Vector3.zero; box.size = Vector3.one * Mathf.Max(1e-3f, colliderSize); }
            _view = Go.GetComponentInChildren<IInteractableView>(true);
            if (_view != null) { _view.WhenStateChanged += OnState; return; }
            _grab = Go.GetComponentInChildren<PointableElement>(true);
            if (_grab != null) _grab.WhenPointerEventRaised += OnPointer;
        }

        void OnState(InteractableStateChangeArgs args)
        {
            if (args.NewState == InteractableState.Select) _click?.Invoke();
        }

        void OnPointer(PointerEvent evt)
        {
            if (_grab == null) return;
            bool selecting = _grab.SelectingPointsCount > 0;
            if (selecting == _grabbed) return;
            _grabbed = selecting;
            if (selecting) _click?.Invoke();
        }

        public void SetActive(bool on) { if (Go != null) Go.SetActive(on); }

        public void Dispose()
        {
            if (_view != null) _view.WhenStateChanged -= OnState;
            if (_grab != null) _grab.WhenPointerEventRaised -= OnPointer;
        }
    }

    bool ScrollEnabled => scrollable && !fillByColumn && maxVisibleRows > 0;
    bool ScrollActive => ScrollEnabled && _rowsTotal > _rowsVisible;
    int MaxScrollRow => Mathf.Max(0, _rowsTotal - _rowsVisible);
    int ScrollRowInt => Mathf.Clamp(Mathf.RoundToInt(_scrollPos), 0, MaxScrollRow);
    int RowOf(int i) => _cols > 0 ? i / _cols : 0;   // row fill — the only shape that scrolls

    bool RowVisible(int i)
    {
        if (!ScrollActive) return true;
        // Fractional window: a row is shown while its CENTRE is within half a row of the window band, so rows
        // pop in/out at the edges mid-drag (3D clones can't be mask-clipped). At rest (_scrollPos whole) this is
        // exactly rows _scrollPos .. _scrollPos+_rowsVisible-1.
        float d = RowOf(i) - _scrollPos;
        return d > -0.5f && d < _rowsVisible - 0.5f;
    }

    /// <summary>Invoked when a tray item is clicked. PieceListPanel wires this to open the popup.</summary>
    public System.Action<PieceInfo, int> ItemClicked;

    Transform Root => root != null ? root.transform : transform;

    void Awake()
    {
        if (root == null) root = gameObject;
        Hide();
    }

    // CompositionRoot.Active can be null for the first frames (scene-load order) — retry each frame until the
    // subscription lands, same pattern as ExplodedModeIndicator.
    void Update() => EnsureBaselineSub();

    void EnsureBaselineSub()
    {
        if (_baselineSub != null) return;
        CompositionRoot app = CompositionRoot.Active;
        if (app == null) return;
        _baselineSub = app.Subscribe<BaselineModeChanged>(e =>
        {
            if (e.On == _baseline) return;
            _baseline = e.On;
            ApplySpinMode();
        });
        if (app.BaselineModeOn != _baseline) { _baseline = app.BaselineModeOn; ApplySpinMode(); }
    }

    /// <summary>Push the baseline-aware spin speed onto every live item: treatment = turntable, baseline =
    /// static 3/4 rest tilt. On entering baseline mid-show, each item also eases back to the rest pose so a
    /// piece isn't frozen at whatever unhelpful yaw the turntable happened to reach.</summary>
    void ApplySpinMode()
    {
        float speed = _baseline ? 0f : autoRotateSpeed;
        foreach (PiecePreview3D it in _items)
        {
            if (it == null || !it.HasPiece) continue;
            it.Configure(itemFitSize, speed, autoRotateAxis, showIds, idFontSize, idHeight);
            if (_baseline) it.ResetNow();
        }
    }

    /// <summary>Show one auto-rotating 3D preview per piece, laid out in a centered grid. <paramref name="ids"/>
    /// (parallel to <paramref name="pieces"/>) floats each piece's step-local id; null = no ids.</summary>
    public void Show(IList<PieceInfo> pieces, IList<int> ids = null)
    {
        if (pieces == null || pieces.Count == 0) { Hide(); return; }
        EnsureBaselineSub();   // Show can beat the first Update — seed the baseline flag before Configure below

        int cap = Capacity();
        int n = Mathf.Min(pieces.Count, cap);
        if (pieces.Count > cap)
            Debug.LogWarning($"[PiecePreviewTray] {pieces.Count} pieces this step — showing the first {cap}.");

        // Same piece set as last time AND already up → the clones are still valid; skip the Destroy/Instantiate
        // /ForceUpdateCanvases rebuild (the hitch). Sub-step navigation within a top-level step lands here.
        string sig = BuildSignature(pieces, ids, n);
        if (_hasPieces && sig == _shownSig) return;
        _shownSig = sig;

        _minimized = false;   // a new step's pieces always come up expanded (per spec)
        if (root != null) root.SetActive(true);
        EnsureCapacity(n);

        ComputeGrid(n, out int cols, out int rows);
        _count = n; _cols = cols; _rowsTotal = rows;
        _rowsVisible = ScrollEnabled ? Mathf.Min(maxVisibleRows, rows) : rows;
        _scrollPos = 0f;    // a new piece set starts at the top; ApplyLeafHighlight below auto-scrolls to the leaf
        _dragging = false;  // any in-flight drag belongs to the previous piece set
        for (int i = 0; i < _items.Count; i++)
        {
            PiecePreview3D it = _items[i];
            if (i < n && pieces[i] != null && pieces[i].sourceGO != null)
            {
                int id = (ids != null && i < ids.Count) ? ids[i] : -1;
                _itemInfos[i] = pieces[i]; _itemIds[i] = id;
                it.gameObject.SetActive(true);
                it.SetGrabRig(itemGrabRigPrefab);   // grab rig → ray-grab rotates the piece in place (needs an ISDK rig)
                it.SetFixedScale(useActualScale, actualScale);   // tray = real-size pieces
                it.SetColliderPadding(colliderPadding);
                it.SetFixedColliderSize(useFixedColliderSize, colliderSize);   // uniform, non-overlapping colliders
                it.SetHoverScale(hoverScale, hoverScaleMultiplier);   // grow slightly on ray-hover (no highlight)
                it.SetKeepHoverScaleWhileGrabbed(true);   // stay at the hovered (enlarged) size while grabbed — readable
                it.SetGrabRotationRate(grabRotationRate);   // rotate faster than the hand while grabbed (popup feel)
                it.SetEaseHomeOnRelease(true);   // release eases the piece home — keeps the grid tidy (chosen behaviour)
                // Baseline (Set B): no turntable — the piece rests at its static 3/4 tilt (see _baseline).
                it.Configure(itemFitSize, _baseline ? 0f : autoRotateSpeed, autoRotateAxis, showIds, idFontSize, idHeight);
                it.SetPiece(pieces[i].sourceGO, id);
                it.SetIdVisible(_idsVisible && !_overlaySuppressed);   // runtime toggle + popup-cover suppression
                it.transform.localPosition = SlotPosition(i, n, cols, rows);
            }
            else
            {
                _itemInfos[i] = null;
                it.ClearPiece();
                it.gameObject.SetActive(false);
            }
        }

        _hasPieces = true;
        if (showBackplate) { EnsureBackplate(); LayoutBackplate(n); }
        ApplyMinimizeState();
        ApplyLeafHighlight();   // rebuilt items start un-highlighted → re-apply the last-known current-leaf set
    }

    public void Hide()
    {
        foreach (PiecePreview3D it in _items)
            if (it != null) { it.ClearPiece(); it.gameObject.SetActive(false); }
        if (root != null) root.SetActive(false);
        _hasPieces = false;
        _shownSig = null;   // a re-Show after a hide must rebuild the clones from scratch
        _leafIds.Clear();   // the next Show's panel call re-supplies the current-leaf set
        if (_backplate != null) _backplate.SetActive(false);
        if (_minHandle != null) _minHandle.SetActive(false);
        _upHandle?.SetActive(false);
        _downHandle?.SetActive(false);
        _dragging = false;   // never carry a live drag across a hide
    }

    /// <summary>Signature of the shown set: ordered piece names (PieceInfo identity) AND the parallel ids, so it
    /// changes if either the pieces OR their id assignment differ. Capped to the items actually shown (n).</summary>
    static string BuildSignature(IList<PieceInfo> pieces, IList<int> ids, int n)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < n; i++)
        {
            PieceInfo p = pieces[i];
            sb.Append(p != null ? p.id : "∅");
            sb.Append('#');
            sb.Append((ids != null && i < ids.Count) ? ids[i] : -1);
            sb.Append('|');
        }
        return sb.ToString();
    }

    /// <summary>Show/hide ALL tray items' floating ids at runtime (the tray's equivalent of the popup ID
    /// button). Wire to a button / voice command if you want an in-headset toggle.</summary>
    public void SetIdsVisible(bool visible)
    {
        _idsVisible = visible;
        ApplyIdVisibility();   // effective visibility folds in the popup-cover suppression
    }

    public void ToggleIds() => SetIdsVisible(!_idsVisible);

    // ─────────────────────── Current-leaf highlight ───────────────────────

    /// <summary>Outline the tray items whose piece belongs to the CURRENT sub-step (leaf) — the pieces to place
    /// right now — leaving the rest of the top-level step's tray un-highlighted. Match is by piece id (== name),
    /// consistent with the tray's by-name dedup. Call AFTER <see cref="Show"/> each step change (Show may skip its
    /// rebuild on a dedup hit, so the highlight is applied here separately). Null/empty clears it.</summary>
    public void HighlightLeafPieces(ICollection<string> leafPieceIds)
    {
        _leafIds.Clear();
        if (leafPieceIds != null)
            foreach (string id in leafPieceIds) if (id != null) _leafIds.Add(id);
        ApplyLeafHighlight();
    }

    /// <summary>Hold the tray's overlay-drawn markers — the current-leaf highlight AND the floating id labels,
    /// both of which draw on top of the popup — OFF (without forgetting the leaf set or the id toggle) for as long
    /// as the detail popup covers the tray, so they don't bleed over the popup window; restores them when cleared.
    /// Driven by <c>PieceListPanel</c> from the popup's open/close.</summary>
    public void SetOverlaySuppressed(bool suppressed)
    {
        if (_overlaySuppressed == suppressed) return;
        _overlaySuppressed = suppressed;
        ApplyLeafHighlight();
        ApplyIdVisibility();
    }

    void ApplyLeafHighlight()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            PiecePreview3D it = _items[i];
            if (it == null) continue;
            bool on = !_overlaySuppressed && _itemInfos[i] != null && _leafIds.Contains(_itemInfos[i].id);
            it.SetLeafHighlight(on, leafHighlightProfile);
        }
        AutoScrollToLeaf();   // overflowing tray → bring the current sub-step's pieces into the window
    }

    /// <summary>Push the EFFECTIVE id visibility (the runtime toggle AND the popup-cover suppression) onto every
    /// active item, so a covered tray hides its ids and an uncovered one honours the toggle.</summary>
    void ApplyIdVisibility()
    {
        bool visible = _idsVisible && !_overlaySuppressed;
        foreach (PiecePreview3D it in _items)
            if (it != null && it.gameObject.activeSelf) it.SetIdVisible(visible);
    }

    // ─────────────────────── Minimize ───────────────────────

    /// <summary>Collapse the tray to its title bar (hides the pieces) / restore it. Never closes the tray.</summary>
    public void ToggleMinimized()
    {
        SetMinimized(!_minimized);
        StudyLog.Event("ui/tray_minimize", data: StudyLog.Kv("minimized", _minimized));
    }

    public void SetMinimized(bool minimized)
    {
        _minimized = minimized;
        ApplyMinimizeState();
    }

    public bool IsMinimized => _minimized;

    /// <summary>Drive item visibility + the backplate's collapsed height + the button glyph from the current
    /// (<see cref="_hasPieces"/>, <see cref="_minimized"/>) state.</summary>
    void ApplyMinimizeState()
    {
        bool show = _hasPieces && showBackplate;
        if (_backplate != null) _backplate.SetActive(show);
        if (_minHandle != null) _minHandle.SetActive(show);
        if (_previewSurface != null) _previewSurface.gameObject.SetActive(show && !_minimized);   // collapse hides the body
        if (_minIcon != null) _minIcon.text = _minimized ? "+" : "-";

        // Hide/show the PIECES by toggling each item individually — NOT the container. `root` defaults to the
        // tray's OWN GameObject (Awake), and the backplate + minimize handle are children of it; deactivating it
        // to collapse would also kill them, leaving the tray stuck collapsed with no way to restore. Keep the
        // container active while shown and only toggle the items.
        if (root != null && _hasPieces) root.SetActive(true);
        bool itemsVisible = _hasPieces && !_minimized;
        for (int i = 0; i < _items.Count; i++)
            if (_items[i] != null)
                _items[i].gameObject.SetActive(itemsVisible && _itemInfos[i] != null && RowVisible(i));

        if (_backplateRect != null)
        {
            float h = _minimized ? _collapsedHeightPx : _expandedSizePx.y;
            _backplateRect.sizeDelta = new Vector2(_expandedSizePx.x, h);
        }

        UpdateScrollUi();
    }

    // ─────────────────────── Scrolling ───────────────────────

    /// <summary>Page the scroll window by <paramref name="deltaRows"/> (negative = up towards row 0). No-op when
    /// the tray isn't overflowing. Wire to the ▲/▼ header buttons (done automatically) or a voice command.</summary>
    public void ScrollRows(int deltaRows)
    {
        if (!ScrollActive) return;
        float before = _scrollPos;
        SetScrollPos(ScrollRowInt + deltaRows, snap: true);
        if (!Mathf.Approximately(_scrollPos, before))
            StudyLog.Event("ui/tray_scroll", data: StudyLog.Kv("row", ScrollRowInt, "delta", deltaRows));
    }

    /// <summary>Move the window to <paramref name="pos"/> (rows; fractional mid-drag) and re-lay the grid.
    /// <paramref name="snap"/> rounds to a whole row — buttons, auto-scroll and drag-release land snapped.</summary>
    void SetScrollPos(float pos, bool snap)
    {
        pos = Mathf.Clamp(pos, 0f, MaxScrollRow);
        if (snap) pos = Mathf.Round(pos);
        if (Mathf.Approximately(pos, _scrollPos)) { UpdateScrollUi(); return; }
        _scrollPos = pos;
        for (int i = 0; i < _count && i < _items.Count; i++)
            if (_items[i] != null && _itemInfos[i] != null)
                _items[i].transform.localPosition = SlotPosition(i, _count, _cols, _rowsTotal);
        ApplyMinimizeState();   // re-window item visibility + refresh the scroll UI
    }

    /// <summary>Scroll the window so the CURRENT sub-step's (leaf) pieces are visible — the "auto-scroll to the
    /// highlight". Brings the WHOLE leaf row range into the window with the smallest move (so a leaf set spanning
    /// several rows isn't left half on the "next page"); a range taller than the window pins its first row to the
    /// top. Skipped while the popup covers the tray (the highlight is suppressed then anyway).</summary>
    void AutoScrollToLeaf()
    {
        if (!ScrollActive || _overlaySuppressed || _leafIds.Count == 0) return;
        int first = int.MaxValue, last = -1;
        for (int i = 0; i < _count && i < _itemInfos.Count; i++)
            if (_itemInfos[i] != null && _leafIds.Contains(_itemInfos[i].id))
            {
                int r = RowOf(i);
                first = Mathf.Min(first, r);
                last = Mathf.Max(last, r);
            }
        if (last < 0) return;
        _dragging = false;   // a step change mid-drag: the auto-scroll wins
        int target;
        if (last - first + 1 <= _rowsVisible)
        {
            // The whole range fits: clamp the current row into [range-fully-visible] — zero movement when it
            // already is, minimal otherwise.
            int lo = Mathf.Clamp(last - _rowsVisible + 1, 0, MaxScrollRow);
            int hi = Mathf.Clamp(first, 0, MaxScrollRow);
            target = Mathf.Clamp(ScrollRowInt, lo, hi);
        }
        else target = Mathf.Clamp(first, 0, MaxScrollRow);   // too tall for the window → start of the range
        SetScrollPos(target, snap: true);
    }

    // ─────────────────────── Drag-to-scroll ───────────────────────

    /// <summary>Build the invisible drag surface once (reuses <see cref="itemGrabRigPrefab"/>, like every other
    /// tray ray target). Subscribes to the rig's pointer stream for Select→Move→Unselect poses; sizing/pinning
    /// happens per-step in <see cref="LayoutBackplate"/>.</summary>
    void EnsureDragSurface()
    {
        if (!ScrollEnabled || _dragGo != null || itemGrabRigPrefab == null) return;
        _dragGo = Instantiate(itemGrabRigPrefab);
        _dragGo.name = "_ScrollDragSurface";
        _dragGo.transform.SetParent(Root, false);
        _dragGo.transform.localRotation = Quaternion.identity;
        _dragGo.transform.localScale = Vector3.one;
        _dragPointable = _dragGo.GetComponentInChildren<RayInteractable>(true);
        if (_dragPointable == null) _dragPointable = _dragGo.GetComponentInChildren<PointableElement>(true);
        if (_dragPointable == null)
        {
            Debug.LogWarning("[PiecePreviewTray] itemGrabRigPrefab has no RayInteractable/PointableElement — " +
                             "drag-to-scroll disabled (buttons still work).");
            Destroy(_dragGo); _dragGo = null;
            return;
        }
        _dragPointable.WhenPointerEventRaised += OnDragPointer;
        _dragSub = true;
    }

    void OnDragPointer(PointerEvent evt)
    {
        // The rig ships with a Grabbable + transformer meant to MOVE what it's attached to — re-pin the surface
        // to its authored pose on every event so only the WINDOW scrolls, never the collider.
        if (_dragGo != null)
        {
            _dragGo.transform.localPosition = _dragHome;
            _dragGo.transform.localRotation = Quaternion.identity;
        }

        switch (evt.Type)
        {
            case PointerEventType.Select:
                if (_dragging || !ScrollActive) return;
                _dragging = true;
                _dragId = evt.Identifier;
                _dragStartY = LocalPointerY(evt);
                _dragStartScroll = _scrollPos;
                break;
            case PointerEventType.Move:
                if (!_dragging || evt.Identifier != _dragId) return;
                // Content follows the hand: dragging UP (+y) slides the rows up → later rows scroll into view.
                float dy = LocalPointerY(evt) - _dragStartY;
                SetScrollPos(_dragStartScroll + dy / Mathf.Max(1e-4f, rowSpacing), snap: false);
                break;
            case PointerEventType.Unselect:
            case PointerEventType.Cancel:
                if (!_dragging || evt.Identifier != _dragId) return;
                _dragging = false;
                SetScrollPos(_scrollPos, snap: true);   // settle on the nearest whole row
                StudyLog.Event("ui/tray_scroll", data: StudyLog.Kv("row", ScrollRowInt, "drag", true));
                break;
        }
    }

    float LocalPointerY(PointerEvent evt) => transform.InverseTransformPoint(evt.Pose.position).y;

    /// <summary>Show/hide + dim the ▲/▼ buttons from the current scroll state, and append the visible range to
    /// the title while overflowing ("Pieces  1–10 / 23").</summary>
    void UpdateScrollUi()
    {
        bool show = ScrollActive && _hasPieces && !_minimized && showBackplate;
        if (_upBtnRect != null) _upBtnRect.gameObject.SetActive(show);
        if (_downBtnRect != null) _downBtnRect.gameObject.SetActive(show);
        _upHandle?.SetActive(show);
        _downHandle?.SetActive(show);
        if (_dragGo != null) _dragGo.SetActive(show);
        if (_upIcon != null) _upIcon.alpha = _scrollPos > 0.01f ? 1f : 0.3f;
        if (_downIcon != null) _downIcon.alpha = _scrollPos < MaxScrollRow - 0.01f ? 1f : 0.3f;

        if (_titleTmp != null)
        {
            if (show)
            {
                int firstItem = ScrollRowInt * _cols + 1;
                int lastItem = Mathf.Min(_count, (ScrollRowInt + _rowsVisible) * _cols);
                _titleTmp.text = $"{title}  {firstItem}–{lastItem} / {_count}";
            }
            else _titleTmp.text = title;
        }
    }

    // ─────────────────────── Backplate (popup-styled, built at runtime) ───────────────────────

    void EnsureBackplate()
    {
        if (!showBackplate || _backplate != null) return;
        if (backplatePrefab != null) BuildBackplateFromPrefab();
        else BuildBackplateInCode();
        WireMinimizeTrigger();
        BuildScrollButtons();
    }

    /// <summary>Build/wire the ▲/▼ scroll buttons. Prefers buttons authored on the backplate prefab's
    /// <see cref="TrayBackplateView"/> (uGUI Button → onClick, else a ray handle overlay); otherwise builds
    /// popup-styled header buttons left of the minimize button — on the built-in panel AND as a prefab fallback.
    /// Hidden whenever the tray isn't overflowing (see <see cref="UpdateScrollUi"/>).</summary>
    void BuildScrollButtons()
    {
        if (!ScrollEnabled || _upBtnRect != null || _backplateRect == null) return;

        var view = _usingPrefab && _backplate != null ? _backplate.GetComponent<TrayBackplateView>() : null;
        if (view != null && view.ScrollUpButton != null && view.ScrollDownButton != null)
        {
            _upBtnRect = view.ScrollUpButton; _downBtnRect = view.ScrollDownButton;
            _upIcon = view.ScrollUpIcon; _downIcon = view.ScrollDownIcon;
        }
        else
        {
            _upBtnRect = MakeScrollButton("ScrollUp", 2, "^", out _upIcon);
            _downBtnRect = MakeScrollButton("ScrollDown", 1, "v", out _downIcon);
        }
        WireScrollTrigger(_upBtnRect, "_ScrollUpHandle", () => ScrollRows(-1), ref _upHandle);
        WireScrollTrigger(_downBtnRect, "_ScrollDownHandle", () => ScrollRows(+1), ref _downHandle);
    }

    /// <summary>Same trigger preference as the minimize button: a uGUI Button on an ISDK-wired canvas fires
    /// onClick directly; anything else gets the invisible ray-handle overlay.</summary>
    void WireScrollTrigger(RectTransform btnRect, string handleName, System.Action click, ref RayHandle handle)
    {
        if (btnRect == null) return;
        var btn = btnRect.GetComponent<Button>();
        if (btn != null) { btn.onClick.AddListener(() => click()); return; }
        if (itemGrabRigPrefab == null)
        {
            Debug.LogWarning("[PiecePreviewTray] No itemGrabRigPrefab assigned — the scroll buttons won't be " +
                             "ray-clickable in VR.");
            return;
        }
        handle = new RayHandle(itemGrabRigPrefab, transform, handleName, handleColliderSize, click);
    }

    /// <summary>Popup-styled square header button, anchored to the backplate's top-right,
    /// <paramref name="slotFromRight"/> slots left of the minimize button.</summary>
    RectTransform MakeScrollButton(string name, int slotFromRight, string glyph, out TMP_Text icon)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(_backplateRect, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(kBtnPx, kBtnPx);
        rt.anchoredPosition = new Vector2(-(kPadX + kBtnPx * 0.5f) - slotFromRight * (kBtnPx + 6f),
                                          -_collapsedHeightPx * 0.5f);
        var img = go.GetComponent<Image>(); img.color = kNeutral; img.raycastTarget = false;
        icon = MakeText(rt, "Icon", glyph, 18f, kFgLight, TextAlignmentOptions.Center, FontStyles.Bold);
        var iRT = icon.rectTransform;
        iRT.anchorMin = Vector2.zero; iRT.anchorMax = Vector2.one; iRT.offsetMin = Vector2.zero; iRT.offsetMax = Vector2.zero;
        return rt;
    }

    /// <summary>Hook the minimize action: prefer the prefab's uGUI Button (its canvas is ISDK-wired, so a poke/ray
    /// fires onClick); else, for the built-in panel, overlay the ISDK ray rig as the click target.</summary>
    void WireMinimizeTrigger()
    {
        if (_minBtnRect == null) return;
        var btn = _minBtnRect.GetComponent<Button>();
        if (btn != null) { btn.onClick.AddListener(ToggleMinimized); return; }
        BuildMinHandle();
    }

    /// <summary>Use a user-authored prefab as the backplate visual. The tray only RESIZES + positions it to fit
    /// the pieces, collapses it on minimize, flips the icon, and overlays the ray click on the minimize button —
    /// every other visual is whatever you built. The prefab ROOT must be a World-Space Canvas carrying a
    /// <see cref="TrayBackplateView"/> with its parts wired.</summary>
    void BuildBackplateFromPrefab()
    {
        var go = Instantiate(backplatePrefab);
        go.name = "_Backplate";
        go.transform.SetParent(transform, false);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;

        var view = go.GetComponent<TrayBackplateView>();
        if (view == null || view.Panel == null)
        {
            Debug.LogError("[PiecePreviewTray] backplatePrefab needs a TrayBackplateView (with a Panel) on its " +
                           "ROOT — falling back to the built-in panel.");
            Destroy(go);
            BuildBackplateInCode();
            return;
        }

        _backplate = go;
        _usingPrefab = true;
        _backplateRect = view.Panel;
        _prefabAuthoredSizePx = _backplateRect.sizeDelta;   // floor for the auto-grow
        _canvasScale = Mathf.Abs(_backplateRect.localScale.x) > 1e-6f ? _backplateRect.localScale.x : kCanvasScale;
        _collapsedHeightPx = view.CollapsedHeight > 1f ? view.CollapsedHeight : kHeaderPx;
        _titleTmp = view.Title;
        _minIcon = view.MinimizeIcon;
        _minBtnRect = view.MinimizeButton;
        _previewSurface = view.PreviewSurface;
    }

    /// <summary>Built-in popup-styled backplate — used when no <see cref="backplatePrefab"/> is assigned.</summary>
    void BuildBackplateInCode()
    {
        _usingPrefab = false;
        _canvasScale = kCanvasScale;
        _collapsedHeightPx = kHeaderPx;

        // Dark panel canvas (world-space) — DISPLAY ONLY. No GraphicRaycaster, all graphics raycastTarget=false,
        // so it never intercepts the controller ray (the minimize handle carries the only click surface).
        var canvasGO = new GameObject("_Backplate", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(Image));
        canvasGO.transform.SetParent(transform, false);
        var canvas = canvasGO.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        _backplateRect = (RectTransform)canvasGO.transform;
        _backplateRect.pivot = new Vector2(0.5f, 1f);   // grow/shrink downward from a fixed top edge on minimize
        _backplateRect.localScale = Vector3.one * kCanvasScale;
        _backplateRect.localRotation = Quaternion.identity;
        var bg = canvasGO.GetComponent<Image>();
        bg.color = kPanelBg; bg.raycastTarget = false;
        _backplate = canvasGO;

        // Header bar pinned to the top, full width.
        var header = new GameObject("Header", typeof(RectTransform));
        header.transform.SetParent(_backplateRect, false);
        var hRT = (RectTransform)header.transform;
        hRT.anchorMin = new Vector2(0f, 1f); hRT.anchorMax = new Vector2(1f, 1f); hRT.pivot = new Vector2(0.5f, 1f);
        hRT.sizeDelta = new Vector2(0f, kHeaderPx); hRT.anchoredPosition = Vector2.zero;

        // Title (left) — vertically centred (TMP "Left" = horizontal-left + vertical-middle).
        _titleTmp = MakeText(hRT, "Title", title, 16f, kFgLight, TextAlignmentOptions.Left, FontStyles.Bold);
        var tRT = _titleTmp.rectTransform;
        tRT.anchorMin = Vector2.zero; tRT.anchorMax = Vector2.one;
        tRT.offsetMin = new Vector2(12f, 0f); tRT.offsetMax = new Vector2(-(kBtnPx + kPadX + 4f), 0f);

        // Minimize button visual (top-right) — styled like the popup's close button, but a "-"/"+" glyph.
        var btnGO = new GameObject("MinimizeButton", typeof(RectTransform), typeof(Image));
        btnGO.transform.SetParent(hRT, false);
        var bRT = (RectTransform)btnGO.transform;
        bRT.anchorMin = new Vector2(1f, 1f); bRT.anchorMax = new Vector2(1f, 1f); bRT.pivot = new Vector2(0.5f, 0.5f);
        bRT.sizeDelta = new Vector2(kBtnPx, kBtnPx);
        bRT.anchoredPosition = new Vector2(-(kPadX + kBtnPx * 0.5f), -(kHeaderPx * 0.5f));
        var btnImg = btnGO.GetComponent<Image>(); btnImg.color = kNeutral; btnImg.raycastTarget = false;
        _minIcon = MakeText(bRT, "Icon", "-", 18f, kFgLight, TextAlignmentOptions.Center, FontStyles.Bold);
        var iRT = _minIcon.rectTransform;
        iRT.anchorMin = Vector2.zero; iRT.anchorMax = Vector2.one; iRT.offsetMin = Vector2.zero; iRT.offsetMax = Vector2.zero;

        _minBtnRect = bRT;   // EnsureBackplate overlays the ray handle here
    }

    /// <summary>Spawn the ISDK ray rig as an invisible click target over the minimize button. A ray select on it
    /// toggles minimize — the SAME mechanism the tray items use, so no canvas-interaction wizard is needed.</summary>
    void BuildMinHandle()
    {
        if (itemGrabRigPrefab == null)
        {
            Debug.LogWarning("[PiecePreviewTray] No itemGrabRigPrefab assigned — the minimize button won't be " +
                             "ray-clickable in VR.");
            return;
        }

        _minHandle = Instantiate(itemGrabRigPrefab);
        _minHandle.name = "_MinimizeHandle";
        _minHandle.transform.SetParent(transform, false);
        _minHandle.transform.localRotation = Quaternion.identity;
        _minHandle.transform.localScale = Vector3.one;

        var box = _minHandle.GetComponentInChildren<BoxCollider>(true);
        if (box != null) { box.center = Vector3.zero; box.size = Vector3.one * Mathf.Max(1e-3f, handleColliderSize); }

        // Prefer the ray-only interactable (our rig); fall back to a Grabbable if a grab rig is ever used.
        _minView = _minHandle.GetComponentInChildren<IInteractableView>(true);
        if (_minView != null) { _minView.WhenStateChanged += OnMinHandleState; _minViewSub = true; return; }
        _minGrab = _minHandle.GetComponentInChildren<PointableElement>(true);
        if (_minGrab != null) { _minGrab.WhenPointerEventRaised += OnMinHandlePointer; _minGrabSub = true; }
    }

    void OnMinHandleState(InteractableStateChangeArgs args)
    {
        if (args.NewState == InteractableState.Select) ToggleMinimized();
    }

    void OnMinHandlePointer(PointerEvent evt)
    {
        if (_minGrab == null) return;
        bool selecting = _minGrab.SelectingPointsCount > 0;
        if (selecting == _minGrabbed) return;
        _minGrabbed = selecting;
        if (selecting) ToggleMinimized();
    }

    /// <summary>Size + place the backplate to fit the current grid (header bar floating just above it), and
    /// re-pin the minimize handle over its button. Stores the expanded size so minimize can restore it.</summary>
    void LayoutBackplate(int n)
    {
        if (_backplate == null || _backplateRect == null) return;
        if (_titleTmp != null) _titleTmp.text = title;

        // The panel fits the visible WINDOW, not the full grid — overflow rows scroll behind it.
        int cols = Mathf.Max(1, _cols);
        int rows = Mathf.Max(1, _rowsVisible);
        float gridW = (cols - 1) * spacing;     // widest span between item centres
        float gridH = (rows - 1) * rowSpacing;

        float headerM = _collapsedHeightPx * _canvasScale;
        float topRoom = backplateMargin + (showIds ? idHeight : 0f);   // extra top room so the floating ids fit
        float panelW = Mathf.Max(minPanelWidth, gridW + 2f * backplateMargin);
        float contentH = gridH + backplateMargin + topRoom;
        float panelH = headerM + contentH;
        // FIXED top edge (no gridH term): the tray only ever grows DOWNWARD as more rows appear, never upward.
        // The backplate height — and thus the PreviewSurface the pieces centre on — scales with the row count, so
        // the top row stays put and extra rows extend below it. Was `gridH*0.5 + …`, which floated the top edge up
        // with the row count → symmetric growth around the tray origin.
        float topY = topRoom + headerM;   // panel top edge

        _backplateRect.pivot = new Vector2(0.5f, 1f);   // deterministic: minimize shrinks downward, top stays put
        _backplateRect.localPosition = new Vector3(0f, topY, backplateZ);
        _expandedSizePx = new Vector2(panelW / _canvasScale, panelH / _canvasScale);
        if (_usingPrefab) _expandedSizePx = Vector2.Max(_expandedSizePx, _prefabAuthoredSizePx);   // never below authored
        _backplateRect.sizeDelta = _expandedSizePx;     // ApplyMinimizeState overrides the height if minimized

        Canvas.ForceUpdateCanvases();   // resolve child rects before reading their world positions

        // Centre the real-size piece grid on the prefab's PreviewSurface (pieces keep their real scale per spec).
        // The surface's height tracks the panel's, so centring on it keeps the top row put while the tray extends
        // downward (see the fixed topY above).
        if (_previewSurface != null && root != null)
        {
            Vector3 c = transform.InverseTransformPoint(_previewSurface.TransformPoint(_previewSurface.rect.center));
            root.transform.localPosition = new Vector3(c.x, c.y, c.z - previewFrontGap);
        }
        else if (root != null)
        {
            // Built-in backplate (no PreviewSurface): the grid is centred on the root, so its top row sits at
            // root.y + gridH/2. Pin that top row just below the header (y = 0 = header bottom minus the id gap) so
            // this path, too, only extends downward → root.y = -gridH/2. Keep x/z as authored.
            Vector3 lp = root.transform.localPosition;
            root.transform.localPosition = new Vector3(lp.x, -gridH * 0.5f, lp.z);
        }

        // Pin the ray-click target over the minimize button (built-in path only — the prefab uses its uGUI button).
        if (_minHandle != null && _minBtnRect != null)
        {
            Vector3 local = transform.InverseTransformPoint(_minBtnRect.position);
            _minHandle.transform.localPosition = new Vector3(local.x, local.y, backplateZ);
        }
        PinHandle(_upHandle, _upBtnRect);
        PinHandle(_downHandle, _downBtnRect);

        // Drag-to-scroll surface: a thin box covering the visible piece area, parented to the grid Root (so it
        // tracks the PreviewSurface centring above), sitting BEHIND the piece colliders — a ray on a piece still
        // picks the piece; a ray on empty tray space lands here and drags the window.
        EnsureDragSurface();
        if (_dragGo != null)
        {
            var dragBox = _dragGo.GetComponentInChildren<BoxCollider>(true);
            if (dragBox != null)
            {
                dragBox.center = Vector3.zero;
                dragBox.size = new Vector3(panelW, gridH + rowSpacing, 0.005f);
            }
            // Just behind the grid plane but IN FRONT of the backplate/canvas plane: a ray over a piece still
            // hits the piece's front face (nearer), while a ray over empty space hits this before any ISDK
            // surface the backplate canvas might carry.
            _dragHome = new Vector3(0f, 0f, Mathf.Min(backplateZ, previewFrontGap) * 0.5f);
            _dragGo.transform.localPosition = _dragHome;
            _dragGo.transform.localRotation = Quaternion.identity;
        }
    }

    /// <summary>Pin a scroll button's ray-click overlay to its button (same as the minimize handle).</summary>
    void PinHandle(RayHandle handle, RectTransform btnRect)
    {
        if (handle == null || handle.Go == null || btnRect == null) return;
        Vector3 local = transform.InverseTransformPoint(btnRect.position);
        handle.Go.transform.localPosition = new Vector3(local.x, local.y, backplateZ);
    }

    static TextMeshProUGUI MakeText(Transform parent, string name, string content, float size, Color color,
                                    TextAlignmentOptions align, FontStyles style)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var tmp = go.AddComponent<TextMeshProUGUI>();
        tmp.text = content; tmp.fontSize = size; tmp.color = color; tmp.alignment = align; tmp.fontStyle = style;
        tmp.raycastTarget = false;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode = TextOverflowModes.Ellipsis;
        return tmp;
    }

    void OnDestroy()
    {
        _baselineSub?.Dispose(); _baselineSub = null;
        if (_minViewSub && _minView != null) _minView.WhenStateChanged -= OnMinHandleState;
        if (_minGrabSub && _minGrab != null) _minGrab.WhenPointerEventRaised -= OnMinHandlePointer;
        _minViewSub = _minGrabSub = false;
        _upHandle?.Dispose(); _upHandle = null;
        _downHandle?.Dispose(); _downHandle = null;
        if (_dragSub && _dragPointable != null) _dragPointable.WhenPointerEventRaised -= OnDragPointer;
        _dragSub = false;
    }

    /// <summary>Total items shown this step. With scrolling enabled, overflow rows scroll instead of being
    /// dropped, so only the perf backstop applies; otherwise the classic caps (maxItems and, if maxPerColumn>0,
    /// maxPerRow×maxPerColumn) drop the excess.</summary>
    int Capacity()
    {
        if (ScrollEnabled) return Mathf.Max(1, scrollHardCap);
        int cap = maxItems;
        if (maxPerColumn > 0) cap = Mathf.Min(cap, Mathf.Max(1, maxPerRow) * maxPerColumn);
        return Mathf.Max(1, cap);
    }

    /// <summary>Resolve the grid shape for <paramref name="n"/> items, honouring maxPerRow / maxPerColumn and the
    /// fill direction. Row fill wraps at maxPerRow (columns); column fill wraps at maxPerColumn (rows).</summary>
    void ComputeGrid(int n, out int cols, out int rows)
    {
        n = Mathf.Max(1, n);
        if (!fillByColumn)
        {
            cols = Mathf.Max(1, Mathf.Min(Mathf.Max(1, maxPerRow), n));   // items per row (the index stride)
            rows = Mathf.CeilToInt(n / (float)cols);
        }
        else
        {
            int perCol = maxPerColumn > 0 ? maxPerColumn : n;
            rows = Mathf.Max(1, Mathf.Min(perCol, n));                    // items per column (the index stride)
            cols = Mathf.CeilToInt(n / (float)rows);
        }
    }

    Vector3 SlotPosition(int i, int n, int cols, int rows)
    {
        if (!fillByColumn)
        {
            int row = i / cols;
            int col = i % cols;
            int countThisRow = Mathf.Min(cols, n - row * cols);   // last row may be short → keep it centred
            float x = (col - (countThisRow - 1) * 0.5f) * spacing;
            // Rows are placed relative to the scroll WINDOW (row - _scrollPos), centred on the visible row count,
            // so scrolling slides the whole grid without changing anyone's (col,row). Without scrolling
            // _scrollPos = 0 and _rowsVisible == rows — identical to the classic centred grid.
            int visRows = _rowsVisible > 0 ? _rowsVisible : rows;
            float y = -((row - _scrollPos) - (visRows - 1) * 0.5f) * rowSpacing;
            return new Vector3(x, y, 0f);
        }
        else
        {
            int col = i / rows;
            int row = i % rows;
            int countThisCol = Mathf.Min(rows, n - col * rows);   // last column may be short → keep it centred
            float x = (col - (cols - 1) * 0.5f) * spacing;
            float y = -(row - (countThisCol - 1) * 0.5f) * rowSpacing;
            return new Vector3(x, y, 0f);
        }
    }

    void EnsureCapacity(int n)
    {
        while (_items.Count < n)
        {
            var go = new GameObject($"TrayItem_{_items.Count}");
            go.transform.SetParent(Root, false);
            go.transform.localScale = Vector3.one;
            var pv = go.AddComponent<PiecePreview3D>();
            int idx = _items.Count;
            pv.Clicked += () => OnItemClicked(idx);   // ray-tap on this item → open the popup
            _items.Add(pv);
            _itemInfos.Add(null);
            _itemIds.Add(-1);
        }
    }

    void OnItemClicked(int idx)
    {
        if (idx < 0 || idx >= _itemInfos.Count || _itemInfos[idx] == null) return;
        StudyLog.Event("ui/tray_item_click", data: StudyLog.Kv("index", idx, "piece", _itemInfos[idx].id));
        ItemClicked?.Invoke(_itemInfos[idx], _itemIds[idx]);
    }
}
