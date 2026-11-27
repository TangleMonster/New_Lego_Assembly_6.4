using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Lego.Study
{
    /// <summary>
    /// Static JSONL study-event logger — the single sink all study observations flow through (the bus tap,
    /// UI instrumentation, input routers, session lifecycle). One call = one JSON line per the client event
    /// schema (v/seq/tm/tw/sid/ev/src/step/data), written to BOTH
    /// <c>Application.persistentDataPath/StudyLogs/study_&lt;stamp&gt;.jsonl</c> (open once, AutoFlush — same
    /// handling as DebugLog, so a mid-session freeze still leaves a complete local trace) and an in-memory
    /// queue that <see cref="StudyLoggerView"/> uploads to the server in batches. Never throws into the
    /// caller: losing a log line must never break the app in front of a participant.
    /// </summary>
    public static class StudyLog
    {
        // Upload-queue cap; beyond it the OLDEST events are dropped (they are already safe in the file)
        // and the drop count is reported via a sys/log_drops event.
        const int QueueCap = 20000;

        /// <summary>Current step breadcrumb stamped onto every event's "step" field. Written by
        /// <see cref="StudyLoggerView"/> on each StepChanged; everyone else only reads.</summary>
        public static string CurrentStep;

        static readonly object _lock = new object();
        static readonly Queue<string> _queue = new Queue<string>();
        static StreamWriter _file;
        static bool _fileEnabled = true;
        static long _seq;
        static int _droppedTotal;
        static int _droppedUnreported;
        static bool _reportingDrops;

        /// <summary>Folder the JSONL files are written to (null if file logging failed to init).</summary>
        public static string LogDirectory { get; private set; }
        /// <summary>Path of this app run's JSONL file, or null.</summary>
        public static string CurrentFile { get; private set; }

        /// <summary>Number of events currently queued for server upload.</summary>
        public static int PendingCount { get { lock (_lock) return _queue.Count; } }

        /// <summary>
        /// Log one study event. <paramref name="ev"/> is the type path (e.g. "ui/tray_item_click").
        /// <paramref name="src"/> defaults to the ambient <see cref="StudyInput.CurrentName"/>.
        /// <paramref name="data"/> must be a JSON OBJECT string or null — build it with <see cref="Kv"/>.
        /// </summary>
        public static void Event(string ev, string src = null, string data = null)
        {
            try
            {
                double tm = 0;
                try { tm = Time.realtimeSinceStartupAsDouble; } catch { }   // main-thread-only API — 0 off-thread
                string tw = DateTimeOffset.Now.ToString("o");

                long seq;
                lock (_lock) { seq = ++_seq; }

                var sb = new StringBuilder(192);
                sb.Append("{\"v\":1,\"seq\":").Append(seq)
                  .Append(",\"tm\":").Append(tm.ToString("F6", CultureInfo.InvariantCulture));
                AppendStringField(sb, "tw", tw);
                AppendStringField(sb, "sid", StudySession.SessionId);
                AppendStringField(sb, "ev", ev);
                AppendStringField(sb, "src", src ?? StudyInput.CurrentName);
                AppendStringField(sb, "step", CurrentStep);
                sb.Append(",\"data\":").Append(string.IsNullOrEmpty(data) ? "null" : data).Append('}');
                string line = sb.ToString();

                lock (_lock)
                {
                    if (_fileEnabled) { try { _file?.WriteLine(line); } catch { } }
                    if (_queue.Count >= QueueCap) { _queue.Dequeue(); _droppedTotal++; _droppedUnreported++; }
                    _queue.Enqueue(line);
                }
                ReportDrops();
            }
            catch (Exception e)
            {
                try { Debug.LogWarning($"[StudyLog] event dropped: {e.Message}"); } catch { }
            }
        }

        /// <summary>Build a flat JSON object from alternating key/value pairs —
        /// <c>Kv("piece", pieceId, "count", 3)</c> → <c>{"piece":"3001","count":3}</c>. Returns null when
        /// empty. string/bool/int/long/float/double serialize natively; anything else (incl. enums) as an
        /// escaped ToString() string. Never throws.</summary>
        public static string Kv(params object[] pairs)
        {
            if (pairs == null || pairs.Length < 2) return null;
            try
            {
                var sb = new StringBuilder(64);
                sb.Append('{');
                bool first = true;
                for (int i = 0; i + 1 < pairs.Length; i += 2)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append('"');
                    AppendEscaped(sb, pairs[i]?.ToString() ?? "");
                    sb.Append("\":");
                    AppendJsonValue(sb, pairs[i + 1]);
                }
                sb.Append('}');
                return sb.ToString();
            }
            catch { return null; }
        }

        /// <summary>Flush the JSONL file to disk (pause / teardown). AutoFlush already flushes per line,
        /// so this is belt-and-braces.</summary>
        public static void Flush()
        {
            lock (_lock) { try { _file?.Flush(); } catch { } }
        }

        // ─────────────────────── upload-queue access (StudyLoggerView) ───────────────────────

        /// <summary>Move up to <paramref name="max"/> of the OLDEST queued events into
        /// <paramref name="buffer"/> and hold them in an in-flight list until
        /// <see cref="ConfirmUploaded"/> (server accepted) or <see cref="AbortBatch"/> (send failed).
        /// Moving (not copying) means an overflow drop during the upload can never desync what
        /// ConfirmUploaded removes from what was actually sent — the old count-based confirm silently
        /// discarded never-uploaded events whenever the queue overflowed mid-upload. A stale in-flight
        /// batch whose outcome never arrived (app pause killed the callback) is requeued here first.
        /// Returns the count moved.</summary>
        public static int FillBatch(List<string> buffer, int max)
        {
            buffer.Clear();
            lock (_lock)
            {
                RequeueInFlightLocked();
                while (buffer.Count < max && _queue.Count > 0)
                {
                    string e = _queue.Dequeue();
                    buffer.Add(e);
                    _inFlight.Add(e);
                }
            }
            return buffer.Count;
        }

        /// <summary>Discard the in-flight batch after the server confirmed the upload.</summary>
        public static void ConfirmUploaded()
        {
            lock (_lock) _inFlight.Clear();
        }

        /// <summary>Put the in-flight batch back at the FRONT of the queue after a failed upload.</summary>
        public static void AbortBatch()
        {
            lock (_lock) RequeueInFlightLocked();
        }

        static readonly List<string> _inFlight = new List<string>();

        static void RequeueInFlightLocked()
        {
            if (_inFlight.Count == 0) return;
            // In-flight events are older than everything queued — prepend to keep chronological order.
            if (_queue.Count > 0)
            {
                _inFlight.AddRange(_queue);
                _queue.Clear();
            }
            foreach (string e in _inFlight) _queue.Enqueue(e);
            _inFlight.Clear();
            while (_queue.Count > QueueCap) { _queue.Dequeue(); _droppedTotal++; _droppedUnreported++; }
        }

        // ─────────────────────── JSON building ───────────────────────

        internal static void AppendJsonValue(StringBuilder sb, object value)
        {
            switch (value)
            {
                case null:     sb.Append("null"); return;
                case bool b:   sb.Append(b ? "true" : "false"); return;
                case int i:    sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case long l:   sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case float f:
                    if (float.IsNaN(f) || float.IsInfinity(f)) sb.Append("null");
                    else sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                    return;
                case double d:
                    if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                    else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    return;
                default:
                    sb.Append('"');
                    AppendEscaped(sb, value.ToString());
                    sb.Append('"');
                    return;
            }
        }

        internal static void AppendEscaped(StringBuilder sb, string s)
        {
            if (s == null) return;
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"':  sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b");  break;
                    case '\f': sb.Append("\\f");  break;
                    case '\n': sb.Append("\\n");  break;
                    case '\r': sb.Append("\\r");  break;
                    case '\t': sb.Append("\\t");  break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
        }

        static void AppendStringField(StringBuilder sb, string name, string value)
        {
            sb.Append(",\"").Append(name).Append("\":");
            if (value == null) { sb.Append("null"); return; }
            sb.Append('"');
            AppendEscaped(sb, value);
            sb.Append('"');
        }

        static void ReportDrops()
        {
            int n, total;
            lock (_lock)
            {
                if (_droppedUnreported == 0 || _reportingDrops) return;
                _reportingDrops = true;
                n = _droppedUnreported;
                _droppedUnreported = 0;
                total = _droppedTotal;
            }
            try { Event("sys/log_drops", "auto", Kv("dropped", n, "total_dropped", total)); }
            finally { lock (_lock) _reportingDrops = false; }
        }

        // ─────────────────────── file recording (mirrors DebugLog) ───────────────────────

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void InitFileLogging()
        {
            // Main thread, before the first scene — the only safe place to read persistentDataPath.
            // (UnityEngine.Application spelled out — the sibling Lego.Application namespace shadows it here.)
            try
            {
                LogDirectory = Path.Combine(UnityEngine.Application.persistentDataPath, "StudyLogs");
                Directory.CreateDirectory(LogDirectory);
                CurrentFile = Path.Combine(LogDirectory, $"study_{DateTime.Now:yyyyMMdd_HHmmss}.jsonl");
                _file = new StreamWriter(CurrentFile, append: true) { AutoFlush = true };
                UnityEngine.Application.quitting += CloseFile;
                Debug.Log($"[StudyLog] study events → {CurrentFile}");
            }
            catch (Exception e)
            {
                _fileEnabled = false;
                Debug.LogWarning($"[StudyLog] file logging disabled: {e.Message}");
            }
        }

        static void CloseFile()
        {
            lock (_lock)
            {
                try { _file?.Flush(); _file?.Dispose(); } catch { }
                _file = null;
                _fileEnabled = false;
            }
        }
    }
}
