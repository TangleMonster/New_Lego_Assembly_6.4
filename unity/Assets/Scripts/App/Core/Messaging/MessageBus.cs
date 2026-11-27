using System;
using System.Collections.Generic;

namespace Lego.Core.Messaging
{
    /// <summary>
    /// Central synchronous, typed publish/subscribe mediator — the ONLY way modules and views talk.
    /// Every input source (control panel, AI/VLM, voice, gesture, debug) publishes the same Command
    /// type, so a "next" from a button and a "next" from the VLM can never diverge.
    ///
    /// Single-threaded by contract: infrastructure marshals async/WebSocket replies onto the main
    /// thread before publishing. Re-entrancy tolerant — a handler may (un)subscribe during dispatch
    /// because each Publish iterates a snapshot of the current subscriber list. Exception-isolated:
    /// a throwing handler is logged and skipped, never blocking delivery to later subscribers.
    /// </summary>
    public sealed class MessageBus
    {
        readonly Dictionary<Type, List<Delegate>> _subs = new Dictionary<Type, List<Delegate>>();

        /// <summary>Raised at the top of every <see cref="Publish{T}"/> with (message type, boxed message),
        /// BEFORE dispatch — a dependency-free tap for cross-cutting observers (e.g. study logging). Fires
        /// even when the type has no subscribers; an observer exception is logged and never blocks dispatch.</summary>
        public event Action<Type, object> Published;

        /// <summary>Subscribe to messages of type <typeparamref name="T"/>. Dispose to unsubscribe.</summary>
        public IDisposable Subscribe<T>(Action<T> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            Type t = typeof(T);
            if (!_subs.TryGetValue(t, out List<Delegate> list))
            {
                list = new List<Delegate>();
                _subs[t] = list;
            }
            list.Add(handler);
            return new Subscription(list, handler);
        }

        /// <summary>Publish a message to every current subscriber of type <typeparamref name="T"/>.</summary>
        public void Publish<T>(in T msg)
        {
            Action<Type, object> hook = Published;
            if (hook != null)
            {
                // Isolated like the handlers below: an observer must never break message delivery.
                try { hook(typeof(T), msg); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }

            if (!_subs.TryGetValue(typeof(T), out List<Delegate> list) || list.Count == 0) return;

            // Snapshot so handlers can (un)subscribe mid-dispatch without invalidating the iteration.
            Delegate[] snapshot = list.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                // Isolate each handler: dispatch order = subscription order, so an uncaught throw
                // in one subscriber would silently starve every later one (and, via a nested
                // Publish, abort the outer dispatch too). Log it and keep delivering.
                try { ((Action<T>)snapshot[i]).Invoke(msg); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }

        sealed class Subscription : IDisposable
        {
            List<Delegate> _list;
            Delegate _handler;

            public Subscription(List<Delegate> list, Delegate handler)
            {
                _list = list;
                _handler = handler;
            }

            public void Dispose()
            {
                if (_handler == null) return;
                _list.Remove(_handler);
                _list = null;
                _handler = null;
            }
        }
    }
}
