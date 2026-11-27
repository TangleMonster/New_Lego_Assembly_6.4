using UnityEngine;
using UnityEngine.Events;
using Oculus.Interaction.Input;   // IHand, Hand, HandJointId, Handedness
using Lego.Study;

/// <summary>
/// Detects a deliberate two-hand FIST and uses it to ENTER "screenshot mode" on the
/// <see cref="MicrogestureCommandRouter"/>. The fist itself only flips the mode; once in
/// screenshot mode the router re-binds the microgestures (Thumb-Tap = verify, Swipe-Left =
/// exit). This is a hand POSE, not a microgesture — so it never collides with microgesture
/// locomotion.
///
/// HARDENED against accidental triggers while assembling Lego (a brick grip IS a four-finger
/// curl, so the raw fist misfires constantly). To fire, the gesture must clear ALL of these
/// (each independently toggleable / tunable in the Inspector):
///   1. THUMB curled too — a real fist tucks the thumb; a brick grip leaves it opposed/extended.
///   2. Each palm faces the HEADSET while clenched (palms toward the headset, then clench) —
///      assembly grips point palms down/inward at the build, never up at the face.
///   3. Both fists held STILL for <see cref="holdSeconds"/> — a grip is transient (clench, seat,
///      release); a command is sustained.
///   4. Detection is SUPPRESSED while a hand is moving fast or near the build
///      (<see cref="ArUco"/> board) — i.e. mid-manipulation. See <see cref="detectionEnabled"/>.
/// Plus the original sequence logic: clench LEFT then RIGHT within <see cref="sequenceWindowSeconds"/>;
/// BOTH hands must open again before it can re-fire.
///
/// A fist is read from the Meta Interaction-SDK <see cref="IHand"/> joints: a finger counts as
/// "curled" when its fingertip is nearly as close to the wrist as its own knuckle (wrist-relative,
/// independent of where the hand is held). Palm orientation + hand speed use WORLD-space joints.
///
/// Wiring: drop on any GameObject (hands + router auto-resolve). Assign <see cref="boardAnchor"/>
/// (the model/board root) to enable the proximity gate. Turn on <see cref="logFistState"/> to tune
/// the ratios / palm-dot on-device; flip <see cref="invertPalmNormal"/> if the palm gate reads backwards.
/// </summary>
public class TwoHandFistVerifier : MonoBehaviour
{
    public enum Order { EitherOrder = 0, LeftThenRight, RightThenLeft }

    [Header("Target")]
    [Tooltip("Router to flip into screenshot mode when the fist sequence fires. Auto-found if empty.")]
    [SerializeField] private MicrogestureCommandRouter modeRouter;
    [Tooltip("Also invoked when the fist sequence completes (optional extra hook — e.g. a sound).")]
    [SerializeField] private UnityEvent onTwoHandFist;

    [Header("Hands (auto-found by Handedness if empty)")]
    [SerializeField] private Hand leftHand;
    [SerializeField] private Hand rightHand;
    [Tooltip("Headset / center-eye transform, used for the palm-toward-HMD gate. Auto = Camera.main.")]
    [SerializeField] private Transform headTransform;

    [Header("Fist Detection")]
    [Tooltip("A finger is 'curled' when (fingertip→wrist) / (knuckle→wrist) is below this. " +
             "Lower = must curl tighter. ~1.20 suits a firm fist; raise if fists aren't detected.")]
    [SerializeField] private float curlRatio = 1.20f;
    [Tooltip("Curled fingers (of 4: index/middle/ring/pinky) needed to ENTER the fist state.")]
    [SerializeField, Range(1, 4)] private int fistEnterFingers = 4;
    [Tooltip("Fist RELEASES once curled fingers drop to this or below (hysteresis vs flicker).")]
    [SerializeField, Range(0, 3)] private int fistReleaseFingers = 3;
    [Tooltip("Ignore a hand unless its tracking is valid AND high-confidence.")]
    [SerializeField] private bool requireHighConfidence = true;

    [Header("Fist Detection — Thumb (rejects brick grips)")]
    [Tooltip("Require the THUMB to be curled/tucked too, turning an accepted 4-finger grip into a " +
             "true 5-finger fist. A brick grip leaves the thumb opposed/extended, so this rejects it.")]
    [SerializeField] private bool requireThumbCurled = true;
    [Tooltip("Thumb 'curled' threshold: (thumbTip→wrist)/(thumbKnuckle→wrist) below this. The thumb " +
             "is short/lateral, so it needs a looser ratio than the fingers. Tune with logFistState.")]
    [SerializeField] private float thumbCurlRatio = 1.5f;

