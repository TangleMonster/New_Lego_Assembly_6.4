using System;
using System.IO;
using UnityEngine;

/// <summary>
/// Central debug event hub. Producers (capture / upload / provider) publish
/// here; the DebugMonitor UI subscribes. Every call is a no-op when nothing is
/// listening, so it is safe to leave the publish calls in shipping code.
///
/// This is the single point all "what is being transmitted" data flows through,
/// so the whole debug surface is driven by one set of scripts (DebugLog +
/// DebugMonitor).
///
/// FILE RECORDING: in addition to the in-headset panel events, every line /
/// request / response is mirrored to disk under
/// <c>Application.persistentDataPath/PipelineLogs</c>:
///   • <c>session_&lt;stamp&gt;.log</c> — everything, the whole play session.
///   • <c>run_&lt;stamp&gt;_&lt;label&gt;.log</c> — one file per pipeline run,
///     delimited by <see cref="BeginRun"/> / <see cref="EndRun"/>.
/// Writes are AutoFlush so a mid-run headset freeze still leaves a complete trace.
/// On Quest: Android/data/&lt;package&gt;/files/PipelineLogs. In Editor:
/// %userprofile%/AppData/LocalLow/&lt;company&gt;/&lt;product&gt;/PipelineLogs.
/// </summary>
public static class DebugLog
{
    /// <summary>PCA camera frame that was just captured (uploaded to the VLM).</summary>
    public static event Action<Texture2D> CameraFrame;
    /// <summary>Composited metacam screenshot pulled from the server.</summary>
    public static event Action<Texture2D> Screenshot;
    /// <summary>Cropped (or full) frame returned by /crop-test, with its X-Crop-Meta string.</summary>
    public static event Action<Texture2D, string> Crop;
    /// <summary>A timestamped status / transmission log line.</summary>
    public static event Action<string> Line;
    /// <summary>Raw outgoing WebSocket request JSON.</summary>
    public static event Action<string> Request;
    /// <summary>Raw incoming WebSocket response JSON.</summary>
    public static event Action<string> Response;

    // ─────────────────────── Event Emitters ───────────────────────

    public static void EmitCameraFrame(Texture2D t)
    {
        if (t == null) return;
        CameraFrame?.Invoke(t);
        WriteFile("IMG", $"camera frame {t.width}x{t.height}");
    }

    public static void EmitScreenshot(Texture2D t)
    {
        if (t == null) return;
        Screenshot?.Invoke(t);
        WriteFile("IMG", $"screenshot {t.width}x{t.height}");
    }

    public static void EmitCrop(Texture2D t, string meta)
    {
        if (t == null) return;
        Crop?.Invoke(t, meta);
        WriteFile("IMG", $"crop {t.width}x{t.height} {meta}");
    }

    public static void Log(string msg)
    {
        Line?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");
        WriteFile("LOG", msg);
    }

    public static void EmitRequest(string json)
    {
        Request?.Invoke(json);
        WriteFile("REQ", json);
    }

    public static void EmitResponse(string json)
    {
        Response?.Invoke(json);
        WriteFile("RESP", json);
    }

    // ─────────────────────── File Recording ───────────────────────

    private static readonly object _ioLock = new();
    private static string       _logDir;
    private static StreamWriter _master;   // every line, whole session
    private static StreamWriter _run;      // current run only (null between runs)
    private static DateTime     _runStart;
    private static string       _runLabel;
    private static bool         _fileEnabled = true;

    /// <summary>Folder all log files are written to (null if file logging failed to init).</summary>
    public static string LogDirectory => _logDir;
    /// <summary>Path of the per-run file currently being written, or null between runs.</summary>
    public static string CurrentRunFile { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InitFileLogging()
    {
        // Runs on the main thread before the first scene loads, so accessing
        // Application.persistentDataPath here is safe (it must not be read off-thread).
        try
        {
            _logDir = Path.Combine(Application.persistentDataPath, "PipelineLogs");
            Directory.CreateDirectory(_logDir);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            _master = new StreamWriter(Path.Combine(_logDir, $"session_{stamp}.log"), append: true)
            { AutoFlush = true };
            _master.WriteLine($"==== SESSION START {DateTime.Now:yyyy-MM-dd HH:mm:ss} ====");
            _master.WriteLine($"persistentDataPath: {Application.persistentDataPath}");
            _master.WriteLine($"platform: {Application.platform}  unity: {Application.unityVersion}");

            Application.quitting += CloseFiles;
            Debug.Log($"[DebugLog] pipeline logs → {_logDir}");
        }
        catch (Exception e)
        {
            _fileEnabled = false;
            Debug.LogWarning($"[DebugLog] file logging disabled: {e.Message}");
        }
    }

    /// <summary>
    /// Open a fresh per-run log file and stamp a header. Any previously-open run is
    /// closed first. Call at the start of a pipeline round-trip (e.g. VerifyPlacement).
    /// </summary>
    public static void BeginRun(string label)
    {
        lock (_ioLock)
        {
            EndRunInternal("superseded by a new run");
            _runStart = DateTime.Now;
            _runLabel = string.IsNullOrEmpty(label) ? "run" : label;
            if (!_fileEnabled) return;
            try
            {
                string stamp = _runStart.ToString("yyyyMMdd_HHmmss");
                CurrentRunFile = Path.Combine(_logDir, $"run_{stamp}_{Sanitize(_runLabel)}.log");
                _run = new StreamWriter(CurrentRunFile, append: false) { AutoFlush = true };
                string header = $"==== RUN '{_runLabel}' START {_runStart:yyyy-MM-dd HH:mm:ss.fff} ====";
                _run.WriteLine(header);
                _master?.WriteLine();
                _master?.WriteLine(header);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[DebugLog] BeginRun failed: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Close the current per-run file with a footer (total duration + optional summary). IDEMPOTENT: if no run is
    /// open (already ended, or never begun) this is a no-op — callers may safely double-close a run. VerificationModule
    /// relies on this to finalize a verify from either OnResult or an Idle state change without risking a duplicate footer.
    /// </summary>
    public static void EndRun(string summary = null)
    {
        lock (_ioLock) EndRunInternal(summary);
    }

    private static void EndRunInternal(string summary)
    {
        if (_run == null) { _runLabel = null; return; }   // idempotent: no open run → nothing to close
        double secs = (DateTime.Now - _runStart).TotalSeconds;
        string footer = $"==== RUN '{_runLabel}' END ({secs:F2}s)"
                      + (string.IsNullOrEmpty(summary) ? "" : $" — {summary}") + " ====";
        try { _run.WriteLine(footer); _run.Flush(); _run.Dispose(); } catch { }
        _run = null;
        _runLabel = null;
        CurrentRunFile = null;
        _master?.WriteLine(footer);
    }

    private static void WriteFile(string kind, string text)
    {
        if (!_fileEnabled) return;
        lock (_ioLock)
        {
            if (_master == null && _run == null) return;
            string ts   = DateTime.Now.ToString("HH:mm:ss.fff");
            string rel  = _run != null ? $" [+{(DateTime.Now - _runStart).TotalSeconds,6:F2}s]" : "";
            string line = $"[{ts}]{rel} [{kind,-4}] {text}";
            _master?.WriteLine(line);
            _run?.WriteLine(line);
        }
    }

    private static void CloseFiles()
    {
        lock (_ioLock)
        {
            EndRunInternal("session quit");
            try { _master?.Flush(); _master?.Dispose(); } catch { }
            _master = null;
        }
    }

    private static string Sanitize(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return s.Replace(' ', '_');
    }
}
