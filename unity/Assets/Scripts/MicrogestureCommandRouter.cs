using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using Lego.Composition;
using Lego.Core.Messaging;
using Lego.Study;

/// <summary>
/// Routes Meta Quest hand <b>microgestures</b> (thumb tap / thumb swipe along the side of the
/// index finger) to <b>UnityEvents you populate in the Inspector</b>, with control <b>split by
/// hand</b>: the SAME gesture can fire a DIFFERENT action depending on
///   • which HAND produced it — Both / Left / Right, and
///   • the current <see cref="GestureMode"/> — Default / Screenshot.
///
/// Three binding <b>scopes</b>, all ADDITIVE (a gesture fires every scope that has it wired):
///   • <b>Both Hands</b> → fires for EITHER hand (the original, hand-agnostic behaviour; keeps
///     existing wiring working). Shares one cooldown clock — also debounces the same gesture
///     reported on consecutive frames or by both hands at once.
///   • <b>Left Hand</b>  → fires only when the LEFT hand performs the gesture.
///   • <b>Right Hand</b> → fires only when the RIGHT hand performs the gesture.
/// Each scope is mode-aware (Default + Screenshot sub-sets) and debounces on its OWN clock, so a
/// left-hand swipe and a right-hand swipe never suppress each other. To FULLY separate the hands,
/// leave the Both-Hands scope empty and wire commands into Left / Right only.
///
/// Mode flow: the two-hand fist (<see cref="TwoHandFistVerifier"/>) calls
/// <see cref="EnterScreenshotMode"/>; wire a Screenshot-mode gesture (or a button) to
/// <see cref="ExitScreenshotMode"/> to leave. Entering/leaving also raise
/// <see cref="onEnterScreenshotMode"/>/<see cref="onExitScreenshotMode"/> (wire the viewfinder
/// frame / hints / sounds there).
///
/// Suggested wiring — drag <c>GestureControlButtons</c> (or AssemblyStepController / this router)
/// onto each event and pick a method. e.g. give the LEFT hand step-navigation and the RIGHT hand
/// view/screenshot control:
///   Left  · Default   : SwipeLeft→Prev, SwipeRight→Next, SwipeForward/Backward→Replay/Reverse
///   Right · Default   : SwipeForward→RecenterToBoard, ThumbTap→EnterScreenshotMode
///   Right · Screenshot: ThumbTap→Verify, SwipeLeft→ExitScreenshotMode
/// Events left empty simply do nothing for that gesture.
///
/// Sources auto-attach to each OVRHand. NOTE: microgestures only fire ON-DEVICE with Hand Tracking
/// — they do not report in the Editor (use the ContextMenu test items below, which let you pick a
/// hand so the Left/Right scopes can be exercised without a headset).
/// </summary>
public class MicrogestureCommandRouter : MonoBehaviour
{
    /// <summary>Which binding set is active. Two-hand fist enters Screenshot.</summary>
    public enum GestureMode { Default = 0, Screenshot }

    /// <summary>Which hand produced a gesture. Left/Right require on-device hand tracking;
    /// in the Editor every gesture resolves as <see cref="GestureHand.Any"/>.</summary>
    public enum GestureHand { Any = 0, Left, Right }

    /// <summary>The five microgestures → a UnityEvent each, for one (scope, mode) slot.</summary>
    [Serializable]
    public class GestureEventSet
    {
        public UnityEvent onSwipeLeft;
        public UnityEvent onSwipeRight;
        public UnityEvent onSwipeForward;
        public UnityEvent onSwipeBackward;
        public UnityEvent onThumbTap;

        /// <summary>The event bound to a gesture (null for anything outside the five).</summary>
        public UnityEvent ForGesture(OVRHand.MicrogestureType g) => g switch
        {
            OVRHand.MicrogestureType.SwipeLeft     => onSwipeLeft,
            OVRHand.MicrogestureType.SwipeRight    => onSwipeRight,
            OVRHand.MicrogestureType.SwipeForward  => onSwipeForward,
            OVRHand.MicrogestureType.SwipeBackward => onSwipeBackward,
            OVRHand.MicrogestureType.ThumbTap      => onThumbTap,
            _                                      => null,
        };
    }

    /// <summary>One hand's binding scope: Default + Screenshot sets, plus its own debounce clock
    /// so this hand's gestures never suppress the other hand's.</summary>
    [Serializable]
    public class HandScope
    {
        public GestureEventSet defaultMode = new();
        public GestureEventSet screenshotMode = new();
        [NonSerialized] public float lastFireTime;   // runtime per-hand debounce

