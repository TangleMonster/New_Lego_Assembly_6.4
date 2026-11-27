using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Messaging;

namespace Lego.Presentation
{
    /// <summary>
    /// Plays Meta's OFFICIAL trigger cue (Interaction SDK "BasicPoke ButtonPress") on EVERY command published
    /// to the bus — so any trigger gives the same audible click no matter the input source: control-panel
    /// button, hand gesture, micro-gesture, voice→VLM, or debug. This is centralised on the bus on purpose:
    /// by design every input source publishes the SAME command type (see <see cref="MessageBus"/>), so a
    /// single subscriber covers them all, and a new input source gets the cue for free.
    ///
    /// Self-contained: <see cref="Lego.Composition.CompositionRoot"/> AddComponent()s this onto its own
    /// GameObject and calls <see cref="Init"/>; no scene wiring is required. The clip is loaded from
    /// Resources (<c>Audio/Interaction_BasicPoke_ButtonPress</c>) unless one is assigned in the Inspector.
    /// A short cooldown collapses a double-published command (or two genuinely-rapid triggers) into one click
    /// instead of an ugly flam.
    /// </summary>
    public sealed class TriggerSoundView : MonoBehaviour
    {
        [Header("Cue")]
        [Tooltip("Meta's official trigger sound. Leave empty to load Resources/Audio/Interaction_BasicPoke_ButtonPress.")]
        [SerializeField] private AudioClip triggerClip;
        [Tooltip("Volume of the trigger cue (0–1).")]
        [SerializeField, Range(0f, 1f)] private float volume = 0.7f;
        [Tooltip("Minimum seconds between two cues — collapses a double-published command into a single click. " +
                 "A human can't intentionally re-trigger nav faster than this.")]
        [SerializeField] private float minInterval = 0.05f;
        [Tooltip("Master on/off for the trigger cue.")]
        [SerializeField] private bool cueEnabled = true;

        // Where the Meta cue lives once imported under a Resources folder (path is extension-less by convention).
        const string ResourcePath = "Audio/Interaction_BasicPoke_ButtonPress";

        AudioSource _audio;
        float _lastPlay = -999f;
        bool _baseline;   // cached from BaselineModeChanged — mutes Replay/Reverse cues in Set B
        readonly List<IDisposable> _subs = new List<IDisposable>();

        /// <summary>Wire to the live bus: subscribe to every command so each trigger plays the Meta cue. Call once.</summary>
        public void Init(MessageBus bus)
        {
            if (bus == null) return;
            EnsureAudio();

            // One Sub<> per command type — i.e. per trigger the user/agent can fire. Adding a NEW command to
            // MessageCatalog? add its Sub<> line here so it also clicks. Facts (state-changes) are intentionally
            // NOT subscribed — only intents (commands) count as a "trigger".
            Sub<NextStepCommand>(bus);
            Sub<PrevStepCommand>(bus);
            Sub<ZoomCommand>(bus);
            Sub<RotateCommand>(bus);
            Sub<RepeatHighlightCommand>(bus);
            Sub<VerifyPlacementCommand>(bus);
            // Replay is the UNIFIED "show again" control — it acts in EVERY mode now (Set A two-beat replay,
            // Set B highlight re-trigger, practice re-appear), so it always clicks. Reverse still no-ops in
            // baseline (AnimationView suppresses it), so its cue stays muted there (dev-only path — the
            // participant panel retired the button and the gesture is kiosk-gated).
            _subs.Add(bus.Subscribe<PlayReverseCommand>(_ => { if (!_baseline) Play(); }));
            Sub<ReplayLastCommand>(bus);
            _subs.Add(bus.Subscribe<BaselineModeChanged>(e => _baseline = e.On));
            Sub<ExportCoordinatesCommand>(bus);
            Sub<RecenterCommand>(bus);
            Sub<ToggleRealtimePositioningCommand>(bus);   // long-press Recenter (toggle real-time positioning)
            Sub<ToggleBodyIdsCommand>(bus);
            Sub<ToggleBaselineModeCommand>(bus);
            Sub<SetBaselineModeCommand>(bus);
            Sub<SwitchModelCommand>(bus);
            Sub<DebugVerifyFixedImageCommand>(bus);
            Sub<ToggleExplodedModeCommand>(bus);
            Sub<ExplodeAllCommand>(bus);
            Sub<CollapseAllCommand>(bus);
        }

        void Sub<T>(MessageBus bus) => _subs.Add(bus.Subscribe<T>(_ => Play()));

        void Play()
        {
            if (!cueEnabled || _audio == null || triggerClip == null) return;
            float now = Time.unscaledTime;                 // UI feedback — independent of Time.timeScale
            if (now - _lastPlay < minInterval) return;     // collapse a double-fire into a single click
            _lastPlay = now;
            _audio.PlayOneShot(triggerClip, volume);
        }

        void EnsureAudio()
        {
            if (triggerClip == null) triggerClip = Resources.Load<AudioClip>(ResourcePath);
            if (triggerClip == null)
                Debug.LogWarning($"[TriggerSoundView] No trigger clip — expected one at Resources/{ResourcePath}. " +
                                 "Triggers will be silent.");

            _audio = GetComponent<AudioSource>();
            if (_audio == null) _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;   // 2D — plays through the headset regardless of head pose
            _audio.loop = false;
        }

        void OnDestroy()
        {
            foreach (IDisposable s in _subs) s.Dispose();
            _subs.Clear();
        }
    }
}
