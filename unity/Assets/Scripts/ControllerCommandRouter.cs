using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using Lego.Composition;
using Lego.Core.Messaging;
using Lego.Study;

/// <summary>
/// Maps Quest Touch CONTROLLER input onto the existing gesture command routes, so the core
/// hand-gesture operations are also reachable with controllers in hand:
///   • LEFT thumbstick flick  → synthetic LEFT-hand swipe  (SwipeLeft/Right/Forward/Backward)
///   • RIGHT thumbstick flick → synthetic RIGHT-hand swipe
///   • A button (right)       → enter Screenshot mode (mirrors the two-hand fist)
///   • Side/hand trigger (right) → capture a frame, ONLY while in Screenshot mode (mirrors SwipeForward)
///   • Menu ☰ button (left)   → show/hide the debug panel (DebugMonitor.Toggle)
///
/// Thumbstick flicks are INJECTED into <see cref="MicrogestureCommandRouter"/> as synthetic
/// microgestures via <see cref="MicrogestureCommandRouter.InjectGesture"/>, so they reuse ALL
/// existing scene wiring — the Left/Right hand scopes, the Default/Screenshot mode sets, the
/// per-scope cooldown debouncing and the gesture logging — with zero duplicate bindings. That
/// also means exiting Screenshot mode works exactly like the hand gesture: flick the stick left
/// while in Screenshot mode (wherever the scene binds SwipeLeft→Exit).
///
/// A flick fires ONCE when the stick deflection crosses <see cref="flickThreshold"/> and only
/// re-arms after it returns under <see cref="rearmThreshold"/>. HOLDING the stick deflected acts
/// like keyboard auto-repeat, behind the <see cref="holdToRepeat"/> gate: after
/// <see cref="repeatDelaySeconds"/> (default 1s) of continuous hold the swipe re-fires every
/// <see cref="repeatIntervalSeconds"/>, re-reading the stick direction each time.
///
/// RIG CONFLICT: the ISDK rig ships its own CONTROLLER locomotion (right-stick snap-turn,
/// left-stick slide, teleport) under the two
/// <c>…/Interactors/Controller/LocomotionControllerInteractorGroup</c> nodes — and deactivating
/// them in the Editor does NOT stick, because the rig's ControllerActiveState modality gate
/// re-activates the Controller subtree the moment controllers become the active input. So this
/// component SUPPRESSES them at runtime (<see cref="suppressRigControllerLocomotion"/>): at Start
/// it disables every Behaviour under those groups (a gate only flips GameObject actives, never
/// Behaviour.enabled, so they stay dead even when re-activated) and a per-frame watchdog re-closes
/// the group objects if a gate reopens them.
///
/// Setup: add this component next to <see cref="MicrogestureCommandRouter"/> (the GestureControl
/// object in Main.unity). All references auto-resolve in Start if left empty.
/// </summary>
public class ControllerCommandRouter : MonoBehaviour
{
    [Header("Targets (auto-found if empty)")]
    [SerializeField] private MicrogestureCommandRouter router;
    [Tooltip("Debug panel owner — its Toggle() is bound to the LEFT controller's menu (☰) button.")]
    [SerializeField] private DebugMonitor debugMonitor;
    [Tooltip("Screenshot capture — the RIGHT controller's side (hand) trigger fires a capture while in " +
             "screenshot mode. Auto-found at Start if left empty.")]
    [SerializeField] private ScreenshotCapture screenshotCapture;

    [Header("Behaviour")]
    [Tooltip("Master switch — uncheck to ignore all controller input without removing the component.")]
    [SerializeField] private bool controllerInputEnabled = true;
    [Tooltip("A (right controller) TOGGLES Screenshot mode instead of only entering it. Off = " +
             "enter-only (a second press no-ops); exit then goes through the Screenshot-mode " +
             "swipe-left binding — stick flick left — same as the hand gesture.")]
    [SerializeField] private bool aButtonToggles = false;
    [Tooltip("Feature switch for exploded-view mode. Off = the LEFT-X button no longer arms it " +
             "(the sole runtime entry — the two-hand explode/collapse gestures require the mode " +
             "armed first), so the whole exploded-view feature is inert. Temporarily disabled.")]
    [SerializeField] private bool explodedModeEnabled = false;
    [Tooltip("Stick deflection (0..1) that fires a flick. One fire per deflection.")]
    [Range(0.2f, 1f)]
    [SerializeField] private float flickThreshold = 0.7f;
    [Tooltip("Stick must return under this before the next FLICK can fire (hysteresis).")]
    [Range(0f, 0.6f)]
    [SerializeField] private float rearmThreshold = 0.3f;
    [Tooltip("Log every accepted controller input to the Console + in-headset debug panel.")]
    [SerializeField] private bool logInput = true;