        public GestureEventSet ForMode(GestureMode m)
            => m == GestureMode.Screenshot ? screenshotMode : defaultMode;
    }

    [Header("Gesture Sources (one per hand)")]
    [Tooltip("OVRMicrogestureEventSource per hand. Leave empty + keep 'Auto Create On " +
             "OVR Hands' on to wire them automatically at runtime.")]
    [SerializeField] private List<OVRMicrogestureEventSource> gestureSources = new();
    [Tooltip("At Start, find every OVRHand in the scene and attach an " +
             "OVRMicrogestureEventSource to it — so hands need no manual wiring.")]
    [SerializeField] private bool autoCreateOnOVRHands = true;

    // ── Both-Hands scope — the ORIGINAL hand-agnostic events, kept as flat fields so existing
    //    scene wiring survives untouched. Fires regardless of which hand made the gesture. ──
    [Header("Both Hands · Default Mode (fires for EITHER hand)")]
    [SerializeField] private UnityEvent onSwipeLeft;
    [SerializeField] private UnityEvent onSwipeRight;
    [SerializeField] private UnityEvent onSwipeForward;
    [SerializeField] private UnityEvent onSwipeBackward;
    [SerializeField] private UnityEvent onThumbTap;

    [Header("Both Hands · Screenshot Mode (fires for EITHER hand)")]
    [SerializeField] private UnityEvent screenshotOnSwipeLeft;
    [SerializeField] private UnityEvent screenshotOnSwipeRight;
    [SerializeField] private UnityEvent screenshotOnSwipeForward;
    [SerializeField] private UnityEvent screenshotOnSwipeBackward;
    [SerializeField] private UnityEvent screenshotOnThumbTap;

    [Header("Mode Lifecycle — wire the viewfinder frame / hints / sounds here")]
    [SerializeField] private UnityEvent onEnterScreenshotMode;
    [SerializeField] private UnityEvent onExitScreenshotMode;

    [Header("Left Hand only — fires ONLY when the LEFT hand makes the gesture")]
    [Tooltip("Default + Screenshot gesture sets that fire exclusively for the left hand. " +
             "Independent cooldown from the Both / Right scopes.")]
    [SerializeField] private HandScope leftHand = new();

    [Header("Right Hand only — fires ONLY when the RIGHT hand makes the gesture")]
    [Tooltip("Default + Screenshot gesture sets that fire exclusively for the right hand. " +
             "Independent cooldown from the Both / Left scopes.")]
    [SerializeField] private HandScope rightHand = new();

    [Header("Behaviour")]
    [Tooltip("Master switch — uncheck to ignore all gestures without unwiring anything.")]
    [SerializeField] private bool gesturesEnabled = true;
    [Tooltip("Minimum seconds between two ACCEPTED gestures within ONE scope. Debounces the same " +
             "physical gesture on consecutive frames (and, for the Both scope, both hands at once). " +
             "Each scope (Both / Left / Right) has its own clock. 0 = off.")]
    [SerializeField] private float cooldownSeconds = 0.35f;
    [Tooltip("Log every recognized gesture (and the scope + mode it fired in) to the Console.")]
    [SerializeField] private bool logGestures = true;

    // Stored handler per source so the handedness-capturing lambda can be removed on teardown.
    private readonly Dictionary<OVRMicrogestureEventSource, Action<OVRHand.MicrogestureType>> _handlers = new();
    private float _bothLastFireTime = -999f;   // Both-Hands scope debounce clock
    private GestureMode _mode = GestureMode.Default;
    // While EXPLODED-VIEW mode is armed, screenshot mode is un-enterable. Cached from the
    // ExplodedViewChanged bus fact — this method is the single choke point every entry path
    // (two-hand fist, controller A, UI buttons, ContextMenus) funnels through.
    private bool _screenshotBlocked;
    private IDisposable _explodedStateSub;

    /// <summary>Runtime master switch (e.g. flip from a 'gesture mode' toggle).</summary>
    public bool GesturesEnabled { get => gesturesEnabled; set => gesturesEnabled = value; }
    /// <summary>Current binding set.</summary>
    public GestureMode Mode => _mode;

    // ─────────────────────── Lifecycle ───────────────────────

