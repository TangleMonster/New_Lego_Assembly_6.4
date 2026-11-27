using System;
using System.Collections.Generic;
using Lego.Core.Messaging;
using Lego.Core.Ports;

namespace Lego.Application
{
    /// <summary>
    /// Coalesces the two VLM round-trips — placement VERIFY (the <see cref="VerifyStateChanged"/> fact) and
    /// free-text CHAT (the gateway's <c>ChatStarted</c>/<c>ChatCompleted</c> events) — into a single
    /// <see cref="AssistantBusyChanged"/> fact: true while ANY reply is being awaited, false once none is.
    ///
    /// One signal so consumers don't each wire both paths: the voice HUD shows its "thinking" model while busy,
    /// and the VoiceController pauses the always-on mic while the assistant thinks (resuming when it clears).
    /// Publishes only on a real transition, so subscribers get clean edges.
    /// </summary>
    public sealed class AssistantBusyModule : IDisposable
    {
        readonly MessageBus _bus;
        readonly IVlmGateway _vlm;
        readonly List<IDisposable> _subs = new List<IDisposable>();
        bool _verifyBusy;
        bool _chatBusy;
        bool _busy;

        public AssistantBusyModule(MessageBus bus, IVlmGateway vlm)
        {
            _bus = bus; _vlm = vlm;
            _subs.Add(bus.Subscribe<VerifyStateChanged>(OnVerify));
            if (_vlm != null)
            {
                _vlm.ChatStarted   += OnChatStarted;
                _vlm.ChatCompleted += OnChatCompleted;
            }
        }

        void OnVerify(VerifyStateChanged e)
        {
            bool busy = e.Status == (int)VerifyStatus.Capturing || e.Status == (int)VerifyStatus.AwaitingVlm;
            if (busy == _verifyBusy) return;
            _verifyBusy = busy;
            if (busy) SignalBusy(); else SignalMaybeIdle();
        }

        void OnChatStarted()           { if (_chatBusy) return;  _chatBusy = true;  SignalBusy(); }
        void OnChatCompleted(string _) { if (!_chatBusy) return; _chatBusy = false; SignalMaybeIdle(); }

        // A source (verify/chat) just STARTED: always (re)assert busy — even if a stale flag from a lost
        // terminating signal left us nominally "busy" — so a fresh command still gets a clean edge and its
        // consumers (thinking model, mic pause) re-arm.
        void SignalBusy()
        {
            _busy = true;
            _bus.Publish(new AssistantBusyChanged(true));
        }

        // A source just CLEARED: publish idle only once BOTH are clear (edge-guarded).
        void SignalMaybeIdle()
        {
            if (_verifyBusy || _chatBusy || !_busy) return;
            _busy = false;
            _bus.Publish(new AssistantBusyChanged(false));
        }

        public void Dispose()
        {
            foreach (IDisposable s in _subs) s.Dispose();
            _subs.Clear();
            if (_vlm != null)
            {
                _vlm.ChatStarted   -= OnChatStarted;
                _vlm.ChatCompleted -= OnChatCompleted;
            }
        }
    }
}
