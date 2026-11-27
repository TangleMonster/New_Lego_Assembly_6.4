using System;
using UnityEngine;
using Oculus.Interaction;         // PointableElement (grab-state suppression)
using Oculus.Interaction.Input;   // IHand, Hand, HandJointId, Handedness
using Lego.Composition;
using Lego.Core.Messaging;
using Lego.Study;

/// <summary>
/// EXPLODED-VIEW hand tracking: while exploded-view mode is armed (left-controller X — see
/// <see cref="ControllerCommandRouter"/>), watches BOTH hands and publishes
///   • <see cref="ExplodeAllCommand"/>  when both hands go FIST → fully-OPEN palm, and
///   • <see cref="CollapseAllCommand"/> when both hands go OPEN → FIST.
/// Outside the mode it does nothing (poses are not even classified), so it can never collide with the
/// two-hand-fist screenshot gesture or with assembly grips.
///
/// Pose math is the same wrist-relative joint-distance ratio <see cref="TwoHandFistVerifier"/> uses —
/// a finger is CURLED when (fingertip→wrist)/(knuckle→wrist) is under <see cref="curlRatio"/>, and
/// EXTENDED when it is over <see cref="openRatio"/> — the band between the two is hysteresis, so a
/// half-open hand is neither and cannot flicker a trigger. Unlike the screenshot fist there is NO
/// stillness gate (a fist→open fling is fast by nature) and NO palm-toward-HMD gate (an open palm
/// pushed toward the model faces away from the face).
///
/// Sequence logic: the trigger is a TRANSITION, not a pose — both hands must be seen FIST
/// simultaneously (priming) before both-OPEN fires the explode; while exploded, both-OPEN primes and
/// both-FIST fires the collapse. Mode enter/exit clears the primes.
///
/// FALSE-TRIGGER GUARDS (a grip IS a four-finger curl — the screenshot fist rejects grips with thumb
/// + palm + stillness gates that a fast fist→open fling can't pass, so this tracker guards differently):
///   • while the model itself is GRABBED (its Grabbable has selecting pointers) poses are ignored and
///     primes cleared, plus a short blank window after release — so wrap-grab-rotate-release can never
///     read as fist→open;
///   • poses are ignored while either hand is within <see cref="modelNearRadius"/> of the build — a
///     two-hand grip at the board (real bricks or the virtual cloud) is manipulation, not a command;
///   • a primed start pose EXPIRES after <see cref="primeWindowSeconds"/> — the end pose must follow
///     promptly, so a fist made minutes ago can't arm a surprise explode.
///
/// Wiring: drop on the GestureControl object (Tools/Lego/Setup Exploded View does it); hands
/// auto-resolve by Handedness like TwoHandFistVerifier. State arrives via the
/// <see cref="ExplodedViewChanged"/> bus fact; commands go out via CompositionRoot.Active.Send.
/// </summary>
public class ExplodedGestureTracker : MonoBehaviour
{
    [Header("Hands (auto-found by Handedness if empty)")]
    [SerializeField] private Hand leftHand;
    [SerializeField] private Hand rightHand;

    [Header("Pose Detection")]
    [Tooltip("A finger is CURLED when (fingertip→wrist)/(knuckle→wrist) is below this — same as the " +
             "screenshot fist (~1.20). All 4 fingers curled = FIST.")]
    [SerializeField] private float curlRatio = 1.20f;
    [Tooltip("A finger is EXTENDED when the same ratio is above this. All 4 fingers extended = OPEN " +
             "palm. Keep a clear band above curlRatio (hysteresis) so a half-open hand is neither.")]
    [SerializeField] private float openRatio = 1.55f;
    [Tooltip("Also require the THUMB extended for the OPEN pose ('fully open'). The thumb is short and " +
             "lateral so its ratio is noisy — off by default, matching the fist detector's scene tuning.")]
    [SerializeField] private bool requireThumbOpen = false;
    [Tooltip("Thumb 'extended' threshold, used only when the above is on (looser than the fingers).")]
    [SerializeField] private float thumbOpenRatio = 1.25f;
    [Tooltip("Ignore a hand unless its tracking is valid AND high-confidence.")]
    [SerializeField] private bool requireHighConfidence = true;

    [Header("Sequence")]
    [Tooltip("Minimum seconds between two accepted triggers (explode/collapse).")]
    [SerializeField] private float cooldownSeconds = 0.5f;
    [Tooltip("A primed start pose (both-fist / both-open) expires after this long — the end pose must " +
             "follow promptly for the transition to count as ONE deliberate gesture.")]
    [SerializeField] private float primeWindowSeconds = 1.5f;