    void Start()
    {
        if (autoCreateOnOVRHands)
            AutoCreateSources();

        // Reset per-scope debounce clocks so the first gesture isn't swallowed.
        _bothLastFireTime = -999f;
        leftHand.lastFireTime = -999f;
        rightHand.lastFireTime = -999f;

        SubscribeAll();

        // Exploded-view gate: block screenshot-mode entry while the mode is armed; if the user is
        // ALREADY framing a screenshot when the mode arms, drop back to Default so the two modes
        // can't overlap. (CompositionRoot.Awake runs before any Start, so Active is wired here.)
        _explodedStateSub = CompositionRoot.Active?.Subscribe<ExplodedViewChanged>(e =>
        {
            _screenshotBlocked = e.ModeOn;
            if (e.ModeOn && _mode == GestureMode.Screenshot) ExitScreenshotMode();
        });

        if (_handlers.Count == 0)
            Debug.LogWarning("[MicrogestureRouter] No OVRMicrogestureEventSource wired. Assign hands in the " +
                             "Inspector or enable 'Auto Create On OVR Hands'. (Microgestures need an OVRHand with " +
                             "Hand Tracking enabled, running on-device — they do not fire in the Editor.)");
    }

    void OnDestroy()
    {
        UnsubscribeAll();
        _explodedStateSub?.Dispose();
        _explodedStateSub = null;
    }

    // ─────────────────────── Mode ───────────────────────

    /// <summary>Flip into Screenshot mode (no-op if already there; refused while exploded-view mode is
    /// armed). Called by the two-hand fist.</summary>
    public void EnterScreenshotMode()
    {
        if (_screenshotBlocked)
        {
            if (logGestures) Debug.Log("[MicrogestureRouter] screenshot mode BLOCKED — exploded-view mode is armed (X exits it)");
            DebugLog.Log("[Gesture] screenshot blocked (exploded view)");
            StudyLog.Event("input/blocked", data: StudyLog.Kv("what", "screenshot_mode", "why", "exploded_view"));
            return;
        }
        if (_mode == GestureMode.Screenshot) return;
        _mode = GestureMode.Screenshot;
        if (logGestures) Debug.Log("[MicrogestureRouter] mode → Screenshot");
        StudyLog.Event("mode/screenshot", data: StudyLog.Kv("on", true, "via", StudyInput.CurrentName));
        onEnterScreenshotMode?.Invoke();
        // Reveal the aiming frame for the WHOLE mode, from ONE place, so every entry path (two-hand fist,
        // controller A, chat screenshot button) shows it identically — no longer reliant on the scene wiring
        // onEnterScreenshotMode → ScreenshotViewfinder.Show (harmless if that's also wired: Show is idempotent).
        ScreenshotViewfinder.ShowNow();
        // Broadcast the mode change so bus subscribers react from ONE choke point (e.g. PieceIdLabelView
        // force-shows the main-body id labels while framing a screenshot). Only fires on a real transition.
        CompositionRoot.Active?.Send(new ScreenshotModeChanged(true));
    }

    /// <summary>Flip back to Default mode (no-op if already there). Wire a Screenshot gesture / a button here.</summary>
    public void ExitScreenshotMode()
    {
        if (_mode == GestureMode.Default) return;
        _mode = GestureMode.Default;
        if (logGestures) Debug.Log("[MicrogestureRouter] mode → Default");
        StudyLog.Event("mode/screenshot", data: StudyLog.Kv("on", false, "via", StudyInput.CurrentName));
        onExitScreenshotMode?.Invoke();
        ScreenshotViewfinder.HideNow();   // drop the aiming frame when the mode ends (mirrors EnterScreenshotMode)
        CompositionRoot.Active?.Send(new ScreenshotModeChanged(false));   // subscribers restore pre-entry state
    }

    public void ToggleScreenshotMode()
    {
        if (_mode == GestureMode.Screenshot) ExitScreenshotMode(); else EnterScreenshotMode();
    }

    /// <summary>
    /// Inject a synthetic gesture from a NON-hand source (e.g. a controller thumbstick flick —
    /// see <see cref="ControllerCommandRouter"/>). Runs the exact same mode-aware, per-scope,
    /// debounced dispatch as a real microgesture, so alternate inputs reuse the scene wiring
    /// (Left/Right scopes + Default/Screenshot sets) without any duplicate bindings.
    /// <paramref name="fromController"/> only affects study logging: injected gestures attribute
    /// to the Controller modality instead of Gesture.
    /// </summary>
    public void InjectGesture(OVRHand.MicrogestureType gesture, GestureHand hand, bool fromController = true)
        => HandleGesture(gesture, hand, fromController);

