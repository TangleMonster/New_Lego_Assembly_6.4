using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Lego.Composition;
using Lego.Core.Messaging;
using UnityEngine;
using UnityEngine.Networking;

namespace Lego.Study
{
    /// <summary>
    /// Frontier-clock stuck detection for the study protocol. Tracks the ADVANCE FRONTIER F — the nav stop
    /// the participant is currently blocked on — rather than the currently viewed step: browsing ahead or
    /// back to hunt for clues does NOT pause F's clock (that time IS part of being stuck; pilots showed
    /// flipping ahead is the typical stuck symptom). Only a CONFIRMED advance moves F: navigating past F
    /// and not returning to ≤F within the confirm window, or a successful verify (the strongest
    /// true-progress signal, which also restarts the clock in place when no excursion is pending).
    ///
    /// At <c>bell_s</c> of frontier dwell a soft in-headset chime plays — framed to the participant as a
    /// routine "you can ask the system / use verify" reminder. The experimenter-side escalation (alarm at
    /// <c>alarm_s</c>, earliest takeover at <c>takeover_s</c>) lives on the server's /monitor page, which
    /// this component feeds with best-effort state snapshots (POST /monitor/state); the device is the
    /// timing authority and keeps working with zero network dependency. Every protocol transition is also
    /// written to the local study JSONL via <see cref="StudyLog"/> (and thus batch-uploaded for free).
    ///
    /// Self-bootstrapping like <see cref="StudyTelemetry"/> — zero scene wiring. Parameters are code
    /// defaults overridable by <c>persistentDataPath/frontier_clock.json</c> (adb push, no rebuild):
    /// <c>{"bell_s":90,"alarm_s":135,"takeover_s":165,"confirm_s":30,"heartbeat_s":2,"volume":0.8,"enabled":true}</c>
    /// </summary>
    public sealed class FrontierClock : MonoBehaviour
    {
        const string ConfigFileName = "frontier_clock.json";
        const float PostMinIntervalSeconds = 0.4f;   // coalesce rapid nav flips into one snapshot
        const int TrailCapacity = 20;

        [Serializable]
        class Config
        {
            public bool  enabled     = true;
            public float bell_s      = 90f;    // first in-headset chime (≈ skilled-user frontier P95; interim 2026-07-15)
            public float alarm_s     = 135f;   // experimenter-side alarm (= bell + 15s VLM reply + 30s act)
            public float takeover_s  = 165f;   // earliest-takeover marker (= alarm + 30s observation)
            public float confirm_s   = 30f;    // forward nav not returning to ≤F for this long = confirmed advance
            public float heartbeat_s = 2f;     // monitor snapshot period when nothing else fires
            public float volume      = 0.8f;
            public bool  session_only = true;  // stuck protocol (clock/bell/alarm) runs only during an active session
            // English chat-panel reminder posted with the first bell (empty = no chat message, sound only).
            public string bell_chat_text = "Reminder: you can ask the AI assistant for help, or use Verify to check your progress.";
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (FindAnyObjectByType<FrontierClock>() != null) return;
            var go = new GameObject("[FrontierClock]");
            DontDestroyOnLoad(go);
            go.AddComponent<FrontierClock>();
        }

        readonly Config _cfg = new Config();

        IDisposable _stepSub, _resultSub, _verifySub, _modelSub;
        VoiceController _voice;

        // Frontier state. Times are realtimeSinceStartupAsDouble seconds (same base as StudyLog "tm").
        bool   _hasFrontier;
        int    _frontierIndex;
        string _frontierLabel = "";
        string _frontierNode = "";
        double _frontierSince;
        bool   _pending;          // an excursion past F is awaiting its confirm window
        double _pendingSince;     // when the participant left F going forward (becomes the new F's clock start)
        bool   _belled;           // one chime per frontier episode
        bool   _bellDeferred;     // chime came due mid-recording — play when the mic closes

        // Currently viewed nav stop (may differ from F while browsing).
        int    _currentIndex;
        string _currentLabel = "";
        string _currentNode = "";
        double _lastNavAt;

        bool   _recording;
        int    _verifyStatus;     // VerifyStateChanged.Status (Idle=0..Failed=4)
        bool   _lastVerifyOk;
        double _lastVerifyAt;

        // Monitor bookkeeping: cumulative dwell per nav stop + recent trajectory, device-computed.
        readonly Dictionary<string, double> _dwellByLabel = new Dictionary<string, double>();
        readonly List<string> _trail = new List<string>(TrailCapacity);