    [Header("Palm Orientation (palms toward headset)")]
    [Tooltip("Require each palm to face the headset while clenched. Assembly grips never point the " +
             "palm up at the face, so this is the key intent filter.")]
    [SerializeField] private bool requirePalmTowardHmd = true;
    [Tooltip("Min dot(palmNormal, dirToHeadset) to count as 'facing the headset'. " +
             "1 = dead-on, 0 = 90°. ~0.3 ≈ within 72°. Lower = more lenient.")]
    [SerializeField, Range(-1f, 1f)] private float palmTowardHmdMinDot = 0.3f;
    [Tooltip("Flip if the palm gate reads backwards on-device (palm-away triggers instead of palm-toward). " +
             "The normal is derived geometrically per hand; this is the on-device escape hatch.")]
    [SerializeField] private bool invertPalmNormal = false;

    [Header("Sequence + Hold")]
    [Tooltip("Both fists must be sustained continuously for this long before firing (deliberate hold).")]
    [SerializeField] private float holdSeconds = 1.0f;
    [Tooltip("Max seconds between the first fist and the second to count as ONE sequence.")]
    [SerializeField] private float sequenceWindowSeconds = 1.2f;
    [Tooltip("Required clench order. LeftThenRight makes a simultaneous grip unable to fire.")]
    [SerializeField] private Order requireOrder = Order.LeftThenRight;
    [Tooltip("Minimum seconds between two accepted triggers.")]
    [SerializeField] private float cooldownSeconds = 3.0f;

    [Header("Context Gate (suppress during manipulation)")]
    [Tooltip("Master switch — uncheck to ignore the gesture entirely without unwiring anything.")]
    [SerializeField] private bool detectionEnabled = true;
    [Tooltip("Only listen while BOTH hands are nearly still (wrist speed below the limit). A hand " +
             "mid-manipulation is moving; a deliberate hold is not.")]
    [SerializeField] private bool requireStillHands = true;
    [Tooltip("Max wrist speed (m/s) a hand may move and still be 'still'. ~0.10 m/s.")]
    [SerializeField] private float maxHandSpeed = 0.10f;
    [Tooltip("Suppress detection while a hand is near the build (the model/board). Needs boardAnchor.")]
    [SerializeField] private bool useProximityGate = true;
    [Tooltip("The model/board root. While either hand is within boardNearRadius of this, detection is " +
             "off (hands are at the build). Leave empty to skip the proximity gate.")]
    [SerializeField] private Transform boardAnchor;
    [Tooltip("Radius (m) around boardAnchor that counts as 'at the build'.")]
    [SerializeField] private float boardNearRadius = 0.25f;

    [Header("Debug")]
    [SerializeField] private bool logTrigger = true;
    [Tooltip("Log per-hand fist/palm/speed state ~2×/sec — use to tune the ratios + palm-dot on-device.")]
    [SerializeField] private bool logFistState = false;

    private IHand _left, _right;
    private bool  _leftFist, _rightFist;
    private float _leftSince = -1f, _rightSince = -1f;   // unscaled time each fist began (-1 = open)
    private bool  _armed = true;                          // false after a fire until both hands open
    private float _lastFire = -999f;
    private float _nextStateLog = 0f;

    // World-space wrist kinematics for the stillness gate (updated every frame).
    private Vector3 _prevLeftPos, _prevRightPos;
    private float   _leftSpeed, _rightSpeed;
    private bool    _hasPrevLeft, _hasPrevRight;
    private bool    _palmGateWarned;

