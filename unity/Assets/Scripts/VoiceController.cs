using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
using TMPro;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Study;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

/// <summary>
/// Voice recognition + command control. Records microphone audio, sends it to the
/// server's <c>/transcribe</c> endpoint (local faster-whisper), and surfaces the
/// recognised text + detected command on the debug panel's Response surface
/// (through <see cref="DebugLog"/>, so no extra panel wiring is needed).
///
/// Two modes, switched with the mode button:
///   • Passive — press the talk button to start listening, press again to stop
///     and send. The AI judges the command from that single utterance.
///   • Active  — continuously listens to the microphone; an energy-based VAD
///     slices out each spoken utterance and sends it automatically.
///
/// Output:
///   • DebugLog.EmitResponse(json)  → Response panel (the raw server reply)
///   • DebugLog.Log(...)            → Transmission log (status + heard text/command)
///
/// Setup: drop on a GameObject, assign ServerConfig + the two buttons (and their
/// labels / a status TMP_Text), then add the buttons to the debug panel.
/// </summary>
public class VoiceController : MonoBehaviour
{
    public enum ListenMode { Passive, Active }

    /// <summary>Continuous state of the always-on listener, for an external indicator (color/label).
    /// Disabled = global listening off; Asleep = waiting for the wake word; Awake = armed, listening for a
    /// command; Hearing = capturing speech; Transcribing = local ASR upload in flight; Working = the assistant
    /// is thinking (a VLM verify/chat round-trip). Transcribing and Working are split so a quick local
    /// transcription doesn't wear the slow "Thinking…" badge.</summary>
    public enum VoicePhase { Disabled, Asleep, Awake, Hearing, Working, Transcribing }

    /// <summary>One-shot moments worth a beep / flash: the wake word landed, a command was accepted,
    /// an utterance was ignored (not addressed), or something failed. RecordStart/RecordStop bracket a
    /// tap-to-talk capture window (dictation or Passive push-to-talk): the rising ding says "speak now",
    /// the falling one says "got it, stopped" — Siri-style, so the user never guesses when to talk.</summary>
    public enum VoiceCue { Wake, Acted, Ignored, Error, RecordStart, RecordStop }

    [Header("Server")]
    [Tooltip("Shared server address. Create via Assets -> Create -> Lego -> Server Config.")]
    [SerializeField] private ServerConfig serverConfig;
    [SerializeField] private int timeoutSeconds = 30;
    [Tooltip("Language hint for Whisper. Empty = auto-detect. e.g. 'en', 'zh'. " +
             "Commands are English-only, so 'en' gives the most reliable recognition.")]
    [SerializeField] private string languageHint = "en";

    [Header("UI — Mode + Talk")]
    [Tooltip("Click to switch Passive <-> Active.")]
    [SerializeField] private Button modeButton;
    [SerializeField] private TMP_Text modeLabel;
    [Tooltip("Passive: click to start, click again to stop + send. " +
             "Active: click to start/stop the always-on listener.")]
    [SerializeField] private Button talkButton;
    [SerializeField] private TMP_Text talkLabel;
    [Tooltip("Short status line (recording / transcribing / idle).")]
    [SerializeField] private TMP_Text statusText;

    [Header("Microphone")]
    [Tooltip("Empty = default device.")]
    [SerializeField] private string microphoneDevice = "";
    [SerializeField] private int sampleRate = 16000;
    [Tooltip("Max length of a single passive recording (seconds).")]
    [SerializeField] private int maxPassiveSeconds = 15;

    [Header("Active mode VAD")]
    [Tooltip("RMS above this counts as speech.")]
    [SerializeField] private float speechThreshold = 0.018f;
    [Tooltip("Silence this long (seconds) ends an utterance. Kept above ~1s so a natural mid-command pause " +
             "doesn't slice the utterance early and drop you into transcription.")]
    [SerializeField] private float silenceHangSeconds = 1.2f;
    [Tooltip("Utterances shorter than this (seconds) are ignored.")]
    [SerializeField] private float minUtteranceSeconds = 0.35f;
    [Tooltip("Force-end an utterance after this long (seconds).")]
    [SerializeField] private float maxUtteranceSeconds = 12f;

    [Header("Wake word (Active mode, Siri-style)")]
    [Tooltip("Require the wake word before acting on a command. The active listener keeps " +
             "transcribing, but only utterances addressed to the wake word run — like \"Hey Siri\". " +
             "Passive (push-to-talk) mode ignores this; the button is the activation.")]
    [SerializeField] private bool requireWakeWord = true;
    [Tooltip("Wake word shown in the UI. Must match the server's WAKE_WORD env (default \"lego\").")]
    [SerializeField] private string wakeWord = "lego";
    [Tooltip("Stay awake this long (seconds) after the wake word so follow-up commands don't " +
             "need to repeat it. Each acted-on command resets the timer. 0 = strictly one-shot. " +
             "Keep >= maxUtteranceSeconds so a single long command can't outlive the window.")]
    [SerializeField] private float wakeWindowSeconds = 12f;

    [Header("Control (optional)")]
    [Tooltip("OFF = only print transcript + command. ON = also drive the assembly.")]
    [SerializeField] private bool executeCommands = false;
    [Tooltip("Transition fallback ONLY — assign the AssemblyStepController here so voice commands still work " +
             "when no CompositionRoot is live (pre-migration scene). Once CompositionRoot drives the scene, " +
             "commands go through the bus and this is ignored. Remove in Phase 7.")]
    [SerializeField] private AssemblyStepController assemblyController;

    [Header("Startup")]
    [Tooltip("Boot straight into Active (always-on, wake-word) listening so \"lego check\" works " +
             "hands-free, instead of Passive push-to-talk. The wake word still gates every command.")]
    [SerializeField] private bool startInActiveMode = true;
    [Tooltip("Automatically begin the Active listener at startup (waits for mic permission). " +
             "Turn OFF if you'd rather press Start Listening once each session.")]
    [SerializeField] private bool autoStartListening = true;

    [Header("Audio cues")]
    [Tooltip("Play a short synthesized beep when the wake word lands, a command is accepted, or something " +
             "fails — so you can tell the voice fired without looking at any panel (hands-free).")]
    [SerializeField] private bool audioCues = true;
    [Tooltip("Volume of the audio cues (0–1).")]
    [SerializeField, Range(0f, 1f)] private float cueVolume = 0.6f;
    [Tooltip("Also beep on utterances that were heard but IGNORED (no wake word). Off by default — in an " +
             "always-on room this would beep at every stray sentence.")]
    [SerializeField] private bool cueOnIgnored = false;

