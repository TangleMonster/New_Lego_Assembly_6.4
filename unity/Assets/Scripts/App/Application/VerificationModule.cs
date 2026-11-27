using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Core.Ports;

namespace Lego.Application
{
    /// <summary>
    /// FEATURE 8: orchestrates a placement-verification round-trip. Runs on <see cref="VerifyStoredFrameCommand"/>
    /// — published by <c>VerifyAimController</c> AFTER it has aimed + captured one fresh frame — so it verifies
    /// against that already-stored frame (SendVerify with capture:false) instead of grabbing a second one. It
    /// stamps the start time, opens a per-run log, and fires the VLM send (fire-and-forget). The reply re-enters
    /// the system as a <see cref="PlacementResult"/> fact (routed by ActionDispatchModule), which this module also
    /// listens for to finalize the run log + timing. Knows nothing about how pieces animate or how the frame was
    /// captured. Mirrors the monolith's VerifyPlacement + LogVerifyElapsed + the DebugLog.BeginRun/EndRun bracketing.
    /// </summary>
    public sealed class VerificationModule : IDisposable
    {
        readonly MessageBus _bus;
        readonly StepState _step;
        readonly IVlmGateway _vlm;
        readonly IServerGateway _server;
        readonly IRunLogger _log;
        readonly VerificationState _state;
        readonly List<IDisposable> _subs = new List<IDisposable>();

        // Watchdog for the LIVE verify (Verify → SendVerify capture:false). That send is fire-and-forget; its
        // reply re-enters via IVlmGateway.AssemblyActionReceived → ActionDispatchModule, which is the ONLY thing
        // that publishes the terminal Idle. If the round-trip fails SILENTLY — WS drop, server 500/unreachable,
        // an unparseable reply, or a missing LlmAgent — no reply ever arrives, so nothing resets the state: it
        // sits at AwaitingVlm forever, freezing the Check button AND blocking every future verify (VerifyAim
        // Controller gates re-entry on _verifyBusy, which never clears). This net force-recovers. Set longer than
        // the worst realistic verify latency (the VLM call can take 60s+) so a slow-but-valid verify is never cut
        // off; the aim/capture phase has its own bounded wait in VerifyAimController.
        const float VerifyWatchdogSeconds = 120f;
        int _verifyGen;    // bumped per Verify(); a pending watchdog no-ops once superseded by a newer verify
        bool _disposed;

        public VerificationModule(MessageBus bus, StepState step, IVlmGateway vlm, IServerGateway server,
                                  IRunLogger log, VerificationState state)
        {
            _bus = bus; _step = step; _vlm = vlm; _server = server; _log = log; _state = state;
            // VerifyStoredFrameCommand (NOT VerifyPlacementCommand): the aim controller owns the user's intent,
            // does the aim + fresh capture, then hands off here to run the check against the frame it just stored.
            _subs.Add(bus.Subscribe<VerifyStoredFrameCommand>(_ => Verify()));
            _subs.Add(bus.Subscribe<DebugVerifyFixedImageCommand>(c => _ = RunDebugVerifyAsync(c.Image)));
            _subs.Add(bus.Subscribe<PlacementResult>(OnResult));
            // Placement replies finalize the run log via OnResult. Every OTHER verify reply (need_photo / chat /
            // highlight / nav) publishes NO PlacementResult — ActionDispatchModule ends the round-trip by publishing
            // VerifyStateChanged(Idle) and nothing else — so OnResult never runs. Listen for Idle here to close a run
            // opened by Verify() but not yet ended, keeping the whole BeginRun/EndRun lifecycle inside this module.
            _subs.Add(bus.Subscribe<VerifyStateChanged>(OnVerifyState));
        }

        public void Verify()
        {
            _state.Status = VerifyStatus.AwaitingVlm;
            _state.StartRealtime = Time.realtimeSinceStartup;
            _bus.Publish(new VerifyStateChanged((int)_state.Status));

            _log.BeginRun($"verify_step{_step.ServerStep}");
            _log.Log($"Verify placement START — step={_step.ServerStep} subStep={_step.CurrentIndex} source={_vlm.Source}");

            // capture:false — VerifyAimController already captured + stored the frame; verify against it.
            _vlm.SendVerify("verify placement", _step.ServerStep, capture: false);

            // Arm the watchdog so a silently-failed round-trip can't leave us stuck at AwaitingVlm.
            _ = WatchdogAsync(++_verifyGen);
        }

