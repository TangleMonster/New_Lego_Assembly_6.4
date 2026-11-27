using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lego.Core.Domain;

namespace Lego.Core.Ports
{
    /// <summary>
    /// Port for the FastAPI step + coordinate backend. Request/response HTTP is naturally async, so this
    /// stays Task-based. Hides UnityWebRequest and JSON DTOs entirely; swap the server or a test mock by
    /// writing one adapter and changing one line in the composition root.
    /// </summary>
    public interface IServerGateway
    {
        Task<int> GetCurrentStepAsync(CancellationToken ct = default);
        Task IncrementStepAsync(CancellationToken ct = default);
        Task DecrementStepAsync(CancellationToken ct = default);

        /// <summary>Report the client's ABSOLUTE position: the TOP-LEVEL step (1-based) plus the
        /// within-submodel sub-step path (1-based per nesting level; empty on a flat step). The server records
        /// both; its <c>current_step</c> only changes when <paramref name="topLevelStep"/> does. Absolute (not
        /// a delta), so out-of-order POSTs from rapid navigation self-heal.</summary>
        Task SetPositionAsync(int topLevelStep, IReadOnlyList<int> subPath, CancellationToken ct = default);
        Task StoreCoordinatesAsync(IReadOnlyList<StepCoordinates> steps, CancellationToken ct = default);
        Task<VerifyResult> DebugVerifyPlacementAsync(int step, string image, CancellationToken ct = default);

        /// <summary>Fetch the active model's per-step instruction text + structured parts (GET
        /// /instructions/{step}) for the Step-Summary panel. Returns null on transport failure; the result's
        /// <see cref="StepInstruction.Ok"/> is false when the step simply has no authored instructions.
        /// <paramref name="sub"/> is the current sub-step's scene node (StepChanged.SubNode); when non-empty the
        /// server returns just that sub-step's text (?sub=&lt;node&gt;), falling back to the merged step otherwise.</summary>
        Task<StepInstruction> GetInstructionsAsync(int step, string sub = null, CancellationToken ct = default);

        /// <summary>Tell the server which LEGO model is active so it serves that model's coordinates +
        /// instruction collection (and resets its step to 1). Returns true if the server confirmed the
        /// switch; false on failure/offline so the caller can surface that verify will use stale data.</summary>
        Task<bool> SetActiveModelAsync(string modelId, CancellationToken ct = default);
    }

    /// <summary>
    /// Port for the slow (60s+) Vision-Language backend. The backend is PUSH/event-driven (a WebSocket reply
    /// fires the provider's action event; chat text streams through the agent's events), so this is
    /// event-based, NOT Task-returning: callers fire-and-forget a send and react to the events / facts.
    /// Replaceable to swap the VLM vendor without touching any feature.
    /// </summary>
    public interface IVlmGateway
    {
        /// <summary>Which image a verification is checked against (Camera vs server metacam screenshot).</summary>
        CaptureSource Source { get; set; }

        /// <summary>Text-only chat — no client frame, so the VLM reads the server-side metacam image.
        /// Carries the client-owned step. Streams via <see cref="ChatDelta"/>, finishes via <see cref="ChatCompleted"/>.</summary>
        void SendChat(string prompt, int clientStep);

        /// <summary>Placement verification — captures per <see cref="Source"/> and sends. The reply arrives
        /// asynchronously via <see cref="AssemblyActionReceived"/> (it re-enters the system as a fact).</summary>
        void SendVerify(string prompt, int clientStep);

        /// <summary>As <see cref="SendVerify(string,int)"/>, but when <paramref name="capture"/> is false the
        /// gateway does NOT grab a fresh frame — it verifies against the image already stored server-side (e.g.
        /// the frame the aim/capture step just POSTed via /capture-screenshot). The unified verify flow captures
        /// ONCE up-front (with a crop preview) then runs the check against that exact frame, so it passes false.</summary>
        void SendVerify(string prompt, int clientStep, bool capture);

        /// <summary>Raised the moment a chat request is dispatched (before the reply streams), so a coordinator
        /// can mark the assistant "busy/thinking". Paired with <see cref="ChatCompleted"/>.</summary>
        event Action ChatStarted;

        event Action<string> ChatDelta;
        event Action<string> ChatCompleted;

        /// <summary>Raised when the backend pushes a parsed assembly action (mapped to the domain type;
        /// fires on the Unity main thread because the provider's WS await chain runs under Unity's sync context).</summary>
        event Action<ParsedAction> AssemblyActionReceived;
    }

    /// <summary>
    /// Port for per-run verification round-trip logging (wraps the existing static DebugLog). Injected so the
    /// in-app DebugMonitor can subscribe and tests can use a no-op.
    /// </summary>
    public interface IRunLogger
    {
        void BeginRun(string label);
        void Log(string line);
        void EmitRequest(string text);
        void EmitResponse(string text);
        void EndRun(string summary);
    }
}