    [Header("Mic level meter (volume visualizer)")]
    [Tooltip("Continuously sample microphone loudness into MicLevel (0–1) so visualizers like the voice level " +
             "sphere can track how loud you are. Sampled every frame the mic is live, in EVERY mode.")]
    [SerializeField] private bool trackMicLevel = true;
    [Tooltip("RMS that maps to MicLevel = 1 (full scale). Lower = more sensitive. Speech RMS runs from about " +
             "the speechThreshold (~0.02) up to ~0.2 when loud.")]
    [SerializeField] private float micLevelFullScaleRms = 0.2f;
    [Tooltip("Smoothing of the level meter — higher snaps faster to the current loudness.")]
    [SerializeField] private float micLevelSmoothing = 14f;

    [Serializable]
    private class TranscribeResponse
    {
        public bool   ok;
        public string transcript;
        public string language;
        public string intent;
        public string message_type;
        public string command;
        public string wake_word;
        public bool   wake_detected;
        public string command_text;
        public string error;
    }

    private ListenMode _mode = ListenMode.Passive;
    private bool       _busy;        // an upload is in flight
    private bool       _micActive;   // microphone is currently capturing
    private AudioClip  _clip;
    private string     _device;

    // Active-mode VAD state
    private int               _readHead;
    private readonly List<float> _utterance = new();
    private bool              _speaking;
    private float            _silenceTimer;

    // A completed utterance captured while a PRIOR upload was still in flight (_busy). Stashed here instead of
    // being dropped, and flushed by Upload() when that upload returns — so the tail of a fragmented command
    // ("lego" … then "next step" spoken before the wake reply came back) isn't silently lost. Only the most
    // recent is kept (no backlog).
    private float[] _pendingUtterance;
    private int     _pendingChannels;

    // Wake-word arming (Active mode). _awake = a recent wake word still lets
    // follow-up commands through until _awakeUntil (Time.time) elapses.
    private bool  _awake;
    private float _awakeUntil;
    // Armed-state snapshot latched when speech STARTS (ProcessChunk onset). HandleTranscript reads THIS instead
    // of recomputing _awake at completion, so a long follow-up command that began inside the wake window still
    // counts as addressed even if the window lapsed mid-utterance. Reset on StartActive/StopMic.
    private bool  _armedAtSpeechStart;

    // Dictation: plain transcript capture for a text field (chat / piece search). When set, a recording's
    // transcript is returned RAW via _onDictation instead of being parsed into an assembly command. Pauses
    // the always-on Active listener while dictating so there is a single mic owner, then resumes it.
    private bool           _dictation;
    private Action<string> _onDictation;
    private bool           _resumeActiveAfterDictation;
    private string         _dictationContext;   // "chat" / "piecelist", inferred from the callback's owner

    /// <summary>True while the microphone is capturing (any mode). Drives external button visuals.</summary>
    public bool IsRecording => _micActive;

    /// <summary>True while a TAP-TO-TALK capture window is open — a dictation (chat / search voice button)
    /// or a Passive push-to-talk recording. This is the "the mic is hot, speak now" window, as opposed to the
    /// always-on Active listener (which keeps the mic live permanently and is NOT a speak-now moment).
    /// Drives the recording waveform on <see cref="VoiceLevelSphere"/>.</summary>
    public bool IsCaptureWindowOpen => _micActive && (_dictation || _mode == ListenMode.Passive);

    /// <summary>True while a text-field DICTATION (chat / piece-search voice button) is capturing — as opposed
    /// to a spoken COMMAND (wake-word "lego …" in Active mode, or Passive push-to-talk). Lets a visualizer keep
    /// the centre model still during text input while still letting it react to spoken commands.</summary>
    public bool IsDictating => _micActive && _dictation;

    /// <summary>Fires when the microphone starts (true) / stops (false) capturing — for tap-to-toggle UI.</summary>
    public event Action<bool> RecordingChanged;

    // ─────────────────────── Public state for indicators / chat toggle ───────────────────────

    // Global "always-on" intent: the user wants the wake-word listener running. Distinct from _micActive
    // (which is briefly false during uploads / dictation) and from _mode — this is the on/off the chat
    // panel toggle drives. Defaults from the startup flags, finalised in Start().
    private bool _globalListening;

    /// <summary>True when the always-on (wake-word) listener is enabled. The chat panel toggle reads this
    /// to render ON/OFF; it stays true across the brief mic gaps during an upload.</summary>
    public bool IsGlobalListening => _globalListening;

    /// <summary>Fires when global listening is turned on/off — for the chat panel toggle label.</summary>
    public event Action<bool> GlobalListeningChanged;

    private VoicePhase _phase = VoicePhase.Disabled;

    /// <summary>Current listener phase (Disabled / Asleep / Awake / Hearing / Working).</summary>
    public VoicePhase Phase => _phase;

    /// <summary>Fires whenever <see cref="Phase"/> changes — drives the world-space indicator colour.</summary>
    public event Action<VoicePhase> PhaseChanged;

    // Smoothed microphone loudness (0–1), refreshed every frame the mic is live in ANY mode (see
    // UpdateMicLevel). Lets volume visualizers like VoiceLevelSphere track how loud you are without each one
    // re-opening the mic. 0 when the mic is off.
    private float _micLevel;

    /// <summary>Smoothed current microphone loudness in 0–1 (1 ≈ <c>micLevelFullScaleRms</c>), updated every
    /// frame while the mic is capturing in any mode; 0 when the mic is off. Drives volume visualizers.</summary>
    public float MicLevel => _micLevel;

    /// <summary>Fires on a one-shot moment (wake / acted / ignored / error) — drives the indicator flash.
    /// Audio cues are played internally; this lets an external indicator flash in sync.</summary>
    public event Action<VoiceCue> CueFired;

    /// <summary>Lifecycle of a text-field DICTATION (chat / search voice button), kept separate from the
    /// always-on command listener so a panel/indicator can show recording → transcribing → done without the
    /// active listener's own mic cycling muddying it.</summary>
    public enum DictationStatus { Recording, Transcribing, Done, Empty, Failed }

    /// <summary>Fires through a dictation's lifecycle. The transcript itself still arrives via the
    /// <see cref="ToggleDictation"/> callback; this is purely for UI feedback (button / indicator).</summary>
    public event Action<DictationStatus> DictationStatusChanged;

    // Self-contained audio: an AudioSource is added at runtime and the cue clips are synthesized, so no
    // scene wiring (or imported sound assets) are needed.
    private AudioSource _audio;
    private AudioClip   _wakeClip, _actedClip, _ignoredClip, _errorClip, _recStartClip, _recStopClip;