        string _postKind;         // pending snapshot kind; higher rank overrides lower until sent
        double _lastPostAt;

        // Session gate for the stuck protocol. Two sources, fresher wins: the /monitor/state response's
        // session_active flag (~2 s heartbeat; ends the clock promptly when the experimenter ends the
        // session from the page) and the 10-30 s StudySession poll (the offline fallback — a network
        // drop MID-session keeps the last known Active=true, so the bell still works offline).
        bool   _remoteSessionActive;
        double _remoteSessionAt = double.NegativeInfinity;
        bool   _gate;             // last applied gate state (for transition detection)

        bool GateActive
        {
            get
            {
                if (!_cfg.session_only) return true;
                bool remoteFresh = Time.realtimeSinceStartupAsDouble - _remoteSessionAt < 10.0;
                return remoteFresh ? _remoteSessionActive : StudySession.Active;
            }
        }

        AudioSource _audio;
        AudioClip _bellClip;
        Lego.Presentation.ChatPanelView _chat;   // cached; the bell posts a reminder here

        void Awake()
        {
            LoadConfig();
            StudyLog.Event("stuck/config", "auto", StudyLog.Kv(
                "enabled", _cfg.enabled, "bell_s", _cfg.bell_s, "alarm_s", _cfg.alarm_s,
                "takeover_s", _cfg.takeover_s, "confirm_s", _cfg.confirm_s));
        }

        void LoadConfig()
        {
            try
            {
                string path = Path.Combine(UnityEngine.Application.persistentDataPath, ConfigFileName);
                if (File.Exists(path)) JsonUtility.FromJsonOverwrite(File.ReadAllText(path), _cfg);
            }
            catch (Exception e) { Debug.LogWarning($"[FrontierClock] config load failed, using defaults: {e.Message}"); }
        }

        void Update()
        {
            EnsureSubscriptions();
            if (!_cfg.enabled) return;
            double now = Time.realtimeSinceStartupAsDouble;

            // Session gate transitions: ON = a fresh clock from the CURRENT step (setup time before the
            // session never counts); OFF = drop pending/bell state so nothing rings during breaks.
            bool gate = GateActive;
            if (gate != _gate)
            {
                _gate = gate;
                if (gate && _hasFrontier) SetFrontier(_currentIndex, _currentLabel, _currentNode, now);
                else { _pending = false; _belled = false; _bellDeferred = false; }
                StudyLog.Event("stuck/gate", "auto", StudyLog.Kv("active", gate));
                SetDirty("verify");
            }

            if (gate)
            {
                if (_pending && now - _pendingSince >= _cfg.confirm_s) ConfirmAdvance("window", now);

                if (_hasFrontier && !_belled && now - _frontierSince >= _cfg.bell_s)
                {
                    _belled = true;
                    if (_recording) _bellDeferred = true;   // don't ring into the participant's utterance
                    else PlayBell(now, wasDeferred: false);
                }
                if (_bellDeferred && !_recording)
                {
                    _bellDeferred = false;
                    PlayBell(now, wasDeferred: true);
                }
            }

            MaybePost(now);
        }

        /// <summary>CompositionRoot.Active can be null for the first frames (scene-load order) — retry each
        /// frame until the subscriptions land, same pattern as PiecePreviewTray/ExplodedModeIndicator.</summary>
        void EnsureSubscriptions()
        {
            CompositionRoot app = CompositionRoot.Active;
            if (app != null && _stepSub == null)
            {
                _stepSub   = app.Subscribe<StepChanged>(OnStep);
                _resultSub = app.Subscribe<PlacementResult>(OnPlacementResult);
                _verifySub = app.Subscribe<VerifyStateChanged>(e => { _verifyStatus = e.Status; SetDirty("verify"); });
                _modelSub  = app.Subscribe<ModelSwitched>(_ => ResetAll());
                if (app.TryGetLastStep(out StepChanged last)) OnStep(last);
            }
            if (_voice == null)
            {
                _voice = FindAnyObjectByType<VoiceController>();
                if (_voice != null) _voice.DictationStatusChanged += OnDictation;
            }
        }

        // ─────────────────────── frontier logic ───────────────────────

        void OnStep(StepChanged sc)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            // StudyLoggerView updates the breadcrumb in the publish hook, BEFORE subscribers run — already new here.
            string label = string.IsNullOrEmpty(StudyLog.CurrentStep) ? sc.Index.ToString() : StudyLog.CurrentStep;

