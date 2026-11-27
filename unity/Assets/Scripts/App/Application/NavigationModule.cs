using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Core.Ports;

namespace Lego.Application
{
    /// <summary>
    /// FEATURE 1: navigation. Subscribes Next/PrevStepCommand, mutates <see cref="StepState"/> (the only
    /// mutator), fire-and-forget syncs the server, and publishes <see cref="StepChanged"/> so the views
    /// react. On startup it reconciles to the server's step (ignored once the user has moved). A pure POCO.
    ///
    /// Advancing flag = "a fly-in should play": true on Next, false on Prev and on the initial sync —
    /// mirroring the monolith (GoToNext animates; GoToPrev and JumpToServerStep do not).
    ///
    /// Sub-step navigation: <see cref="StepState"/> walks the flattened SUB-STEP sequence, but the server only
    /// tracks top-level steps. We report the ABSOLUTE position (top-level step + within-submodel sub-path) on
    /// every move via <see cref="IServerGateway.SetPositionAsync"/>; the server's step number only changes at
    /// top-level boundaries (because <see cref="StepState.ServerStep"/> does), and it also records the sub-step.
    /// </summary>
    public sealed class NavigationModule : IDisposable
    {
        readonly MessageBus _bus;
        readonly StepState _step;
        // NOT readonly: a model switch re-points the module at the new model's structure via SetModel
        // (the module itself is built ONCE — never recreated — so its Next/Prev subscriptions never stack).
        AssemblyModel _model;
        readonly IServerGateway _server;
        readonly List<IDisposable> _subs = new List<IDisposable>();

        public NavigationModule(MessageBus bus, StepState step, AssemblyModel model, IServerGateway server)
        {
            _bus = bus; _step = step; _model = model; _server = server;
            _subs.Add(bus.Subscribe<NextStepCommand>(_ => Next()));
            _subs.Add(bus.Subscribe<PrevStepCommand>(_ => Prev()));
            _subs.Add(bus.Subscribe<JumpToServerStepCommand>(c => Jump(c.ServerStep)));
        }

        /// <summary>Re-point at a different model's structure on a switch. Re-point only — does NOT
        /// subscribe (the module is constructed once), so handlers never stack.</summary>
        public void SetModel(AssemblyModel model) => _model = model ?? throw new ArgumentNullException(nameof(model));

        public void Next()
        {
            if (!_step.TryNext(out _)) return;
            SyncPosition();
            PublishStepChanged(advancing: true);
        }

        public void Prev()
        {
            if (!_step.TryPrev(out _)) return;
            SyncPosition();
            PublishStepChanged(advancing: false);
        }

        /// <summary>Experimenter-driven jump (remote /monitor control, segment-start positioning). Unlike
        /// the startup reconcile this must work after the user has moved. No fly-in (advancing:false),
        /// same as Prev.</summary>
        public void Jump(int serverStep)
        {
            if (!_step.TryForceJumpToServerStep(serverStep)) return;
            SyncPosition();
            PublishStepChanged(advancing: false);
        }

        /// <summary>Report the absolute position to the server (top-level step + within-submodel sub-path).
        /// Fire-and-forget; absolute so out-of-order POSTs self-heal.</summary>
        void SyncPosition() => _ = _server.SetPositionAsync(_step.ServerStep, SubPath(_step.CurrentPosition));

        /// <summary>
        /// Publish the current state WITHOUT a server round-trip — used right after a model switch, where
        /// the step is already known (Reconfigure put us at index 0 and the server is told to reset to 1
        /// separately). Avoids the race where a stale GetCurrentStepAsync resolves after the switch and
        /// jumps the new model. isInitialSync ⇒ no fly-in / no highlight, matching the startup reconcile.
        /// </summary>
        public void RepublishInitial() =>
            PublishStepChanged(advancing: false, isInitialSync: true);

        /// <summary>Initial reconcile to the server's step. <see cref="StepState"/> ignores it once the
        /// user has navigated manually, so a late sync never yanks them back.</summary>
        public async Task SyncFromServerAsync()
        {
            int serverStep = await _server.GetCurrentStepAsync();
            if (serverStep >= 0) _step.TryJumpToServerStep(serverStep);
            // Always publish the initial state so every view initializes (step shown, counter set, ids
            // labelled) even when the server is unreachable. isInitialSync => no highlight.
            PublishStepChanged(advancing: false, isInitialSync: true);
        }

        void PublishStepChanged(bool advancing, bool isInitialSync = false)
        {
            int sub = _step.CurrentIndex;
            int top = _step.TopLevelIndex;
            IReadOnlyList<string> newNames = _model.NewPieceNamesAt(top);   // legacy panels want the whole step
            _bus.Publish(new StepChanged(sub, top, _step.ServerStep, _model.StepCount, _step.CurrentPosition,
                                         _step.AtTopLevelBoundary, _step.CurrentIsAttach, newNames, advancing,
                                         _step.CurrentNode, isInitialSync));
        }

        /// <summary>The within-submodel 1-based path (levels below the top-level) for the server's sub_step
        /// record. Empty on a flat step.</summary>
        static int[] SubPath(StepPosition pos)
        {
            int d = pos.Depth;
            if (d <= 1) return Array.Empty<int>();
            var arr = new int[d - 1];
            for (int i = 1; i < d; i++) arr[i - 1] = pos[i].Index + 1;   // 1-based, within-submodel
            return arr;
        }

        public void Dispose()
        {
            foreach (IDisposable s in _subs) s.Dispose();
            _subs.Clear();
        }
    }
}