    [Header("Hold To Repeat (auto-repeat gate)")]
    [Tooltip("Gate: keep the stick deflected to auto-repeat the swipe, like a held keyboard key. " +
             "Off = one fire per deflection, no matter how long it is held.")]
    [SerializeField] private bool holdToRepeat = true;
    [Tooltip("Continuous hold (seconds, from the first fire) before auto-repeat kicks in.")]
    [Range(0.2f, 3f)]
    [SerializeField] private float repeatDelaySeconds = 1f;
    [Tooltip("Seconds between auto-repeat fires while held. Keep this ABOVE the router's " +
             "cooldownSeconds (default 0.35) or repeats get swallowed by its debounce.")]
    [Range(0.1f, 2f)]
    [SerializeField] private float repeatIntervalSeconds = 0.4f;

    [Header("Rig Locomotion Override")]
    [Tooltip("Kill the ISDK rig's CONTROLLER locomotion (right-stick snap-turn / left-stick slide / " +
             "teleport) at runtime so the sticks belong exclusively to the swipe mappings. Needed at " +
             "RUNTIME because the rig's ControllerActiveState modality gate re-activates the " +
             "LocomotionControllerInteractorGroup subtree whenever controllers become the active " +
             "input — an edit-mode deactivation does not survive picking the controllers up.")]
    [SerializeField] private bool suppressRigControllerLocomotion = true;

    /// <summary>Per-stick latch + hold-repeat clocks.</summary>
    private struct StickState
    {
        public bool armed;        // true = ready to fire the next flick
        public float heldSince;   // time of the initial fire of the current deflection
        public float lastFire;    // time of the most recent fire (initial or repeat)
        public static StickState Ready => new StickState { armed = true };
    }

    private StickState _left  = StickState.Ready;
    private StickState _right = StickState.Ready;

    // Suppressed rig locomotion groups (watchdog re-closes them when a modality gate reopens them).
    private readonly List<GameObject> _locoGroups = new();
    // Edge/debounce state for the menu button's two input stacks.
    private bool _xrMenuHeldPrev;
    private float _lastMenuToggleTime = -999f;
    // Debounce for the X button's two OVRInput query forms (masked Button.One + RawButton.X).
    private float _lastExplodedToggleTime = -999f;
    // Debounce for the B button's two OVRInput query forms (masked Button.Two + RawButton.B).
    private float _lastRecenterTime = -999f;
    // Debounce for the right hand-trigger capture's two OVRInput query forms (Raw + masked).
    private float _lastCaptureTime = -999f;
    // Modality forensics — log when the connected-controller set changes.
    private OVRInput.Controller? _lastConnected;

    // TEMP STUDY LOCKOUT — hard-disables ALL controller bindings (sticks, A/B/X, grip capture,
    // menu → debug panel) regardless of the scene-serialized controllerInputEnabled value, which
    // would otherwise override a changed default. Rig-locomotion suppression stays active so the
    // sticks don't fall back to snap-turn/slide. Set false to restore controller input.
    private static readonly bool StudyControllerLockout = true;

    void Start()
    {
        if (router == null)          router          = FindAnyObjectByType<MicrogestureCommandRouter>();
        if (debugMonitor == null)    debugMonitor    = FindAnyObjectByType<DebugMonitor>(FindObjectsInactive.Include);
        if (screenshotCapture == null) screenshotCapture = FindAnyObjectByType<ScreenshotCapture>();

        if (router == null)
            Debug.LogWarning("[ControllerRouter] No MicrogestureCommandRouter in scene — thumbstick " +
                             "swipes and the A button will do nothing.");
        if (debugMonitor == null)
            Debug.LogWarning("[ControllerRouter] No DebugMonitor in scene — the menu (☰) button will do nothing.");

        if (suppressRigControllerLocomotion)
            SuppressRigControllerLocomotion();
    }

