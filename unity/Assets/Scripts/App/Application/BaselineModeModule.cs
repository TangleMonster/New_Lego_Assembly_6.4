using System;
using System.Collections.Generic;
using Lego.Core.Messaging;
using Lego.Study;

namespace Lego.Application
{
    /// <summary>
    /// Owns the single BASELINE study-mode flag and is the one place that flips it. Mirrors the device-toggle
    /// pattern of PieceIdLabelView (ToggleBodyIds), but the state is consumed by several views
    /// (AnimationView, HighlightView, the control panel), so it lives in one module that publishes a
    /// <see cref="BaselineModeChanged"/> fact rather than each view holding its own copy.
    ///
    /// Baseline mode (a user-study control): disables ALL guidance motion (fly-in / submodel staging /
    /// placement-correction reproduce), leaving only the step highlight, and on a failed verify red-flashes the
    /// step's pieces instead of reproducing them. The behaviour itself lives in the subscribing views — this
    /// module only tracks and announces the flag.
    ///
    /// Bus-only and model-independent, so (like CoordinateExportModule) it is built ONCE in the
    /// composition root and survives model switches. It does NOT publish an initial fact: subscribers default to
    /// OFF, matching the default-OFF flag here, so there is nothing to reconcile at startup.
    /// </summary>
    public sealed class BaselineModeModule : IDisposable
    {
        readonly MessageBus _bus;
        readonly List<IDisposable> _subs = new List<IDisposable>();
        bool _on;

        /// <summary>True while baseline study mode is active.</summary>
        public bool On => _on;

        public BaselineModeModule(MessageBus bus, bool initialOn = false)
        {
            _bus = bus;
            _on = initialOn;
            _subs.Add(bus.Subscribe<ToggleBaselineModeCommand>(_ => OnToggle()));
            _subs.Add(bus.Subscribe<SetBaselineModeCommand>(c => OnSet(c.On)));
            StudySession.SessionChanged += OnSessionChanged;
        }

        void OnToggle()
        {
            // Kiosk lockdown: baseline vs treatment IS the experiment's manipulation, so a participant (or a
            // stray input) must not flip it while a VR study condition is running. The EXPERIMENTER's remote
            // /monitor commands are exempt (the bus is synchronous, so the ambient source is still "remote").
            if (StudySession.KioskActive && StudyInput.Current != StudySource.Remote)
            { StudySession.LogViolation("baseline_toggle_blocked"); return; }
            Set(!_on);
        }

        // Same kiosk lockdown for the explicit-set path (the Set A / Set B selector buttons). Session
        // condition enforcement calls Set() directly, so it is unaffected by this guard.
        void OnSet(bool on)
        {
            if (StudySession.KioskActive && StudyInput.Current != StudySource.Remote)
            { StudySession.LogViolation("baseline_set_blocked"); return; }
            Set(on);
        }

        /// <summary>Session attach (or a mid-session condition edit): enforce the assigned condition through
        /// the normal Set path, so <see cref="BaselineModeChanged"/> publishes exactly as a manual flip would.
        /// Non-VR / unknown conditions leave the mode as the experimenter set it.</summary>
        void OnSessionChanged()
        {
            if (!StudySession.Active) return;
            bool baseline;
            switch (StudySession.Condition)
            {
                case "vr_baseline":  baseline = true;  break;
                case "vr_treatment": baseline = false; break;
                // PRACTICE session: runs on the training model in Set B, so no fly-in can leak before the
                // participant's first measured segment (S1 zero-contamination). The practice-dialect Replay
                // (re-appear) is per-model, not per-Set — see LegoModelProfile.practiceNeutralGuidance.
                case "vr_practice":  baseline = true;  break;
                default: return;
            }
            using (StudyInput.With(StudySource.Auto))
                Set(baseline);
            StudyLog.Event("session/condition_enforced", "auto",
                StudyLog.Kv("condition", StudySession.Condition, "baseline", baseline));
        }

        void Set(bool on)
        {
            if (on == _on) return;   // no-op (and no fact) when already in the requested state
            _on = on;
            _bus.Publish(new BaselineModeChanged(_on));
        }

        public void Dispose()
        {
            StudySession.SessionChanged -= OnSessionChanged;
            foreach (IDisposable s in _subs) s.Dispose();
            _subs.Clear();
        }
    }
}
