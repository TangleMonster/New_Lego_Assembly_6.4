using System.Collections;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
using Lego.Study;

namespace LegoAssembly
{
    /// <summary>
    /// Attach to GrabBar. Exposes public methods to be wired in
    /// InteractableUnityEventWrapper (inside ISDK_HandGrabInteraction /
    /// ISDK_RayGrabInteraction) for hover and grab color feedback.
    /// </summary>
    public class GrabBarHighlight : MonoBehaviour
    {
        [SerializeField] private Color _normalColor = new Color(0.22f, 0.22f, 0.22f, 1f);
        [SerializeField] private Color _hoverColor  = new Color(0.40f, 0.70f, 1.00f, 1f);
        [SerializeField] private Color _grabColor   = new Color(0.15f, 0.45f, 0.80f, 1f);
        [SerializeField] private float _fadeDuration = 0.12f;

        // Resolved at runtime from children if not assigned
        [SerializeField] private Image _image;

        private int       _hoverCount;
        private bool      _isGrabbed;
        private Coroutine _fadeRoutine;

        private void Awake()
        {
            if (_image == null)
                _image = GetComponentInChildren<Image>(true);

            if (_image != null)
                _image.color = _normalColor;
        }

        // ── Wire these to InteractableUnityEventWrapper ─────────────────────

        public void OnHoverEnter()
        {
            _hoverCount++;
            if (!_isGrabbed) FadeTo(_hoverColor);
        }

        public void OnHoverExit()
        {
            _hoverCount = Mathf.Max(0, _hoverCount - 1);
            if (!_isGrabbed && _hoverCount == 0) FadeTo(_normalColor);
        }

        public void OnGrabEnter()
        {
            _isGrabbed = true;
            FadeTo(_grabColor);
        }

        public void OnGrabExit()
        {
            _isGrabbed = false;
            FadeTo(_hoverCount > 0 ? _hoverColor : _normalColor);

            // Study logging: the release pose of the panel this bar moves. The bar is a child of the panel
            // root, so the parent's world pose reflects wherever the drag left the panel.
            Transform panel = transform.parent != null ? transform.parent : transform;
            Vector3 p = panel.position;
            StudyLog.Event("ui/panel_move", data: StudyLog.Kv(
                "panel", panel.gameObject.name,
                "pos", p.x.ToString("F2", CultureInfo.InvariantCulture) + ","
                     + p.y.ToString("F2", CultureInfo.InvariantCulture) + ","
                     + p.z.ToString("F2", CultureInfo.InvariantCulture),
                "yaw_deg", Mathf.Round(panel.eulerAngles.y * 10f) / 10f));
        }

        // ────────────────────────────────────────────────────────────────────

        private void FadeTo(Color target)
        {
            if (_image == null) return;
            if (_fadeRoutine != null) StopCoroutine(_fadeRoutine);
            _fadeRoutine = StartCoroutine(LerpColor(target));
        }

        private IEnumerator LerpColor(Color target)
        {
            Color from = _image.color;
            float t    = 0f;
            while (t < 1f)
            {
                t += Time.unscaledDeltaTime / Mathf.Max(_fadeDuration, 0.001f);
                _image.color = Color.Lerp(from, target, Mathf.Clamp01(t));
                yield return null;
            }
            _image.color = target;
        }
    }
}
