using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using TryAR.MarkerTracking;   // ArUcoTrackingAppCoordinator (recenter / mode toggle)
using Lego.Core.Messaging;
using Lego.Composition;

/// <summary>
/// Virtual-button fallback that mirrors the hand GESTURES — every gesture operation can
/// also be triggered by a UI button (hand poke / ray, or controller), no gesture needed.
/// Mirrors <see cref="MicrogestureCommandRouter"/>'s commands.
///
/// PRIMARY ROLE: the public methods below are the targets you drag onto a
/// <see cref="MicrogestureCommandRouter"/> gesture UnityEvent. They are ALSO safe to wire
/// straight onto a <c>Button.onClick</c> in the Inspector.
///
/// The serialized Button fields are bound in Start ONLY for operations no OTHER panel owns:
/// screenshot-mode enter/exit, reset-mode toggle, and Verify (kept here on purpose — the panel's
/// Check button is GATED while a verify is in flight / mid-submodel, whereas this is the un-gated,
/// mode-independent manual fallback). Step-nav / replay / reverse / recenter buttons are
/// deliberately NOT bound here — <see cref="Lego.Presentation.ControlPanelView"/> (and its meta skin
/// ControlPanelMetaView) are the single owner of those, so a shared panel button can't be
/// double-bound (one click → two commands → skipped step). The screenshot-capture button lives on
/// <see cref="DebugMonitor"/> (capture is a debug-overlay snapshot, not a control-panel action).
/// ALL public methods stay regardless — incl. Capture() and Reverse(), which the scene wires to the
/// screenshot-mode swipe-forward / swipe-backward gestures.
///
/// Unlike the gestures, the buttons are mode-independent direct triggers (e.g. Verify
/// works without first entering screenshot mode) — they ARE the manual fallback.
/// </summary>
public class GestureControlButtons : MonoBehaviour
{
    [Header("Targets (auto-found if empty)")]
    [SerializeField] private MicrogestureCommandRouter router;
    [Tooltip("Transition fallback ONLY — used when no CompositionRoot is live (pre-migration scene). " +
             "Once CompositionRoot drives the scene, commands go through the bus and this is ignored. Remove in Phase 7.")]
    [SerializeField] private AssemblyStepController controller;
    [SerializeField] private ScreenshotCapture shot;
    [SerializeField] private ArUcoTrackingAppCoordinator aruco;

    // Only operations no OTHER panel owns are bound here. Step-nav / replay / reverse / recenter are
    // owned by ControlPanelView(+Meta), and the screenshot-capture button lives on DebugMonitor —
    // wiring those here too would double-bind a shared button (one click → two commands → skipped
    // step). Their public methods below stay for gestures (e.g. Capture() ← screenshot-mode swipe).
    // Verify stays (the panel's Check is gated; this is the un-gated mode-independent fallback).
    [Header("Buttons (optional — bound in Start if assigned)")]
    [SerializeField] private Button enterScreenshotButton; // → EnterScreenshotMode
    [SerializeField] private Button verifyButton;          // → VerifyPlacement (un-gated fallback)
    [SerializeField] private Button exitScreenshotButton;  // → ExitScreenshotMode
    [SerializeField] private Button toggleResetModeButton; // → ToggleResetMode (auto-reset ↔ manual-reset)

    void Start()
    {
        if (router == null)     router     = FindAnyObjectByType<MicrogestureCommandRouter>();
        if (controller == null) controller = FindAnyObjectByType<AssemblyStepController>();
        if (shot == null) shot = FindAnyObjectByType<ScreenshotCapture>();
        if (aruco == null) aruco = FindAnyObjectByType<ArUcoTrackingAppCoordinator>();

        Bind(enterScreenshotButton, EnterScreenshotMode);
        Bind(verifyButton,          Verify);
        Bind(exitScreenshotButton,  ExitScreenshotMode);
        Bind(toggleResetModeButton, ToggleResetMode);
    }

    static void Bind(Button b, UnityAction a)
    {
        if (b != null) b.onClick.AddListener(a);
    }

    // ── Public API — also wireable directly from a Button.onClick in the Inspector ──

    // Each command: drive the live CompositionRoot bus if present, else fall back to the monolith
    // (transition only — until the scene is migrated to CompositionRoot).
    public void Prev()    { if (CompositionRoot.Active != null) CompositionRoot.Active.Send(new PrevStepCommand());        else if (controller != null) controller.GoToPrev(); }
    public void Next()    { if (CompositionRoot.Active != null) CompositionRoot.Active.Send(new NextStepCommand());        else if (controller != null) controller.GoToNext(); }
    public void Replay()  { if (CompositionRoot.Active != null) CompositionRoot.Active.Send(new ReplayLastCommand());      else if (controller != null) controller.ReplayLastAnimation(); }
    // Reverse is retired from the PARTICIPANT surface (its motion folded into Set A's two-beat replay): under
    // kiosk (any active vr_* session — practice and measured segments alike) the gesture is a silent no-op,
    // matching the panel where the Reverse button is retired. Outside a session it stays a dev tool.
    public void Reverse()
    {
        if (Lego.Study.StudySession.KioskActive) return;
        if (CompositionRoot.Active != null) CompositionRoot.Active.Send(new PlayReverseCommand());
        else if (controller != null) controller.PlayReverse();
    }
    // Request the server crop too (fetchCrop:true) so a hands-free screenshot-mode capture mirrors the
    // chat button: the cropped build lands in the chat preview via DebugLog.Crop. Plain shot.Capture()
    // skipped the crop, so the gesture snapshot only reached the debug overlay, never the chat panel.
    public void Capture() { if (shot != null) shot.Capture(null, true); }
    public void Verify()  { if (CompositionRoot.Active != null) CompositionRoot.Active.Send(new VerifyPlacementCommand()); else if (controller != null) controller.VerifyPlacement(); }
    public void EnterScreenshotMode() { if (router != null) router.EnterScreenshotMode(); }
    public void ExitScreenshotMode()  { if (router != null) router.ExitScreenshotMode(); }
    public void ToggleScreenshotMode(){ if (router != null) router.ToggleScreenshotMode(); }
    public void RecenterToBoard()     { if (CompositionRoot.Active != null) CompositionRoot.Active.Send(new RecenterCommand()); else if (aruco != null) aruco.RecenterToBoard(); }
    public void ToggleResetMode()     { if (aruco != null) aruco.ToggleResetMode(); }
}
