using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Serialization;
using TMPro;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Study;

namespace Lego.Presentation
{
    /// <summary>
    /// META-UISET re-skin of <see cref="ControlPanelView"/> — a parallel, fully independent copy so the original
    /// (and its CompositionRoot wiring) stays untouched. Same behaviour: control-panel buttons publish commands,
    /// the hierarchical step counter renders from <see cref="StepChanged"/>, and Check is gated while a verify is
    /// in flight or mid-submodel.
    ///
    /// Unlike the original (which is Init'd by CompositionRoot), this copy ALSO SELF-BOOTSTRAPS off
    /// <see cref="CompositionRoot.Active"/> — publishing via <c>Active.Send</c> and subscribing via
    /// <c>Active.Subscribe</c> — so it can be dropped into the scene with ZERO CompositionRoot changes. (Init is
    /// still honoured for parity.) One cosmetic note for the self-bootstrap path: the model-name label fills in on
    /// the first model switch — the synchronous startup <see cref="ModelSwitched"/> is published before a Start
    /// subscriber exists; the selector's enabled state is seeded immediately from CompositionRoot.ModelCount.
    /// </summary>
    public sealed class ControlPanelMetaView : MonoBehaviour
    {
        [Header("Buttons")]
        [SerializeField] private Button nextStepButton;
        [SerializeField] private Button prevStepButton;
        [SerializeField] private Button zoomInButton;
        [SerializeField] private Button zoomOutButton;
        [SerializeField] private Button rotateLeftButton;
        [SerializeField] private Button rotateRightButton;
        [SerializeField, FormerlySerializedAs("repeatButton")] private Button highlightButton;  // → RepeatHighlightCommand (re-highlight the current step's pieces; static glow, no motion)
        [SerializeField] private Button checkButton;
        [SerializeField] private Button replayLastAnimationButton;
        [SerializeField] private Button reverseButton;    // → PlayReverseCommand (reverse playback / fly out & hover)
        [SerializeField] private Button recenterButton;   // → RecenterCommand (re-locate model onto the ArUco board)

        [Header("Study mode")]
        [Tooltip("Toggles BASELINE study mode (no fly-in / reproduce animations; failed verify red-flashes the " +
                 "step). Optional — leave unassigned to hide the control. Its own label shows the on/off state.")]
        [SerializeField] private Button baselineButton;   // → ToggleBaselineModeCommand

        [Header("Model Selector")]
        [SerializeField] private Button prevModelButton;
        [SerializeField] private Button nextModelButton;
        [SerializeField] private TextMeshProUGUI modelNameText;

        [Header("Counter")]
        [SerializeField] private TextMeshProUGUI currentStepText;
        [SerializeField] private TextMeshProUGUI totalStepsText;
        // Total step count is MODEL data — it comes from StepChanged.Total, not a hardcoded field, so the
        // counter updates automatically when a different model (with a different step count) is loaded.

        [Header("Window Chrome")]
        [Tooltip("Shared collapse-to-title-bar chrome (the Meta builder already adds one). The Minimize/Restore " +
                 "interface below delegates to it; auto-resolved from this GameObject when left unassigned.")]
        [SerializeField] private PanelChrome chrome;

        readonly List<IDisposable> _subs = new List<IDisposable>();
        MessageBus _bus;   // set only on the explicit Init path; null when self-bootstrapped
        bool _inited;

        // Cached selector state from the last ModelSwitched fact.
        int _modelIndex;
        int _modelTotal;

        // The baseline button's own label (resolved at WireUp): text shows ON/OFF, and the color is dimmed to
        // grey while OFF so the button only reads white (like the action buttons) while the toggle is active.
        TextMeshProUGUI _baselineLabel;
        Color _baselineOnColor = Color.white;   // the label's authored color, snapshotted at WireUp
        static readonly Color k_baselineOffColor = new Color(0.55f, 0.55f, 0.55f, 1f);

        // Recenter button real-time-mode feedback: while Auto-Recentering (real-time positioning, toggled by a
        // LONG-PRESS) is ON the label reads "Auto Recentering" and the button tints green. Defaults snapshotted at WireUp.
        TextMeshProUGUI _recenterLabel;
        string _recenterLabelDefault = "Recenter";
        Image _recenterBg;                     // background image to tint (targetGraphic / "Background" child / 1st raycast image)
        Color _recenterBgDefault = Color.white;
        Animator _recenterAnimator;            // Animation-transition buttons drive the bg color via clips → suspend while green
        ColorBlock _recenterColorsDefault;     // ColorTint-transition buttons
        bool _recenterCaptured;
        static readonly Color k_recenterOnColor = new Color(0.20f, 0.72f, 0.35f, 1f);

