using System;
using System.Collections;
using UnityEngine;
using Lego.Application;          // VerifyStatus
using Lego.Core.Messaging;       // MessageBus + the verify commands/facts

namespace Lego.Presentation
{
    /// <summary>
    /// The AIM step of the unified verify flow. It sits between the user's intent
    /// (<see cref="VerifyPlacementCommand"/>, published by the chat Verify button / voice "check" / gesture)
    /// and the actual VLM check (VerificationModule, which listens for <see cref="VerifyStoredFrameCommand"/>).
    ///
    /// FLOW on VerifyPlacementCommand:
    ///   1. Show the <see cref="ScreenshotViewfinder"/> so the wearer sees the exact metacam capture region and
    ///      can frame the build inside it, and publish <see cref="VerifyStateChanged"/>=Capturing (which drives
    ///      the "Thinking …" reply box + pauses the always-on mic via AssistantBusyModule).
    ///   2. Watch the head pose. Once it holds STILL (below the angular + linear thresholds) for
    ///      <see cref="settleSeconds"/> — or <see cref="maxAimSeconds"/> elapses as a safety net — capture ONE
    ///      fresh server metacam frame (with the crop preview, so the chat panel shows what the VLM will read).
    ///   3. On a successful capture publish <see cref="VerifyStoredFrameCommand"/> → VerificationModule verifies
    ///      against that stored frame WITHOUT capturing again. On failure, clear the state so the UI re-enables.
    ///
    /// WHY head-still auto-capture: it needs no button, gesture, or typing — the wearer just looks at the model
    /// and holds for a beat — and it captures a well-framed, motion-free frame, which is the single biggest lever
    /// on verify accuracy. If the head is already steady when verify is triggered, it fires after one settle.
    ///
    /// RE-ENTRANCY: a second verify is blocked while EITHER the aim coroutine is running (<c>_aim != null</c>) OR
    /// a verify round-trip is awaiting the VLM (<c>_verifyBusy</c>, tracked off the bus). Gating on the live
    /// coroutine — not a flag the bus can clear — is what stops an UNRELATED <see cref="VerifyStateChanged"/>=Idle
    /// (a model switch publishes one) from opening the gate mid-aim. The coroutine is wrapped in try/finally so
    /// the in-flight state is ALWAYS released (exception, interruption, or normal exit), never left stuck.
    ///
    /// Runtime-added by <see cref="Lego.Composition.CompositionRoot"/> (like TriggerSoundView / StudyLoggerView),
    /// so it needs no scene wiring — it finds the ScreenshotCapture + viewfinder itself and rides the bus.
    /// </summary>
    public sealed class VerifyAimController : MonoBehaviour
    {
        [Header("Head-still auto-capture tuning")]
        [Tooltip("How long (s) the head must hold still — below the thresholds below — before the frame is captured.")]
        public float settleSeconds = 1.0f;
        [Tooltip("Safety net: if the head never settles within this many seconds, capture anyway so verify still runs.")]
        public float maxAimSeconds = 5.0f;
        [Tooltip("Head is 'still' when its rotational speed is at or below this (degrees/second).")]
        public float angularStillDegPerSec = 5.0f;
        [Tooltip("Head is 'still' when its positional speed is at or below this (metres/second).")]
        public float linearStillMetersPerSec = 0.03f;
        [Tooltip("Give up waiting for the (slow, adb-backed) capture after this many seconds.")]
        public float captureTimeoutSeconds = 35f;

        MessageBus _bus;
        ScreenshotCapture _shot;
        IDisposable _cmdSub;
        IDisposable _stateSub;
        IDisposable _busySub;
        IDisposable _stepSub;
        Coroutine _aim;
        bool _verifyBusy;    // mirrors the bus: true while a verify is Capturing/AwaitingVlm (used to gate re-entry)
        bool _torn;          // set in OnDestroy so the coroutine's finally never publishes onto a tearing-down bus
        // True while there is an UNCONSUMED capture stored server-side — set when any /capture-screenshot succeeds
        // (grip trigger, screenshot-mode SwipeForward, chat button, or our own aim capture), cleared when a VLM
        // round-trip finishes (the server drops last_image_bytes after every call_vlm). Lets verify reuse a
        // manually-captured frame instead of re-aiming + grabbing a new one.
        bool _hasFreshFrame;

