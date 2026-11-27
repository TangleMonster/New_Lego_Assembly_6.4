using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Newtonsoft.Json;
using Lego.Core.Domain;
using Lego.Core.Ports;

namespace Lego.Infrastructure
{
    /// <summary>
    /// <see cref="IServerGateway"/> adapter over <c>ServerConfig</c> + UnityWebRequest (awaited via a
    /// TaskCompletionSource, same pattern as CustomBackendProvider). The only place the step/coordinate
    /// HTTP and its JSON DTOs live. A plain class — call its methods from the main thread (modules do);
    /// SendWebRequest's op.completed marshals the continuation back to the main thread.
    /// </summary>
    public sealed class HttpServerGateway : IServerGateway
    {
        const int StepTimeoutSeconds   = 10;
        const int HttpTimeoutSeconds   = 30;
        const int VerifyTimeoutSeconds = 180;   // the debug VLM call can take 60s+

        readonly ServerConfig _config;
        readonly IRunLogger _log;

        // The lego model this client is on, piggybacked onto every /position POST so the server can
        // self-heal its lego_model global after a mid-session restart (it resets to the default and the
        // client only announces on an actual switch — the 2026-07-09 pilot mislabelled a whole hard-car
        // run as car_easy that way). Seeded with the startup default, updated on SetActiveModelAsync.
        string _activeModelId;

        // Mirror of the monolith's _isSyncing: drop an increment/decrement that overlaps an in-flight one.
        bool _stepRequestInFlight;

        public HttpServerGateway(ServerConfig config, IRunLogger log = null, string initialModelId = null)
        {
            _config = config;
            _log = log;
            _activeModelId = initialModelId;
        }

        public async Task<int> GetCurrentStepAsync(CancellationToken ct = default)
        {
            if (_config == null) return -1;
            using var req = UnityWebRequest.Get($"{_config.HttpUrl}/current_step");
            req.timeout = StepTimeoutSeconds;
            if (!await SendAsync(req, ct)) { _log?.Log($"GetCurrentStep failed: {req.error}"); return -1; }
            try
            {
                var data = JsonConvert.DeserializeObject<StepResp>(req.downloadHandler.text);
                return data != null ? data.current_step : -1;
            }
            catch (Exception e) { _log?.Log($"GetCurrentStep parse failed: {e.Message}"); return -1; }
        }

        public Task IncrementStepAsync(CancellationToken ct = default) => StepRequestAsync("/increment_step", ct);
        public Task DecrementStepAsync(CancellationToken ct = default) => StepRequestAsync("/decrement_step", ct);

        public async Task SetPositionAsync(int topLevelStep, IReadOnlyList<int> subPath, CancellationToken ct = default)
        {
            if (_config == null) return;
            // Absolute (not in-flight-guarded): every sub-step move is reported, and the absolute payload means
            // the final state converges even if rapid POSTs arrive out of order.
            var payload = new PositionReq { step = topLevelStep, sub_step = subPath != null ? new List<int>(subPath) : new List<int>(),
                                            model_id = _activeModelId };
            string json = JsonConvert.SerializeObject(payload);
            using var req = Post($"{_config.HttpUrl}/position", json, StepTimeoutSeconds);
            if (!await SendAsync(req, ct)) _log?.Log($"SetPosition(step {topLevelStep}) failed: {req.error}");
        }

        async Task StepRequestAsync(string endpoint, CancellationToken ct)
        {
            if (_config == null || _stepRequestInFlight) return;
            _stepRequestInFlight = true;
            try
            {
                using var req = UnityWebRequest.Get($"{_config.HttpUrl}{endpoint}");
                req.timeout = StepTimeoutSeconds;
                if (!await SendAsync(req, ct)) _log?.Log($"{endpoint} failed: {req.error}");
            }
            finally { _stepRequestInFlight = false; }
        }

        public async Task StoreCoordinatesAsync(IReadOnlyList<StepCoordinates> steps, CancellationToken ct = default)
        {
            if (_config == null) return;

            var payload = new WireStorePayload { steps = new List<WireCoordPayload>() };
            int totalPieces = 0;
            if (steps != null)
                foreach (var s in steps)
                {
                    var wp = new WireCoordPayload { step = s.Step, pieces = new List<WireCoordItem>() };
                    if (s.Pieces != null)
                        foreach (var p in s.Pieces)
                            wp.pieces.Add(new WireCoordItem { id = p.Id, name = p.Name, coord = p.Coord });
                    totalPieces += wp.pieces.Count;
                    payload.steps.Add(wp);
                }

            string json = JsonConvert.SerializeObject(payload);
            using var req = Post($"{_config.HttpUrl}/coordinates/store", json, HttpTimeoutSeconds);
            _log?.Log($"Exporting {payload.steps.Count} steps ({totalPieces} pieces) → /coordinates/store");
            if (!await SendAsync(req, ct)) _log?.Log($"Coords export FAILED: {req.error}");
            else _log?.Log($"Coords export OK: {req.downloadHandler.text}");
        }

        public async Task<bool> SetActiveModelAsync(string modelId, CancellationToken ct = default)
        {
            if (_config == null || string.IsNullOrEmpty(modelId)) return false;

            // Remember it even if the POST fails — the /position piggyback re-asserts it every move.
            _activeModelId = modelId;
            string json = JsonConvert.SerializeObject(new LegoModelReq { model_id = modelId });
            using var req = Post($"{_config.HttpUrl}/lego_model", json, StepTimeoutSeconds);
            if (!await SendAsync(req, ct)) { _log?.Log($"SetActiveModel('{modelId}') FAILED: {req.error}"); return false; }
            _log?.Log($"SetActiveModel OK: {req.downloadHandler.text}");
            return true;
        }

