using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// A small world-space "is the voice listening?" badge that floats in the lower part of the field of view and
/// follows the head. It reads <see cref="VoiceController"/>'s phase + one-shot cues so you can SEE the always-on
/// listener working — asleep / awake / hearing / thinking — and watch it flash when the wake word lands, a
/// command runs, or something fails. Pairs with the audio cues for hands-free confidence (no panel to look at).
///
/// Self-contained: it builds its own canvas + dot + label at runtime, never blocks pointer rays (no
/// GraphicRaycaster, raycastTarget off), and auto-finds the scene <see cref="VoiceController"/> and camera.
/// Drop the component on any GameObject (or use Tools/Lego/Build Voice Status Indicator) and position via the
/// follow fields — no scene wiring required.
/// </summary>
public sealed class VoiceStatusIndicator : MonoBehaviour
{
    [Header("Sources (auto-found if empty)")]
    [SerializeField] private VoiceController voiceController;
    [Tooltip("Head camera the badge follows / faces. Empty = Camera.main.")]
    [SerializeField] private Camera headCamera;
    [Tooltip("Wake word shown on the asleep label (cosmetic only — match VoiceController's).")]
    [SerializeField] private string wakeWord = "lego";

    [Header("Placement (head-locked)")]
    [Tooltip("Keep the badge pinned in the field of view. Off = it stays where you place it in the scene.")]
    [SerializeField] private bool followCamera = true;
    [Tooltip("Metres in front of the head.")]
    [SerializeField] private float distance = 1.1f;
    [Tooltip("Metres below eye level (negative = down). Keeps it off the model.")]
    [SerializeField] private float verticalOffset = -0.42f;
    [Tooltip("Metres to the right of centre.")]
    [SerializeField] private float horizontalOffset = 0f;
    [Tooltip("Position smoothing — higher snaps faster.")]
    [SerializeField] private float followSharpness = 12f;
    [Tooltip("World-space canvas scale. ~0.0012 ≈ a 0.4 m wide badge.")]
    [SerializeField] private float canvasScale = 0.0012f;

    [Header("Behaviour")]
    [Tooltip("Show a dim 'Mic off' badge when global listening is disabled. Off = hide entirely when disabled.")]
    [SerializeField] private bool showWhenDisabled = true;
    [Tooltip("How long a cue flash (wake / got it / error) holds before settling back to the phase colour.")]
    [SerializeField] private float cueFlashSeconds = 0.9f;

    [Header("Colours")]
    [SerializeField] private Color disabledColor = new(0.45f, 0.45f, 0.50f, 1f);
    [SerializeField] private Color asleepColor   = new(0.30f, 0.45f, 0.70f, 1f);
    [SerializeField] private Color awakeColor    = new(0.20f, 0.75f, 1.00f, 1f);
    [SerializeField] private Color hearingColor  = new(0.55f, 0.90f, 1.00f, 1f);
    [SerializeField] private Color workingColor  = new(1.00f, 0.78f, 0.25f, 1f);
    [SerializeField] private Color dictationColor = new(0.78f, 0.45f, 0.95f, 1f);   // violet = "filling a text field"
    [SerializeField] private Color wakeFlash     = new(0.20f, 0.85f, 1.00f, 1f);
    [SerializeField] private Color actedFlash    = new(0.35f, 0.90f, 0.45f, 1f);
    [SerializeField] private Color errorFlash    = new(0.95f, 0.35f, 0.35f, 1f);

    // Built UI
    private RectTransform _badge;
    private Image _bg, _dot;
    private TMP_Text _label;

    private VoiceController.VoicePhase _phase = VoiceController.VoicePhase.Disabled;
    private float _flashUntil;            // Time.unscaledTime while a cue flash is active
    private Color _flashColor;
    private string _flashText;
    private bool _subscribed;

