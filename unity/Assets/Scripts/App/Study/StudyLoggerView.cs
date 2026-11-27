using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using Lego.Core.Messaging;

namespace Lego.Study
{
    /// <summary>
    /// The study-logging orchestrator. Taps the bus's <see cref="MessageBus.Published"/> hook to mirror EVERY
    /// command ("cmd/&lt;Type&gt;") and fact ("fact/&lt;Type&gt;") into <see cref="StudyLog"/> with the ambient
    /// <see cref="StudyInput"/> source, tracks the step breadcrumb from <see cref="StepChanged"/>, polls the
    /// server for the experimenter-controlled session (updating <see cref="StudySession"/>), runs the
    /// NTP-style clock handshake against GET /health, and uploads queued events in batches to
    /// POST /session/events. Runtime-added by CompositionRoot (like TriggerSoundView) — zero scene wiring.
    /// </summary>
    public sealed class StudyLoggerView : MonoBehaviour
    {
        const int BatchSize = 1000;
        const int MaxDataChars = 512;          // reflection-serialized payloads stay small and flat
        const float UploadPeriodSeconds = 2f;
        const float InFlightTimeoutSeconds = 30f;   // a POST whose outcome never arrives can't block forever
        const float PollDetachedSeconds = 10f;
        const float PollAttachedSeconds = 30f;
        const float ClockPeriodSeconds = 60f;

        MessageBus _bus;
        ServerConfig _config;
        string _prevBreadcrumb;
        bool _uploadInFlight;
        float _uploadInFlightSince;
        bool _lastUploadOk;
        readonly List<string> _batch = new List<string>(BatchSize);

        string BaseUrl => _config != null ? _config.HttpUrl : null;

        /// <summary>Wire to the live bus + server config. Call once, right after the bus exists.</summary>
        public void Init(MessageBus bus, ServerConfig config)
        {
            _bus = bus;
            _config = config;
            if (_bus != null) _bus.Published += OnBusPublished;

            // UnityEngine.Application spelled out — the sibling Lego.Application namespace shadows it here.
            StudyLog.Event("sys/logger_started", "auto", StudyLog.Kv(
                "platform", UnityEngine.Application.platform, "device", SystemInfo.deviceName,
                "app_version", UnityEngine.Application.version));

            StartCoroutine(SessionPollLoop());
            StartCoroutine(ClockLoop());
            StartCoroutine(UploadLoop());
        }

        // ─────────────────────── bus tap ───────────────────────

        void OnBusPublished(Type type, object msg)
        {
            // Catalog convention: intents end in "Command"; everything else on the bus is a fact.
            if (msg is StepChanged sc) { LogStepChanged(in sc); return; }
            string prefix = type.Name.EndsWith("Command", StringComparison.Ordinal) ? "cmd/" : "fact/";
            StudyLog.Event(prefix + type.Name, data: SerializePayload(msg));
        }

        void LogStepChanged(in StepChanged sc)
        {
            string from = _prevBreadcrumb;
            string to = Breadcrumb(in sc);
            _prevBreadcrumb = to;
            // Set BEFORE logging: the hook runs before dispatch, so every event a subscriber logs while
            // handling this StepChanged already carries the NEW step.
            StudyLog.CurrentStep = to;
            StudyLog.Event("fact/StepChanged", data: StudyLog.Kv(
                "from", from, "to", to, "server_step", sc.ServerStep, "total", sc.Total,
                "advancing", sc.Advancing, "initial_sync", sc.IsInitialSync));
        }

        /// <summary>Compact ASCII breadcrumb from the hierarchical position, 1-based like the counter —
        /// e.g. "12/19" (flat), "12/19>3/7>1/2" (nested), "attach:12/19>3/7" (slide stop).</summary>
        static string Breadcrumb(in StepChanged sc)
        {
            var sb = new StringBuilder(24);
            if (sc.IsAttach) sb.Append("attach:");
            int depth = sc.Position.Depth;
            if (depth == 0) sb.Append(sc.Index);   // placeholder position — fall back to the raw nav index
            for (int i = 0; i < depth; i++)
            {
                if (i > 0) sb.Append('>');
                sb.Append(sc.Position[i].Index + 1).Append('/').Append(sc.Position[i].Count);
            }
            return sb.ToString();
        }