    void Update()
    {
        if (suppressRigControllerLocomotion)
            WatchdogRigLocomotion();

        if (StudyControllerLockout || !controllerInputEnabled) return;

        // Modality forensics: knowing WHEN the runtime hands controllers over explains dead
        // buttons (e.g. menu pressed while the system still considers hands the active input).
        // Detection runs regardless of logInput so the study log never depends on a debug flag.
        var connected = OVRInput.GetConnectedControllers();
        if (connected != _lastConnected)
        {
            if (logInput)
                Log($"connected controllers: {_lastConnected?.ToString() ?? "startup"} → {connected} " +
                    $"(active={OVRInput.GetActiveController()})");
            StudyLog.Event("sys/controller", "auto", StudyLog.Kv("connected", connected.ToString()));
            _lastConnected = connected;
        }

        PollStick(OVRInput.Controller.LTouch, ref _left,  MicrogestureCommandRouter.GestureHand.Left);
        PollStick(OVRInput.Controller.RTouch, ref _right, MicrogestureCommandRouter.GestureHand.Right);

        // A (right controller) → Screenshot mode, mirroring the two-hand fist.
        if (router != null && OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.RTouch))
        {
            if (logInput) Log("A → screenshot mode");
            using (StudyInput.With(StudySource.Controller))
            {
                StudyLog.Event("input/controller", data: StudyLog.Kv(
                    "control", "a", "action", aButtonToggles ? "toggle_screenshot_mode" : "enter_screenshot_mode"));
                if (aButtonToggles) router.ToggleScreenshotMode();
                else                router.EnterScreenshotMode();
            }
        }