    // Dictation overlay: while a text field is being filled by voice, show that instead of the command phase.
    private bool _dictating;
    private string _dictationText = "";
    private Color _dictationColorActive;

    void Start()
    {
        if (voiceController == null) voiceController = FindAnyObjectByType<VoiceController>();
        BuildUi();
        Subscribe();
        if (voiceController != null) _phase = voiceController.Phase;
        Render(immediate: true);
    }

    void OnDestroy()
    {
        if (voiceController != null && _subscribed)
        {
            voiceController.PhaseChanged -= OnPhase;
            voiceController.CueFired     -= OnCue;
            voiceController.DictationStatusChanged -= OnDictation;
        }
    }

    void Subscribe()
    {
        if (voiceController == null || _subscribed) return;
        voiceController.PhaseChanged += OnPhase;
        voiceController.CueFired     += OnCue;
        voiceController.DictationStatusChanged += OnDictation;
        _subscribed = true;
    }

    void OnPhase(VoiceController.VoicePhase p) => _phase = p;

    void OnDictation(VoiceController.DictationStatus s)
    {
        switch (s)
        {
            case VoiceController.DictationStatus.Recording:
                _dictating = true; _dictationColorActive = dictationColor; _dictationText = "● Recording"; break;
            case VoiceController.DictationStatus.Transcribing:
                _dictating = true; _dictationColorActive = workingColor;   _dictationText = "Transcribing…"; break;
            case VoiceController.DictationStatus.Done:
                _dictating = false; Flash(actedFlash, "Added ✓"); break;
            case VoiceController.DictationStatus.Empty:
                _dictating = false; Flash(disabledColor, "Nothing heard"); break;
            case VoiceController.DictationStatus.Failed:
                _dictating = false; Flash(errorFlash, "Voice failed"); break;
        }
    }

    void Flash(Color c, string text)
    {
        _flashColor = c; _flashText = text; _flashUntil = Time.unscaledTime + cueFlashSeconds;
    }

    void OnCue(VoiceController.VoiceCue cue)
    {
        switch (cue)
        {
            case VoiceController.VoiceCue.Wake:    _flashColor = wakeFlash;  _flashText = $"\"{wakeWord}\" ✓"; break;
            case VoiceController.VoiceCue.Acted:   _flashColor = actedFlash; _flashText = "Got it ✓";          break;
            case VoiceController.VoiceCue.Error:   _flashColor = errorFlash; _flashText = "Try again";         break;
            default: return;   // Ignored: no flash
        }
        _flashUntil = Time.unscaledTime + cueFlashSeconds;
    }

    void LateUpdate()
    {
        // Late subscribe in case the VoiceController spawned after us.
        if (voiceController == null) { voiceController = FindAnyObjectByType<VoiceController>(); Subscribe(); }

        if (followCamera)
        {
            Camera cam = ResolveCamera();
            if (cam != null)
            {
                Transform c = cam.transform;
                Vector3 target = c.position + c.forward * distance + c.up * verticalOffset + c.right * horizontalOffset;
                float k = 1f - Mathf.Exp(-followSharpness * Time.unscaledDeltaTime);
                transform.position = Vector3.Lerp(transform.position, target, k);
                transform.rotation = Quaternion.LookRotation(c.forward, c.up);   // face the viewer, not mirrored
            }
        }

        Render(immediate: false);
    }

    Camera ResolveCamera()
    {
        if (headCamera != null) return headCamera;
        headCamera = Camera.main;
        return headCamera;
    }

    // ─────────────────────── rendering ───────────────────────

