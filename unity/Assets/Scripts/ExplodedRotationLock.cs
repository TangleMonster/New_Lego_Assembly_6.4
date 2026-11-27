using System;
using UnityEngine;
using Oculus.Interaction;          // PointableElement (the model root's Grabbable)
using TryAR.MarkerTracking;        // ArUcoTrackingAppCoordinator (reset-mode swap)
using Lego.Composition;
using Lego.Core.Messaging;

/// <summary>
/// EXPLODED-VIEW manipulation lock: while exploded-view mode is armed (<see cref="ExplodedViewChanged"/>),
/// the model's POSITION and SCALE are frozen and only ROTATION manipulation is allowed. The user can still
/// grab the model (the ISDK GrabFreeTransformer keeps running) — this component simply re-writes the
/// grabbed root's world position + localScale every LateUpdate (after the transformer's Update), so a grab
/// visibly turns the model in place instead of dragging or two-hand-zooming it.
///
/// Three coordinated pieces:
///   1. External pose hold — <see cref="ArUcoTrackingAppCoordinator.SetExternalPoseHold"/> parks the
///      coordinator's write gate in Free for the whole mode: ArUco writes nothing (no per-frame fight
///      with the pin), an in-flight reset is completed instantly before the pose is captured (never a
///      mid-air snapshot), the lowest-plane pin is skipped (exploded pieces spreading below the marker
///      plane must not hoist the whole build), and RecenterToBoard is refused.
///   2. Reset-mode swap — the coordinator's default AutoResetOnRelease animates position, ROTATION and
///      scale back onto the board the moment a grab ends, which would undo the user's rotation. While the
///      lock is engaged the coordinator is switched to ManualReset, and the previous mode is restored on
///      exit — restoring AutoReset while the model sits free auto-triggers the animated recenter, so
///      leaving the mode also re-seats the board pose and rotation.
///   3. LateUpdate pin — position + localScale captured at engage are re-asserted every LateUpdate.
///      Rotation is deliberately left alone: a grab (whose GrabFreeTransformer runs in Update) visibly
///      only turns the model.
///
/// Zoom via the control panel targets the stepsRoot, not this root — ViewManipulationView suppresses it
/// while the mode is on. Zero CompositionRoot edits: self-resolves via CompositionRoot.Active like
/// GrabColliderFitter; drop on any persistent object (Tools/Lego/Setup Exploded View does it).
/// </summary>
public class ExplodedRotationLock : MonoBehaviour
{
    [Header("Targets (auto-resolved when left empty)")]
    [Tooltip("The grabbed/ArUco-posed model root. Empty → the PointableElement (Grabbable) ancestor of the " +
             "active model's steps-root, re-resolved every time the lock engages, so it tracks model switches.")]
    [SerializeField] private Transform modelRoot;
    [Tooltip("ArUco coordinator whose reset mode is swapped to ManualReset while locked. Auto-found if empty.")]
    [SerializeField] private ArUcoTrackingAppCoordinator arucoCoordinator;

    [Header("Debug")]
    [SerializeField] private bool logLock = true;

    IDisposable _stateSub;
    Transform _anchor;                 // resolved root being pinned (null = lock inert this engage)
    Vector3 _lockedPosition;
    Vector3 _lockedScale;
    bool _engaged;
    bool _hadPreviousResetMode;
    ArUcoTrackingAppCoordinator.ResetMode _previousResetMode;

    void Start()
    {
        if (arucoCoordinator == null)
            arucoCoordinator = FindAnyObjectByType<ArUcoTrackingAppCoordinator>(FindObjectsInactive.Include);
        EnsureSubscribed();
    }

    void OnDestroy()
    {
        if (_engaged) Release();   // never leave the coordinator stuck in ManualReset
        _stateSub?.Dispose();
        _stateSub = null;
    }

    void EnsureSubscribed()
    {
        if (_stateSub != null) return;
        _stateSub = CompositionRoot.Active?.Subscribe<ExplodedViewChanged>(e =>
        {
            if (e.ModeOn && !_engaged) Engage();
            else if (!e.ModeOn && _engaged) Release();
        });
    }

    void Engage()
    {
        // Order matters: the pose hold FIRST (it completes an in-flight reset instantly and stops all
        // coordinator writes), THEN capture — so the pin can never freeze a mid-reset/mid-tracking pose.
        if (arucoCoordinator != null)
        {
            arucoCoordinator.SetExternalPoseHold(true);
            _previousResetMode = arucoCoordinator.Mode;
            _hadPreviousResetMode = true;
            arucoCoordinator.SetResetMode(ArUcoTrackingAppCoordinator.ResetMode.ManualReset);
        }

        _anchor = ResolveModelRoot();
        if (_anchor == null)
        {
            if (logLock) Debug.LogWarning("[ExplodedLock] no grabbable model root found — position lock inert " +
                                          "(with the pose hold on, nothing writes the pose at all).");
        }
        else
        {
            _lockedPosition = _anchor.position;
            _lockedScale = _anchor.localScale;
        }

        _engaged = true;
        if (logLock) Debug.Log($"[ExplodedLock] engaged — position+scale pinned on " +
                               $"'{(_anchor != null ? _anchor.name : "<none>")}', rotation free");
    }

    void Release()
    {
        _engaged = false;
        _anchor = null;
        if (arucoCoordinator != null)
        {
            arucoCoordinator.SetExternalPoseHold(false);
            if (_hadPreviousResetMode)
            {
                // Restoring AutoResetOnRelease while the model sits free auto-runs the animated recenter,
                // so exiting the mode re-seats the board pose (and clears the user's rotation) by itself.
                arucoCoordinator.SetResetMode(_previousResetMode);
                _hadPreviousResetMode = false;
            }
        }
        if (logLock) Debug.Log("[ExplodedLock] released");
    }

    void LateUpdate()
    {
        EnsureSubscribed();
        if (!_engaged || _anchor == null) return;
        // Rotation is intentionally NOT written — a grab turns the model in place.
        _anchor.position = _lockedPosition;
        _anchor.localScale = _lockedScale;
    }

    /// <summary>The transform grabs move = the PointableElement (Grabbable) ancestor of the active model's
    /// steps-root — the same element the ArUco coordinator's write gate watches. Serialized override wins.</summary>
    Transform ResolveModelRoot()
    {
        if (modelRoot != null) return modelRoot;
        GameObject stepsRoot = CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepsRoot : null;
        if (stepsRoot == null) return null;
        PointableElement grabbable = stepsRoot.transform.GetComponentInParent<PointableElement>(true);
        return grabbable != null ? grabbable.transform : null;
    }
}