    void Start()
    {
        if (modeRouter == null)
            modeRouter = FindAnyObjectByType<MicrogestureCommandRouter>();
        if (modeRouter == null)
            Debug.LogWarning("[FistVerify] No MicrogestureCommandRouter found — the fist will only fire " +
                             "onTwoHandFist; nothing will switch into screenshot mode.");

        _left  = ResolveHand(leftHand,  Handedness.Left);
        _right = ResolveHand(rightHand, Handedness.Right);

        if (_left == null || _right == null)
            Debug.LogWarning($"[FistVerify] Hand(s) not resolved (left={_left != null}, right={_right != null}). " +
                             "Assign them, or ensure the rig has Interaction-SDK Hands with Handedness set.");

        if (headTransform == null && Camera.main != null)
            headTransform = Camera.main.transform;
        if (requirePalmTowardHmd && headTransform == null)
            Debug.LogWarning("[FistVerify] requirePalmTowardHmd is ON but no head transform / Camera.main found — " +
                             "the palm gate will pass-through (not block) until one is assigned.");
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
        float now = Time.unscaledTime;
        float dt  = Time.unscaledDeltaTime;

        // Track wrist speed every frame (continuous, independent of the gate) so the stillness
        // test has a valid delta the moment detection becomes eligible.
        UpdateSpeed(_left,  ref _prevLeftPos,  ref _leftSpeed,  ref _hasPrevLeft,  dt);
        UpdateSpeed(_right, ref _prevRightPos, ref _rightSpeed, ref _hasPrevRight, dt);

        // Context gate: master switch + suppress while moving fast or at the build. When blocked we
        // are NOT listening, so clear any in-progress fist so it can't accumulate a hold across the gate.
        if (!detectionEnabled || !ContextAllows())
        {
            ResetFistState();
            if (logFistState && now >= _nextStateLog)
            {
                _nextStateLog = now + 0.5f;
                Debug.Log($"[FistVerify] gated off (enabled={detectionEnabled}, " +
                          $"Lspeed={_leftSpeed:F2} Rspeed={_rightSpeed:F2} m/s)");
            }
            return;
        }

        int lc = CurledCount(_left);
        int rc = CurledCount(_right);
        bool lGate = ThumbOk(_left)  && PalmTowardHmd(_left,  GestureSign.Left);
        bool rGate = ThumbOk(_right) && PalmTowardHmd(_right, GestureSign.Right);
        _leftFist  = UpdateFist(_leftFist,  lc, lGate);
        _rightFist = UpdateFist(_rightFist, rc, rGate);

        _leftSince  = StampSince(_leftFist,  _leftSince,  now);
        _rightSince = StampSince(_rightFist, _rightSince, now);

        if (logFistState && now >= _nextStateLog)
        {
            _nextStateLog = now + 0.5f;
            Debug.Log($"[FistVerify] L curled={lc} thumb={ThumbOk(_left)} palm={PalmTowardHmd(_left, GestureSign.Left)} fist={_leftFist} | " +
                      $"R curled={rc} thumb={ThumbOk(_right)} palm={PalmTowardHmd(_right, GestureSign.Right)} fist={_rightFist} | armed={_armed}");
        }

        // Re-arm only once BOTH hands have opened.
        if (!_armed && !_leftFist && !_rightFist)
            _armed = true;

        if (!_armed) return;
        if (!_leftFist || !_rightFist) return;          // need both clenched
        if (now - _lastFire < cooldownSeconds) return;

        float gap = Mathf.Abs(_leftSince - _rightSince);
        if (gap > sequenceWindowSeconds) return;        // onsets too far apart — not one sequence

        bool leftFirst = _leftSince <= _rightSince;
        if (requireOrder == Order.LeftThenRight && !leftFirst) return;
        if (requireOrder == Order.RightThenLeft &&  leftFirst) return;

        // Deliberate HOLD: both fists must have been sustained continuously for holdSeconds,
        // measured from the LATER onset.
        float bothSince = Mathf.Max(_leftSince, _rightSince);
        if (now - bothSince < holdSeconds) return;

        Fire(now, leftFirst, gap);
    }

    void Fire(float now, bool leftFirst, float gap)
    {
        _armed = false;
        _lastFire = now;
        if (logTrigger)
        {
            string m = $"Two-hand fist → enter screenshot mode (order={(leftFirst ? "L→R" : "R→L")}, gap={gap:F2}s, hold≥{holdSeconds:F1}s)";
            Debug.Log($"[FistVerify] {m}");
            DebugLog.Log($"[Gesture] {m}");   // in-headset panel + PipelineLogs file
        }
        using (StudyInput.With(StudySource.Gesture))
        {
            StudyLog.Event("input/gesture", data: StudyLog.Kv("gesture", "two_hand_fist"));
            if (modeRouter != null) modeRouter.EnterScreenshotMode();
            onTwoHandFist?.Invoke();
        }
    }

    /// <summary>Clear in-progress fist state (used when the context gate blocks detection).</summary>
    void ResetFistState()
    {
        _leftFist = _rightFist = false;
        _leftSince = _rightSince = -1f;
    }

    // ─────────────────── Context gate ───────────────────

    enum GestureSign { Left, Right }

    /// <summary>True only when neither hand is moving fast and neither is at the build.</summary>
    bool ContextAllows()
    {
        if (requireStillHands)
        {
            if (_hasPrevLeft  && _leftSpeed  > maxHandSpeed) return false;
            if (_hasPrevRight && _rightSpeed > maxHandSpeed) return false;
        }
        if (useProximityGate && boardAnchor != null)
        {
            if (HandNearBoard(_left) || HandNearBoard(_right)) return false;
        }
        return true;
    }

    bool HandNearBoard(IHand hand)
    {
        if (hand == null || boardAnchor == null) return false;
        if (!hand.GetRootPose(out Pose root)) return false;
        return Vector3.Distance(root.position, boardAnchor.position) < boardNearRadius;
    }

