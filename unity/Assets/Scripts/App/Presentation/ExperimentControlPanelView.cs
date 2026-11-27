using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Study;

namespace Lego.Presentation
{
    /// <summary>
    /// Standalone one-button panel that marks the TRUE start / stop of the experiment in the study log.
    /// Everything before the first toggle (setup, calibration, chit-chat) and everything after the second is
    /// NOT the measured session — analysis clips to the [experiment_start, experiment_stop] window using these
    /// timestamps. This is PURELY a marker: it changes no app behaviour and gates nothing (per spec — "just a
    /// timestamp, no logic change").
    ///
    /// A 2-second LONG PRESS toggles the marker, guarded against accidental taps exactly like the baseline
    /// toggle (auto-fires mid-hold via <see cref="HoldButton"/>, no release needed). First hold writes
    /// <c>session/experiment_start</c>; the next writes <c>session/experiment_stop</c>; and so on.
    ///
    /// Fully SELF-CONTAINED: it writes straight to the static <see cref="StudyLog"/>, so it needs no
    /// MessageBus, no CompositionRoot wiring and no scene references beyond its own button — just drop the panel
    /// (built by <c>Tools/Lego/Build Experiment Panel</c>) into the scene and it works.
    /// </summary>
    public sealed class ExperimentControlPanelView : MonoBehaviour
    {
        [Header("Button")]
        [Tooltip("The single 'Start Experiment' button. A long press toggles the experiment marker on / off.")]
        [SerializeField] private Button experimentButton;

        [Tooltip("Seconds the button must be held to toggle the marker (guards against accidental taps).")]
        [SerializeField] private float longPressSeconds = 1.5f;

        [Tooltip("Hide the panel at runtime — the experiment start/stop marker moved to the server's /monitor " +
                 "page (remote 'exp' command via FrontierClock). Untick to restore the in-headset button as a " +
                 "fallback when no monitor is available.")]
        [SerializeField] private bool hideInHeadset = true;

        // Green while the experiment is running (matches the recenter/baseline 'active' green).
        static readonly Color k_runningColor = new Color(0.20f, 0.72f, 0.35f, 1f);
        static readonly Color k_runningPressed = new Color(0.15f, 0.55f, 0.27f, 1f);

        TextMeshProUGUI _label;
        Image _bg;                         // targetGraphic — tinted directly for None/SpriteSwap/Animation transitions
        Color _bgDefault = Color.white;
        Animator _animator;                // Animation-transition buttons drive the bg every frame → suspend while green
        ColorBlock _colorsDefault;         // ColorTint-transition buttons (the plain-uGUI builder default)
        bool _running;
        bool _inited;

        // Self-initialising: no bus, no CompositionRoot hand-off — the panel just needs to exist in the scene.
        void Awake()
        {
            if (hideInHeadset) { gameObject.SetActive(false); return; }
            Init();
        }

        /// <summary>Wire the long-press toggle and snapshot the button's default look. Idempotent.</summary>
        public void Init()
        {
            if (_inited) return;
            _inited = true;
            if (experimentButton == null) return;

            // Long-press-ONLY (a short tap does nothing) — same guard the baseline mode toggle uses. HoldButton is
            // added at runtime alongside the Button; the Button's own onClick stays unbound so there's no double-fire.
            var hold = experimentButton.gameObject.GetComponent<HoldButton>();
            if (hold == null) hold = experimentButton.gameObject.AddComponent<HoldButton>();
            hold.LongPressSeconds = longPressSeconds;
            hold.onLongPress.AddListener(Toggle);

            _label = experimentButton.GetComponentInChildren<TextMeshProUGUI>();
            _animator = experimentButton.GetComponent<Animator>();
            _bg = experimentButton.targetGraphic as Image;
            if (_bg == null) _bg = experimentButton.GetComponent<Image>();
            if (_bg != null) _bgDefault = _bg.color;
            _colorsDefault = experimentButton.colors;

            ApplyLook(false);
        }

        void Toggle()
        {
            _running = !_running;
            // One timestamped marker per toggle. StudyLog stamps sid / step / tw (wall clock) / tm automatically;
            // src=button matches the panel-button convention. Never throws into us (StudyLog swallows its own errors).
            // Tagged with the active model + set (blinded condition: A = baseline off / B = baseline on) so the
            // analysis window carries its own configuration and needs no cross-referencing of earlier events.
            var root = Lego.Composition.CompositionRoot.Active;
            int    model = root != null ? root.ActiveModelIndex + 1 : 0;   // 1-based "Model 1"/"Model 2"; 0 = unknown
            string set   = root != null && root.BaselineModeOn ? "B" : "A";
            StudyLog.Event(_running ? "session/experiment_start" : "session/experiment_stop",
                           "button", StudyLog.Kv("running", _running, "model", model, "set", set));
            ApplyLook(_running);
        }

        /// <summary>Reflect the running state on the button: label text + green tint. Dispatched by transition
        /// type so the tint sticks — ColorTint (builder default) is applied via the ColorBlock; Animation/None
        /// tint the background image directly (with the Animator suspended so its clips don't overwrite it).</summary>
        void ApplyLook(bool running)
        {
            if (_label != null) _label.text = running ? "Experiment Running" : "Start Experiment";
            if (experimentButton == null) return;

            if (experimentButton.transition == Selectable.Transition.ColorTint)
            {
                if (running)
                {
                    ColorBlock cb = _colorsDefault;   // keep fadeDuration / colorMultiplier
                    cb.normalColor = cb.selectedColor = cb.highlightedColor = k_runningColor;
                    cb.pressedColor = k_runningPressed;
                    experimentButton.colors = cb;
                }
                else experimentButton.colors = _colorsDefault;
                return;
            }

            if (_animator != null) _animator.enabled = !running;
            if (_bg != null) _bg.color = running ? k_runningColor : _bgDefault;
        }
    }
}