        /// <summary>Safety net for a live verify whose VLM reply never arrives (see the field comment). After
        /// <see cref="VerifyWatchdogSeconds"/>, if THIS verify is still the current one AND still in flight, it
        /// force-resets to Idle so Check re-enables and future verifies unblock. A superseded verify (newer one
        /// started) or an already-finished one is a no-op. A reply that lands AFTER this fires is harmless —
        /// ActionDispatchModule drops it because the verify is no longer InFlight. Continuation runs on the main
        /// thread (Unity's SynchronizationContext), so the state/bus/log touches below are main-thread-safe.</summary>
        async Task WatchdogAsync(int gen)
        {
            await Task.Delay(TimeSpan.FromSeconds(VerifyWatchdogSeconds));
            if (_disposed || gen != _verifyGen || !_state.InFlight) return;
            _log.Log($"Verify placement TIMED OUT after {VerifyWatchdogSeconds:0}s — no VLM reply; resetting to Idle.");
            _log.EndRun("timeout");
            // State matches the published fact (the timeout itself is recorded in the log above). Idle, not
            // Failed, so nothing that might later read Status==Idle is tripped by a dangling Failed.
            _state.Status = VerifyStatus.Idle;
            _state.StartRealtime = -1f;
            _bus.Publish(new VerifyStateChanged((int)VerifyStatus.Idle));
        }

        /// <summary>DEBUG (editor): verify the current step against a FIXED server-side image (no headset
        /// capture) via the server's /debug/verify-placement, then publish the result like the live path.</summary>
        public async Task RunDebugVerifyAsync(string image)
        {
            // Supersede any pending live-verify watchdog so it can't fire mid-debug-verify (this path awaits the
            // HTTP call and recovers on its own, so it needs no watchdog of its own).
            _verifyGen++;
            _state.Status = VerifyStatus.AwaitingVlm;
            _state.StartRealtime = Time.realtimeSinceStartup;
            _log.BeginRun($"debug_verify_step{_step.ServerStep}");
            _log.Log($"Debug verify START — step={_step.ServerStep} " +
                     $"image='{(string.IsNullOrEmpty(image) ? "(server default)" : image)}'");

            VerifyResult result = await _server.DebugVerifyPlacementAsync(_step.ServerStep, image);
            if (result == null)
            {
                _log.Log("Debug verify FAILED");
                _log.EndRun("http error");
                _state.Status = VerifyStatus.Failed;
                _state.StartRealtime = -1f;
                _bus.Publish(new VerifyStateChanged((int)VerifyStatus.Idle));
                return;
            }

            _log.Log($"Debug verify conf={result.Confidence}");
            WrongPieceData[] wrong = result.WrongPieces ?? Array.Empty<WrongPieceData>();
            // StepIndex must be the TOP-LEVEL step (coordinates.json + reproduce enumerate per top-level step).
            _bus.Publish(new PlacementResult(wrong, result.Feedback, _step.TopLevelIndex));
        }

        void OnResult(PlacementResult r)
        {
            if (_state.StartRealtime >= 0f)
            {
                float elapsed = Time.realtimeSinceStartup - _state.StartRealtime;
                _log.Log($"Verify placement: total {elapsed:F1}s");
                _state.StartRealtime = -1f;
            }

            int n = r.WrongPieces?.Length ?? 0;
            _log.Log($"Placement RESULT — {(n == 0 ? "all correct" : n + " misplaced")}; feedback=\"{r.Feedback}\"");
            _log.EndRun(n == 0 ? "all correct → next" : $"{n} misplaced");

            _state.Status = VerifyStatus.Done;
            _bus.Publish(new VerifyStateChanged((int)VerifyStatus.Idle));
        }

        /// <summary>
        /// Finalize the run log on the same signal that ends every verify round-trip. A verify can terminate
        /// WITHOUT a <see cref="PlacementResult"/> (need_photo / chat / highlight / nav replies, or a model switch
        /// dropping an in-flight verify), in which case <see cref="OnResult"/> never fires and the run opened by
        /// <see cref="Verify"/> would stay open until the next BeginRun. Idle is only ever published at a terminal
        /// point, so any run still open here is genuinely finished. EndRun is idempotent — on the placement path
        /// OnResult already closed the run before publishing Idle, so this is a harmless no-op there.
        /// </summary>
        void OnVerifyState(VerifyStateChanged e)
        {
            if (e.Status == (int)VerifyStatus.Idle)
                _log.EndRun("ended (no placement result)");
        }

        public void Dispose()
        {
            _disposed = true;   // a pending watchdog must not publish onto a disposing bus
            foreach (IDisposable s in _subs) s.Dispose();
            _subs.Clear();
        }
    }
}