    [Header("False-Trigger Guards")]
    [Tooltip("Ignore poses while the model itself is grabbed (a wrap grab IS a four-finger curl) and for " +
             "postGrabBlankSeconds after release, so grab-rotate-release can't read as fist→open.")]
    [SerializeField] private bool suppressWhileModelGrabbed = true;
    [SerializeField] private float postGrabBlankSeconds = 0.4f;
    [Tooltip("Ignore poses while either hand is within this radius (m) of the build — a two-hand grip at " +
             "the board is manipulation, not a command. 0 = gate off.")]
    [SerializeField] private float modelNearRadius = 0.25f;

    [Header("Debug")]
    [SerializeField] private bool logTrigger = true;
    [Tooltip("Log per-hand curled/extended counts ~2×/sec while the mode is armed — for on-device tuning.")]
    [SerializeField] private bool logPoseState = false;

    enum HandPose { Unknown, Fist, Open, Neutral }

    IHand _left, _right;
    IDisposable _stateSub;
    bool _modeOn, _exploded;
    bool _primedExplode, _primedCollapse;
    float _primeStamp;                     // unscaled time the live prime was (re)confirmed
    float _lastFire = -999f;
    float _nextStateLog;
    // Grab/proximity suppression targets, re-resolved every time the mode arms (they track model switches).
    PointableElement _modelGrabbable;
    Transform _modelAnchor;
    float _grabBlankUntil = -1f;

    void Start()
    {
        _left  = ResolveHand(leftHand,  Handedness.Left);
        _right = ResolveHand(rightHand, Handedness.Right);
        if (_left == null || _right == null)
            Debug.LogWarning($"[ExplodedGesture] Hand(s) not resolved (left={_left != null}, right={_right != null}). " +
                             "Assign them, or ensure the rig has Interaction-SDK Hands with Handedness set.");
        EnsureSubscribed();
    }

    void OnDestroy()
    {
        _stateSub?.Dispose();
        _stateSub = null;
    }

    /// <summary>Bus subscription with a retry: CompositionRoot.Active can be null for the first frames if
    /// scene-load order runs this Start before the root's Awake wiring completes.</summary>
    void EnsureSubscribed()
    {
        if (_stateSub != null) return;
        _stateSub = CompositionRoot.Active?.Subscribe<ExplodedViewChanged>(e =>
        {
            bool armed = e.ModeOn && !_modeOn;
            _modeOn = e.ModeOn;
            _exploded = e.Exploded;
            if (!e.ModeOn) _primedExplode = _primedCollapse = false;
            if (armed) ResolveModelTargets();   // re-resolve per arm so the guards track model switches
        });
    }

    /// <summary>The grab-suppression Grabbable + proximity anchor for the ACTIVE model (the same
    /// PointableElement ancestor of the steps-root the ArUco write gate and ExplodedRotationLock use).</summary>
    void ResolveModelTargets()
    {
        _modelGrabbable = null;
        _modelAnchor = null;
        GameObject stepsRoot = CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepsRoot : null;
        if (stepsRoot == null) return;
        _modelAnchor = stepsRoot.transform;
        _modelGrabbable = stepsRoot.transform.GetComponentInParent<PointableElement>(true);
    }

    /// <summary>Use the assigned hand, else find a scene Hand of the wanted handedness
    /// (preferring the root 'OVRHands' data hand over interactor-subtree copies).</summary>
    IHand ResolveHand(Hand explicitHand, Handedness want)
    {
        if (explicitHand != null) return explicitHand;
        Hand best = null;
        foreach (var h in FindObjectsByType<Hand>(FindObjectsInactive.Include))
        {
            if (h == null || h.Handedness != want) continue;
            if (h.name == "OVRHands") return h;   // canonical root hand
            if (best == null) best = h;
        }
        return best;
    }

    void Update()
    {
        EnsureSubscribed();
        if (!_modeOn) return;   // outside exploded-view mode the hands are not even classified

        float now = Time.unscaledTime;

        // Guard 1 — the model is being grabbed (wrap grab = four-finger curl): ignore poses, clear
        // primes, and keep a short blank window running so the release-open can't read as a gesture.
        if (suppressWhileModelGrabbed && _modelGrabbable != null && _modelGrabbable.SelectingPointsCount > 0)
        {
            _grabBlankUntil = now + postGrabBlankSeconds;
            _primedExplode = _primedCollapse = false;
            return;
        }
        if (now < _grabBlankUntil) { _primedExplode = _primedCollapse = false; return; }

        // Guard 2 — a hand at the build (real bricks or the virtual cloud) is manipulating, not commanding.
        if (modelNearRadius > 0f && _modelAnchor != null && (HandNearModel(_left) || HandNearModel(_right)))
        {
            _primedExplode = _primedCollapse = false;
            return;
        }

        HandPose l = Classify(_left);
        HandPose r = Classify(_right);
        bool bothFist = l == HandPose.Fist && r == HandPose.Fist;
        bool bothOpen = l == HandPose.Open && r == HandPose.Open;

        if (logPoseState && now >= _nextStateLog)
        {
            _nextStateLog = now + 0.5f;
            Debug.Log($"[ExplodedGesture] L={l} R={r} exploded={_exploded} " +
                      $"primedExplode={_primedExplode} primedCollapse={_primedCollapse}");
        }

        // A trigger is a TRANSITION: prime on the start pose, fire on the end pose — but only within
        // primeWindowSeconds of the start pose (guard 3: a stale prime can't arm a surprise trigger).
        // The exploded flag (from the bus, so it tracks AnimationView's truth incl. interrupts) picks
        // which transition is live, so the two primes can never fire against the wrong state.
        if (_primedExplode && now - _primeStamp > primeWindowSeconds) _primedExplode = false;
        if (_primedCollapse && now - _primeStamp > primeWindowSeconds) _primedCollapse = false;

        if (!_exploded)
        {
            if (bothFist) { _primedExplode = true; _primedCollapse = false; _primeStamp = now; }
            else if (_primedExplode && bothOpen && now - _lastFire >= cooldownSeconds)
                Fire(explode: true);
        }
        else
        {
            if (bothOpen) { _primedCollapse = true; _primedExplode = false; _primeStamp = now; }
            else if (_primedCollapse && bothFist && now - _lastFire >= cooldownSeconds)
                Fire(explode: false);
        }
    }

