using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LegoAssembly
{
    /// <summary>
    /// Attach to TextTileButton_IconAndLabel_Toggle to give color feedback: fade on hover, turn white on click.
    /// Added automatically by GridMenuController, no manual attachment needed.
    /// </summary>
    [RequireComponent(typeof(Toggle))]
    public class ButtonColorEffect : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        // Colors for the three states (adjustable in the Inspector)
        [SerializeField] private Color _normalColor   = new Color(0.29f, 0.29f, 0.29f, 1f);
        [SerializeField] private Color _hoverColor    = new Color(0.55f, 0.55f, 0.55f, 1f);
        [SerializeField] private Color _selectedColor = Color.white;
        [SerializeField] private float _fadeDuration  = 0.12f;

        private Toggle _toggle;
        private Image  _backgroundImage;
        private bool   _isHovered;

        private void Awake()
        {
            _toggle          = GetComponent<Toggle>();
            _backgroundImage = FindBackgroundImage();

            // Disable the Toggle's built-in color transition; this script takes over
            _toggle.transition = Selectable.Transition.None;

            // Disable the Animator (if any) to avoid conflicts with color control
            var animator = GetComponent<Animator>();
            if (animator != null)
                animator.enabled = false;
        }

        private void OnEnable()
        {
            _toggle.onValueChanged.AddListener(HandleToggleChanged);
            SetColorInstant(_normalColor);
        }

        private void OnDisable()
        {
            _toggle.onValueChanged.RemoveListener(HandleToggleChanged);
            _isHovered = false;
        }

        // ── Hover enter: fade ──────────────────────────────────────────────
        public void OnPointerEnter(PointerEventData eventData)
        {
            _isHovered = true;
            if (!_toggle.isOn)
                StartLerp(_hoverColor);
        }

        // ── Hover exit: restore ────────────────────────────────────────────
        public void OnPointerExit(PointerEventData eventData)
        {
            _isHovered = false;
            if (!_toggle.isOn)
                StartLerp(_normalColor);
        }

        // ── Click (Toggle state change): turn white / restore ──────────────
        private void HandleToggleChanged(bool isOn)
        {
            Color target = isOn
                ? _selectedColor
                : (_isHovered ? _hoverColor : _normalColor);
            StartLerp(target);
        }

        // ── Color fade ─────────────────────────────────────────────────────
        private void StartLerp(Color target)
        {
            StopAllCoroutines();
            StartCoroutine(LerpColor(target));
        }

        private IEnumerator LerpColor(Color target)
        {
            if (_backgroundImage == null) yield break;

            Color from = _backgroundImage.color;
            float t    = 0f;
            while (t < 1f)
            {
                t += Time.unscaledDeltaTime / _fadeDuration;
                _backgroundImage.color = Color.Lerp(from, target, Mathf.Clamp01(t));
                yield return null;
            }
            _backgroundImage.color = target;
        }

        private void SetColorInstant(Color color)
        {
            if (_backgroundImage != null)
                _backgroundImage.color = color;
        }

        // ── Find background Image ──────────────────────────────────────────
        private Image FindBackgroundImage()
        {
            // Prefer the child named "Background"
            foreach (Transform child in GetComponentsInChildren<Transform>(true))
            {
                if (child.name == "Background")
                {
                    var img = child.GetComponent<Image>();
                    if (img != null) return img;
                }
            }
            // Fall back to the first Image if none is found
            return GetComponentInChildren<Image>(true);
        }
    }
}