        // RIGHT side/hand trigger → capture a frame, but ONLY while in Screenshot mode (so the grip stays free
        // for grabbing outside the mode). Mirrors the screenshot-mode SwipeForward capture: shot.Capture(null,
        // true) stores the metacam frame server-side AND fetches the crop into the chat preview (DebugLog.Crop).
        // RawButton.RHandTrigger is the direct right-hand grip; the masked PrimaryHandTrigger form is belt-and-
        // braces for exotic active-controller states, debounced so both stacks can't double-fire one squeeze.
        bool rGripDown = OVRInput.GetDown(OVRInput.RawButton.RHandTrigger)
                      || OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger, OVRInput.Controller.RTouch);
        if (router != null && router.Mode == MicrogestureCommandRouter.GestureMode.Screenshot
            && rGripDown && Time.unscaledTime - _lastCaptureTime > 0.3f)
        {
            _lastCaptureTime = Time.unscaledTime;
            if (logInput) Log("R hand trigger → capture (screenshot mode)");
            using (StudyInput.With(StudySource.Controller))
            {
                StudyLog.Event("input/controller", data: StudyLog.Kv("control", "r_hand_trigger", "action", "capture"));
                if (screenshotCapture != null) screenshotCapture.Capture(null, true);   // fetchCrop → chat preview
                else Log("capture requested but no ScreenshotCapture in scene");
            }
        }

        // B (right controller) → one-shot recenter, same as a SHORT press on the control-panel
        // Recenter button. TEMPORARY binding for hands-on testing without reaching for the panel.
        // Button.Two masked to RTouch IS the B button; RawButton.B is the belt-and-braces second
        // stack, debounced so one press can't double-fire.
        bool bDown = OVRInput.GetDown(OVRInput.Button.Two, OVRInput.Controller.RTouch)
                  || OVRInput.GetDown(OVRInput.RawButton.B);
        if (bDown && Time.unscaledTime - _lastRecenterTime > 0.3f)
        {
            _lastRecenterTime = Time.unscaledTime;
            if (logInput) Log("B → recenter");
            using (StudyInput.With(StudySource.Controller))
            {
                StudyLog.Event("input/controller", data: StudyLog.Kv("control", "b", "action", "recenter"));
                CompositionRoot.Active?.Send(new RecenterCommand());
            }
        }

        // X (left controller) → exploded-view mode toggle (no UI button; the two-hand fist→open /
        // open→fist poses then explode/collapse the build — see ExplodedGestureTracker). Button.One
        // masked to LTouch IS the X button (LTouch's per-controller map has Three=None); RawButton.X
        // is the belt-and-braces second stack, debounced so one press can't double-toggle.
        // Gated behind explodedModeEnabled — the feature is temporarily disabled, so X does nothing.
        bool xDown = explodedModeEnabled
                  && (OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.LTouch)
                   || OVRInput.GetDown(OVRInput.RawButton.X));
        if (xDown && Time.unscaledTime - _lastExplodedToggleTime > 0.3f)
        {
            _lastExplodedToggleTime = Time.unscaledTime;
            if (logInput) Log("X → exploded-view mode toggle");
            using (StudyInput.With(StudySource.Controller))
            {
                StudyLog.Event("input/controller", data: StudyLog.Kv("control", "x", "action", "toggle_exploded_mode"));
                CompositionRoot.Active?.Send(new ToggleExplodedModeCommand());
            }
        }

        // Menu ☰ (left controller) → debug panel show/hide. The LTouch-masked query is the
        // canonical one (this SDK maps LTouch Button.Start → RawButton.Start; verified in
        // OVRInput.cs ConfigureButtonMap) and works regardless of which controller is 'active'.
        // The Active-mask + RawButton forms and the UnityEngine.XR InputDevices read are
        // belt-and-braces for exotic runtime states; edge-detected + debounced so one physical
        // press toggles exactly once even if two stacks report it on different frames.
        bool ovrMenuDown = OVRInput.GetDown(OVRInput.Button.Start, OVRInput.Controller.LTouch)
                        || OVRInput.GetDown(OVRInput.Button.Start)
                        || OVRInput.GetDown(OVRInput.RawButton.Start);

        bool xrMenuHeld = false;
        InputDevice leftDev = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        if (leftDev.isValid) leftDev.TryGetFeatureValue(CommonUsages.menuButton, out xrMenuHeld);
        bool xrMenuDown = xrMenuHeld && !_xrMenuHeldPrev;
        _xrMenuHeldPrev = xrMenuHeld;

        if (debugMonitor != null && (ovrMenuDown || xrMenuDown)
            && Time.unscaledTime - _lastMenuToggleTime > 0.3f)
        {
            _lastMenuToggleTime = Time.unscaledTime;
            if (logInput) Log($"Menu → debug panel toggle (via {(ovrMenuDown ? "OVRInput" : "XR InputDevices")})");
            using (StudyInput.With(StudySource.Controller))
            {
                StudyLog.Event("input/controller", data: StudyLog.Kv("control", "menu", "action", "debug_panel_toggle"));
                debugMonitor.Toggle();
            }
        }
    }

    // ── Rig locomotion suppression ──

    /// <summary>Disable every Behaviour under each LocomotionControllerInteractorGroup and close
    /// the group objects. Gates only SetActive GameObjects — they never touch Behaviour.enabled —
    /// so the interactors stay dead even if a gate reopens the subtree. ALSO disables the
    /// ScrollLocomotionGate nodes' Behaviours: their ActiveStateTracker holds the group in its
    /// serialized list and SetActive(true)s it whenever the user isn't scrolling a UI — that
    /// tracker is what kept undoing the saved scene deactivation.</summary>
    void SuppressRigControllerLocomotion()
    {
        _locoGroups.Clear();
        int gates = 0;
        foreach (var tr in FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (tr.name == "LocomotionControllerInteractorGroup")
            {
                foreach (var b in tr.GetComponentsInChildren<Behaviour>(true))
                    b.enabled = false;
                tr.gameObject.SetActive(false);
                _locoGroups.Add(tr.gameObject);
            }
            else if (tr.name == "ScrollLocomotionGate")
            {
                foreach (var b in tr.GetComponents<Behaviour>())
                    b.enabled = false;   // kills the ActiveStateTracker that re-opens the group
                gates++;
            }
        }
        if (logInput) Log($"suppressed {_locoGroups.Count} rig controller-locomotion group(s) + {gates} scroll gate(s)");
    }

    /// <summary>Re-close any suppressed group a modality gate reopened (their Behaviours are
    /// already disabled, so this is belt-and-braces + keeps forensics honest).</summary>
    void WatchdogRigLocomotion()
    {
        for (int i = 0; i < _locoGroups.Count; i++)
        {
            var go = _locoGroups[i];
            if (go == null || !go.activeSelf) continue;
            go.SetActive(false);
            if (logInput) Log("modality gate re-activated a locomotion group — re-suppressed");
        }
    }

    /// <summary>Fire ONE synthetic swipe when the stick crosses the flick threshold (dominant
    /// axis); re-arm once it returns under the rearm threshold. While it STAYS deflected and the
    /// <see cref="holdToRepeat"/> gate is on, auto-repeat after <see cref="repeatDelaySeconds"/>,
    /// then every <see cref="repeatIntervalSeconds"/>, re-reading the direction each fire.</summary>
    void PollStick(OVRInput.Controller ctrl, ref StickState s, MicrogestureCommandRouter.GestureHand hand)
    {
        Vector2 v = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, ctrl);
        float mag = v.magnitude;
        float now = Time.unscaledTime;

        if (s.armed)
        {
            if (mag < flickThreshold || router == null) return;
            s.armed = false;
            s.heldSince = now;
            s.lastFire = now;
            Fire(v, hand, repeat: false);
            return;
        }

        if (mag <= rearmThreshold) { s.armed = true; return; }   // released → next flick allowed

        // Still held. Auto-repeat only behind the gate, only while FULLY deflected (a stick
        // drifting through the dead band pauses repeats but keeps the latch), and only after the
        // initial delay has passed.
        if (!holdToRepeat || router == null || mag < flickThreshold) return;
        if (now - s.heldSince < repeatDelaySeconds) return;
        if (now - s.lastFire < repeatIntervalSeconds) return;

        s.lastFire = now;
        Fire(v, hand, repeat: true);
    }

    /// <summary>Inject the swipe matching the stick's dominant axis into the gesture router
    /// (which applies mode + scope wiring and its own debounce).</summary>
    void Fire(Vector2 v, MicrogestureCommandRouter.GestureHand hand, bool repeat)
    {
        OVRHand.MicrogestureType gesture = Mathf.Abs(v.x) >= Mathf.Abs(v.y)
            ? (v.x > 0f ? OVRHand.MicrogestureType.SwipeRight   : OVRHand.MicrogestureType.SwipeLeft)
            : (v.y > 0f ? OVRHand.MicrogestureType.SwipeForward : OVRHand.MicrogestureType.SwipeBackward);

        if (logInput) Log($"{hand} stick → {gesture}{(repeat ? " (repeat)" : "")}");
        using (StudyInput.With(StudySource.Controller))
        {
            StudyLog.Event("input/controller", data: StudyLog.Kv(
                "control", hand == MicrogestureCommandRouter.GestureHand.Left ? "left_stick" : "right_stick",
                "action", gesture, "repeat", repeat));
            router.InjectGesture(gesture, hand, fromController: true);
        }
    }

    void Log(string msg)
    {
        Debug.Log($"[ControllerRouter] {msg}");
        DebugLog.Log($"[Controller] {msg}");   // in-headset panel + PipelineLogs file
    }