        /// <summary>Wire to the running bus. Called once by CompositionRoot.</summary>
        public void Init(MessageBus bus)
        {
            if (_bus != null) return;   // Subscribe is not idempotent — Init runs exactly once
            _bus = bus;
            if (_bus == null) return;
            _shot = FindAnyObjectByType<ScreenshotCapture>();

            _cmdSub = _bus.Subscribe<VerifyPlacementCommand>(_ => BeginAim());
            // Track (don't gate on) the verify lifecycle: true while Capturing/AwaitingVlm, false on Idle. Note this
            // ALONE can't be trusted to open the gate — an unrelated Idle (model switch) would clear it mid-aim — so
            // BeginAim also checks the live coroutine (_aim). Together they block re-entry for the WHOLE round-trip.
            _stateSub = _bus.Subscribe<VerifyStateChanged>(e =>
                _verifyBusy = e.Status == (int)VerifyStatus.Capturing || e.Status == (int)VerifyStatus.AwaitingVlm);

            // A metacam frame was captured + stored server-side → an unconsumed frame now exists.
            DebugLog.Screenshot += OnCaptured;
            // Any VLM round-trip finishing (verify OR chat OR voice) means the server consumed last_image_bytes →
            // the stored frame is gone, so the next verify must capture again. Clear on the trailing (idle) edge.
            _busySub = _bus.Subscribe<AssistantBusyChanged>(e => { if (!e.Busy) _hasFreshFrame = false; });
            // Navigating steps makes a held capture stale (it shows a different step's build) — drop it so the
            // next verify aims + captures the CURRENT step rather than checking an old frame against new coords.
            _stepSub = _bus.Subscribe<StepChanged>(_ => _hasFreshFrame = false);
        }

        void OnCaptured(Texture2D _) => _hasFreshFrame = true;

        void BeginAim()
        {
            if (_bus == null) return;
            // Block a second verify while we're still aiming/capturing (_aim != null) OR while VerificationModule is
            // awaiting the VLM (_verifyBusy). Gating on _aim — a flag the bus can't reach — is what stops an
            // UNRELATED VerifyStateChanged(Idle) (e.g. a model switch) from opening the gate mid-aim.
            if (_aim != null || _verifyBusy) return;

            // Already have an UNCONSUMED capture (grip trigger / screenshot-mode capture)? Verify THAT frame —
            // skip the head-still aim + re-capture entirely. This is the fix for "I already took the shot, don't
            // grab a new one": once a manual capture has landed, verify checks it directly. VerificationModule
            // moves the state to AwaitingVlm; the reply returns it to Idle (which also re-clears _hasFreshFrame).
            if (_hasFreshFrame)
            {
                _hasFreshFrame = false;
                DebugLog.Log("Verify: using the already-captured frame (no re-aim)");
                _bus.Publish(new VerifyStoredFrameCommand());
                return;
            }

            // No frame yet → aim. Assert Capturing SYNCHRONOUSLY (bus dispatch is synchronous) so the chat
            // "Thinking …" appears, the Verify button disables, and the mic pauses the instant the user triggers —
            // and _verifyBusy flips true — before the aim coroutine even yields. VerificationModule later moves it
            // to AwaitingVlm; the reply (or a capture failure below) moves it back to Idle.
            _bus.Publish(new VerifyStateChanged((int)VerifyStatus.Capturing));
            _aim = StartCoroutine(AimThenCapture());
        }