            if (_currentLabel.Length > 0 && _lastNavAt > 0)
            {
                _dwellByLabel.TryGetValue(_currentLabel, out double d);
                _dwellByLabel[_currentLabel] = d + (now - _lastNavAt);
            }
            _currentIndex = sc.Index;
            _currentLabel = label;
            // Scene-node name for the official-manual step mapping (flat steps have an empty SubNode —
            // derive the top-level node name the same way the mapping table spells it: "step_04").
            _currentNode = string.IsNullOrEmpty(sc.SubNode)
                ? "step_" + sc.ServerStep.ToString("00", CultureInfo.InvariantCulture)
                : sc.SubNode;
            _lastNavAt = now;
            if (_trail.Count >= TrailCapacity) _trail.RemoveAt(0);
            _trail.Add(label + "@" + now.ToString("F1", CultureInfo.InvariantCulture));

            if (sc.IsInitialSync || !_hasFrontier)
            {
                SetFrontier(sc.Index, label, _currentNode, now);
            }
            else if (sc.Index <= _frontierIndex)
            {
                _pending = false;   // returned to (or behind) the frontier — the excursion was a look-around
            }
            else if (!_pending)
            {
                _pending = true;    // left F going forward; the confirm window runs from this departure
                _pendingSince = now;
            }
            SetDirty("nav");
        }