    void UpdateSpeed(IHand hand, ref Vector3 prevPos, ref float speed, ref bool hasPrev, float dt)
    {
        if (hand == null || dt <= 0f) return;
        if (!hand.GetRootPose(out Pose root)) { hasPrev = false; speed = 0f; return; }
        Vector3 p = root.position;
        speed = hasPrev ? (p - prevPos).magnitude / dt : 0f;
        prevPos = p;
        hasPrev = true;
    }

    // ─────────────────── Fist math ───────────────────

    int CurledCount(IHand hand)
    {
        if (hand == null) return 0;
        if (requireHighConfidence && (!hand.IsTrackedDataValid || !hand.IsHighConfidence)) return 0;
        int n = 0;
        if (Curled(hand, HandJointId.HandIndex1,  HandJointId.HandIndexTip,  curlRatio)) n++;
        if (Curled(hand, HandJointId.HandMiddle1, HandJointId.HandMiddleTip, curlRatio)) n++;
        if (Curled(hand, HandJointId.HandRing1,   HandJointId.HandRingTip,   curlRatio)) n++;
        if (Curled(hand, HandJointId.HandPinky1,  HandJointId.HandPinkyTip,  curlRatio)) n++;
        return n;
    }

    /// <summary>Thumb curled/tucked test (its own looser ratio). True = gate passes.</summary>
    bool ThumbOk(IHand hand)
    {
        if (!requireThumbCurled) return true;
        if (hand == null) return false;
        return Curled(hand, HandJointId.HandThumb1, HandJointId.HandThumbTip, thumbCurlRatio);
    }

    bool Curled(IHand hand, HandJointId knuckle, HandJointId tip, float ratio)
    {
        if (!hand.GetJointPoseFromWrist(tip, out Pose tp)) return false;
        if (!hand.GetJointPoseFromWrist(knuckle, out Pose kp)) return false;
        float kn = kp.position.magnitude;
        if (kn < 1e-5f) return false;
        return (tp.position.magnitude / kn) < ratio;
    }

    /// <summary>
    /// World-space test: does this hand's palm face the headset? The palm normal is derived
    /// geometrically from wrist / index-knuckle / pinky-knuckle world positions (so it stays
    /// valid even in a clenched fist), with a per-hand sign flip so it points OUT of the palm
    /// for both hands. Passes through (true) when the gate is disabled or no head is available.
    /// </summary>
    bool PalmTowardHmd(IHand hand, GestureSign sign)
    {
        if (!requirePalmTowardHmd) return true;
        if (headTransform == null)
        {
            if (!_palmGateWarned)
            {
                _palmGateWarned = true;
                Debug.LogWarning("[FistVerify] palm-toward-HMD gate skipped — no head transform / Camera.main. " +
                                 "Assign headTransform to enable it.");
            }
            return true;   // can't evaluate without a head reference — don't hard-block
        }
        if (hand == null) return false;
        if (!hand.GetJointPose(HandJointId.HandWristRoot, out Pose wrist)) return false;
        if (!hand.GetJointPose(HandJointId.HandIndex1,    out Pose idx))   return false;
        if (!hand.GetJointPose(HandJointId.HandPinky1,    out Pose pky))   return false;

        Vector3 normal = Vector3.Cross(idx.position - wrist.position, pky.position - wrist.position);
        if (sign == GestureSign.Right) normal = -normal;   // make it point out of the palm for both hands
        if (invertPalmNormal) normal = -normal;
        if (normal.sqrMagnitude < 1e-8f) return false;

        Vector3 toHead = headTransform.position - wrist.position;
        if (toHead.sqrMagnitude < 1e-8f) return false;

        return Vector3.Dot(normal.normalized, toHead.normalized) >= palmTowardHmdMinDot;
    }

    /// <summary>Fist state with curl hysteresis; <paramref name="gate"/> (thumb + palm) is a hard
    /// per-frame condition — failing it drops the fist immediately so the hold restarts.</summary>
    bool UpdateFist(bool current, int curled, bool gate)
    {
        if (!gate) return false;                                      // thumb/palm gate failed → not a fist
        if (!current && curled >= fistEnterFingers)   return true;    // open → fist
        if ( current && curled <= fistReleaseFingers) return false;   // fist → open
        return current;                                               // hysteresis band: hold
    }

    static float StampSince(bool isFist, float since, float now)
        => isFist ? (since < 0f ? now : since) : -1f;

#if UNITY_EDITOR
    [ContextMenu("Test → Fire (enter screenshot mode, bypass detection)")]
    void TestFire() => Fire(Time.unscaledTime, true, 0f);
#endif
}