        IEnumerator AimThenCapture()
        {
            bool handedOff = false;

            // Show the aiming frame so the wearer can position the build inside the capture region. Restore the
            // viewfinder's previous visibility afterwards so a user who keeps it on isn't switched off (and one who
            // keeps it off only sees it during the aim). ResolveViewfinder may be null (no viewfinder in scene).
            ScreenshotViewfinder vf = ScreenshotViewfinder.Resolve();
            bool vfWasVisible = vf != null && vf.visible;
            if (vf != null) vf.Show();

            // try/finally (no catch — legal around `yield` in a C# iterator): the finally runs on EVERY exit path —
            // normal completion, a capture failure, an exception mid-coroutine, or StopCoroutine during teardown — so
            // the in-flight state is ALWAYS released. Without it an exception would leave _aim non-null forever and
            // block all future verifies.
            try
            {
                Transform head = Camera.main != null ? Camera.main.transform : null;

                // ── Settle loop: wait for the head to hold still (or time out) ──
                float still = 0f, elapsed = 0f;
                Quaternion prevRot = head != null ? head.rotation : Quaternion.identity;
                Vector3 prevPos = head != null ? head.position : Vector3.zero;

                while (true)
                {
                    yield return null;
                    float dt = Time.unscaledDeltaTime;
                    if (dt <= 0f) continue;
                    elapsed += dt;

                    if (head != null)
                    {
                        float angSpeed = Quaternion.Angle(prevRot, head.rotation) / dt;   // deg/s
                        float linSpeed = (head.position - prevPos).magnitude / dt;        // m/s
                        prevRot = head.rotation;
                        prevPos = head.position;
                        bool stillNow = angSpeed <= angularStillDegPerSec && linSpeed <= linearStillMetersPerSec;
                        still = stillNow ? still + dt : 0f;
                    }
                    else
                    {
                        still += dt;   // no head transform (editor headless) — just wait out the settle window
                    }

                    if (still >= settleSeconds) { DebugLog.Log($"Verify aim: head still {still:0.0}s → capture"); break; }
                    if (elapsed >= maxAimSeconds) { DebugLog.Log($"Verify aim: {elapsed:0.0}s elapsed, no settle → capture anyway"); break; }
                }

                // ── Capture ONE fresh frame (fetchCrop:true → the chat preview shows exactly what the VLM will read) ──
                if (_shot == null) _shot = FindAnyObjectByType<ScreenshotCapture>();
                if (_shot == null)
                {
                    DebugLog.Log("Verify aim: no ScreenshotCapture in scene — cannot capture, aborting verify");
                }
                else
                {
                    bool done = false, ok = false;
                    _shot.Capture(success => { ok = success; done = true; }, true);

                    // Bounded wait: if the capture callback never fires (server unreachable, component destroyed
                    // mid-capture), we fall through after captureTimeoutSeconds instead of hanging forever.
                    float wait = 0f;
                    while (!done && wait < captureTimeoutSeconds) { wait += Time.unscaledDeltaTime; yield return null; }

                    if (ok)
                    {
                        // Frame is stored server-side (the slot the VLM reads) → run the check against it.
                        // VerificationModule takes ownership of the state from here (Capturing → AwaitingVlm → Idle),
                        // so DON'T reset the state in the finally — handedOff records that hand-off happened.
                        handedOff = true;
                        _bus.Publish(new VerifyStoredFrameCommand());
                    }
                    else
                    {
                        DebugLog.Log("Verify aim: capture failed / timed out — not verifying");
                    }
                }
            }
            finally
            {
                if (vf != null) vf.SetVisible(vfWasVisible);   // restore prior visibility (Unity null-check skips destroyed)
                _aim = null;
                // Release the in-flight state on ANY exit that did NOT hand off (failure, exception, interruption)
                // so the UI re-enables and the next verify can run. On a successful hand-off VerificationModule
                // publishes Idle itself once the VLM replies — publishing here too would clear "busy" prematurely.
                // Skip during teardown (_torn) so we never publish onto a disposing bus.
                if (!handedOff && !_torn && _bus != null)
                    _bus.Publish(new VerifyStateChanged((int)VerifyStatus.Idle));
            }
        }

        void OnDestroy()
        {
            // Stop the aim coroutine BEFORE unsubscribing so a mid-flight capture-wait can't fire a bus publish
            // after teardown. _torn makes the coroutine's finally skip its own publish; StopCoroutine runs that
            // finally (restoring the viewfinder + clearing _aim) synchronously here.
            _torn = true;
            if (_aim != null) StopCoroutine(_aim);
            _aim = null;
            DebugLog.Screenshot -= OnCaptured;
            _cmdSub?.Dispose();   _cmdSub = null;
            _stateSub?.Dispose(); _stateSub = null;
            _busySub?.Dispose();  _busySub = null;
            _stepSub?.Dispose();  _stepSub = null;
        }
    }
}