        // Check is enabled only when a verify is idle AND we're at a top-level boundary (mid-submodel the
        // pieces are staged off to the side, so a placement verify against the step coords isn't meaningful).
        bool _verifyIdle = true;
        bool _atBoundary = true;

        // ─────────────────────── init paths ───────────────────────

        /// <summary>Explicit init (parity with the original; optional — Start self-bootstraps otherwise).</summary>
        public void Init(MessageBus bus)
        {
            if (_inited) return;   // AddListener / Subscribe are not idempotent — wiring runs exactly once
            _inited = true;
            _bus = bus;
            WireUp();
        }

        void Start()
        {
            if (_inited) return;   // Init() may have run first
            _inited = true;
            WireUp();
        }

        void WireUp()
        {
            if (chrome == null) chrome = GetComponent<PanelChrome>();   // resolve the minimize delegate

            Bind(nextStepButton,            () => Publish(new NextStepCommand()));
            Bind(prevStepButton,            () => Publish(new PrevStepCommand()));
            Bind(zoomInButton,              () => Publish(new ZoomCommand(true)));
            Bind(zoomOutButton,             () => Publish(new ZoomCommand(false)));
            Bind(rotateLeftButton,          () => Publish(new RotateCommand(true)));
            Bind(rotateRightButton,         () => Publish(new RotateCommand(false)));
            Bind(checkButton,               () => Publish(new VerifyPlacementCommand()));
            Bind(replayLastAnimationButton, () => Publish(new ReplayLastCommand()));
            // UNIFIED panel (study condition parity) — mirrors ControlPanelView: identical panel in both
            // sets; Replay is the single "show again" control; Highlight/Reverse buttons retired.
            if (highlightButton != null) highlightButton.gameObject.SetActive(false);
            if (reverseButton != null)   reverseButton.gameObject.SetActive(false);
            // Recenter: SHORT press = one-shot position onto the board.
            // NOTE: long-press auto-recenter (real-time positioning toggle) is TEMPORARILY DISABLED — the
            // long-press path (ToggleRealtimePositioningCommand) is left unwired so a hold does nothing; the
            // short-press one-shot Recenter is unchanged. To restore, swap back to:
            //   BindHold(recenterButton, () => Publish(new RecenterCommand()),
            //                            () => Publish(new ToggleRealtimePositioningCommand()));
            Bind(recenterButton, () => Publish(new RecenterCommand()));
            // Baseline is a study-mode switch — guard it against accidental taps: require a 2s HOLD to toggle.
            BindLongPress(baselineButton,   () => Publish(new ToggleBaselineModeCommand()), 2f);
            Bind(prevModelButton,           () => SwitchModel(-1));
            Bind(nextModelButton,           () => SwitchModel(+1));

            if (baselineButton != null) _baselineLabel = baselineButton.GetComponentInChildren<TextMeshProUGUI>();
            if (_baselineLabel != null) _baselineOnColor = _baselineLabel.color;
            ApplyBaselineLook(false);   // BaselineModeModule starts OFF and publishes no initial fact

            AddSub(Subscribe<StepChanged>(OnStepChanged));
            AddSub(Subscribe<VerifyStateChanged>(OnVerifyState));
            AddSub(Subscribe<ModelSwitched>(OnModelSwitched));
            AddSub(Subscribe<BaselineModeChanged>(OnBaselineModeChanged));

            // Recenter button: snapshot its default look, then reflect real-time positioning (long-press) state.
            if (recenterButton != null)
            {
                _recenterLabel = recenterButton.GetComponentInChildren<TextMeshProUGUI>();
                if (_recenterLabel != null) _recenterLabelDefault = _recenterLabel.text;
                _recenterAnimator = recenterButton.GetComponent<Animator>();
                _recenterBg = recenterButton.targetGraphic as Image;
                if (_recenterBg == null)
                    foreach (Image im in recenterButton.GetComponentsInChildren<Image>(true))
                    {
                        if (im.name.ToLower().Contains("background")) { _recenterBg = im; break; }
                        if (_recenterBg == null && im.raycastTarget) _recenterBg = im;
                    }
                if (_recenterBg != null) _recenterBgDefault = _recenterBg.color;
                _recenterColorsDefault = recenterButton.colors;
                _recenterCaptured = true;
            }
            AddSub(Subscribe<RealtimePositioningChanged>(e => ApplyRealtimeLook(e.Active)));

            // Self-bootstrap path missed the synchronous startup ModelSwitched — seed selector state from the
            // public getters (the name fills on the next switch; with one model the selector is just disabled).
            if (_bus == null)
            {
                CompositionRoot root = CompositionRoot.Active;
                if (root != null)
                {
                    _modelTotal = root.ModelCount;
                    _modelIndex = root.ActiveModelIndex;
                    bool canSwitch = _modelTotal > 1;
                    if (prevModelButton != null) prevModelButton.interactable = canSwitch;
                    if (nextModelButton != null) nextModelButton.interactable = canSwitch;
                }
            }
        }