    // ─────────────────────── Wiring ───────────────────────

    /// <summary>Attach an event source to every OVRHand in the scene (reusing any already present).</summary>
    void AutoCreateSources()
    {
        var hands = FindObjectsByType<OVRHand>(FindObjectsInactive.Include);
        int created = 0;
        foreach (var hand in hands)
        {
            if (hand == null) continue;
            var src = hand.GetComponent<OVRMicrogestureEventSource>();
            if (src == null)
            {
                src = hand.gameObject.AddComponent<OVRMicrogestureEventSource>();
                created++;
            }
            if (src.Hand == null) src.Hand = hand;
            if (!gestureSources.Contains(src)) gestureSources.Add(src);
        }
        if (logGestures)
            Debug.Log($"[MicrogestureRouter] Auto-wired {gestureSources.Count} gesture source(s) " +
                      $"({created} created) across {hands.Length} OVRHand(s).");
    }

    void SubscribeAll()
    {
        foreach (var src in gestureSources)
        {
            if (src == null || _handlers.ContainsKey(src)) continue;
            if (src.Hand == null)
            {
                Debug.LogWarning($"[MicrogestureRouter] '{src.name}' has no OVRHand assigned — skipped.");
                continue;
            }
            // Resolve handedness once and capture it in the handler so each fired gesture knows
            // which hand produced it (the event itself only carries the gesture type).
            GestureHand hand = ResolveHandedness(src.Hand);
            Action<OVRHand.MicrogestureType> handler = g => HandleGesture(g, hand);
            src.WhenGestureRecognized += handler;
            _handlers[src] = handler;
        }
    }

    void UnsubscribeAll()
    {
        foreach (var kvp in _handlers)
            if (kvp.Key != null) kvp.Key.WhenGestureRecognized -= kvp.Value;
        _handlers.Clear();
    }

    /// <summary>
    /// Map an <see cref="OVRHand"/> to Left/Right via its skeleton type. This works from any
    /// assembly even though <c>OVRHand.HandType</c> is internal: <see cref="OVRHand"/> implements
    /// <see cref="OVRSkeleton.IOVRSkeletonDataProvider"/>, whose <c>GetSkeletonType()</c> is public
    /// through the interface. Returns <see cref="GestureHand.Any"/> if it can't be determined.
    /// </summary>
    GestureHand ResolveHandedness(OVRHand hand)
    {
        if (hand is OVRSkeleton.IOVRSkeletonDataProvider provider)
        {
            switch (provider.GetSkeletonType())
            {
                case OVRSkeleton.SkeletonType.HandLeft:
                case OVRSkeleton.SkeletonType.XRHandLeft:
                    return GestureHand.Left;
                case OVRSkeleton.SkeletonType.HandRight:
                case OVRSkeleton.SkeletonType.XRHandRight:
                    return GestureHand.Right;
            }
        }
        return GestureHand.Any;
    }

    // ─────────────────────── Dispatch ───────────────────────

