/*
 * CustomBackendProvider.cs
 *
 * Meta AI Building Block Provider — connects to a custom LAN backend server.
 *
 * Setup:
 *   1. In Unity: Assets -> Create -> Meta -> AI -> Provider Assets -> Local -> CustomBackend Provider
 *   2. Assign a ServerConfig asset and fill in ModelName / ProviderName in the Inspector
 *   3. Drag the created asset onto the LlmAgent's Provider field in the scene
 *
 * Backend requirements (all endpoints already exist):
 *   - POST  /upload-image   multipart/form-data
 *   - PUT   /model/         {"name": ..., "provider": ...}
 *   - WS    /ws/{clientId}  JSON send/receive — see BackendMessage / BackendMessageContent
 *
 * Data flow:
 *   Quest3 Passthrough -> LlmAgent.SendPromptAsync()
 *     -> CustomBackendProvider.ChatAsync()
 *       -> (1) [optional] PUT /model/        sync active model
 *         -> (2) [optional] POST /upload-image  upload captured frame
 *           -> (3) WebSocket /ws              send text, await AI reply
 *             -> ChatResponse -> LlmAgent -> TextToSpeechAgent
 */

using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Meta.XR.BuildingBlocks.AIBlocks
{
    [CreateAssetMenu(menuName = "Meta/AI/Provider Assets/Local/CustomBackend Provider")]
    public sealed class CustomBackendProvider : AIProviderBase, IChatTask
    {
        // ─────────────────────── Inspector Fields ───────────────────────

        [Header("Server")]
        [Tooltip("Shared server address. Create via Assets -> Create -> Lego -> Server Config.")]
        public ServerConfig serverConfig;

        [Header("Model")]
        [Tooltip("Model name as used in VLM_Toggle, e.g. ernie-4.5-turbo-vl")]
        public string modelName = "ernie-4.5-turbo-vl";

        [Tooltip("Provider name as used in VLM_Toggle, e.g. qianfan / dashscope / openrouter (lmuai is dev-only)")]
        public string providerName = "qianfan";

        [Tooltip("Sync the active model to the backend before each chat request. Disable to reduce latency.")]
        public bool syncModelBeforeChat = true;

        [Header("Vision")]
        [Tooltip("Enable image input from Passthrough Camera via LlmAgent.")]
        public bool supportsVision = true;

        [Header("Timeouts (seconds)")]
        public int httpTimeoutSeconds = 30;
        [Tooltip("WS reply wait. Placement/compare uses a slow 2-image VLM call " +
                 "(gemini-2.5-pro often > 60s); too low and the client drops the " +
                 "socket before the reply arrives.")]
        public int wsTimeoutSeconds   = 180;

        // ─────────────────────── Endpoint Paths ───────────────────────

        private const string UploadImagePath = "/upload-image";
        private const string ModelPath       = "/model/";
        private const string WebSocketPath   = "/ws";

        // Unique client ID per provider instance — avoids collisions with Chat.cs connections
        private readonly string _clientId = Guid.NewGuid().ToString("N")[..8];

        // ─────────────────────── Client-Authoritative Step ───────────────────────

        /// <summary>
        /// The step the Unity scene is actually displaying. The client owns the true
        /// step (the user navigates locally and instantly); the server's own counter
        /// can drift if a fire-and-forget /increment_step GET is lost, which made
        /// verify build its prompt for the wrong step. Set by AssemblyStepController
        /// on every step change and sent with each chat so the server always verifies
        /// against the step on screen.
        /// </summary>
        public static int ClientStep = 1;

        /// <summary>
        /// One-shot flag: when true, the NEXT ChatAsync skips the client image
        /// upload entirely. The Meta LlmAgent auto-attaches a passthrough camera
        /// frame to every request when vision is on; in the Screenshot source the
        /// server already holds a sharp metacam composited screenshot, and that
        /// auto-attached camera frame would POST /upload-image and OVERWRITE it —
        /// so the VLM ends up verifying the blurry camera frame instead. Set by
        /// ImageUploader's Screenshot path right before sending; ChatAsync reads
        /// and immediately clears it.
        /// </summary>
        public static bool UseServerScreenshot = false;

        /// <summary>
        /// One-shot intent override for the NEXT WebSocket send. When non-null the server SKIPS its own
        /// intent classification and routes directly (e.g. "verify"). Set by the verify path
        /// (CustomBackendVlmGateway.SendVerify) so an explicit verify never pays the classifier round-trip;
        /// read and cleared in ChatViaWebSocketAsync. Mirrors the ClientStep / UseServerScreenshot pattern.
        /// </summary>
        public static string PendingIntent = null;

        // ─────────────────────── IChatTask ───────────────────────

        bool IChatTask.SupportsVision => supportsVision;

        protected override InferenceType DefaultSupportedTypes => InferenceType.LocalServer;

        /// <summary>
        /// Full chat pipeline:
        ///   1. Sync model to backend (optional)
        ///   2. Upload image frames (optional, only when supportsVision = true)
        ///   3. Send text via WebSocket and await the AI reply
        /// </summary>
        public async Task<ChatResponse> ChatAsync(
            ChatRequest req,
            IProgress<ChatDelta> stream = null,
            CancellationToken ct = default)
        {
            // Guard: a missing ServerConfig would otherwise throw a bare
            // NullReferenceException deep in SyncModelAsync/UploadImage/Chat and
            // never reach the WebSocket — so the Request/Response panels stay
            // empty with no obvious cause. Fail loudly and early instead.
            if (serverConfig == null)
            {
                const string msg = "[CustomBackend] ServerConfig is not assigned on the " +
                                   "CustomBackend Provider asset — assign it (Assets/Settings/ServerConfig) " +
                                   "in the Inspector. Aborting chat.";
                Debug.LogError(msg);
                DebugLog.Log(msg);
                return new ChatResponse(string.Empty, "ServerConfig not assigned");
            }

            // Step 1 — sync model
            if (syncModelBeforeChat)
                await SyncModelAsync(ct);

            // Step 2 — upload images. Skipped when the server already holds a
            // metacam screenshot for this request (Screenshot source); otherwise
            // the LlmAgent's auto-attached passthrough frame would overwrite it.
            bool useServerShot = UseServerScreenshot;
            UseServerScreenshot = false;   // one-shot, consume it
            if (supportsVision && !useServerShot && req.images != null && req.images.Count > 0)
            {
                foreach (var img in req.images)
                    await UploadImageAsync(img, ct);
            }
            else if (useServerShot)
            {
                Debug.Log("[CustomBackend] Screenshot source — skipping client image upload (using server metacam screenshot)");
            }

            // Step 3 — chat and return reply
            var replyText = await ChatViaWebSocketAsync(req.text ?? string.Empty, stream, ct);
            return new ChatResponse(replyText, string.Empty);
        }

        // ─────────────────────── Step 1: Model Sync ───────────────────────

        /// <summary>
        /// PUT /model/  {"name": "...", "provider": "..."}
        /// Mirrors the behaviour of VLM_Toggle.cs.
        /// </summary>
        private async Task SyncModelAsync(CancellationToken ct)
        {
            var url     = serverConfig.HttpUrl + ModelPath;
            var payload = $"{{\"name\":\"{EscapeJson(modelName)}\",\"provider\":\"{EscapeJson(providerName)}\"}}";
            var bytes   = Encoding.UTF8.GetBytes(payload);

            var tcs = new TaskCompletionSource<bool>();
            var req = new UnityWebRequest(url, "PUT")
            {
                uploadHandler   = new UploadHandlerRaw(bytes),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout         = httpTimeoutSeconds
            };
            req.SetRequestHeader("Content-Type", "application/json");

            var op = req.SendWebRequest();
            op.completed += _ => tcs.TrySetResult(true);
            using var reg = ct.Register(() => { req.Abort(); tcs.TrySetCanceled(); });

            await tcs.Task;

            if (req.result != UnityWebRequest.Result.Success)
                Debug.LogWarning($"[CustomBackend] Model sync failed: {req.error}");
            else
                Debug.Log($"[CustomBackend] Model synced -> {modelName} ({providerName})");

            req.Dispose();
        }

        // ─────────────────────── Step 2: Image Upload ───────────────────────

        /// <summary>
        /// POST /upload-image  multipart/form-data
        /// Mirrors the behaviour of ImageUploadAdapter.cs.
        /// Handles three image sources: raw bytes, data URIs, and remote URLs.
        /// </summary>
        private async Task UploadImageAsync(ImageInput img, CancellationToken ct)
        {
            byte[] imageBytes = null;

            if (img.bytes != null && img.bytes.Length > 0)
            {
                // Raw bytes from Passthrough Camera capture
                imageBytes = img.bytes;
            }
            else if (!string.IsNullOrEmpty(img.url))
            {
                if (img.url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    // Data URI: data:image/jpeg;base64,<payload>
                    imageBytes = DecodeDataUri(img.url);
                }
                else
                {
                    // Remote URL: download first
                    imageBytes = await DownloadBytesAsync(img.url, ct);
                }
            }

            if (imageBytes == null || imageBytes.Length == 0)
            {
                Debug.LogWarning("[CustomBackend] Image is empty, skipping upload.");
                return;
            }

            var url       = serverConfig.HttpUrl + UploadImagePath;
            var timestamp = DateTime.UtcNow.ToString("o");
            var filename  = $"quest3_{DateTime.UtcNow:yyyyMMdd_HHmmss}.jpg";

            // Build multipart form — matches ImageUploadAdapter field names
            var form = new WWWForm();
            form.AddBinaryData("file", imageBytes, filename, "image/jpeg");
            form.AddField("source",    "quest3_passthrough");
            form.AddField("timestamp", timestamp);

            var tcs = new TaskCompletionSource<bool>();
            var req = UnityWebRequest.Post(url, form);
            req.timeout = httpTimeoutSeconds;

            var op = req.SendWebRequest();
            op.completed += _ => tcs.TrySetResult(true);
            using var reg = ct.Register(() => { req.Abort(); tcs.TrySetCanceled(); });

            await tcs.Task;

            if (req.result != UnityWebRequest.Result.Success)
                Debug.LogError($"[CustomBackend] Image upload failed: {req.error}");
            else
                Debug.Log($"[CustomBackend] Image uploaded ({imageBytes.Length / 1024} KB)");

            req.Dispose();
        }

        // ─────────────────────── Step 3: WebSocket Chat ───────────────────────

        /// <summary>
        /// Opens a WebSocket to /ws/{clientId}, sends the user message, and waits for
        /// the first chat reply from the AI.
        ///
        /// Send format (matches Chat.cs):
        ///   {"type": "chat", "message": "user input", "step": <client step>}
        ///
        /// Receive format:
        ///   {"type": "chat", "message": {"feedback": "AI reply", ...}, "model_name": "...", "provider": "..."}
        ///   Other types (system / echo / error) are logged and skipped.
        /// </summary>
        private async Task<string> ChatViaWebSocketAsync(
            string userText,
            IProgress<ChatDelta> stream,
            CancellationToken ct)
        {
            var wsUrl    = serverConfig.WsUrl + WebSocketPath + "/" + _clientId;
            var wsClient = new ClientWebSocket();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(wsTimeoutSeconds));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            long sentAtMs = 0;

            try
            {
                // Connect
                await wsClient.ConnectAsync(new Uri(wsUrl), timeoutCts.Token);
                Debug.Log($"[CustomBackend] WebSocket connected: {wsUrl}");
                DebugLog.Log($"WS connected in {sw.ElapsedMilliseconds} ms (timeout {wsTimeoutSeconds}s)");

                // Send message — carry the client-authoritative step so the server
                // verifies against the step on screen (its own counter can drift).
                // One-shot intent override (verify/chat/command): when set, the server skips classification.
                var intentField = string.IsNullOrEmpty(PendingIntent)
                    ? string.Empty
                    : $",\"intent\":\"{EscapeJson(PendingIntent)}\"";
                PendingIntent = null;
                var sendPayload = $"{{\"type\":\"chat\",\"message\":\"{EscapeJson(userText)}\",\"step\":{ClientStep}{intentField}}}";
                DebugLog.EmitRequest(sendPayload);
                var sendBytes   = Encoding.UTF8.GetBytes(sendPayload);
                await wsClient.SendAsync(
                    new ArraySegment<byte>(sendBytes),
                    WebSocketMessageType.Text,
                    endOfMessage: true,
                    timeoutCts.Token);

                sentAtMs = sw.ElapsedMilliseconds;
                Debug.Log($"[CustomBackend] Message sent: {userText}");
                DebugLog.Log($"WS sent \"{userText}\" at {sentAtMs} ms; awaiting reply…");

                // Receive — loop until a chat-type reply arrives
                var buffer     = new byte[8192];
                var msgBuilder = new StringBuilder();

                while (wsClient.State == WebSocketState.Open)
                {
                    var result = await wsClient.ReceiveAsync(
                        new ArraySegment<byte>(buffer),
                        timeoutCts.Token);

                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    msgBuilder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));

                    if (!result.EndOfMessage) continue;

                    var rawJson = msgBuilder.ToString();
                    msgBuilder.Clear();

                    var reply = ParseBackendMessage(rawJson);
                    if (reply == null) continue;   // not a chat reply — keep waiting

                    DebugLog.Log($"WS reply after {sw.ElapsedMilliseconds - sentAtMs} ms " +
                                 $"(total {sw.ElapsedMilliseconds} ms, {rawJson.Length} chars)");
                    DebugLog.EmitResponse(rawJson);

                    // Report delta for streaming UI updates
                    stream?.Report(new ChatDelta(reply));

                    await wsClient.CloseAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "done",
                        CancellationToken.None);

                    return reply;
                }
            }
            catch (OperationCanceledException)
            {
                Debug.LogError("[CustomBackend] WebSocket timed out or was cancelled.");
                DebugLog.Log($"WS TIMEOUT/cancel after {sw.ElapsedMilliseconds} ms " +
                             $"(limit {wsTimeoutSeconds}s)");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[CustomBackend] WebSocket error: {ex.Message}");
                DebugLog.Log($"WS ERROR after {sw.ElapsedMilliseconds} ms: {ex.Message}");
            }
            finally
            {
                wsClient.Dispose();
            }

            return string.Empty;
        }

        // ─────────────────────── Assembly Action Event ───────────────────────

        /// <summary>
        /// Fired on the calling thread whenever the backend sends a complete chat reply.
        /// Subscribe in AssemblyStepController to react to AI commands.
        /// </summary>
        public static event System.Action<AssemblyAction> OnAssemblyAction;

        public class AssemblyAction
        {
            public string       feedback;
            public int          step;
            public bool         is_complete;
            public string       message_type;
            public WrongPiece[] wrong_pieces;
            public string[]     missing_pieces;   // pieces absent from the physical build (placement path)
            public int          confidence;       // VLM self-reported confidence 1-10 (0 = unknown/not provided)
        }

        /// <summary>
        /// One misplaced piece reported by the placement-verification path.
        /// correct_coord / wrong_coord are [x,y,z] (the piece CENTER) in the step's local
        /// space. rotation_error_deg is a discrete quarter-turn about the vertical (stud)
        /// axis — 0/90/180/270, where 0 means the orientation is correct.
        /// </summary>
        [Serializable]
        public class WrongPiece
        {
            public int     piece_id;
            public string  piece_name;
            public float[] correct_coord;
            public float[] wrong_coord;
            public int     rotation_error_deg;
        }

        // ─────────────────────── JSON Parsing ───────────────────────

        // Mirrors EchoMessage / MessageContent in Chat.cs
        [Serializable]
        private class BackendMessageContent
        {
            public string       feedback;      // AI reply text
            public int          step;
            public bool         is_complete;
            public string       message_type;
            public WrongPiece[] wrong_pieces;     // populated by the placement path
            public string[]     missing_pieces;   // pieces absent from the physical build (placement path)
            public int          confidence;       // VLM self-reported confidence 1-10 (0 = unknown)
        }

        [Serializable]
        private class BackendMessage
        {
            public string               type;     // "chat" / "system" / "echo" / "error"
            public BackendMessageContent message;  // populated when type == "chat"
            public string               echo;     // populated when type == "echo"
            public string               model_name;
            public string               provider;
        }

        /// <summary>
        /// Parses a raw JSON string from the backend.
        /// Returns the AI feedback text for type=="chat" messages, null otherwise.
        /// </summary>
        private static string ParseBackendMessage(string rawJson)
        {
            if (string.IsNullOrEmpty(rawJson)) return null;

            try
            {
                var msg = JsonUtility.FromJson<BackendMessage>(rawJson);

                switch (msg?.type)
                {
                    case "chat":
                        var feedback = msg.message?.feedback;
                        if (!string.IsNullOrEmpty(feedback))
                        {
                            OnAssemblyAction?.Invoke(new AssemblyAction
                            {
                                feedback       = feedback,
                                step           = msg.message?.step         ?? 0,
                                is_complete    = msg.message?.is_complete  ?? false,
                                message_type   = msg.message?.message_type ?? string.Empty,
                                wrong_pieces   = msg.message?.wrong_pieces,
                                missing_pieces = msg.message?.missing_pieces,
                                confidence     = msg.message?.confidence ?? 0,
                            });
                            Debug.Log($"[CustomBackend] AI reply [{msg.model_name}/{msg.provider}]: {feedback}");
                            return feedback;
                        }
                        break;

                    case "error":
                        Debug.LogError($"[CustomBackend] Backend error: {rawJson}");
                        break;

                    case "system":
                    case "echo":
                        Debug.Log($"[CustomBackend] Server message [{msg.type}]: {msg.echo ?? rawJson}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[CustomBackend] JSON parse failed: {ex.Message}\nRaw: {rawJson}");
            }

            return null;
        }

        // ─────────────────────── Utilities ───────────────────────

        /// <summary>Downloads raw bytes from a remote URL.</summary>
        private async Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<byte[]>();
            var req = UnityWebRequest.Get(url);
            req.timeout = httpTimeoutSeconds;

            var op = req.SendWebRequest();
            op.completed += _ =>
            {
                tcs.TrySetResult(req.result == UnityWebRequest.Result.Success
                    ? req.downloadHandler.data
                    : null);
            };
            using var reg = ct.Register(() => { req.Abort(); tcs.TrySetCanceled(); });

            var bytes = await tcs.Task;
            req.Dispose();
            return bytes;
        }

        /// <summary>Decodes a data URI to raw bytes (data:image/jpeg;base64,xxxx).</summary>
        private static byte[] DecodeDataUri(string dataUri)
        {
            try
            {
                var commaIdx = dataUri.IndexOf(',');
                if (commaIdx < 0) return null;
                return Convert.FromBase64String(dataUri[(commaIdx + 1)..]);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[CustomBackend] Data URI decode failed: {ex.Message}");
                return null;
            }
        }
    }
}