        // ─────────────────────── bus shims (Init bus OR CompositionRoot.Active) ───────────────────────

        void Publish<T>(T msg)
        {
            if (_bus != null) _bus.Publish(msg);
            else CompositionRoot.Active?.Send(msg);
        }

        IDisposable Subscribe<T>(Action<T> handler)
            => _bus != null ? _bus.Subscribe(handler) : CompositionRoot.Active?.Subscribe(handler);

        void AddSub(IDisposable d) { if (d != null) _subs.Add(d); }

        // ─────────────────────── minimize interface ───────────────────────
        // Collapse the panel to its title bar via the shared PanelChrome. These are the programmatic entry
        // points (so voice / gesture / bus can drive minimize the same way the title-bar button does); each
        // safely no-ops when no PanelChrome is present on the panel.

        /// <summary>True when the panel is currently collapsed to its title bar.</summary>
        public bool IsMinimized => chrome != null && chrome.IsMinimized;

        /// <summary>Collapse the panel to its title bar (animated).</summary>
        public void Minimize() => SetMinimized(true);

        /// <summary>Expand the panel from its title bar (animated).</summary>
        public void Restore() => SetMinimized(false);

        /// <summary>Flip between minimized and expanded (animated).</summary>
        public void ToggleMinimized() { if (chrome != null) chrome.Toggle(); }

        /// <summary>Set the minimized state directly (animated).</summary>
        public void SetMinimized(bool minimized) { if (chrome != null) chrome.SetMinimized(minimized, animate: true); }

        // ─────────────────────── model selector ───────────────────────

        /// <summary>Cycle the active model by <paramref name="delta"/> (±1, wrapping). No-op with ≤1 models.</summary>
        void SwitchModel(int delta)
        {
            if (_modelTotal <= 1) return;
            int next = ((_modelIndex + delta) % _modelTotal + _modelTotal) % _modelTotal;
            if (next == _modelIndex) return;
            Publish(new SwitchModelCommand(next));
        }

        void OnModelSwitched(ModelSwitched e)
        {
            _modelIndex = e.Index;
            _modelTotal = e.Total;
            if (modelNameText != null) modelNameText.text = e.DisplayName;
            // Disable the selector when there's nothing to switch to.
            bool canSwitch = e.Total > 1;
            if (prevModelButton != null) prevModelButton.interactable = canSwitch;
            if (nextModelButton != null) nextModelButton.interactable = canSwitch;
        }

        // Study logging: every panel button tags its action (and any commands published during it) as Button.
        static void Bind(Button b, Action a) { if (b != null) b.onClick.AddListener(() => { using (StudyInput.With(StudySource.Button)) a(); }); }

        // Hold-button binding: attach a HoldButton alongside the Button (runtime) so a SHORT press and a LONG press
        // fire different actions. Instance (not static) because Publish routes through _bus / CompositionRoot.Active.
        void BindHold(Button b, Action shortPress, Action longPress)
        {
            if (b == null) return;
            var hold = b.gameObject.GetComponent<HoldButton>();
            if (hold == null) hold = b.gameObject.AddComponent<HoldButton>();
            hold.onShortPress.AddListener(() => { using (StudyInput.With(StudySource.Button)) shortPress(); });
            hold.onLongPress.AddListener(()  => { using (StudyInput.With(StudySource.Button)) longPress(); });
        }

        // Long-press-ONLY binding: the action fires only after holding for `seconds` (auto-fires at the threshold,
        // no release needed); a short tap does nothing. Guards mode-switching actions against accidental taps.
        void BindLongPress(Button b, Action longPress, float seconds)
        {
            if (b == null) return;
            var hold = b.gameObject.GetComponent<HoldButton>();
            if (hold == null) hold = b.gameObject.AddComponent<HoldButton>();
            hold.LongPressSeconds = seconds;
            hold.onLongPress.AddListener(() => { using (StudyInput.With(StudySource.Button)) longPress(); });
        }

