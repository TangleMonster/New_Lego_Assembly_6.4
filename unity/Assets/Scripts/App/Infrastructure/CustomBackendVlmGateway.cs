using System;
using UnityEngine;
using Meta.XR.BuildingBlocks.AIBlocks;
using Lego.Core.Domain;
using Lego.Core.Ports;

namespace Lego.Infrastructure
{
    /// <summary>
    /// <see cref="IVlmGateway"/> adapter wrapping the Meta <c>LlmAgent</c> + <c>CustomBackendProvider</c>
    /// WebSocket pipeline + the <c>ImageUploader</c> capture/send path. The single place the backend message
    /// schema is translated: it maps the provider's <c>AssemblyAction</c>/<c>WrongPiece</c> DTOs into the
    /// domain types and re-raises them as a typed <see cref="ParsedAction"/>.
    ///
    /// A MonoBehaviour because it holds scene references to the Meta agent + the uploader and rides their
    /// UnityEvent lifecycle. Sends are fire-and-forget; the VLM reply re-enters the system as an event.
    /// </summary>
    public sealed class CustomBackendVlmGateway : MonoBehaviour, IVlmGateway
    {
        [Tooltip("Meta AI agent that sends prompts/frames to the VLM and streams the reply.")]
        [SerializeField] private LlmAgent llmAgent;

        [Tooltip("Owns 'what leaves the headset' — captures (camera/screenshot) and sends for the verify path.")]
        [SerializeField] private ImageUploader imageUploader;

        public event Action ChatStarted;
        public event Action<string> ChatDelta;
        public event Action<string> ChatCompleted;
        public event Action<ParsedAction> AssemblyActionReceived;

        // True while the outstanding request is a CHAT (not a verify). Both funnel through the SAME LlmAgent, so
        // its onResponseReceived fires for verify replies too; without this a verify's reply would spuriously
        // raise ChatCompleted and clear a chat's "busy" state. Set by SendChat, cleared by SendVerify.
        bool _chatOutstanding;

        /// <summary>Maps the verification source onto the uploader's capture source.</summary>
        public CaptureSource Source
        {
            get => imageUploader != null && imageUploader.Source == ImageUploader.CaptureSource.Screenshot
                   ? CaptureSource.ServerScreenshot
                   : CaptureSource.Camera;
            set { if (imageUploader != null)
                      imageUploader.Source = value == CaptureSource.ServerScreenshot
                          ? ImageUploader.CaptureSource.Screenshot
                          : ImageUploader.CaptureSource.Camera; }
        }

        void OnEnable()
        {
            CustomBackendProvider.OnAssemblyAction += OnProviderAction;
            if (llmAgent != null)
            {
                llmAgent.onStreamingDelta.AddListener(OnStreamingDelta);
                llmAgent.onResponseReceived.AddListener(OnResponseReceived);
            }
        }

        void OnDisable()
        {
            CustomBackendProvider.OnAssemblyAction -= OnProviderAction;
            if (llmAgent != null)
            {
                llmAgent.onStreamingDelta.RemoveListener(OnStreamingDelta);
                llmAgent.onResponseReceived.RemoveListener(OnResponseReceived);
            }
        }

        public void SendChat(string prompt, int clientStep)
        {
            CustomBackendProvider.ClientStep = clientStep;
            if (llmAgent == null) { Debug.LogWarning("[VlmGateway] No LlmAgent assigned — cannot chat."); return; }
            _chatOutstanding = true;   // the next onResponseReceived is THIS chat's reply
            ChatStarted?.Invoke();     // mark "thinking" now that a request is actually going out
            // 2-arg null overload: do NOT auto-capture a passthrough frame; the VLM reads the server-side image.
            _ = llmAgent.SendPromptAsync(prompt, (Texture2D)null);
        }

        public void SendVerify(string prompt, int clientStep) => SendVerify(prompt, clientStep, capture: true);

        public void SendVerify(string prompt, int clientStep, bool capture)
        {
            CustomBackendProvider.ClientStep = clientStep;
            _chatOutstanding = false;   // a verify's reply must NOT be mistaken for a chat completion
            // Explicit verify — tell the server to skip intent classification (this IS a verify), so the
            // placement check never pays the classifier round-trip. One-shot; cleared on the next WS send.
            CustomBackendProvider.PendingIntent = "verify";

            // capture:false — the caller (the aim controller) already POSTed a fresh /capture-screenshot, so the
            // frame the VLM must read is the one the server already holds. Skip the ImageUploader capture (which
            // would fire a SECOND, redundant metacam round-trip) and send with no client frame so the server
            // reads the stored screenshot. UseServerScreenshot points the provider at that stored frame.
            if (!capture)
            {
                CustomBackendProvider.UseServerScreenshot = true;
                if (llmAgent != null) _ = llmAgent.SendPromptAsync(prompt, (Texture2D)null);
                else Debug.LogWarning("[VlmGateway] No LlmAgent assigned — cannot verify stored frame.");
                return;
            }

            if (imageUploader != null)
                imageUploader.Submit(prompt);                              // capture (screenshot/camera) + send
            else if (llmAgent != null)
                _ = llmAgent.SendPromptAsync(prompt, (Texture2D)null);      // fallback: verify vs server image
            else
                Debug.LogWarning("[VlmGateway] No ImageUploader/LlmAgent assigned — cannot verify.");
        }

        void OnStreamingDelta(string text) => ChatDelta?.Invoke(text);

        void OnResponseReceived(string text)
        {
            // Only a CHAT reply completes a chat. A verify reply also lands here (shared LlmAgent) but must not
            // fire ChatCompleted — it re-enters via AssemblyActionReceived instead.
            if (!_chatOutstanding) return;
            _chatOutstanding = false;
            ChatCompleted?.Invoke(text);
        }

        void OnProviderAction(CustomBackendProvider.AssemblyAction a)
        {
            if (a == null) return;
            var msg = new BackendMessageContent
            {
                MessageType   = a.message_type,
                IsComplete    = a.is_complete,
                Step          = a.step,
                Feedback      = a.feedback,
                WrongPieces   = MapWrong(a.wrong_pieces),
                MissingPieces = a.missing_pieces,
                Confidence    = a.confidence
            };
            AssemblyActionReceived?.Invoke(AssemblyActionParser.Parse(msg));
        }

        static WrongPieceData[] MapWrong(CustomBackendProvider.WrongPiece[] src)
        {
            if (src == null) return null;
            var result = new WrongPieceData[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var w = src[i];
                bool valid = w != null && w.correct_coord != null && w.wrong_coord != null
                             && w.correct_coord.Length >= 3 && w.wrong_coord.Length >= 3;
                result[i] = new WrongPieceData
                {
                    PieceId = w?.piece_id ?? -1,
                    PieceName = w?.piece_name,
                    CorrectCoord = valid ? new Vector3(w.correct_coord[0], w.correct_coord[1], w.correct_coord[2]) : Vector3.zero,
                    WrongCoord   = valid ? new Vector3(w.wrong_coord[0],   w.wrong_coord[1],   w.wrong_coord[2])   : Vector3.zero,
                    RotationErrorDeg = w?.rotation_error_deg ?? 0,
                    HasValidCoords = valid
                };
            }
            return result;
        }
    }
}
