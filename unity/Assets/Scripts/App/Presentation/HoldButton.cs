using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;

namespace Lego.Presentation
{
    /// <summary>
    /// Distinguishes a SHORT press ("tap") from a LONG press ("hold") on a UI element. Works with the Oculus
    /// poke / ray canvas, which routes standard EventSystem pointer events (IPointerDown/Up) — so both a hand
    /// poke and a controller-ray trigger drive it.
    ///
    /// The LONG press AUTO-FIRES the INSTANT the hold reaches <see cref="longPressSeconds"/> — it does NOT wait
    /// for release — so the user gets immediate feedback (e.g. the button turning green) mid-hold. Releasing
    /// BEFORE the threshold fires the SHORT press instead; releasing AFTER the long press has fired does nothing.
    ///
    /// Attach to a <see cref="UnityEngine.UI.Button"/>'s GameObject alongside the Button (added at runtime); the
    /// Button's own <c>onClick</c> is left with nothing bound, so there is no double-trigger.
    /// </summary>
    public sealed class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        [Tooltip("Hold duration (seconds, unscaled) at which a LONG press AUTO-FIRES mid-hold (no release needed).")]
        [SerializeField] private float longPressSeconds = 1f;

        [Tooltip("Fired on release when the press was SHORTER than the long-press threshold.")]
        public UnityEvent onShortPress = new UnityEvent();

        [Tooltip("Fired the instant the hold REACHES the threshold (does not wait for release).")]
        public UnityEvent onLongPress = new UnityEvent();

        bool  _down;
        bool  _longFired;
        float _downTime;

        /// <summary>Long-press threshold in seconds (also settable from code).</summary>
        public float LongPressSeconds { get => longPressSeconds; set => longPressSeconds = value; }

        public void OnPointerDown(PointerEventData eventData)
        {
            _down = true;
            _longFired = false;
            _downTime = Time.unscaledTime;
        }

        void Update()
        {
            // Auto-fire the long press the INSTANT the hold reaches the threshold — not on release.
            if (_down && !_longFired && Time.unscaledTime - _downTime >= longPressSeconds)
            {
                _longFired = true;
                onLongPress.Invoke();
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (!_down) return;
            _down = false;
            if (!_longFired) onShortPress.Invoke();   // released before the threshold → short press
            // else: the long press already fired mid-hold; releasing does nothing.
        }
    }
}
