using System;
using UnityEngine;
using UnityEngine.UI;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Study;

namespace Lego.Presentation
{
    /// <summary>
    /// Two-button (Easy / Hard) model selector with a persistent green "selected" state — the replacement
    /// for the old ‹ name › arrow selector. Additive and SELF-BOOTSTRAPPING off <see cref="CompositionRoot.Active"/>
    /// (no CompositionRoot wiring needed), mirroring <see cref="ControlPanelMetaView"/>'s bus shim.
    ///
    /// Each button is a LONG-PRESS toggle (guarded against accidental taps, exactly like the baseline / experiment
    /// markers): holding it for <see cref="longPressSeconds"/> publishes <see cref="SwitchModelCommand"/>(index) the
    /// instant the threshold is reached (a short tap does nothing). The green highlight is then driven by the
    /// resulting <see cref="ModelSwitched"/> fact — so the visual always reflects the ACTUAL active model
    /// (single source of truth), and stays green until the other model becomes active. Holding the already-active
    /// button is a no-op (stays green).
    ///
    /// The highlight is applied by tinting each button's rounded <c>Content/Background</c> graphic directly; the
    /// Button's own transition is set to None and its Animator disabled so nothing overwrites that colour.
    /// </summary>
    public sealed class ModelSelectorButtons : MonoBehaviour
    {
        [Header("Buttons")]
        [SerializeField] private Button easyButton;   // selects catalog index `easyIndex` (car_easy)
        [SerializeField] private Button hardButton;   // selects catalog index `hardIndex` (car_hard)

        [Header("Catalog indices")]
        [SerializeField] private int easyIndex = 0;
        [SerializeField] private int hardIndex = 1;

        [Header("Activation")]
        [Tooltip("Seconds the button must be held to switch model (guards against accidental taps). A short tap does nothing.")]
        [SerializeField] private float longPressSeconds = 1.5f;

        [Header("Colours")]
        [Tooltip("Background tint of the currently-selected model's button.")]
        [SerializeField] private Color selectedColor   = new Color(0.18f, 0.65f, 0.30f, 1f);  // green
        [Tooltip("Background tint of the non-selected button.")]
        [SerializeField] private Color unselectedColor = new Color(1f, 1f, 1f, 0.10f);

        IDisposable _sub;
        Graphic _easyBg, _hardBg;

        void Start()
        {
            _easyBg = ResolveBg(easyButton);
            _hardBg = ResolveBg(hardButton);
            Neutralize(easyButton);
            Neutralize(hardButton);

            AddHold(easyButton, easyIndex);
            AddHold(hardButton, hardIndex);

            CompositionRoot root = CompositionRoot.Active;
            if (root != null)
            {
                _sub = root.Subscribe<ModelSwitched>(OnModelSwitched);
                // The synchronous startup ModelSwitched fired before this Start subscriber existed — seed from
                // the current active index, and disable Hard when there's no second model registered.
                Highlight(root.ActiveModelIndex);
                if (hardButton != null) hardButton.interactable = root.ModelCount > hardIndex;
            }
            else
            {
                Highlight(easyIndex);   // editor / no-root fallback: show Easy selected
            }
        }

        /// <summary>Wire a LONG press on <paramref name="b"/> to select model <paramref name="index"/>. HoldButton is
        /// added at runtime alongside the Button and auto-fires mid-hold; the Button's own onClick stays unbound so
        /// there is no double-trigger. The <c>interactable</c> guard is re-checked at fire time (pointer events reach
        /// HoldButton even on a disabled Button) so Hard stays inert while there's no second model registered.</summary>
        void AddHold(Button b, int index)
        {
            if (b == null) return;
            var hold = b.gameObject.GetComponent<HoldButton>();
            if (hold == null) hold = b.gameObject.AddComponent<HoldButton>();
            hold.LongPressSeconds = longPressSeconds;
            hold.onLongPress.AddListener(() => { if (b.interactable) Select(index); });
        }

        /// <summary>Request the model at <paramref name="index"/>; no-op if it's already active.</summary>
        void Select(int index)
        {
            CompositionRoot root = CompositionRoot.Active;
            if (root == null || root.ActiveModelIndex == index) return;
            using (StudyInput.With(StudySource.Button)) root.Send(new SwitchModelCommand(index));
        }

        void OnModelSwitched(ModelSwitched e) => Highlight(e.Index);

        void Highlight(int activeIndex)
        {
            if (_easyBg != null) _easyBg.color = activeIndex == easyIndex ? selectedColor : unselectedColor;
            if (_hardBg != null) _hardBg.color = activeIndex == hardIndex ? selectedColor : unselectedColor;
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