    void HandleGesture(OVRHand.MicrogestureType gesture, GestureHand hand = GestureHand.Any, bool injected = false)
    {
        if (!gesturesEnabled) return;

        float now = Time.unscaledTime;
        // Study attribution: a real microgesture is Gesture; an injected one (controller stick
        // flick) is Controller. The scope makes every command Sent by the wired UnityEvents —
        // which run synchronously inside Invoke — inherit the tag.
        StudySource source = injected ? StudySource.Controller : StudySource.Gesture;

        // ── (1) Both-Hands scope — hand-agnostic, single shared cooldown. Fires for either hand
        //    and debounces the same gesture across frames / both hands at once. ──
        UnityEvent shared = ResolveBothEvent(gesture);
        if (shared != null && now - _bothLastFireTime >= cooldownSeconds)
        {
            _bothLastFireTime = now;
            if (logGestures)
            {
                Debug.Log($"[MicrogestureRouter] [{_mode}] Both {gesture} ({hand})");
                DebugLog.Log($"[Gesture] {gesture} ({_mode} mode, Both)");   // in-headset panel + PipelineLogs file
            }
            using (StudyInput.With(source))
            {
                StudyLog.Event("input/gesture", data: StudyLog.Kv(
                    "gesture", gesture, "mode", _mode, "hand", hand, "scope", "both", "injected", injected));
                shared.Invoke();   // does nothing if you left this gesture's event empty
            }
        }

        // ── (2) Per-hand scope — fires ONLY the scope matching the producing hand, on its own
        //    clock so Left and Right never suppress each other. Editor/unknown hands (Any) hit
        //    no per-hand scope; use the ContextMenu Left/Right tests to exercise them. ──
        HandScope scope = hand == GestureHand.Left  ? leftHand
                        : hand == GestureHand.Right ? rightHand
                        : null;
        if (scope != null)
        {
            UnityEvent evt = scope.ForMode(_mode)?.ForGesture(gesture);
            if (evt != null && now - scope.lastFireTime >= cooldownSeconds)
            {
                scope.lastFireTime = now;
                if (logGestures)
                {
                    Debug.Log($"[MicrogestureRouter] [{_mode}] {hand} {gesture}");
                    DebugLog.Log($"[Gesture] {gesture} ({_mode} mode, {hand})");
                }
                using (StudyInput.With(source))
                {
                    StudyLog.Event("input/gesture", data: StudyLog.Kv(
                        "gesture", gesture, "mode", _mode, "hand", hand,
                        "scope", hand == GestureHand.Left ? "left" : "right", "injected", injected));
                    evt.Invoke();   // does nothing if you left this gesture's event empty
                }
            }
        }
    }

    /// <summary>Pick the Both-Hands UnityEvent for a gesture in the CURRENT mode.</summary>
    UnityEvent ResolveBothEvent(OVRHand.MicrogestureType g)
    {
        if (_mode == GestureMode.Screenshot)
            return g switch
            {
                OVRHand.MicrogestureType.SwipeLeft     => screenshotOnSwipeLeft,
                OVRHand.MicrogestureType.SwipeRight    => screenshotOnSwipeRight,
                OVRHand.MicrogestureType.SwipeForward  => screenshotOnSwipeForward,
                OVRHand.MicrogestureType.SwipeBackward => screenshotOnSwipeBackward,
                OVRHand.MicrogestureType.ThumbTap      => screenshotOnThumbTap,
                _                                      => null,
            };
        return g switch
        {
            OVRHand.MicrogestureType.SwipeLeft     => onSwipeLeft,
            OVRHand.MicrogestureType.SwipeRight    => onSwipeRight,
            OVRHand.MicrogestureType.SwipeForward  => onSwipeForward,
            OVRHand.MicrogestureType.SwipeBackward => onSwipeBackward,
            OVRHand.MicrogestureType.ThumbTap      => onThumbTap,
            _                                      => null,
        };
    }

#if UNITY_EDITOR
    // Editor smoke tests — invoke a gesture in the CURRENT mode without a headset. The plain
    // variants fire as 'Any' (Both-Hands scope only); the L/R variants exercise the per-hand scopes.
    [ContextMenu("Test → Enter Screenshot Mode")]      void TestEnter()    => EnterScreenshotMode();
    [ContextMenu("Test → Exit Screenshot Mode")]       void TestExit()     => ExitScreenshotMode();
    [ContextMenu("Test → Thumb Tap (Both)")]           void TestTap()      => HandleGesture(OVRHand.MicrogestureType.ThumbTap);
    [ContextMenu("Test → Swipe Left (Both)")]          void TestLeft()     => HandleGesture(OVRHand.MicrogestureType.SwipeLeft);
    [ContextMenu("Test → Swipe Right (Both)")]         void TestRight()    => HandleGesture(OVRHand.MicrogestureType.SwipeRight);
    [ContextMenu("Test → LEFT hand · Thumb Tap")]      void TestLTap()     => HandleGesture(OVRHand.MicrogestureType.ThumbTap,  GestureHand.Left);
    [ContextMenu("Test → LEFT hand · Swipe Left")]     void TestLSwipeL()  => HandleGesture(OVRHand.MicrogestureType.SwipeLeft,  GestureHand.Left);
    [ContextMenu("Test → RIGHT hand · Thumb Tap")]     void TestRTap()     => HandleGesture(OVRHand.MicrogestureType.ThumbTap,  GestureHand.Right);
    [ContextMenu("Test → RIGHT hand · Swipe Right")]   void TestRSwipeR()  => HandleGesture(OVRHand.MicrogestureType.SwipeRight, GestureHand.Right);
#endif
}