#if UNITY_EDITOR
    // Editor smoke tests — exercise each binding without a headset (targets must be resolvable).
    [ContextMenu("Test → A button (screenshot mode)")]
    void TestA()
    {
        if (router == null) router = FindAnyObjectByType<MicrogestureCommandRouter>();
        if (router == null) return;
        if (aButtonToggles) router.ToggleScreenshotMode(); else router.EnterScreenshotMode();
    }

    [ContextMenu("Test → Menu button (debug panel)")]
    void TestMenu()
    {
        if (debugMonitor == null) debugMonitor = FindAnyObjectByType<DebugMonitor>(FindObjectsInactive.Include);
        if (debugMonitor != null) debugMonitor.Toggle();
    }

    [ContextMenu("Test → B button (recenter)")]
    void TestB() => CompositionRoot.Active?.Send(new RecenterCommand());

    [ContextMenu("Test → X button (exploded-view mode toggle)")]
    void TestX() => CompositionRoot.Active?.Send(new ToggleExplodedModeCommand());

    [ContextMenu("Test → R hand trigger (capture)")]
    void TestCapture()
    {
        if (screenshotCapture == null) screenshotCapture = FindAnyObjectByType<ScreenshotCapture>();
        if (screenshotCapture != null) screenshotCapture.Capture(null, true);
    }

    [ContextMenu("Test → LEFT stick · flick left")]
    void TestLeftFlickLeft()  => TestFlick(OVRHand.MicrogestureType.SwipeLeft,  MicrogestureCommandRouter.GestureHand.Left);

    [ContextMenu("Test → LEFT stick · flick right")]
    void TestLeftFlickRight() => TestFlick(OVRHand.MicrogestureType.SwipeRight, MicrogestureCommandRouter.GestureHand.Left);

    [ContextMenu("Test → RIGHT stick · flick left")]
    void TestRightFlickLeft() => TestFlick(OVRHand.MicrogestureType.SwipeLeft,  MicrogestureCommandRouter.GestureHand.Right);

    [ContextMenu("Test → RIGHT stick · flick right")]
    void TestRightFlickRight() => TestFlick(OVRHand.MicrogestureType.SwipeRight, MicrogestureCommandRouter.GestureHand.Right);

    void TestFlick(OVRHand.MicrogestureType g, MicrogestureCommandRouter.GestureHand hand)
    {
        if (router == null) router = FindAnyObjectByType<MicrogestureCommandRouter>();
        if (router != null) router.InjectGesture(g, hand);
    }
#endif
}
