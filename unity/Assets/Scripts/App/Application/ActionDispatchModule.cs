using System;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Core.Ports;
using Lego.Study;

namespace Lego.Application
{
    /// <summary>
    /// FEATURE 2: the only consumer of <see cref="IVlmGateway.AssemblyActionReceived"/>. Routes a parsed
    /// action to the right command/fact — pure routing, no view refs. Replaces the monolith's giant
    /// HandleAssemblyAction switch (the string parsing already happened in AssemblyActionParser).
    ///
    /// Mirrors the monolith exactly: 'check'/'next' → advance, placement-all-correct → advance AND emit a
    /// (empty) PlacementResult so the verify run is finalized, wrong_pieces → PlacementResult, 'current
    /// step'/unknown → repeat highlight.
    /// </summary>
    public sealed class ActionDispatchModule : IDisposable
    {
        readonly MessageBus _bus;
        readonly StepState _step;
        readonly IVlmGateway _vlm;
        readonly VerificationState _verify;

        public ActionDispatchModule(MessageBus bus, StepState step, IVlmGateway vlm, VerificationState verify)
        {
            _bus = bus; _step = step; _vlm = vlm; _verify = verify;
            _vlm.AssemblyActionReceived += OnAction;
        }

        void OnAction(ParsedAction a)
        {
            if (a == null) return;
            // Everything published here is SYSTEM-initiated (the VLM decided, not a user press) — the Auto tag
            // is what lets the study analysis separate auto-advances from participant navigation.
            using (StudyInput.With(StudySource.Auto))
            {
                switch (a.Type)
                {
                    case AssemblyActionType.Next:             _bus.Publish(new NextStepCommand());        break;
                    case AssemblyActionType.Prev:             _bus.Publish(new PrevStepCommand());        break;
                    case AssemblyActionType.ZoomIn:           _bus.Publish(new ZoomCommand(true));        break;
                    case AssemblyActionType.ZoomOut:          _bus.Publish(new ZoomCommand(false));       break;
                    case AssemblyActionType.RotateLeft:       _bus.Publish(new RotateCommand(true));      break;
                    case AssemblyActionType.RotateRight:      _bus.Publish(new RotateCommand(false));     break;
                    case AssemblyActionType.HighlightCurrent: _bus.Publish(new RepeatHighlightCommand()); break;
                    case AssemblyActionType.ToggleIds:        _bus.Publish(new ToggleBodyIdsCommand());   break;

                    // Chat answers (the 'chat' intent) are shown by ChatPanelView via the gateway's
                    // ChatCompleted event — there is no model-manipulation to do on the bus.
                    case AssemblyActionType.Chat:             break;

                    // need_photo: the user asked to verify but the server has no stored image. The feedback
                    // (shown in the chat panel) prompts a capture; the user then taps Check / says "check",
                    // which runs the real verify pipeline (captures + sets InFlight + animates the result).
                    case AssemblyActionType.NeedPhoto:        break;

                    // Placement replies are only acted on while a verify is genuinely in flight. A model switch
                    // sets the verify state to Idle, so a verify outstanding across the switch is dropped here
                    // (its wrong/correct coords were computed against the OLD model — reproducing them on the
                    // new model would move the wrong pieces, and an "all correct" would auto-advance the new model).
                    case AssemblyActionType.PlacementAllCorrect:
                        if (_verify == null || _verify.InFlight)
                        {
                            // StepIndex is TOP-LEVEL (matches coordinates.json / the reproduce enumeration).
                            _bus.Publish(new PlacementResult(Array.Empty<WrongPieceData>(), a.Feedback, _step.TopLevelIndex));
                            StudyLog.Event("sys/auto_advance", data: StudyLog.Kv("step", _step.TopLevelIndex));
                            _bus.Publish(new NextStepCommand());
                        }
                        break;

                    case AssemblyActionType.WrongPieces:
                        if (_verify == null || _verify.InFlight)
                            _bus.Publish(new PlacementResult(a.WrongPieces ?? Array.Empty<WrongPieceData>(), a.Feedback, _step.TopLevelIndex));
                        break;

                    case AssemblyActionType.None:
                    default:
                        break;
                }
            }

            // Finalize a verify that is STILL in flight after routing this reply. The placement replies above
            // already finalized it via PlacementResult → VerificationModule.OnResult (Status → Done); every
            // OTHER verify reply (need_photo / chat / none / highlight / nav) published nothing, so the verify
            // state — and any indicator watching VerifyStateChanged (the Check button, the voice HUD) — would
            // otherwise hang until a timeout. Publishing Idle here lets them all recover immediately.
            if (_verify != null && _verify.InFlight)
            {
                _verify.Status = VerifyStatus.Idle;
                _verify.StartRealtime = -1f;
                _bus.Publish(new VerifyStateChanged((int)VerifyStatus.Idle));
            }
        }

        public void Dispose() => _vlm.AssemblyActionReceived -= OnAction;
    }
}