        /// <summary>Serialize a message's public instance fields (primitive/string/enum only) into a small
        /// JSON object, or null when there is nothing loggable. Capped at ~<see cref="MaxDataChars"/>.</summary>
        static string SerializePayload(object msg)
        {
            try
            {
                FieldInfo[] fields = msg.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);
                StringBuilder sb = null;
                foreach (FieldInfo f in fields)
                {
                    Type ft = f.FieldType;
                    if (!ft.IsPrimitive && !ft.IsEnum && ft != typeof(string)) continue;   // flat values only
                    if (sb != null && sb.Length > MaxDataChars) break;
                    if (sb == null) sb = new StringBuilder(64).Append('{');
                    else sb.Append(',');
                    sb.Append('"');
                    StudyLog.AppendEscaped(sb, f.Name);
                    sb.Append("\":");
                    StudyLog.AppendJsonValue(sb, f.GetValue(msg));
                }
                return sb?.Append('}').ToString();
            }
            catch { return null; }
        }

        // ─────────────────────── session polling ───────────────────────

        IEnumerator SessionPollLoop()
        {
            while (true)
            {
                if (BaseUrl != null) yield return PollSessionOnce();
                yield return new WaitForSeconds(StudySession.Active ? PollAttachedSeconds : PollDetachedSeconds);
            }
        }

