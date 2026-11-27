using UnityEngine;
using TMPro;

/// <summary>
/// Marks a USER-AUTHORED backplate prefab for <see cref="PiecePreviewTray"/> (assign it to the tray's
/// <c>backplatePrefab</c>). Put this on the prefab's ROOT — a World-Space Canvas — and wire the parts. The tray
/// instantiates the prefab and ONLY:
///   • resizes/positions <see cref="Panel"/> to fit the step's pieces (header floating just above the grid),
///   • collapses it to <see cref="CollapsedHeight"/> on minimize (and restores),
///   • flips <see cref="MinimizeIcon"/> ("-" expanded / "+" minimized),
///   • fills <see cref="Title"/> from <c>PiecePreviewTray.title</c>,
///   • overlays an invisible ray-click target on <see cref="MinimizeButton"/> (so it works in VR with NO Meta
///     canvas-interaction wizard — same mechanism the tray pieces use).
/// Everything else — colours, sprite, rounded corners, fonts, layout — is whatever you build in the prefab; the
/// tray never touches the look.
///
/// Prefab conventions so the auto-resize behaves:
///   • Root = World-Space Canvas; put this component + the panel graphic on it. Keep <see cref="panel"/> = the
///     root (leave it empty to default to this RectTransform). Set the root's localScale to your canvas scale
///     (e.g. 0.001 = 1 uGUI unit per millimetre); the tray reads it for px↔metre sizing.
///   • Header / title / minimize button are CHILDREN anchored to the TOP of the panel (button top-right) so they
///     stay put when the tray changes the panel height. The tray forces the panel pivot to top-centre.
///   • <see cref="collapsedHeight"/> = your header bar's height (px) — what the panel shrinks to when minimized.
/// </summary>
[DisallowMultipleComponent]
public class TrayBackplateView : MonoBehaviour
{
    [Tooltip("The RectTransform the tray RESIZES + positions to fit the pieces (and collapses on minimize). " +
             "Leave empty to use this object's RectTransform (recommended: keep it the prefab root).")]
    [SerializeField] private RectTransform panel;
    [Tooltip("Header-bar height (px) the panel collapses to when minimized.")]
    [SerializeField] private float collapsedHeight = 48f;
    [Tooltip("Minimize button's RectTransform. If it has a uGUI Button (canvas ISDK-wired), the tray hooks its " +
             "onClick; otherwise the tray overlays a ray-click target here. Empty = no minimize.")]
    [SerializeField] private RectTransform minimizeButton;
    [Tooltip("Optional glyph the tray flips: '-' when expanded, '+' when minimized.")]
    [SerializeField] private TMP_Text minimizeIcon;
    [Tooltip("Optional title text the tray fills from PiecePreviewTray.title.")]
    [SerializeField] private TMP_Text title;
    [Tooltip("Area the 3D preview pieces are CENTRED on. Empty = auto-find a child named 'PreviewSurface'.")]
    [SerializeField] private RectTransform previewSurface;

    [Header("Scroll buttons (OPTIONAL — used when the tray overflows into a scroll window)")]
    [Tooltip("Scroll-UP button. Same wiring rules as the minimize button (uGUI Button → onClick, else a ray " +
             "overlay). Leave BOTH scroll buttons empty and the tray builds its own header buttons instead.")]
    [SerializeField] private RectTransform scrollUpButton;
    [Tooltip("Scroll-DOWN button — see scrollUpButton.")]
    [SerializeField] private RectTransform scrollDownButton;
    [Tooltip("Optional glyph the tray DIMS when the window can't scroll further up.")]
    [SerializeField] private TMP_Text scrollUpIcon;
    [Tooltip("Optional glyph the tray DIMS when the window can't scroll further down.")]
    [SerializeField] private TMP_Text scrollDownIcon;

    public RectTransform Panel => panel != null ? panel : (RectTransform)transform;
    public float CollapsedHeight => collapsedHeight;
    public RectTransform MinimizeButton => minimizeButton;
    public TMP_Text MinimizeIcon => minimizeIcon;
    public TMP_Text Title => title;
    public RectTransform PreviewSurface => previewSurface != null ? previewSurface : FindByName("PreviewSurface");
    public RectTransform ScrollUpButton => scrollUpButton;
    public RectTransform ScrollDownButton => scrollDownButton;
    public TMP_Text ScrollUpIcon => scrollUpIcon;
    public TMP_Text ScrollDownIcon => scrollDownIcon;

    RectTransform FindByName(string n)
    {
        foreach (var rt in GetComponentsInChildren<RectTransform>(true))
            if (rt != null && rt.name == n) return rt;
        return null;
    }
}
