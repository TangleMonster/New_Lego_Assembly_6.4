using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Study;

namespace Lego.Presentation
{
    /// <summary>
    /// Shared window chrome for the world-space panels (Chat / Piece-list / Step-summary): a persistent
    /// title row with a minimize toggle that collapses the panel to just that row and back. Pure uGUI — no
    /// MessageBus dependency, so it can sit on any panel built by the editor builders.
    ///
    /// Minimize hides the <see cref="content"/> child and shrinks the panel RectTransform's height to
    /// <see cref="titleBarHeight"/> (animated, unscaled-time ease-out so it works while paused); restore
    /// reverses it. The expanded height is captured at Awake from the panel's current sizeDelta, so the
    /// builder just sets the full size and PanelChrome remembers it.
    /// </summary>
    public sealed class PanelChrome : MonoBehaviour
    {
        [Tooltip("The RectTransform to resize on minimize. Defaults to this GameObject's RectTransform.")]
        [SerializeField] private RectTransform panel;
        [Tooltip("The collapsible body — everything BELOW the title row. Hidden while minimized.")]
        [SerializeField] private GameObject content;
        [Tooltip("Button in the title row that toggles minimize/restore.")]
        [SerializeField] private Button toggleButton;
        [Tooltip("Optional glyph on the toggle button: shows '–' when expanded, '+' when minimized.")]
        [SerializeField] private TMP_Text toggleIcon;

        [Header("Behavior")]
        [Tooltip("Height the panel collapses to (the title row). World-units before the canvas 0.001 scale.")]
        [SerializeField] private float titleBarHeight = 48f;
        [Tooltip("Collapse/expand animation length (seconds, unscaled). 0 = instant.")]
        [SerializeField] private float animDuration = 0.18f;
        [Tooltip("Start collapsed.")]
        [SerializeField] private bool startMinimized = false;

        Vector2 _expandedSize;
        bool _minimized;
        bool _captured;
        Coroutine _anim;

        public bool IsMinimized => _minimized;

        void Awake()
        {
            if (panel == null) panel = transform as RectTransform;
            CaptureExpanded();
            if (toggleButton != null) toggleButton.onClick.AddListener(Toggle);
            ApplyInstant(startMinimized);
        }

        void CaptureExpanded()
        {
            if (_captured || panel == null) return;
            _expandedSize = panel.sizeDelta;
            _captured = true;
        }

        /// <summary>Flip between minimized and expanded (animated).</summary>
        public void Toggle()
        {
            SetMinimized(!_minimized, animate: true);
            StudyLog.Event("ui/panel_toggle", data: StudyLog.Kv("panel", gameObject.name, "minimized", _minimized));
        }

        public void SetMinimized(bool minimized, bool animate)
        {
            CaptureExpanded();
            _minimized = minimized;
            UpdateIcon();

            // Flip body visibility at the START in both directions: minimizing hides it then the bg shrinks
            // away; restoring shows it then the bg grows to reveal (an "unroll" — brief, negligible clip).
            if (content != null) content.SetActive(!minimized);

            float targetH = minimized ? titleBarHeight : _expandedSize.y;
            if (_anim != null) StopCoroutine(_anim);
            if (!animate || animDuration <= 0f || !isActiveAndEnabled) SetHeight(targetH);
            else _anim = StartCoroutine(Animate(targetH));
        }

        void ApplyInstant(bool minimized)
        {
            _minimized = minimized;
            UpdateIcon();
            SetHeight(minimized ? titleBarHeight : _expandedSize.y);
            if (content != null) content.SetActive(!minimized);
        }

        IEnumerator Animate(float targetH)
        {
            float from = panel.sizeDelta.y;
            float t = 0f;
            while (t < 1f)
            {
                t += Time.unscaledDeltaTime / Mathf.Max(animDuration, 0.0001f);
                float p = Mathf.Clamp01(t);
                p = 1f - (1f - p) * (1f - p);   // ease-out quad (matches the fly-in / aruco-reset feel)
                SetHeight(Mathf.Lerp(from, targetH, p));
                yield return null;
            }
            SetHeight(targetH);
            _anim = null;
        }

        void SetHeight(float h)
        {
            Vector2 s = panel.sizeDelta;
            panel.sizeDelta = new Vector2(s.x, h);
        }

        void UpdateIcon()
        {
            if (toggleIcon != null) toggleIcon.text = _minimized ? "+" : "-";
        }
    }
}