        IEnumerator PollSessionOnce()
        {
            using (UnityWebRequest req = UnityWebRequest.Get(BaseUrl + "/session/current"))
            {
                req.timeout = 8;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success) yield break;
                ApplySessionJson(req.downloadHandler.text);
            }
        }

        void ApplySessionJson(string json)
        {
            try
            {
                bool active = WireJson.GetBool(json, "active", false);
                WireJson.TryGetString(json, "session_id", out string sid);
                WireJson.TryGetString(json, "participant_id", out string pid);
                WireJson.TryGetString(json, "condition", out string condition);
                WireJson.TryGetString(json, "sequence", out string sequence);
                WireJson.TryGetString(json, "segment", out string segment);
                bool recordAudio = WireJson.GetBool(json, "record_audio", true);

                string prevSid = StudySession.SessionId;
                bool changed = StudySession.Apply(active, sid, pid, condition, sequence, segment, recordAudio);
                if (!changed) return;

                if (active)
                {
                    StudyLog.Event("session/attached", "auto", StudyLog.Kv(
                        "session_id", sid, "participant", pid, "condition", condition,
                        "sequence", sequence, "segment", segment, "record_audio", recordAudio));
                    StartCoroutine(ClockHandshake());   // fresh offset sample the moment a session begins
                }
                else
                {
                    StudyLog.Event("session/detached", "auto", StudyLog.Kv("session_id", prevSid));
                }
            }
            catch (Exception e) { Debug.LogWarning($"[StudyLoggerView] session poll parse failed: {e.Message}"); }
        }

        // ─────────────────────── clock handshake ───────────────────────

        IEnumerator ClockLoop()
        {
            var wait = new WaitForSeconds(ClockPeriodSeconds);
            while (true)
            {
                yield return wait;
                if (BaseUrl != null) yield return ClockHandshake();
            }
        }

        IEnumerator ClockHandshake()
        {
            if (BaseUrl == null) yield break;
            double t0 = Time.realtimeSinceStartupAsDouble;
            double wall0 = UnixNow();
            using (UnityWebRequest req = UnityWebRequest.Get(BaseUrl + "/health"))
            {
                req.timeout = 8;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success) yield break;
                double t1 = Time.realtimeSinceStartupAsDouble;
                double wall1 = UnixNow();
                if (!WireJson.TryGetNumber(req.downloadHandler.text, "timestamp", out double serverTs)) yield break;
                // Server clock vs the wall clock all "tw" stamps use, estimated at the request midpoint.
                StudyLog.Event("sys/clock_offset", "auto", StudyLog.Kv(
                    "server_ts", serverTs, "t_send_wall", wall0, "t_recv_wall", wall1,
                    "rtt_ms", (t1 - t0) * 1000.0, "offset_ms_est", (serverTs - (wall0 + wall1) * 0.5) * 1000.0));
            }
        }

        static double UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        // ─────────────────────── upload ───────────────────────

        IEnumerator UploadLoop()
        {
            var wait = new WaitForSeconds(UploadPeriodSeconds);
            while (true)
            {
                yield return wait;
                // Upload whenever a server is configured — NOT only during an active session. The server
                // files session-less events under _unsessioned, and gating on Active meant a forgotten
                // study_cli start (or a failed session poll) silently kept everything on the headset.
                if (BaseUrl == null) continue;
                while (StudyLog.PendingCount > 0)
                {
                    yield return UploadBatch();
                    if (!_lastUploadOk) break;   // keep events queued; retry next tick (file has them anyway)
                }
            }
        }

        IEnumerator UploadBatch()
        {
            _lastUploadOk = false;
            if (InFlightBlocked() || BaseUrl == null) yield break;
            int n = StudyLog.FillBatch(_batch, BatchSize);
            if (n == 0) { _lastUploadOk = true; yield break; }

            MarkInFlight();
            try
            {
                using (UnityWebRequest req = PostJson(BaseUrl + "/session/events", BuildEventsBody(_batch), 15))
                {
                    yield return req.SendWebRequest();
                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        StudyLog.ConfirmUploaded();
                        _lastUploadOk = true;
                    }
                    else StudyLog.AbortBatch();
                }
            }
            finally { _uploadInFlight = false; }
        }

        /// <summary>In-flight guard with an expiry: FireFinalUpload's completed-callback is torn down with
        /// the player loop on an app pause (headset taken off), so its flag reset may never run. In the
        /// 2026-07-09 pilot that left <c>_uploadInFlight</c> stuck true and blocked every upload for the
        /// remaining 69 minutes of the run. FillBatch requeues the orphaned batch itself.</summary>
        bool InFlightBlocked()
        {
            if (!_uploadInFlight) return false;
            if (Time.realtimeSinceStartup - _uploadInFlightSince < InFlightTimeoutSeconds) return true;
            Debug.LogWarning("[StudyLoggerView] in-flight upload timed out — resuming uploads");
            _uploadInFlight = false;
            return false;
        }

        void MarkInFlight()
        {
            _uploadInFlight = true;
            _uploadInFlightSince = Time.realtimeSinceStartup;
        }

        static string BuildEventsBody(List<string> events)
        {
            var sb = new StringBuilder(64 + events.Count * 160);
            sb.Append("{\"session_id\":");
            string sid = StudySession.SessionId;
            if (sid == null) sb.Append("null");
            else { sb.Append('"'); StudyLog.AppendEscaped(sb, sid); sb.Append('"'); }
            sb.Append(",\"events\":[");
            for (int i = 0; i < events.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(events[i]);   // each queued event is already a complete JSON object
            }
            return sb.Append("]}").ToString();
        }

        static UnityWebRequest PostJson(string url, string json, int timeout)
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

        /// <summary>Best-effort fire-and-forget upload for pause/teardown, where coroutines no longer tick.
        /// Events are already safe in the local file; a rare duplicate upload after resume is acceptable
        /// (the "seq" field lets analysis dedupe).</summary>
        void FireFinalUpload()
        {
            if (InFlightBlocked() || BaseUrl == null) return;
            int n = StudyLog.FillBatch(_batch, BatchSize);
            if (n == 0) return;
            try
            {
                MarkInFlight();
                UnityWebRequest req = PostJson(BaseUrl + "/session/events", BuildEventsBody(_batch), 10);
                req.SendWebRequest().completed += _ =>
                {
                    // On success clear the in-flight batch; on failure LEAVE it — the next FillBatch
                    // requeues it. This callback often never runs at all on an app pause; the
                    // InFlightBlocked expiry unblocks uploads in that case.
                    if (req.result == UnityWebRequest.Result.Success) StudyLog.ConfirmUploaded();
                    else StudyLog.AbortBatch();
                    req.Dispose();
                    _uploadInFlight = false;
                };
            }
            catch (Exception e)
            {
                _uploadInFlight = false;
                StudyLog.AbortBatch();
                Debug.LogWarning($"[StudyLoggerView] final upload failed: {e.Message}");
            }
        }

        void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            StudyLog.Event("sys/app_pause", "auto");
            StudyLog.Flush();
            FireFinalUpload();
        }

        void OnDestroy()
        {
            if (_bus != null) { _bus.Published -= OnBusPublished; _bus = null; }
            StudyLog.Flush();
            FireFinalUpload();
        }

        // ─────────────────────── minimal wire-JSON reader ───────────────────────

        /// <summary>Tiny flat-object JSON reader for the two study wire shapes (/session/current, /health) —
        /// no external JSON lib. Top-level keys only; a key name occurring inside a string VALUE could
        /// false-match, which the study payloads never do.</summary>
        static class WireJson
        {
            public static bool TryGetString(string json, string key, out string value)
            {
                value = null;
                int p = FindValueStart(json, key);
                if (p < 0) return false;
                if (json[p] == '"') { value = ParseString(json, p); return true; }
                if (string.CompareOrdinal(json, p, "null", 0, 4) == 0) return true;   // value stays null
                return false;
            }

            public static bool GetBool(string json, string key, bool fallback)
            {
                int p = FindValueStart(json, key);
                if (p < 0) return fallback;
                if (string.CompareOrdinal(json, p, "true", 0, 4) == 0) return true;
                if (string.CompareOrdinal(json, p, "false", 0, 5) == 0) return false;
                return fallback;
            }

            public static bool TryGetNumber(string json, string key, out double value)
            {
                value = 0;
                int p = FindValueStart(json, key);
                if (p < 0) return false;
                int end = p;
                while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-' || json[end] == '+'
                                             || json[end] == '.' || json[end] == 'e' || json[end] == 'E'))
                    end++;
                return end > p && double.TryParse(json.Substring(p, end - p), NumberStyles.Float,
                                                  CultureInfo.InvariantCulture, out value);
            }

            static int FindValueStart(string json, string key)
            {
                if (json == null) return -1;
                string needle = "\"" + key + "\"";
                int i = 0;
                while ((i = json.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
                {
                    int j = i + needle.Length;
                    while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                    if (j < json.Length && json[j] == ':')
                    {
                        j++;
                        while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                        return j < json.Length ? j : -1;
                    }
                    i += needle.Length;
                }
                return -1;
            }

            static string ParseString(string json, int p)
            {
                var sb = new StringBuilder();
                p++;   // past the opening quote
                while (p < json.Length)
                {
                    char c = json[p];
                    if (c == '"') return sb.ToString();
                    if (c == '\\' && p + 1 < json.Length)
                    {
                        char e = json[++p];
                        switch (e)
                        {
                            case '"':  sb.Append('"');  break;
                            case '\\': sb.Append('\\'); break;
                            case '/':  sb.Append('/');  break;
                            case 'b':  sb.Append('\b'); break;
                            case 'f':  sb.Append('\f'); break;
                            case 'n':  sb.Append('\n'); break;
                            case 'r':  sb.Append('\r'); break;
                            case 't':  sb.Append('\t'); break;
                            case 'u':
                                if (p + 4 < json.Length && int.TryParse(json.Substring(p + 1, 4),
                                        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                                { sb.Append((char)cp); p += 4; }
                                break;
                        }
                    }
                    else sb.Append(c);
                    p++;
                }
                return sb.ToString();
            }
        }
    }
}