    bool HandNearModel(IHand hand)
    {
        if (hand == null || _modelAnchor == null) return false;
        if (!hand.GetRootPose(out Pose root)) return false;
        return Vector3.Distance(root.position, _modelAnchor.position) < modelNearRadius;
    }

    void Fire(bool explode)
    {
        _lastFire = Time.unscaledTime;
        _primedExplode = _primedCollapse = false;
        if (logTrigger)
        {
            string m = explode ? "fist→open → EXPLODE" : "open→fist → COLLAPSE";
            Debug.Log($"[ExplodedGesture] {m}");
            DebugLog.Log($"[Gesture] {m}");   // in-headset panel + PipelineLogs file
        }
        using (StudyInput.With(StudySource.Gesture))
        {
            StudyLog.Event("input/gesture", data: StudyLog.Kv("gesture", explode ? "fist_to_open" : "open_to_fist"));
            if (explode) CompositionRoot.Active?.Send(new ExplodeAllCommand());
            else         CompositionRoot.Active?.Send(new CollapseAllCommand());
        }
    }

    // ─────────────────── Pose math (wrist-relative ratios, as TwoHandFistVerifier) ───────────────────

    HandPose Classify(IHand hand)
    {
        if (hand == null) return HandPose.Unknown;
        if (requireHighConfidence && (!hand.IsTrackedDataValid || !hand.IsHighConfidence)) return HandPose.Unknown;

        int curled = 0, extended = 0;
        CountFinger(hand, HandJointId.HandIndex1,  HandJointId.HandIndexTip,  ref curled, ref extended);
        CountFinger(hand, HandJointId.HandMiddle1, HandJointId.HandMiddleTip, ref curled, ref extended);
        CountFinger(hand, HandJointId.HandRing1,   HandJointId.HandRingTip,   ref curled, ref extended);
        CountFinger(hand, HandJointId.HandPinky1,  HandJointId.HandPinkyTip,  ref curled, ref extended);

        if (curled >= 4) return HandPose.Fist;
        if (extended >= 4 && curled == 0 && ThumbOpenOk(hand)) return HandPose.Open;
        return HandPose.Neutral;
    }

    void CountFinger(IHand hand, HandJointId knuckle, HandJointId tip, ref int curled, ref int extended)
    {
        if (!TryRatio(hand, knuckle, tip, out float ratio)) return;
        if (ratio < curlRatio) curled++;
        else if (ratio > openRatio) extended++;
    }

    bool ThumbOpenOk(IHand hand)
    {
        if (!requireThumbOpen) return true;
        return TryRatio(hand, HandJointId.HandThumb1, HandJointId.HandThumbTip, out float ratio)
               && ratio > thumbOpenRatio;
    }

    bool TryRatio(IHand hand, HandJointId knuckle, HandJointId tip, out float ratio)
    {
        ratio = 0f;
        if (!hand.GetJointPoseFromWrist(tip, out Pose tp)) return false;
        if (!hand.GetJointPoseFromWrist(knuckle, out Pose kp)) return false;
        float kn = kp.position.magnitude;
        if (kn < 1e-5f) return false;
        ratio = tp.position.magnitude / kn;
        return true;
    }

#if UNITY_EDITOR
    // Editor smoke tests — the commands are still gated by AnimationView (mode must be armed to explode).
    [ContextMenu("Test → Toggle exploded mode (X)")]
    void TestToggleMode() => CompositionRoot.Active?.Send(new ToggleExplodedModeCommand());

    [ContextMenu("Test → Explode (fist→open)")]
    void TestExplode() => CompositionRoot.Active?.Send(new ExplodeAllCommand());

    [ContextMenu("Test → Collapse (open→fist)")]
    void TestCollapse() => CompositionRoot.Active?.Send(new CollapseAllCommand());
#endif
}