    void Render(bool immediate)
    {
        if (_badge == null) return;

        bool flashing = Time.unscaledTime < _flashUntil;
        bool disabled = _phase == VoiceController.VoicePhase.Disabled;

        bool visible = !disabled || showWhenDisabled || flashing || _dictating;
        if (_badge.gameObject.activeSelf != visible) _badge.gameObject.SetActive(visible);
        if (!visible) return;

        // Priority: a one-shot flash > an active dictation overlay > the steady command phase.
        Color accent; string text; bool pulse;
        if (flashing)        { accent = _flashColor;          text = _flashText;          pulse = true; }
        else if (_dictating) { accent = _dictationColorActive; text = _dictationText;      pulse = true; }
        else                 { accent = PhaseColor(_phase);    text = PhaseLabel(_phase);
                               pulse = _phase == VoiceController.VoicePhase.Hearing; }
        float pulseT = pulse ? (0.78f + 0.22f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 7f))) : 1f;

        if (_dot != null)
        {
            var dc = accent; dc.a = pulseT;
            _dot.color = dc;
            _dot.rectTransform.localScale = Vector3.one * (pulse ? pulseT : 1f);
        }
        if (_label != null)
        {
            _label.text = text;
            _label.color = disabled && !flashing ? new Color(0.85f, 0.85f, 0.88f, 0.75f)
                                                  : new Color(0.96f, 0.97f, 1f, 1f);
        }
        if (_bg != null)
        {
            // Dark, readable backdrop tinted slightly toward the state colour.
            Color baseBg = new(0.07f, 0.08f, 0.10f, 0.82f);
            _bg.color = Color.Lerp(baseBg, accent, 0.12f);
        }
    }

    Color PhaseColor(VoiceController.VoicePhase p) => p switch
    {
        VoiceController.VoicePhase.Disabled => disabledColor,
        VoiceController.VoicePhase.Asleep   => asleepColor,
        VoiceController.VoicePhase.Awake    => awakeColor,
        VoiceController.VoicePhase.Hearing      => hearingColor,
        VoiceController.VoicePhase.Transcribing => workingColor,
        VoiceController.VoicePhase.Working      => workingColor,
        _                                       => asleepColor,
    };

    string PhaseLabel(VoiceController.VoicePhase p) => p switch
    {
        VoiceController.VoicePhase.Disabled => "Mic off",
        VoiceController.VoicePhase.Asleep   => $"Say \"{wakeWord}\"",
        VoiceController.VoicePhase.Awake    => "Listening…",
        VoiceController.VoicePhase.Hearing      => "Hearing…",
        VoiceController.VoicePhase.Transcribing => "Transcribing…",
        VoiceController.VoicePhase.Working      => "Thinking…",
        _                                       => "",
    };

    // ─────────────────────── self-built UI ───────────────────────

    void BuildUi()
    {
        if (_badge != null) return;

        var go = new GameObject("VoiceStatusBadge",
            typeof(RectTransform), typeof(Canvas), typeof(Image), typeof(HorizontalLayoutGroup));
        go.transform.SetParent(transform, false);

        _badge = (RectTransform)go.transform;
        _badge.sizeDelta = new Vector2(360, 96);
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

        // State dot
        var dotGo = new GameObject("Dot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        dotGo.transform.SetParent(_badge, false);
        _dot = dotGo.GetComponent<Image>();
        _dot.sprite = CircleSprite();
        _dot.raycastTarget = false;
        _dot.color = asleepColor;
        var dotLe = dotGo.GetComponent<LayoutElement>();
        dotLe.minWidth = 44; dotLe.preferredWidth = 44; dotLe.minHeight = 44; dotLe.preferredHeight = 44;
        dotLe.flexibleWidth = 0;

        // Label
        var lblGo = new GameObject("Label", typeof(RectTransform));
        lblGo.transform.SetParent(_badge, false);
        _label = lblGo.AddComponent<TextMeshProUGUI>();
        _label.text = "Mic off";
        _label.fontSize = 40;
        _label.color = new Color(0.96f, 0.97f, 1f, 1f);
        _label.alignment = TextAlignmentOptions.MidlineLeft;
        _label.raycastTarget = false;
        var lblLe = lblGo.AddComponent<LayoutElement>();
        lblLe.flexibleWidth = 1;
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