    // Mic pause while the assistant "thinks" (a VLM verify/chat round-trip is in flight). Driven by the
    // AssistantBusyChanged bus fact: pause the always-on listener when a VLM reply is awaited, resume when it
    // returns. A realtime safety cap force-resumes if the done-signal is ever lost, so the mic can't stick off.
    private bool        _pausedForVlm;
    private float       _vlmResumeDeadline;
    private IDisposable _busSub;
    private const float VlmPauseSafetySeconds = 90f;

    private void Start()
    {
        _device = string.IsNullOrEmpty(microphoneDevice) ? null : microphoneDevice;

#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            Permission.RequestUserPermission(Permission.Microphone);
#endif

        if (modeButton != null) modeButton.onClick.AddListener(SwitchMode);
        if (talkButton != null) talkButton.onClick.AddListener(ToggleTalk);

        EnsureAudio();

        // Default to Active wake-word listening so "lego check" is hands-free (hands are full of bricks).
        _mode = startInActiveMode ? ListenMode.Active : ListenMode.Passive;
        _globalListening = _mode == ListenMode.Active && autoStartListening;

        UpdateLabels();
        SetStatus(_globalListening ? "Idle" : "Voice off");
        SetPhase(_globalListening ? VoicePhase.Asleep : VoicePhase.Disabled);
        // Re-announce intent so a chat-panel toggle that subscribed before this ran picks up the initial state.
        GlobalListeningChanged?.Invoke(_globalListening);

        if (Microphone.devices == null || Microphone.devices.Length == 0)
            DebugLog.Log("Voice: no microphone device detected");

        if (_globalListening)
            StartCoroutine(AutoStartWhenReady());

        EnsureBusSubscription();
    }

    /// <summary>
    /// Begin the always-on Active listener once the mic is usable. On Quest the microphone
    /// permission is granted asynchronously, so wait (up to a few seconds) for permission + a
    /// device before starting — otherwise Microphone.Start would fail on the very first launch.
    /// </summary>
    private IEnumerator AutoStartWhenReady()
    {
        float deadline = Time.realtimeSinceStartup + 15f;
        while (Time.realtimeSinceStartup < deadline)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone)) { yield return null; continue; }
