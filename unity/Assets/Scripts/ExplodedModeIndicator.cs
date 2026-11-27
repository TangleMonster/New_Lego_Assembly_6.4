using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Composition;
using Lego.Core.Messaging;

/// <summary>
/// The EXPLODED-VIEW mode badge — the visible "you are in 爆炸图 mode" indicator. A small head-locked
/// world-space pill in the UPPER field of view (the voice badge owns the lower edge) that appears the
/// moment X arms the mode and disappears when it drops. Two states:
///   • armed, build intact — cyan, steady:  "Exploded View: fist-to-open explodes"
///   • pieces out          — orange, pulsing dot: "Exploded: open-to-fist collapses"
/// The label doubles as the gesture hint, so the mode is discoverable without a manual; it also signals
/// WHY screenshot mode refuses to open while armed.
///
/// Modeled on <see cref="VoiceStatusIndicator"/>: builds its own canvas + dot + label at runtime
/// (procedural sprites, no art assets), never blocks pointer rays (no GraphicRaycaster, raycastTarget
/// off), and reads state from the <see cref="ExplodedViewChanged"/> bus fact via CompositionRoot.
/// ASCII-only label text — the project's only TMP font (LiberationSans SDF) has no CJK/arrow glyphs.
/// Drop on any GameObject (Tools/Lego/Setup Exploded View adds it to GestureControl).
/// </summary>
public sealed class ExplodedModeIndicator : MonoBehaviour
{
    [Header("Placement (head-locked, upper field of view)")]
    [Tooltip("Head camera the badge follows / faces. Empty = Camera.main.")]
    [SerializeField] private Camera headCamera;
    [Tooltip("Metres in front of the head.")]
    [SerializeField] private float distance = 1.1f;
    [Tooltip("Metres above eye level (positive = up). Upper band keeps it off the model and the voice badge.")]
    [SerializeField] private float verticalOffset = 0.32f;
    [Tooltip("Metres to the right of centre.")]
    [SerializeField] private float horizontalOffset = 0f;
    [Tooltip("Position smoothing — higher snaps faster.")]
    [SerializeField] private float followSharpness = 12f;
    [Tooltip("World-space canvas scale. ~0.0012 ≈ a 0.5 m wide badge.")]
    [SerializeField] private float canvasScale = 0.0012f;

    [Header("Labels (ASCII only — LiberationSans SDF has no CJK/arrow glyphs)")]
    [SerializeField] private string armedText    = "Exploded View: fist-to-open explodes";
    [SerializeField] private string explodedText = "Exploded: open-to-fist collapses";

    [Header("Colours")]
    [SerializeField] private Color armedColor    = new(0.20f, 0.75f, 1.00f, 1f);   // cyan  = armed, build intact
    [SerializeField] private Color explodedColor = new(1.00f, 0.60f, 0.15f, 1f);   // orange = pieces out

    // Built UI
    private RectTransform _badge;
    private Image _bg, _dot;
    private TMP_Text _label;

    private IDisposable _stateSub;
    private bool _modeOn, _exploded;

    void Start()
    {
        BuildUi();
        EnsureSubscribed();
        Render();
    }

    void OnDestroy()
    {
        _stateSub?.Dispose();
        _stateSub = null;
    }

    /// <summary>Bus subscription with a retry: CompositionRoot.Active can be null for the first frames if
    /// scene-load order runs this Start before the root's Awake wiring completes.</summary>
    void EnsureSubscribed()
    {
        if (_stateSub != null) return;
        _stateSub = CompositionRoot.Active?.Subscribe<ExplodedViewChanged>(e =>
        {
            _modeOn = e.ModeOn;
            _exploded = e.Exploded;
            Render();
        });
    }