        public async Task<VerifyResult> DebugVerifyPlacementAsync(int step, string image, CancellationToken ct = default)
        {
            if (_config == null) return null;

            string json = JsonConvert.SerializeObject(new DebugVerifyReq { step = step, image = image ?? "" });
            using var req = Post($"{_config.HttpUrl}/debug/verify-placement", json, VerifyTimeoutSeconds);
            if (!await SendAsync(req, ct)) { _log?.Log($"Debug verify FAILED: {req.error} (HTTP {req.responseCode})"); return null; }
            try
            {
                var resp = JsonConvert.DeserializeObject<DebugVerifyResp>(req.downloadHandler.text);
                var r = resp?.result;
                if (r == null) return new VerifyResult { WrongPieces = Array.Empty<WrongPieceData>() };
                return new VerifyResult { Feedback = r.feedback, Confidence = r.confidence, WrongPieces = MapWrong(r.wrong_pieces) };
            }
            catch (Exception e) { _log?.Log($"Debug verify parse failed: {e.Message}"); return null; }
        }

        public async Task<StepInstruction> GetInstructionsAsync(int step, string sub = null, CancellationToken ct = default)
        {
            if (_config == null) return null;
            string url = $"{_config.HttpUrl}/instructions/{step}";
            if (!string.IsNullOrEmpty(sub)) url += $"?sub={UnityWebRequest.EscapeURL(sub)}";
            using var req = UnityWebRequest.Get(url);
            req.timeout = StepTimeoutSeconds;
            if (!await SendAsync(req, ct)) { _log?.Log($"GetInstructions({step}) failed: {req.error}"); return null; }
            try
            {
                var w = JsonConvert.DeserializeObject<WireInstruction>(req.downloadHandler.text);
                if (w == null) return null;
                int n = w.parts != null ? w.parts.Length : 0;
                var parts = new StepPart[n];
                for (int i = 0; i < n; i++)
                {
                    var p = w.parts[i];
                    parts[i] = new StepPart { Color = p?.color, Name = p?.name, PartId = p?.part_id, Quantity = p?.quantity ?? 0 };
                }
                return new StepInstruction
                {
                    Ok = w.ok, Step = w.step, Document = w.document,
                    Instruction = w.instruction, Orientation = w.orientation, Parts = parts
                };
            }
            catch (Exception e) { _log?.Log($"GetInstructions parse failed: {e.Message}"); return null; }
        }

        // ─────────────────────── helpers ───────────────────────

        static UnityWebRequest Post(string url, string json, int timeout)
        {
            var req = new UnityWebRequest(url, "POST")
            {
                uploadHandler   = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json)),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout         = timeout
            };
            req.SetRequestHeader("Content-Type", "application/json");
            return req;
        }

        /// <summary>Awaits a UnityWebRequest; returns true on success. ct aborts the request.</summary>
        static Task<bool> SendAsync(UnityWebRequest req, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>();
            var op = req.SendWebRequest();
            op.completed += _ => tcs.TrySetResult(req.result == UnityWebRequest.Result.Success);
            if (ct.CanBeCanceled)
                ct.Register(() => { try { req.Abort(); } catch { } tcs.TrySetResult(false); });
            return tcs.Task;
        }

        static WrongPieceData[] MapWrong(WireWrongPiece[] src)
        {
            if (src == null) return Array.Empty<WrongPieceData>();
            var result = new WrongPieceData[src.Length];
            for (int i = 0; i < src.Length; i++) result[i] = MapOne(src[i]);
            return result;
        }

        internal static WrongPieceData MapOne(WireWrongPiece w)
        {
            bool valid = w != null && w.correct_coord != null && w.wrong_coord != null
                         && w.correct_coord.Length >= 3 && w.wrong_coord.Length >= 3;
            return new WrongPieceData
            {
                PieceId = w?.piece_id ?? -1,
                PieceName = w?.piece_name,
                CorrectCoord = valid ? new Vector3(w.correct_coord[0], w.correct_coord[1], w.correct_coord[2]) : Vector3.zero,
                WrongCoord   = valid ? new Vector3(w.wrong_coord[0],   w.wrong_coord[1],   w.wrong_coord[2])   : Vector3.zero,
                RotationErrorDeg = w?.rotation_error_deg ?? 0,
                HasValidCoords = valid
            };
        }

        // ─────────────────────── wire DTOs (server JSON shapes; lowercase field names) ───────────────────────

        [Serializable] class StepResp { public int current_step; }

        [Serializable] internal class WireWrongPiece
        {
            public int piece_id;
            public string piece_name;
            public float[] correct_coord;
            public float[] wrong_coord;
            public int rotation_error_deg;
        }

        [Serializable] class WireCoordItem    { public int id; public string name; public float[] coord; }
        [Serializable] class WireCoordPayload { public int step; public List<WireCoordItem> pieces; }
        [Serializable] class WireStorePayload { public List<WireCoordPayload> steps; }

        [Serializable] class WireInstruction
        {
            public bool ok; public int step; public string document; public string instruction;
            public string orientation; public WirePart[] parts;
        }
        [Serializable] class WirePart { public string color; public string name; public string part_id; public int quantity; }

        [Serializable] class PositionReq       { public int step; public List<int> sub_step; public string model_id; }
        [Serializable] class LegoModelReq      { public string model_id; }
        [Serializable] class DebugVerifyReq    { public int step; public string image; }
        [Serializable] class DebugVerifyResp   { public DebugVerifyResult result; }
        [Serializable] class DebugVerifyResult { public string feedback; public int confidence; public WireWrongPiece[] wrong_pieces; }
    }
}
