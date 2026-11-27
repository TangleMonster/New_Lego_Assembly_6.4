using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lego.Core.Domain;
using Lego.Core.Ports;

namespace Lego.Infrastructure
{
    /// <summary>
    /// <see cref="IServerGateway"/> decorator that answers <see cref="GetInstructionsAsync"/> from an
    /// on-device baked store (Resources/Instructions/&lt;model&gt;.json via <see cref="LocalInstructionStore"/>)
    /// instead of a per-step HTTP round-trip, and delegates EVERYTHING else — step nav, coordinates,
    /// verify, model switch — to the wrapped HTTP gateway (those mutate server state and must stay remote).
    ///
    /// It tracks the active model so it can pick the right store: seeded with the default model's id at
    /// construction (the initial load does NOT announce the model via SetActiveModelAsync — the server
    /// already serves the default), then updated on every <see cref="SetActiveModelAsync"/>. If a model has
    /// no baked file (or it fails to parse) the store is null and this transparently falls back to the inner
    /// gateway's server fetch, so nothing regresses. The server keeps the same text for VLM prompts.
    /// </summary>
    public sealed class LocalFirstServerGateway : IServerGateway
    {
        readonly IServerGateway _inner;
        readonly Func<string, LocalInstructionStore> _load;
        readonly Dictionary<string, LocalInstructionStore> _cache = new Dictionary<string, LocalInstructionStore>();
        string _activeModelId;

        public LocalFirstServerGateway(IServerGateway inner, Func<string, LocalInstructionStore> loader,
                                       string initialModelId)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _load = loader ?? throw new ArgumentNullException(nameof(loader));
            _activeModelId = initialModelId;
        }

        // Cache per model id; a null value means "checked, no baked file" so we don't Resources.Load again.
        LocalInstructionStore ActiveStore()
        {
            if (string.IsNullOrEmpty(_activeModelId)) return null;
            if (!_cache.TryGetValue(_activeModelId, out var store))
            {
                store = _load(_activeModelId);
                _cache[_activeModelId] = store;
            }
            return store;
        }

        public Task<StepInstruction> GetInstructionsAsync(int step, string sub = null, CancellationToken ct = default)
        {
            var store = ActiveStore();
            if (store != null) return Task.FromResult(store.Resolve(step, sub));
            return _inner.GetInstructionsAsync(step, sub, ct);   // no baked file → server fetch
        }

        /// <summary>Point the on-device instruction mirror at <paramref name="modelId"/> IMMEDIATELY
        /// (synchronous; no server round-trip). Call this the moment a switch is INTENDED so the
        /// Step-Summary panel's next fetch reads the new model's text even before the server confirms —
        /// and even when the server is unreachable, which is the whole point of an offline mirror. The
        /// server switch (coordinates/RAG + step reset) still goes through <see cref="SetActiveModelAsync"/>.</summary>
        public void SetActiveModel(string modelId)
        {
            if (!string.IsNullOrEmpty(modelId)) _activeModelId = modelId;
        }

        public Task<bool> SetActiveModelAsync(string modelId, CancellationToken ct = default)
        {
            SetActiveModel(modelId);
            return _inner.SetActiveModelAsync(modelId, ct);
        }

        // ── pure delegation to the HTTP gateway ──
        public Task<int> GetCurrentStepAsync(CancellationToken ct = default) => _inner.GetCurrentStepAsync(ct);
        public Task IncrementStepAsync(CancellationToken ct = default) => _inner.IncrementStepAsync(ct);
        public Task DecrementStepAsync(CancellationToken ct = default) => _inner.DecrementStepAsync(ct);
        public Task SetPositionAsync(int topLevelStep, IReadOnlyList<int> subPath, CancellationToken ct = default)
            => _inner.SetPositionAsync(topLevelStep, subPath, ct);
        public Task StoreCoordinatesAsync(IReadOnlyList<StepCoordinates> steps, CancellationToken ct = default)
            => _inner.StoreCoordinatesAsync(steps, ct);
        public Task<VerifyResult> DebugVerifyPlacementAsync(int step, string image, CancellationToken ct = default)
            => _inner.DebugVerifyPlacementAsync(step, image, ct);
    }
}