    void LateUpdate()
    {
        EnsureSubscribed();
        if (!_modeOn) return;   // hidden — nothing to follow or pulse

        Camera cam = ResolveCamera();
        if (cam != null)
        {
            Transform c = cam.transform;
            Vector3 target = c.position + c.forward * distance + c.up * verticalOffset + c.right * horizontalOffset;
            float k = 1f - Mathf.Exp(-followSharpness * Time.unscaledDeltaTime);
            transform.position = Vector3.Lerp(transform.position, target, k);
            transform.rotation = Quaternion.LookRotation(c.forward, c.up);   // face the viewer, not mirrored
        }

        // Pulse the dot while the pieces are out (matches the voice badge's 'hearing' pulse feel).
        if (_exploded && _dot != null)
        {
            float pulseT = 0.78f + 0.22f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 7f));
            var dc = explodedColor; dc.a = pulseT;
            _dot.color = dc;
            _dot.rectTransform.localScale = Vector3.one * pulseT;
        }
    }

    Camera ResolveCamera()
    {
        if (headCamera != null) return headCamera;
        headCamera = Camera.main;
        return headCamera;
    }

    void Render()
    {
        if (_badge == null) return;

        if (_badge.gameObject.activeSelf != _modeOn) _badge.gameObject.SetActive(_modeOn);
        if (!_modeOn) return;

        Color accent = _exploded ? explodedColor : armedColor;
        if (_dot != null)
        {
            _dot.color = accent;
            _dot.rectTransform.localScale = Vector3.one;
        }
        if (_label != null) _label.text = _exploded ? explodedText : armedText;
        if (_bg != null)
        {
            Color baseBg = new(0.07f, 0.08f, 0.10f, 0.82f);
            _bg.color = Color.Lerp(baseBg, accent, 0.12f);
        }

        // Snap in front of the head on appear so the badge doesn't lerp in from a stale position.
        Camera cam = ResolveCamera();
        if (cam != null)
        {
            Transform c = cam.transform;
            transform.position = c.position + c.forward * distance + c.up * verticalOffset + c.right * horizontalOffset;
            transform.rotation = Quaternion.LookRotation(c.forward, c.up);
        }
    }

    // ─────────────────────── self-built UI (VoiceStatusIndicator idiom) ───────────────────────

    void BuildUi()
    {
        if (_badge != null) return;

        var go = new GameObject("ExplodedModeBadge",
            typeof(RectTransform), typeof(Canvas), typeof(Image), typeof(HorizontalLayoutGroup));
        go.transform.SetParent(transform, false);

        _badge = (RectTransform)go.transform;
        _badge.sizeDelta = new Vector2(560, 96);
        _badge.localScale = Vector3.one * canvasScale;
        _badge.localPosition = Vector3.zero;
        _badge.localRotation = Quaternion.identity;

        go.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;   // no GraphicRaycaster → never eats rays

        _bg = go.GetComponent<Image>();
        _bg.color = new Color(0.07f, 0.08f, 0.10f, 0.82f);
        _bg.raycastTarget = false;
        _bg.sprite = RoundedSprite();
        _bg.type = Image.Type.Sliced;

        var hlg = go.GetComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(26, 26, 12, 12);
        hlg.spacing = 18;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true; hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false; hlg.childForceExpandHeight = false;   // keep the dot square

        var dotGo = new GameObject("Dot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        dotGo.transform.SetParent(_badge, false);
        _dot = dotGo.GetComponent<Image>();
        _dot.sprite = CircleSprite();
        _dot.raycastTarget = false;
        _dot.color = armedColor;
        var dotLe = dotGo.GetComponent<LayoutElement>();
        dotLe.minWidth = 44; dotLe.preferredWidth = 44; dotLe.minHeight = 44; dotLe.preferredHeight = 44;
        dotLe.flexibleWidth = 0;

        var lblGo = new GameObject("Label", typeof(RectTransform));
        lblGo.transform.SetParent(_badge, false);
        _label = lblGo.AddComponent<TextMeshProUGUI>();
        _label.text = armedText;
        _label.fontSize = 40;
        _label.color = new Color(0.96f, 0.97f, 1f, 1f);
        _label.alignment = TextAlignmentOptions.MidlineLeft;
        _label.raycastTarget = false;
        var lblLe = lblGo.AddComponent<LayoutElement>();
        lblLe.flexibleWidth = 1;

        _badge.gameObject.SetActive(false);   // hidden until the mode arms
    }

    // Procedurally generated sprites so the badge ships no art assets.

    static Sprite _circle;
    static Sprite CircleSprite()
    {
        if (_circle != null) return _circle;
        const int n = 64; float r = n / 2f - 1f; Vector2 c = new(n / 2f, n / 2f);
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), c);
                float a = Mathf.Clamp01(r - d);   // 1px antialiased edge
                px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
        tex.SetPixels32(px); tex.Apply();
        _circle = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        return _circle;
    }

    static Sprite _rounded;
    static Sprite RoundedSprite()
    {
        if (_rounded != null) return _rounded;
        const int n = 48; const float rad = 14f;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = Mathf.Max(rad - x, x - (n - 1 - rad), 0f);
                float dy = Mathf.Max(rad - y, y - (n - 1 - rad), 0f);
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(rad - d + 1f);
                px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
        tex.SetPixels32(px); tex.Apply();
        _rounded = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f,
                                 0, SpriteMeshType.FullRect, new Vector4(rad, rad, rad, rad));
        return _rounded;
    }
}