        void OnBaselineModeChanged(BaselineModeChanged e) => ApplyBaselineLook(e.On);

        /// <summary>Reflect real-time positioning (Auto-Recentering) on the Recenter button: label + green tint.</summary>
        void ApplyRealtimeLook(bool on)
        {
            if (_recenterLabel != null) _recenterLabel.text = on ? "Auto Recentering" : _recenterLabelDefault;
            if (recenterButton == null || !_recenterCaptured) return;

            if (recenterButton.transition == Selectable.Transition.ColorTint)
            {
                if (on)
                {
                    ColorBlock cb = _recenterColorsDefault;   // keep fadeDuration / colorMultiplier
                    cb.normalColor = cb.selectedColor = cb.highlightedColor = k_recenterOnColor;
                    cb.pressedColor = new Color(0.15f, 0.55f, 0.27f, 1f);
                    recenterButton.colors = cb;
                }
                else recenterButton.colors = _recenterColorsDefault;
                return;
            }

            // Animation (scene button) or None/SpriteSwap: tint the background image directly. Animation clips would
            // overwrite it every frame, so suspend the Animator while green and restore it when off.
            if (_recenterAnimator != null) _recenterAnimator.enabled = !on;
            if (_recenterBg != null) _recenterBg.color = on ? k_recenterOnColor : _recenterBgDefault;
        }

        void ApplyBaselineLook(bool on)
        {
            // Panel parity — mirrors ControlPanelView: Replay stays visible in BOTH sets (Set B re-triggers
            // the highlight via HighlightView); Reverse/Highlight are retired unconditionally at WireUp.

            if (_baselineLabel == null) return;
            // Blinded study labels: "Set: B" = baseline ON, "Set: A" = baseline OFF (treatment).
            _baselineLabel.text  = on ? "Set: B" : "Set: A";
            _baselineLabel.color = on ? _baselineOnColor : k_baselineOffColor;
        }

        // ─────────────────────── counter ───────────────────────

        void OnStepChanged(StepChanged e)
        {
            FormatCounter(e.Position, e.IsAttach);
            _atBoundary = e.AtTopLevelBoundary;
            UpdateCheckButton();
        }

        /// <summary>Renders the hierarchical breadcrumb into the "current / total" fields. A flat step stays
        /// "X / Total". Inside a submodel the deepest level's index sits left of the layout slash and its count
        /// to the right, with the ancestor path prefixed — e.g. "69/83  ›  sub-step 6/7  ›  sub-sub-step 1"
        /// over a total of "2". A SLIDE/attach stop is prefixed "Attach " (e.g. "Attach 69/83  ›  sub-step 6").
        /// (ASCII marker — the counter font LiberationSans SDF has no CJK glyphs and there is no CJK fallback,
        /// so non-ASCII text renders as tofu boxes; keep counter text ASCII unless a CJK fallback font is added.)</summary>
        void FormatCounter(StepPosition pos, bool isAttach)
        {
            int depth = pos.Depth;
            if (depth <= 0) return;   // empty placeholder — leave the fields as-is

            var sb = new StringBuilder();
            if (isAttach) sb.Append("Attach ");
            for (int i = 0; i < depth - 1; i++)
                sb.Append(LevelLabel(i)).Append(pos[i].Index + 1).Append('/').Append(pos[i].Count).Append("  ›  ");

            StepPosition.Level last = pos[depth - 1];
            sb.Append(LevelLabel(depth - 1)).Append(last.Index + 1);

            if (currentStepText != null) currentStepText.text = sb.ToString();
            if (totalStepsText != null) totalStepsText.text = last.Count.ToString();
        }

        /// <summary>"" for the top level, "sub-step " for the first submodel level, "sub-sub-step " for the
        /// next, and so on.</summary>
        static string LevelLabel(int level)
        {
            if (level <= 0) return string.Empty;
            var sb = new StringBuilder();
            for (int i = 0; i < level; i++) sb.Append("sub-");
            return sb.Append("step ").ToString();
        }

        void OnVerifyState(VerifyStateChanged e)
        {
            _verifyIdle = e.Status == 0;   // Status 0 == Idle
            UpdateCheckButton();
        }

        void UpdateCheckButton()
        {
            if (checkButton != null) checkButton.interactable = _verifyIdle && _atBoundary;
        }

        void OnDestroy() { foreach (IDisposable s in _subs) s.Dispose(); }
    }
}
