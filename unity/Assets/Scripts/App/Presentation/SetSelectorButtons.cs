using System;
using UnityEngine;
using UnityEngine.UI;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Study;

namespace Lego.Presentation
{
    /// <summary>
    /// Two-button (Set A / Set B) study-condition selector with a persistent green "selected" state — the
    /// replacement for the old single Baseline toggle button, mirroring <see cref="ModelSelectorButtons"/>
    /// exactly (same self-bootstrapping off <see cref="CompositionRoot.Active"/>, same long-press guard,
    /// same background-tint highlight).
    ///
    /// Set A = baseline OFF (treatment, guidance animations on); Set B = baseline ON. Each button long-press
    /// publishes <see cref="SetBaselineModeCommand"/> with the explicit state (idempotent — holding the
    /// already-active set is a no-op inside BaselineModeModule). The highlight is driven by the resulting
    /// <see cref="BaselineModeChanged"/> fact, so the visual always reflects the ACTUAL mode, including flips
    /// from other sources (session condition enforcement, debug).
    /// </summary>
    public sealed class SetSelectorButtons : MonoBehaviour
    {
        [Header("Buttons")]
        [SerializeField] private Button setAButton;   // baseline OFF (treatment)
        [SerializeField] private Button setBButton;   // baseline ON

        [Header("Activation")]
        [Tooltip("Seconds the button must be held to switch set (guards against accidental taps). A short tap does nothing.")]
        [SerializeField] private float longPressSeconds = 1.5f;

        [Header("Colours")]
        [Tooltip("Background tint of the currently-selected set's button.")]
        [SerializeField] private Color selectedColor   = new Color(0.18f, 0.65f, 0.30f, 1f);  // green
        [Tooltip("Background tint of the non-selected button.")]
        [SerializeField] private Color unselectedColor = new Color(1f, 1f, 1f, 0.10f);

        IDisposable _sub;
        Graphic _aBg, _bBg;

        void Start()
        {
            _aBg = ResolveBg(setAButton);
            _bBg = ResolveBg(setBButton);
            Neutralize(setAButton);
            Neutralize(setBButton);

            AddHold(setAButton, false);
            AddHold(setBButton, true);

            CompositionRoot root = CompositionRoot.Active;
            if (root != null)
            {
                _sub = root.Subscribe<BaselineModeChanged>(e => Highlight(e.On));
                // BaselineModeModule publishes no initial fact — seed from the current state.
                Highlight(root.BaselineModeOn);
            }
            else
            {
                Highlight(false);   // editor / no-root fallback: show Set A selected (module default = OFF)
            }
        }

        /// <summary>Wire a LONG press on <paramref name="b"/> to select the given baseline state. HoldButton is
        /// added at runtime alongside the Button and auto-fires mid-hold; the Button's own onClick stays unbound
        /// so there is no double-trigger.</summary>
        void AddHold(Button b, bool baselineOn)
        {
            if (b == null) return;
            var hold = b.gameObject.GetComponent<HoldButton>();
            if (hold == null) hold = b.gameObject.AddComponent<HoldButton>();
            hold.LongPressSeconds = longPressSeconds;
            hold.onLongPress.AddListener(() => { if (b.interactable) Select(baselineOn); });
        }

        /// <summary>Request the given set; BaselineModeModule no-ops (and publishes nothing) if already there.</summary>
        void Select(bool baselineOn)
        {
            CompositionRoot root = CompositionRoot.Active;
            if (root == null) return;
            using (StudyInput.With(StudySource.Button)) root.Send(new SetBaselineModeCommand(baselineOn));
        }

        void Highlight(bool baselineOn)
        {
            if (_aBg != null) _aBg.color = baselineOn ? unselectedColor : selectedColor;
            if (_bBg != null) _bBg.color = baselineOn ? selectedColor : unselectedColor;
        }

        /// <summary>The rounded pill graphic to tint — the Meta button's <c>Content/Background</c>, falling back
        /// to the Selectable's targetGraphic or the first child Graphic.</summary>
        static Graphic ResolveBg(Button b)
        {
            if (b == null) return null;
            Transform t = b.transform.Find("Content/Background");
            if (t != null) { var g = t.GetComponent<Graphic>(); if (g != null) return g; }
            return b.targetGraphic != null ? b.targetGraphic : b.GetComponentInChildren<Graphic>();
        }

        /// <summary>Stop the Button's own transition/animator from overwriting the highlight colour.</summary>
        static void Neutralize(Button b)
        {
            if (b == null) return;
            b.transition = Selectable.Transition.None;
            var anim = b.GetComponent<Animator>();
            if (anim != null) anim.enabled = false;
        }

        void OnDestroy() { _sub?.Dispose(); }
    }
}