#endif
            if (Microphone.devices != null && Microphone.devices.Length > 0) break;
            yield return null;
        }

        if (_globalListening && !_micActive && !_dictation)
        {
            StartActive();
            UpdateLabels();
        }
    }

    private void OnDisable()
    {
        StopMic();
        _busSub?.Dispose();
        _busSub = null;
    }

    // ─────────────────────── Mic pause while the assistant thinks (VLM round-trip) ───────────────────────

    /// <summary>Late-bind the AssistantBusyChanged subscription — the CompositionRoot may spawn after us.</summary>
    private void EnsureBusSubscription()
    {
        if (_busSub != null) return;
        var root = CompositionRoot.Active;
        if (root == null) return;
        _busSub = root.Subscribe<AssistantBusyChanged>(OnAssistantBusy);
    }

    /// <summary>
    /// A VLM round-trip (verify / chat) started or finished. Only VLM commands reach this — plain navigation
    /// commands never fire it — so it cleanly brackets the "thinking" window. Pause the always-on ACTIVE
    /// listener while thinking so the mic is off, and resume it once the reply returns — re-armed with a fresh
    /// wake window, so a follow-up within it needs no wake word (same as after any acted command). Dictation /
    /// Passive own their own mic lifecycle and are left alone.
    /// </summary>
    private void OnAssistantBusy(AssistantBusyChanged e)
    {
        if (e.Busy) PauseForVlm();
        else        ResumeAfterVlm();
    }

    private void PauseForVlm()
    {
        if (_mode != ListenMode.Active || !_micActive || _dictation) return;
        _pausedForVlm = true;
        _vlmResumeDeadline = Time.realtimeSinceStartup + VlmPauseSafetySeconds;
        StopMic();                 // pause the listener; StopMic parks the phase (Asleep/Disabled)
        SetPhase(VoicePhase.Working);   // the genuine VLM round-trip IS the real "Thinking…" state (mic is off)
        SetStatus("Thinking…");
        DebugLog.Log("Voice: listener paused while the assistant thinks");
    }

    private void ResumeAfterVlm()
    {
        if (!_pausedForVlm) return;
        _pausedForVlm = false;
        // Resume the listener we paused, judged by the ACTUAL listener state — NOT _globalListening, which may
        // be false even though the listener was started manually (PauseForVlm doesn't check it either, so the
        // guards must be symmetric or the mic sticks off). Re-check the mode: if the user switched to Passive
        // during the round-trip, leave the mic off (Passive is push-to-talk).
        // _awake==true here means the pause bracketed a VOICE-acted command: PauseForVlm's StopMic cleared it,
        // and only ActOn's tail (which runs after ExecuteCommand kicked off the VLM) re-arms it. A panel-button
        // verify/chat pauses the listener too but never ActOns, so _awake stays false and the resume below is
        // a plain fresh listen — no hot mic the user didn't ask for. StartActive clears _awake, so latch first.
        bool voiceInitiated = _awake;
        if (_mode == ListenMode.Active && !_micActive && !_dictation)
        {
            StartActive();
            // Treat the reply as the end of an acted exchange: re-arm the wake window so a follow-up within
            // it needs no wake word. Only when the mic actually started — arming with a dead mic would park
            // the phase at Awake where Update()'s lapse check never runs (the stuck-session bug pattern).
            if (requireWakeWord && _micActive && voiceInitiated)
            {
                ArmWakeWindow();
                SetStatus(ActiveIdleStatus());
                SetPhase(VoicePhase.Awake);
            }
            UpdateLabels();
            DebugLog.Log("Voice: listener resumed after the assistant replied");
        }
    }

    // ─────────────────────── Global listening (chat-panel toggle) ───────────────────────

    /// <summary>Flip the always-on wake-word listener on/off (the chat-panel toggle calls this).</summary>
    public void ToggleGlobalListening() => SetGlobalListening(!_globalListening);

    /// <summary>
    /// Turn the always-on wake-word listener on or off. ON forces Active mode and starts the mic; OFF stops
    /// the mic and parks the indicator at <see cref="VoicePhase.Disabled"/>. Push-to-talk dictation (the chat
    /// Voice button) still works while OFF — it just won't resume the always-on listener afterward.
    /// </summary>
    public void SetGlobalListening(bool on)
    {
        _globalListening = on;
        // A user-driven listening change abandons any in-flight VLM-pause: a returning reply must NOT revive a
        // listener the user just turned off (nor double-start one they turned on). Mirrors SwitchMode.
        _pausedForVlm = false;

        if (_dictation)
        {
            // Dictation owns the mic right now; just record the intent. MaybeResumeActive honours it on finish.
            SetStatus(on ? "Voice on (after dictation)" : "Voice off (after dictation)");
        }
        else if (on)
        {
            _mode = ListenMode.Active;
            if (!_micActive) StartActive();   // StartActive sets the phase/status
            else SetPhase(ActiveBasePhase());
            SetStatus("Voice on");
        }
        else
        {
            StopMic();
            SetPhase(VoicePhase.Disabled);
            SetStatus("Voice off");
        }

        UpdateLabels();
        GlobalListeningChanged?.Invoke(_globalListening);
        DebugLog.Log($"Voice: global listening → {(on ? "ON" : "OFF")}");
        StudyLog.Event("input/voice_config", data: StudyLog.Kv("listening", on));
    }

    // ─────────────────────── Phase + audio cues ───────────────────────

    private void SetPhase(VoicePhase p)
    {
        if (_phase == p) return;
        _phase = p;
        PhaseChanged?.Invoke(p);
    }

    /// <summary>Base phase of the active listener between utterances: Awake while a wake window is open,
    /// otherwise Asleep (or Awake immediately when the wake word isn't required).</summary>
    private VoicePhase ActiveBasePhase()
    {
        if (!requireWakeWord) return VoicePhase.Awake;
        return (_awake && Time.time < _awakeUntil) ? VoicePhase.Awake : VoicePhase.Asleep;
    }

    /// <summary>Fire a one-shot cue: notify listeners (for the indicator flash) and play the matching beep.</summary>
    private void FireCue(VoiceCue cue)
    {
        CueFired?.Invoke(cue);
        if (!audioCues || _audio == null) return;
        AudioClip clip = cue switch
        {
            VoiceCue.Wake        => _wakeClip,
            VoiceCue.Acted       => _actedClip,
            VoiceCue.Error       => _errorClip,
            VoiceCue.Ignored     => cueOnIgnored ? _ignoredClip : null,
            VoiceCue.RecordStart => _recStartClip,
            VoiceCue.RecordStop  => _recStopClip,
            _                    => null,
        };
        if (clip != null) _audio.PlayOneShot(clip, cueVolume);
    }

    private void EnsureAudio()
    {
        if (_audio == null)
        {
            _audio = GetComponent<AudioSource>();
            if (_audio == null) _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;     // 2D — plays through the headset regardless of head pose
            _audio.loop = false;
        }
        // Built once. Short, distinct earcons: rising = "ready/heard", brighter rising = "done", low = "nope".
        // Record start/stop mirror each other (rising fifth / falling fifth) so open-mic vs closed-mic is
        // audible without looking — and both are pitched apart from the wake ding (a G→C fourth).
        _wakeClip     ??= BuildCue("voice_wake",      new (float, float)[] { (784f, 0.07f), (1047f, 0.11f) });
        _actedClip    ??= BuildCue("voice_acted",     new (float, float)[] { (1047f, 0.06f), (1319f, 0.06f), (1568f, 0.11f) });
        _ignoredClip  ??= BuildCue("voice_ignored",   new (float, float)[] { (440f, 0.06f) });
        _errorClip    ??= BuildCue("voice_error",     new (float, float)[] { (392f, 0.10f), (262f, 0.16f) });
        _recStartClip ??= BuildCue("voice_rec_start", new (float, float)[] { (659f, 0.07f), (988f, 0.13f) });
        _recStopClip  ??= BuildCue("voice_rec_stop",  new (float, float)[] { (988f, 0.07f), (659f, 0.13f) });
    }

    /// <summary>Synthesize a tiny multi-note sine earcon (mono, 44.1 kHz) with a soft attack/release so it
    /// doesn't click. Avoids shipping any audio assets.</summary>
    private static AudioClip BuildCue(string name, (float freq, float dur)[] notes)
    {
        const int sr = 44100;
        int total = 0;
        foreach (var n in notes) total += Mathf.CeilToInt(n.dur * sr);
        if (total <= 0) total = 1;

        var data = new float[total];
        int idx = 0;
        foreach (var n in notes)
        {
            int len = Mathf.CeilToInt(n.dur * sr);
            float attack = 0.005f * sr;
            float release = 0.02f * sr;
            for (int i = 0; i < len && idx < total; i++)
            {
                float t = i / (float)sr;
                float env = Mathf.Min(1f, i / attack) * Mathf.Min(1f, (len - i) / release);
                data[idx++] = Mathf.Sin(2f * Mathf.PI * n.freq * t) * env * 0.85f;
            }
        }

        var clip = AudioClip.Create(name, total, 1, sr, false);
        clip.SetData(data, 0);
        return clip;
    }

    // ─────────────────────── Buttons ───────────────────────

    private void SwitchMode()
    {
        StopMic();
        _pausedForVlm = false;   // a manual mode change abandons any VLM-pause; a late reply must not re-arm it
        _mode = _mode == ListenMode.Passive ? ListenMode.Active : ListenMode.Passive;
        UpdateLabels();
        SetStatus($"Mode → {_mode}");
        DebugLog.Log($"Voice mode → {_mode}");
        StudyLog.Event("input/voice_config", data: StudyLog.Kv("mode", _mode));
    }

    private void ToggleTalk()
    {
        if (_mode == ListenMode.Passive)
        {
            if (_busy) return;                 // ignore taps while a clip is uploading
            if (!_micActive) StartPassive();
            else             StopPassiveAndSend();
        }
        else // Active
        {
            if (!_micActive) StartActive();
            else            { StopMic(); SetStatus("Stopped"); }
        }
        UpdateLabels();
    }

    // ─────────────────────── Passive mode ───────────────────────

    private void StartPassive()
    {
        if (!BeginMic(loop: false, lengthSec: maxPassiveSeconds)) return;
        SetStatus("Listening… (tap to stop)");
        FireCue(VoiceCue.RecordStart);   // audible "speak now" — the mic just went hot
        DebugLog.Log("Voice: passive recording started");
    }

    private void StopPassiveAndSend()
    {
        if (!_micActive || _clip == null) return;
        int pos = Microphone.GetPosition(_device);
        Microphone.End(_device);
        _micActive = false;
        RecordingChanged?.Invoke(false);
        FireCue(VoiceCue.RecordStop);    // audible "stopped" — the capture window just closed

        if (pos <= 0)
        {
            SetStatus("No audio captured");
            DebugLog.Log("Voice: passive recording empty");
            return;
        }

        int ch = _clip.channels;
        var samples = new float[pos * ch];
        _clip.GetData(samples, 0);
        SendSamples(samples, ch);
    }

    // ─────────────────────── Active mode ───────────────────────

    private void StartActive()
    {
        if (!BeginMic(loop: true, lengthSec: 1)) return;
        _readHead = 0;
        _utterance.Clear();
        _speaking = false;
        _silenceTimer = 0f;
        _awake = false;
        _armedAtSpeechStart = false;
        _pendingUtterance = null;
        SetStatus(ActiveIdleStatus());
        SetPhase(ActiveBasePhase());
        DebugLog.Log(requireWakeWord
            ? $"Voice: active listener started — say \"{wakeWord}\" to talk"
            : "Voice: active listener started");
    }

    private void Update()
    {
        EnsureBusSubscription();
        // Safety: if the "thinking done" signal was ever lost, force-resume so the mic can't stick off.
        if (_pausedForVlm && Time.realtimeSinceStartup > _vlmResumeDeadline) ResumeAfterVlm();

        if (trackMicLevel) UpdateMicLevel();   // live loudness for visualizers — every mode, before the VAD gate

        // While dictating (chat / search text field) the dictation flow owns the mic exclusively and reads the
        // clip itself on stop — the always-on VAD must stay OUT, or it would slice the dictation audio, route it
        // through the command path, and end dictation early. Hence the _dictation gate.
        if (_mode != ListenMode.Active || !_micActive || _clip == null || _dictation) return;

        // Wake window lapsed → go back to sleep (Siri-style). Do NOT lapse while the user is mid-utterance:
        // a long follow-up that BEGAN inside the window stays armed to completion (latched at speech onset in
        // ProcessChunk), so we must not clear _awake underneath it — that was what dropped long commands and
        // kicked the badge from "Listening…" back to "Say lego".
        if (requireWakeWord && _awake && !_speaking && Time.time >= _awakeUntil)
        {
            _awake = false;
            SetStatus(ActiveIdleStatus());
            SetPhase(VoicePhase.Asleep);
        }

        int len = _clip.samples;
        int pos = Microphone.GetPosition(_device);
        if (len <= 0 || pos < 0) return;

        int count = pos - _readHead;
        if (count < 0) count += len;   // wrapped around the loop buffer
        if (count == 0) return;

        int ch = _clip.channels;
        var chunk = new float[count * ch];
        if (_readHead + count <= len)
        {
            _clip.GetData(chunk, _readHead);
        }
        else
        {
            int first = len - _readHead;
            var a = new float[first * ch];
            var b = new float[(count - first) * ch];
            _clip.GetData(a, _readHead);
            _clip.GetData(b, 0);
            Array.Copy(a, 0, chunk, 0, a.Length);
            Array.Copy(b, 0, chunk, a.Length, b.Length);
        }
        _readHead = pos;

        ProcessChunk(chunk, ch);
    }

    private void ProcessChunk(float[] chunk, int ch)
    {
        float rms = Rms(chunk);
        float dt  = (chunk.Length / (float)ch) / sampleRate;

        if (!_speaking)
        {
            if (rms >= speechThreshold)
            {
                _speaking = true;
                // Latch the arming decision at speech ONSET. The wake window is wall-clock and can lapse while a
                // long follow-up command is still being spoken; deciding "armed" at completion (HandleTranscript)
                // would then wrongly drop a command that BEGAN inside the window. Snapshot it here instead.
                _armedAtSpeechStart = _awake && Time.time < _awakeUntil;
                _silenceTimer = 0f;
                _utterance.Clear();
                _utterance.AddRange(chunk);
                SetStatus("Hearing speech…");
                SetPhase(VoicePhase.Hearing);
            }
            return;
        }

        _utterance.AddRange(chunk);
        _silenceTimer = rms < speechThreshold ? _silenceTimer + dt : 0f;
        float uttLen = (_utterance.Count / (float)ch) / sampleRate;

        if (_silenceTimer >= silenceHangSeconds || uttLen >= maxUtteranceSeconds)
        {
            _speaking = false;
            if (uttLen >= minUtteranceSeconds)
            {
                var samples = _utterance.ToArray();
                _utterance.Clear();
                if (!_busy)
                {
                    SendSamples(samples, ch, _armedAtSpeechStart);
                }
                else
                {
                    // A prior upload is still in flight, so we can't send now. DON'T drop this utterance — that
                    // silently ate the tail of a fragmented command. Stash the most recent one; Upload() flushes
                    // it when the in-flight upload returns.
                    if (_pendingUtterance != null)
                        DebugLog.Log("Voice: superseding an unsent queued utterance (kept the latest)");
                    _pendingUtterance = samples;
                    _pendingChannels  = ch;
                }
            }
            else
            {
                _utterance.Clear();
                SetStatus(ActiveIdleStatus());
                SetPhase(ActiveBasePhase());
            }
        }
    }

    // ─────────────────────── Mic level meter (volume visualizer) ───────────────────────

    private const int LevelWindowSamples = 1024;   // ~64 ms at 16 kHz — short enough to feel live

    /// <summary>
    /// Fold the most recent slice of the mic buffer into <see cref="_micLevel"/> (smoothed, 0–1). Independent
    /// of the VAD read head, so it runs in Passive / Active / dictation alike — the visualizer follows the live
    /// loudness whenever the mic is on, not just while a command is being captured. Reads a small contiguous
    /// window ending at the current capture position (never crossing the loop-buffer wrap, so no manual split).
    /// </summary>
    private void UpdateMicLevel()
    {
        float target = 0f;
        if (_micActive && _clip != null)
        {
            int len = _clip.samples;
            int ch  = _clip.channels;
            int pos = Microphone.GetPosition(_device);
            if (len > 0 && ch > 0 && pos > 0)
            {
                int want = Mathf.Min(Mathf.Min(LevelWindowSamples, len), pos);   // contiguous, no wrap
                var buf = new float[want * ch];
                _clip.GetData(buf, pos - want);
                float rms = Rms(buf);
                target = Mathf.Clamp01(rms / Mathf.Max(1e-4f, micLevelFullScaleRms));
            }
        }

        float k = 1f - Mathf.Exp(-micLevelSmoothing * Time.unscaledDeltaTime);
        _micLevel = Mathf.Lerp(_micLevel, target, k);
    }

    // ─────────────────────── Mic helpers ───────────────────────

    private bool BeginMic(bool loop, int lengthSec)
    {
        if (Microphone.devices == null || Microphone.devices.Length == 0)
        {
            DebugLog.Log("Voice: cannot record — no microphone device");
            SetStatus("No microphone");
            return false;
        }
        _clip = Microphone.Start(_device, loop, lengthSec, sampleRate);
        _micActive = _clip != null;
        if (!_micActive)
        {
            DebugLog.Log("Voice: Microphone.Start failed");
            SetStatus("Mic start failed");
        }
        else RecordingChanged?.Invoke(true);
        return _micActive;
    }

    private void StopMic()
    {
        if (_micActive)
        {
            Microphone.End(_device);
            _micActive = false;
            RecordingChanged?.Invoke(false);
        }
        _speaking = false;
        _silenceTimer = 0f;
        _awake = false;
        _armedAtSpeechStart = false;
        _pendingUtterance = null;
        _utterance.Clear();
        // Park the phase as the mic tears down, so external indicators (VoiceLevelSphere, VoiceStatusIndicator)
        // don't stay stuck at Awake/Hearing/Working. Update() early-returns while the mic is off, so the
        // wake-window lapse that would otherwise demote the phase never runs — leaving a "lego session" frozen
        // on with the mic dead. Callers that immediately re-arm (dictation, StartActive) override this next.
        SetPhase(_globalListening ? VoicePhase.Asleep : VoicePhase.Disabled);
    }

    // ─────────────────────── Dictation (chat / search text field) ───────────────────────

    /// <summary>
    /// Tap-to-toggle plain dictation: first tap starts recording, second tap stops and transcribes, then the
    /// RAW transcript is handed to <paramref name="onTranscript"/> (e.g. to fill a chat or search field)
    /// instead of being parsed into an assembly command. Pauses the always-on Active listener while
    /// dictating and resumes it afterward, so there is one mic owner. No-op while an upload is in flight.
    /// </summary>
    public void ToggleDictation(Action<string> onTranscript)
    {
        if (_busy) return;
        // Branch on _dictation, NOT _micActive: the always-on Active listener holds the mic permanently, so
        // "mic busy" ≠ "dictating". The old !_micActive guard made the FIRST Voice tap fall into the stop
        // branch — killing the listener, uploading its 1 s loop buffer as a command, and needing a second tap
        // to actually record. One tap must mean: take the mic (pausing the listener) and record NOW.
        if (!_dictation)
        {
            _onDictation = onTranscript;
            _dictationContext = DictationContext(onTranscript);
            _dictation = true;
            _resumeActiveAfterDictation = _globalListening;
            StopMic();   // release the active listener cleanly so dictation owns the mic
            if (!BeginMic(loop: false, lengthSec: maxPassiveSeconds))
            {
                _dictation = false; _onDictation = null;
                MaybeResumeActive();   // we may have just stopped the listener — bring it back
                return;
            }
            SetStatus("Listening… (tap to stop)");
            SetPhase(VoicePhase.Hearing);                         // so the world badge reflects dictation too
            DictationStatusChanged?.Invoke(DictationStatus.Recording);
            FireCue(VoiceCue.RecordStart);   // audible "speak now" — the mic just went hot
        }
        else
        {
            StopDictationAndSend();
        }
    }

    private void StopDictationAndSend()
    {
        if (!_micActive || _clip == null) { _dictation = false; _onDictation = null; return; }
        int pos = Microphone.GetPosition(_device);
        Microphone.End(_device);
        _micActive = false;
        RecordingChanged?.Invoke(false);
        FireCue(VoiceCue.RecordStop);    // audible "stopped" — the capture window just closed

        if (pos <= 0)
        {
            SetStatus("No audio captured");
            var cb = _onDictation; _onDictation = null; _dictation = false;
            DictationStatusChanged?.Invoke(DictationStatus.Empty);
            cb?.Invoke(string.Empty);
            MaybeResumeActive();
            return;
        }

        DictationStatusChanged?.Invoke(DictationStatus.Transcribing);
        int ch = _clip.channels;
        var samples = new float[pos * ch];
        _clip.GetData(samples, 0);
        SendSamples(samples, ch);   // goes through Upload(); the _dictation flag branches there
    }

    /// <summary>Study-log context of a dictation, inferred from the callback's owning type (the chat panels
    /// pass a chat-view method, the piece lists a search-field lambda) — callers stay untouched.</summary>
    private static string DictationContext(Action<string> cb)
    {
        var t = cb?.Target?.GetType();
        if (t == null) return null;
        string n = t.FullName ?? t.Name;
        if (n.Contains("Chat")) return "chat";
        if (n.Contains("Piece")) return "piecelist";
        return t.Name;
    }

    private void MaybeResumeActive()
    {
        if (_resumeActiveAfterDictation && _globalListening && !_micActive)
            StartActive();
        else if (!_globalListening && !_micActive)
            SetPhase(VoicePhase.Disabled);
        _resumeActiveAfterDictation = false;
    }

    // ─────────────────────── Send + parse ───────────────────────

    private void SendSamples(float[] samples, int channels, bool armed = false)
    {
        if (serverConfig == null)
        {
            DebugLog.Log("Voice: ServerConfig not assigned");
            return;
        }
        byte[] wav = EncodeWav(samples, sampleRate, channels);
        DebugLog.Log($"Voice: sending {samples.Length / channels} samples ({wav.Length / 1024} KB) → /transcribe");
        StartCoroutine(Upload(wav, armed));
    }

    private IEnumerator Upload(byte[] wav, bool armed = false)
    {
        _busy = true;
        SetStatus("Transcribing…");
        SetPhase(VoicePhase.Transcribing);   // local ASR — a quick step, distinct from the VLM "Thinking…"
                                             // (PauseForVlm). Ending an utterance no longer reads as "thinking".

        var form = new WWWForm();
        form.AddBinaryData("file", wav, $"voice_{DateTime.UtcNow:yyyyMMdd_HHmmss}.wav", "audio/wav");
        form.AddField("source", "quest3_voice");
        if (!string.IsNullOrWhiteSpace(languageHint))
            form.AddField("language", languageHint.Trim());

        using var req = UnityWebRequest.Post($"{serverConfig.HttpUrl}/transcribe", form);
        req.timeout = timeoutSeconds;
        yield return req.SendWebRequest();

        _busy = false;

        if (req.result != UnityWebRequest.Result.Success)
        {
            DebugLog.Log($"Voice: transcribe FAILED: {req.error} (code {req.responseCode})");
            SetStatus("Transcribe error");
            if (_dictation)
            {
                // Don't leave dictation wedged on a network error: clear the flag, signal Failed, resume the
                // listener. (Previously this branch left _dictation stuck true and never resumed.)
                _dictation = false; _onDictation = null;
                DictationStatusChanged?.Invoke(DictationStatus.Failed);
                MaybeResumeActive();
            }
            else FireCue(VoiceCue.Error);
        }
        else
        {
            string json = req.downloadHandler.text;

            TranscribeResponse r = null;
            try { r = JsonUtility.FromJson<TranscribeResponse>(json); }
            catch (Exception ex) { DebugLog.Log($"Voice: parse failed: {ex.Message}"); }

            if (_dictation)
            {
                // Plain dictation: hand the raw transcript to the text field, skip command routing.
                _dictation = false;
                string text = (r != null && r.ok && !string.IsNullOrEmpty(r.transcript)) ? r.transcript : string.Empty;
                DebugLog.Log($"Voice dictation: \"{(string.IsNullOrEmpty(text) ? "(empty)" : text)}\"");
                StudyLog.Event("ui/voice_dictation", "voice", StudyLog.Kv(
                    "context", _dictationContext, "transcript", TrimForLog(text)));
                SetStatus(string.IsNullOrEmpty(text) ? "Heard nothing" : "Done");
                var cb = _onDictation; _onDictation = null;
                cb?.Invoke(text);
                DictationStatusChanged?.Invoke(string.IsNullOrEmpty(text) ? DictationStatus.Empty : DictationStatus.Done);
                MaybeResumeActive();
            }
            else if (r != null && r.ok)
            {
                HandleTranscript(r, json, armed);
            }
            else
            {
                DebugLog.EmitResponse(json);   // surface the raw error reply
                DebugLog.Log($"Voice: server error: {(r != null ? r.error : json)}");
                SetStatus("Server error");
                FireCue(VoiceCue.Error);
            }
        }

        // Flush a tail utterance that completed while THIS upload was in flight (it was stashed, not dropped).
        // The reply just handled may have (re)armed the wake window, and the stash belongs to the same command
        // breath, so re-evaluate arming live. Skip (and discard it) if we're no longer actively listening — a
        // mode switch, dictation, or VLM pause turned the mic off in the meantime.
        if (_pendingUtterance != null)
        {
            if (_mode == ListenMode.Active && _micActive && !_dictation)
            {
                var p = _pendingUtterance; int pc = _pendingChannels;
                _pendingUtterance = null;
                SendSamples(p, pc, _awake && Time.time < _awakeUntil);
                yield break;   // the flushed upload owns the phase / idle-reset from here
            }
            _pendingUtterance = null;
        }

        if (_mode == ListenMode.Active && _micActive && !_speaking)
        {
            SetStatus(ActiveIdleStatus());
            SetPhase(ActiveBasePhase());
        }
    }

    /// <summary>
    /// Decide whether a recognised utterance should drive the assembly. In Active mode
    /// with <see cref="requireWakeWord"/> on, an utterance acts only if it carries the
    /// wake word (one-breath: "lego next step") or arrives while the assistant is still
    /// awake from a recent wake word (two-breath: "lego" … "next step"). Otherwise it's
    /// logged as ignored. Passive mode always acts — the button is the activation.
    /// </summary>
    private void HandleTranscript(TranscribeResponse r, string json, bool armed)
    {
        string text = string.IsNullOrEmpty(r.transcript) ? "(empty)" : r.transcript;
        DebugLog.Log($"Voice heard: \"{text}\"  → command: {r.command} [{r.intent}/{r.message_type}]");

        if (!(_mode == ListenMode.Active && requireWakeWord))
        {
            ActOn(r, json);                          // passive / wake-word disabled
            return;
        }

        // 'armed' is captured at SEND time and threaded through Upload — the speech-onset latch for a normal
        // utterance, or the live wake window for a flushed queued tail. Passing it (rather than re-reading a
        // shared field after the network round-trip) means a slow reply or an overlapping capture can't corrupt
        // it: a follow-up that began inside the window still counts as addressed.

        if (r.wake_detected)
        {
            ArmWakeWindow();
            if (IsActionable(r.command))
            {
                ActOn(r, json);                      // one-breath: "lego, next step"
            }
            else
            {
                DebugLog.Log($"Voice: \"{wakeWord}\" detected — listening for a command…");
                StudyLog.Event("input/voice", "voice", StudyLog.Kv(
                    "transcript", TrimForLog(r.transcript), "acted", false, "reason", "wake_only"));
                SetStatus($"\"{wakeWord}\" — listening…");
                SetPhase(VoicePhase.Awake);
                FireCue(VoiceCue.Wake);              // two-breath: "lego" … (then a command)
            }
        }
        else if (armed)
        {
            // Follow-up inside the wake window CONSUMES the awake state: one wake word buys exactly one
            // wake-word-free follow-up. Without this, every acted utterance re-armed the window (here and
            // on the assistant-reply resume), so a single "lego" let ambient room speech chain VLM calls
            // and even step commands indefinitely — observed in the 2026-07-09 pilot logs.
            _awake = false;
            ActOn(r, json);
        }
        else
        {
            DebugLog.Log($"Voice: ignored (say \"{wakeWord}\" first): \"{text}\"");
            StudyLog.Event("input/voice", "voice", StudyLog.Kv(
                "transcript", TrimForLog(r.transcript), "acted", false, "reason", "no_wake_word"));
            SetStatus($"Say \"{wakeWord}\" to talk");
            SetPhase(ActiveBasePhase());
            FireCue(VoiceCue.Ignored);
        }
    }

    private void ActOn(TranscribeResponse r, string json)
    {
        DebugLog.EmitResponse(json);                 // → Response panel (only when acted on)
        string text = string.IsNullOrEmpty(r.transcript) ? "(empty)" : r.transcript;
        SetStatus($"\"{text}\" → {r.command}");
        FireCue(IsActionable(r.command) ? VoiceCue.Acted : VoiceCue.Ignored);
        if (executeCommands) ExecuteCommand(r);
        else StudyLog.Event("input/voice", "voice", StudyLog.Kv(
            "transcript", TrimForLog(r.transcript), "command", r.command, "acted", false, "reason", "execute_disabled"));
        // Re-arm only for utterances that carried the wake word themselves — a window-only follow-up must
        // not extend the window (chain-breaker; see HandleTranscript's armed branch).
        if (_mode == ListenMode.Active && requireWakeWord)
        {
            if (r.wake_detected) { ArmWakeWindow(); SetPhase(VoicePhase.Awake); }
            else SetPhase(ActiveBasePhase());
        }
    }

    private void ArmWakeWindow()
    {
        _awake = true;
        _awakeUntil = Time.time + Mathf.Max(0f, wakeWindowSeconds);
    }

    private static bool IsActionable(string command) =>
        !string.IsNullOrEmpty(command) && command != "none" && command != "current step";

    /// <summary>Transcript capped for study events (~200 chars — enough for analysis, keeps lines small).</summary>
    private static string TrimForLog(string s) =>
        string.IsNullOrEmpty(s) || s.Length <= 200 ? s : s.Substring(0, 200);

    private void ExecuteCommand(TranscribeResponse r)
    {
        // Prefer the MessageBus; fall back to a directly-wired AssemblyStepController when no
        // CompositionRoot is live yet (pre-migration). 'check' runs the full verify pipeline
        // (was TriggerHighlight, which only flashed the local highlight, never verified).
        var root = CompositionRoot.Active;
        if (root == null && assemblyController == null)
        {
            DebugLog.Log("Voice: executeCommands ON but neither CompositionRoot nor a fallback AssemblyStepController is available");
            StudyLog.Event("input/voice", "voice", StudyLog.Kv(
                "transcript", TrimForLog(r.transcript), "command", r.command, "acted", false, "reason", "no_controller"));
            return;
        }
        bool acted = IsActionable(r.command);
        StudyLog.Event("input/voice", "voice", acted
            ? StudyLog.Kv("transcript", TrimForLog(r.transcript), "command", r.command, "acted", true)
            : StudyLog.Kv("transcript", TrimForLog(r.transcript), "command", r.command, "acted", false, "reason", "no_command"));
        // Every command Sent (and the chat send) runs inside the Voice scope, so the bus tap tags it "voice".
        using (StudyInput.With(StudySource.Voice))
        {
            switch (r.command)
            {
                case "next":         if (root != null) root.Send(new NextStepCommand());        else assemblyController.GoToNext();        break;
                case "prev":         if (root != null) root.Send(new PrevStepCommand());        else assemblyController.GoToPrev();        break;
                case "zoom in":      if (root != null) root.Send(new ZoomCommand(true));        else assemblyController.ZoomIn();          break;
                case "zoom out":     if (root != null) root.Send(new ZoomCommand(false));       else assemblyController.ZoomOut();         break;
                case "rotate left":  if (root != null) root.Send(new RotateCommand(true));      else assemblyController.RotateLeft();      break;
                case "rotate right": if (root != null) root.Send(new RotateCommand(false));     else assemblyController.RotateRight();     break;
                case "toggle ids":   if (root != null) root.Send(new ToggleBodyIdsCommand());                                              break;
                case "check":        if (root != null) root.Send(new VerifyPlacementCommand()); else assemblyController.VerifyPlacement(); break;
                // 'chat' (free-form Q&A) — forward the spoken text to the VLM; the reply shows in the chat panel.
                case "chat":
                    if (root != null)
                    {
                        string chatText = string.IsNullOrEmpty(r.command_text) ? r.transcript : r.command_text;
                        StudyLog.Event("ui/chat_send", data: StudyLog.Kv("text", TrimForLog(chatText), "via", "voice"));
                        root.SendChat(chatText);
                    }
                    break;
                default: /* "current step" / "none" — nothing to drive */ break;
            }
        }
    }

    // ─────────────────────── UI helpers ───────────────────────

    private void UpdateLabels()
    {
        if (modeLabel != null) modeLabel.text = $"Mode: {_mode}";
        if (talkLabel != null)
        {
            if (_micActive)
                talkLabel.text = "Listening, click to stop";
            else
                talkLabel.text = _mode == ListenMode.Passive ? "Talk" : "Start Listening";
        }
    }

    private void SetStatus(string s)
    {
        if (statusText != null) statusText.text = s;
    }

    /// <summary>Idle-line shown between utterances in Active mode: prompts for the wake
    /// word while asleep, or "Listening…" while awake within the wake window.</summary>
    private string ActiveIdleStatus()
    {
        if (!requireWakeWord) return "Listening (active)…";
        return (_awake && Time.time < _awakeUntil) ? "Listening…" : $"Say \"{wakeWord}\" to talk";
    }

    private static float Rms(float[] samples)
    {
        if (samples == null || samples.Length == 0) return 0f;
        double sum = 0;
        for (int i = 0; i < samples.Length; i++) sum += (double)samples[i] * samples[i];
        return (float)Math.Sqrt(sum / samples.Length);
    }

    // ─────────────────────── WAV encoding (16-bit PCM) ───────────────────────

    private static byte[] EncodeWav(float[] samples, int sampleRate, int channels)
    {
        int byteCount = samples.Length * 2;          // 16-bit
        var bytes = new byte[44 + byteCount];

        void WriteAscii(int at, string s)
        {
            for (int i = 0; i < s.Length; i++) bytes[at + i] = (byte)s[i];
        }
        void WriteInt(int at, int v)
        {
            bytes[at]     = (byte)(v        & 0xFF);
            bytes[at + 1] = (byte)((v >> 8)  & 0xFF);
            bytes[at + 2] = (byte)((v >> 16) & 0xFF);
            bytes[at + 3] = (byte)((v >> 24) & 0xFF);
        }
        void WriteShort(int at, short v)
        {
            bytes[at]     = (byte)(v       & 0xFF);
            bytes[at + 1] = (byte)((v >> 8) & 0xFF);
        }

        int blockAlign = channels * 2;
        WriteAscii(0, "RIFF");
        WriteInt(4, 36 + byteCount);
        WriteAscii(8, "WAVE");
        WriteAscii(12, "fmt ");
        WriteInt(16, 16);                            // PCM fmt chunk size
        WriteShort(20, 1);                           // PCM
        WriteShort(22, (short)channels);
        WriteInt(24, sampleRate);
        WriteInt(28, sampleRate * blockAlign);       // byte rate
        WriteShort(32, (short)blockAlign);
        WriteShort(34, 16);                          // bits per sample
        WriteAscii(36, "data");
        WriteInt(40, byteCount);

        int offset = 44;
        for (int i = 0; i < samples.Length; i++)
        {
            float clamped = Mathf.Clamp(samples[i], -1f, 1f);
            short s = (short)Mathf.RoundToInt(clamped * short.MaxValue);
            bytes[offset]     = (byte)(s       & 0xFF);
            bytes[offset + 1] = (byte)((s >> 8) & 0xFF);
            offset += 2;
        }
        return bytes;
    }
}