        void OnPlacementResult(PlacementResult r)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            _lastVerifyOk = r.WrongPieces == null || r.WrongPieces.Length == 0;
            _lastVerifyAt = now;
            if (_lastVerifyOk)
            {
                if (_pending) ConfirmAdvance("verify", now);
                else if (_hasFrontier)
                {
                    // Verified correct while AT the frontier — proven progress; restart the dwell clock in place.
                    StudyLog.Event("stuck/frontier_verify_reset", "auto",
                        StudyLog.Kv("dwell_s", Math.Round(now - _frontierSince, 1)));
                    _frontierSince = now;
                    _belled = false;
                    _bellDeferred = false;
                }
            }
            SetDirty("verify");
        }

        void ConfirmAdvance(string reason, double now)
        {
            string from = _frontierLabel;
            double dwell = (_pending ? _pendingSince : now) - _frontierSince;
            // The new frontier became "the step being worked on" the moment the participant left the old one.
            SetFrontier(_currentIndex, _currentLabel, _currentNode, _pending ? _pendingSince : now);
            StudyLog.Event("stuck/frontier_advance", "auto", StudyLog.Kv(
                "from", from, "to", _frontierLabel, "dwell_s", Math.Round(dwell, 1), "reason", reason));
            SetDirty("advance");
        }

        void SetFrontier(int index, string label, string node, double since)
        {
            _hasFrontier   = true;
            _frontierIndex = index;
            _frontierLabel = label;
            _frontierNode  = node;
            _frontierSince = since;
            _pending       = false;
            _belled        = false;
            _bellDeferred  = false;
        }

        void ResetAll()
        {
            // Model switch republishes a fresh StepChanged, which re-seeds the frontier.
            _hasFrontier = false;
            _pending = false;
            _belled = false;
            _bellDeferred = false;
            _dwellByLabel.Clear();
            _trail.Clear();
            _currentLabel = "";
            _currentNode = "";
            _frontierNode = "";
            _lastNavAt = 0;
            SetDirty("advance");
        }

        void OnDictation(VoiceController.DictationStatus s)
        {
            bool rec = s == VoiceController.DictationStatus.Recording;
            if (rec == _recording) return;
            _recording = rec;
            SetDirty("voice");
        }

        // ─────────────────────── bell ───────────────────────

        void PlayBell(double now, bool wasDeferred)
        {
            EnsureAudio();
            if (_audio != null && _bellClip != null) _audio.PlayOneShot(_bellClip, _cfg.volume);

            // The bell's participant-facing meaning is "routine reminder you can ask the system / verify" —
            // reinforce it with an English line in the chat panel (ShowSystemNotice no-ops if a VLM call is
            // already in flight, so it never interrupts someone already using the assistant).
            bool posted = false;
            if (!string.IsNullOrEmpty(_cfg.bell_chat_text))
            {
                if (_chat == null) _chat = FindAnyObjectByType<Lego.Presentation.ChatPanelView>();
                if (_chat != null) { _chat.ShowSystemNotice(_cfg.bell_chat_text); posted = true; }
            }

            StudyLog.Event("stuck/bell", "auto", StudyLog.Kv(
                "dwell_s", Math.Round(now - _frontierSince, 1), "deferred", wasDeferred, "chat_posted", posted));
            SetDirty("bell");
        }

        void EnsureAudio()
        {
            if (_audio != null) return;
            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;   // 2D — plays through the headset regardless of head pose
            _audio.loop = false;
            _bellClip = BuildBellClip();
        }

        /// <summary>A single soft bell strike (880 Hz + octave overtone, exponential decay) — deliberately a
        /// different timbre from the app's short two-note voice earcons, per protocol. Synthesized like
        /// VoiceController.BuildCue so no audio asset ships.</summary>
        static AudioClip BuildBellClip()
        {
            const int sr = 44100;
            const float dur = 0.9f;
            int n = (int)(sr * dur);
            var data = new float[n];
            float attack = 0.005f * sr;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)sr;
                float env = Mathf.Min(1f, i / attack) * Mathf.Exp(-4.5f * t);
                data[i] = (Mathf.Sin(2f * Mathf.PI * 880f * t) * 0.72f
                         + Mathf.Sin(2f * Mathf.PI * 1760f * t) * 0.22f) * env;
            }
            var clip = AudioClip.Create("frontier_bell", n, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }

        // ─────────────────────── monitor snapshots (best-effort mirror) ───────────────────────

        static int Rank(string kind) => kind switch
        {
            "bell" => 4, "advance" => 4, "verify" => 3, "voice" => 2, "nav" => 1, _ => 0
        };

        void SetDirty(string kind)
        {
            if (Rank(kind) >= Rank(_postKind)) _postKind = kind;
        }

        void MaybePost(double now)
        {
            CompositionRoot app = CompositionRoot.Active;
            ServerConfig server = app != null ? app.ServerEndpoint : null;
            if (server == null) return;
            bool due = _postKind != null ? now - _lastPostAt >= PostMinIntervalSeconds
                                         : now - _lastPostAt >= _cfg.heartbeat_s;
            if (!due) return;
            string kind = _postKind ?? "heartbeat";
            _postKind = null;
            _lastPostAt = now;
            PostSnapshot(server.HttpUrl + "/monitor/state", BuildSnapshot(kind, now, app));
        }

        string BuildSnapshot(string kind, double now, CompositionRoot app)
        {
            return StudyLog.Kv(
                "kind", kind,
                "tm", Math.Round(now, 3),
                "sid", StudySession.SessionId,
                "pid", StudySession.ParticipantId,
                "cond", StudySession.Condition,
                "model", app != null ? app.ActiveModelIndex : -1,
                "model_id", app != null ? app.ActiveServerModelId : null,
                "set", app != null && app.BaselineModeOn ? "B" : "A",
                "exp", _expRunning,
                "cur", _currentLabel,
                "cur_i", _currentIndex,
                "cur_node", _currentNode,
                "frontier", _frontierLabel,
                "frontier_i", _frontierIndex,
                "frontier_node", _frontierNode,
                "protocol", _gate,
                "dwell_s", _gate && _hasFrontier ? Math.Round(now - _frontierSince, 1) : 0.0,
                "pending", _pending,
                "belled", _belled,
                "rec", _recording,
                "verify_status", _verifyStatus,
                "verify_ok", _lastVerifyOk,
                "verify_age_s", _lastVerifyAt > 0 ? Math.Round(now - _lastVerifyAt, 1) : -1.0,
                "bell_s", _cfg.bell_s,
                "alarm_s", _cfg.alarm_s,
                "takeover_s", _cfg.takeover_s,
                "trail", string.Join("|", _trail),
                "dwell_top", DwellTop(now));
        }

        /// <summary>Current stop (with its live span folded in) plus the 7 largest accumulated dwells —
        /// "label=seconds" pairs joined with ";" so the whole snapshot stays one flat JSON object.</summary>
        string DwellTop(double now)
        {
            var pairs = new List<KeyValuePair<string, double>>(_dwellByLabel.Count + 1);
            foreach (var kv in _dwellByLabel)
            {
                double d = kv.Value;
                if (kv.Key == _currentLabel && _lastNavAt > 0) d += now - _lastNavAt;
                pairs.Add(new KeyValuePair<string, double>(kv.Key, d));
            }
            if (!_dwellByLabel.ContainsKey(_currentLabel) && _currentLabel.Length > 0 && _lastNavAt > 0)
                pairs.Add(new KeyValuePair<string, double>(_currentLabel, now - _lastNavAt));
            pairs.Sort((a, b) => b.Value.CompareTo(a.Value));

            var sb = new StringBuilder(96);
            int count = Math.Min(8, pairs.Count);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(';');
                sb.Append(pairs[i].Key).Append('=')
                  .Append(pairs[i].Value.ToString("F1", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>Best-effort snapshot POST. The response doubles as the experimenter's REMOTE-CONTROL
        /// channel: /monitor/state replies with any nav commands queued from the /monitor page
        /// ({"ok":true,"cmds":[{"op":"next"},{"op":"jump","step":41}]}), which we dispatch onto the bus.
        /// Piggybacking on the ≤2 s heartbeat means no reverse connection to the device is ever needed.</summary>
        void PostSnapshot(string url, string json)
        {
            try
            {
                var req = new UnityWebRequest(url, "POST")
                {
                    uploadHandler   = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json)),
                    downloadHandler = new DownloadHandlerBuffer(),
                    timeout         = 5
                };
                req.SetRequestHeader("Content-Type", "application/json");
                // completed callbacks run on the main thread — publishing onto the bus here is safe.
                req.SendWebRequest().completed += _ =>
                {
                    try
                    {
                        if (req.result == UnityWebRequest.Result.Success)
                            DispatchRemoteCommands(req.downloadHandler.text);
                    }
                    catch { /* remote control is best-effort */ }
                    finally { req.Dispose(); }
                };
            }
            catch { /* the mirror is best-effort; the local JSONL is the truth source */ }
        }

        bool _expRunning;

        /// <summary>Remote replacement for the in-headset Start-Experiment panel (now hidden): write the
        /// same session/experiment_start|stop marker, tagged with the active model + set, src:"remote".
        /// Explicit start/stop (not a toggle) so a repeated click is a no-op instead of a double mark.</summary>
        void MarkExperiment(bool running, CompositionRoot app)
        {
            if (running == _expRunning) return;
            _expRunning = running;
            int model = app != null ? app.ActiveModelIndex + 1 : 0;
            string set = app != null && app.BaselineModeOn ? "B" : "A";
            StudyLog.Event(running ? "session/experiment_start" : "session/experiment_stop",
                           "remote", StudyLog.Kv("running", running, "model", model, "set", set));
            SetDirty("verify");   // rank-3: push the new exp state to the monitor promptly
        }

        [Serializable] class RemoteCmd { public string op; public int step; }
        [Serializable] class RemoteCmdResponse { public RemoteCmd[] cmds; public bool session_active; }

        void DispatchRemoteCommands(string body)
        {
            if (string.IsNullOrEmpty(body)) return;
            // Guard on field presence so an OLD server (no session_active in the response) can never
            // gate the protocol off mid-session — we just fall back to the StudySession poll.
            bool hasSession = body.IndexOf("\"session_active\"", StringComparison.Ordinal) >= 0;
            bool hasCmds = body.IndexOf("\"cmds\"", StringComparison.Ordinal) >= 0;
            if (!hasSession && !hasCmds) return;
            RemoteCmdResponse resp;
            try { resp = JsonUtility.FromJson<RemoteCmdResponse>(body); } catch { return; }
            if (resp == null) return;
            if (hasSession)
            {
                _remoteSessionActive = resp.session_active;
                _remoteSessionAt = Time.realtimeSinceStartupAsDouble;
            }
            if (resp.cmds == null || resp.cmds.Length == 0) return;
            CompositionRoot app = CompositionRoot.Active;
            if (app == null) return;
            foreach (RemoteCmd c in resp.cmds)
            {
                if (c == null || string.IsNullOrEmpty(c.op)) continue;
                using (StudyInput.With(StudySource.Remote))   // study log tags these src:"remote"
                {
                    switch (c.op)
                    {
                        case "next":  app.Send(new NextStepCommand()); break;
                        case "prev":  app.Send(new PrevStepCommand()); break;
                        case "jump":  app.Send(new JumpToServerStepCommand(c.step)); break;
                        case "model": app.Send(new SwitchModelCommand(c.step - 1)); break;      // wire is 1-based
                        case "set":   app.Send(new SetBaselineModeCommand(c.step == 1)); break; // 1 = Set B
                        case "exp":   MarkExperiment(c.step == 1, app); break;
                    }
                }
            }
        }

        void OnDestroy()
        {
            _stepSub?.Dispose();
            _resultSub?.Dispose();
            _verifySub?.Dispose();
            _modelSub?.Dispose();
            if (_voice != null) _voice.DictationStatusChanged -= OnDictation;
        }
    }
}
