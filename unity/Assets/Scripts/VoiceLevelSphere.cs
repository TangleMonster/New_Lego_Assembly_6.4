using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Composition;
using Lego.Core.Messaging;

/// <summary>
/// Head-locked voice HUD: a MODEL sits in the centre, flanked on BOTH SIDES by a symmetric bar-graph "wave"
/// equaliser. The waves only appear while the assistant is listening, and — with the default zero idle floor —
/// stay FLAT until real sound arrives, so they don't auto-wave the instant the mic goes hot (e.g. right after
/// the "lego" wake word); they only fluctuate once you actually speak. The centre model's behaviour depends on
/// WHICH kind of listening: during text-field DICTATION it stays perfectly still ("asleep") so only the waves
/// move, but while listening for a spoken COMMAND after the "lego" wake word it REACTS, pulsing with your voice.
/// The model is swapped ONLY inside a confirmed "lego" SESSION — from when the wake word is recognised
/// (Phase → Awake) through the command and its processing, until the listener sleeps again. Two sub-states:
///   • LISTENING — armed / capturing the command / transcribing it → an optional SECOND "listening" model.
///   • THINKING — awaiting a VLM reply (a "lego check" verify or a "lego chat …" answer, until it lands in the
///     chat panel; the AssistantBusyChanged bus fact) → an optional THIRD "thinking" model with a slow spin.
///     Only VLM commands reach THINKING, and the mic is PAUSED throughout (VoiceController).
/// Every other time — idle, dictation, or merely Hearing a sound that isn't yet "lego" — shows the default
/// model, untouched. Unassigned slots fall back to the default model, and only the shown model renders (hidden
/// ones cost nothing per frame). The session is held alive across the VLM round-trip so a slow reply (60s+)
/// stays covered.
///
/// Requirements this implements:
///   • Centre = your own model (a prefab is instantiated, an existing scene Transform is used in place, or a
///     placeholder sphere is built if neither is assigned — so a bare scene never breaks).
///   • Sides = a wave equaliser, <see cref="barsPerSide"/> bars on each side, mirrored so it reads as sound
///     radiating out from the model.
///   • The waves are shown ONLY while listening — a tap-to-talk capture window
///     (<see cref="VoiceController.IsCaptureWindowOpen"/>) or, in Active always-on mode, while the listener is
///     Awake / Hearing. Otherwise there are no waves, just the model.
///   • Text-field DICTATION (<see cref="VoiceController.IsDictating"/> — chat / piece-search voice input): the
///     model is HELD STILL at its rest scale; only the bars move.
///   • Inside a lego session the (activated) model REACTS, pulsing with mic loudness
///     (<see cref="modelReactsWhileListening"/>) plus a one-shot pop on the wake word
///     (<see cref="modelWakePop"/>). Outside a session the default model stays calm; idle reaction is opt-in
///     via <see cref="modelReactsToVolumeWhenIdle"/>.
///
/// Self-contained: it head-locks to the field of view, strips colliders off everything it spawns so it never
/// blocks pointer rays, and auto-finds the scene <see cref="VoiceController"/> + camera. Drop the component on
/// a GameObject (or use Tools/Lego/Build Voice Level Sphere) and assign your model — no other wiring needed.
/// </summary>
public sealed class VoiceLevelSphere : MonoBehaviour
{
    [Header("Sources (auto-found if empty)")]
    [SerializeField] private VoiceController voiceController;
    [Tooltip("Head camera the HUD follows / faces. Empty = Camera.main.")]
    [SerializeField] private Camera headCamera;

    [Header("Centre model")]
    [Tooltip("Your model as a PREFAB — instantiated at runtime and placed in the centre. " +
             "Empty (and no Model Instance) = a placeholder sphere so the scene still shows something.")]
    [SerializeField] private GameObject modelPrefab;
    [Tooltip("Use THIS existing scene object as the centre model instead of instantiating the prefab. " +
             "Takes priority over Model Prefab when set — it is reparented under the HUD anchor in place.")]
    [SerializeField] private Transform modelInstance;
    [Tooltip("Auto-scale the model so its largest dimension is this many metres. 0 = keep the model's own scale.")]
    [SerializeField] private float autoFitSize = 0.12f;
    [Tooltip("Extra uniform scale multiplier applied on top of the auto-fit.")]
    [SerializeField] private float modelScale = 1f;
    [Tooltip("Local position offset of the model from the HUD anchor (metres).")]
    [SerializeField] private Vector3 modelOffset = Vector3.zero;
    [Tooltip("Local rotation offset of the model (degrees) — spin it to face you.")]
    [SerializeField] private Vector3 modelEuler = Vector3.zero;
    [Tooltip("Render the model ON TOP of the world-space panels so a panel can never hide it. (Panels draw in " +
             "the transparent queue WITHOUT writing depth, so an ordinary opaque model gets painted over.) This " +
             "instantiates the model's materials and bumps their render queue; where the shader exposes _ZTest " +
             "it also draws over solid geometry. On by default.")]
    [SerializeField] private bool renderOnTop = true;
    [Tooltip("Render queue used by Render On Top. 4000 = after world-space UI (≈3000), so panels can't cover it.")]
    [SerializeField] private int onTopRenderQueue = 4000;

    [Header("Activated model (after \"lego\")")]
    [Tooltip("Optional SECOND model, swapped in only once the \"lego\" wake word is CONFIRMED (VoicePhase.Awake — " +
             "armed for a command) and swapped back to the default model when it returns to sleep. Merely hearing " +
             "a sound (before it transcribes to \"lego\") does NOT count. Empty = keep the default model the whole " +
             "time. As a prefab it is instantiated at runtime.")]
    [SerializeField] private GameObject activeModelPrefab;
    [Tooltip("Use THIS existing scene object as the activated model (reparented in place). Priority over Active " +
             "Model Prefab. It shares the same placement / auto-fit / rotation / render-on-top as the default model.")]
    [SerializeField] private Transform activeModelInstance;

    [Header("Processing model (\"thinking\")")]
    [Tooltip("Optional THINKING model — shown while the assistant awaits a VLM reply INSIDE a lego session: a " +
             "\"lego check\" verify or a \"lego chat …\" answer, until it lands in the chat panel. Only VLM " +
             "commands reach this, and the mic is PAUSED throughout (VoiceController). Plain navigation and the " +
             "command's own transcribe stay on the listening model. Empty = keep the listening model.")]
    [SerializeField] private GameObject processingModelPrefab;
    [Tooltip("Use THIS existing scene object as the processing model (reparented in place). Priority over " +
             "Processing Model Prefab.")]
    [SerializeField] private Transform processingModelInstance;
    [Tooltip("Spin the processing model around its up axis while thinking (degrees/second) so a frozen model " +
             "doesn't look stalled. 0 = no spin.")]
    [SerializeField] private float processingSpinDegPerSec = 120f;
    [Tooltip("Safety cap (seconds) for the 'awaiting VLM reply' processing state: if a reply is ever lost, it " +
             "clears after this so the processing model can't stick. The VLM backend is slow (60s+), keep it generous.")]
    [SerializeField] private float vlmWaitTimeout = 120f;

    [Header("Model reaction")]
    [Tooltip("REACT to your voice while listening for a spoken COMMAND — after the \"lego\" wake word (Active " +
             "mode) or during a Passive push-to-talk — the model pulses with mic loudness so it visibly " +
             "responds. Does NOT apply to text-field DICTATION (chat / piece-search voice input): there the " +
             "model stays still (asleep) and only the waves move.")]
    [SerializeField] private bool modelReactsWhileListening = true;
    [Tooltip("React pulse strength while listening — fraction of the model size added at full volume.")]
    [SerializeField] private float modelReactAmount = 0.2f;
    [Tooltip("Extra one-shot scale 'pop' the instant the \"lego\" wake word lands, so the model punches to life. " +
             "0 = no pop.")]
    [SerializeField] private float modelWakePop = 0.25f;
    [Tooltip("Also pulse the model with mic loudness WHEN IDLE (not listening). Off = a still centrepiece until " +
             "you address it.")]
    [SerializeField] private bool modelReactsToVolumeWhenIdle = false;
    [Tooltip("Idle pulse strength — fraction of the model size added at full volume.")]
    [SerializeField] private float modelPulseAmount = 0.15f;
    [Tooltip("Smoothing of the model pulse — higher settles faster.")]
    [SerializeField] private float modelPulseSharpness = 14f;

    [Header("Placement (head-locked)")]
    [Tooltip("Keep the HUD pinned in the field of view. Off = it stays where you place it in the scene.")]
    [SerializeField] private bool followCamera = true;
    [Tooltip("Metres in front of the head.")]
    [SerializeField] private float distance = 0.9f;
    [Tooltip("Metres below eye level (negative = down).")]
    [SerializeField] private float verticalOffset = -0.28f;
    [Tooltip("Metres to the right of centre.")]
    [SerializeField] private float horizontalOffset = 0.32f;

    [Header("Waves (flank the model while listening)")]
    [Tooltip("Master switch for the flanking wave equaliser. Off = never show waves.")]
    [SerializeField] private bool showWaves = true;
    [Tooltip("In Active always-on mode, show the waves the whole time the listener is ARMED (Awake) after the " +
             "wake word — not only once speech is detected. Off = waves appear only while actually Hearing speech.")]
    [SerializeField] private bool showWavesWhileAwake = true;
    [Tooltip("Number of bars on EACH side of the model.")]
    [SerializeField] private int barsPerSide = 5;
    [Tooltip("Width (and depth) of each bar (metres).")]
    [SerializeField] private float barWidth = 0.016f;
    [Tooltip("Gap between adjacent bars on a side (metres).")]
    [SerializeField] private float barGap = 0.012f;
    [Tooltip("Half-width of the empty zone reserved for the model — where each side's innermost bar begins " +
             "(metres from centre).")]
    [SerializeField] private float modelHalfWidth = 0.075f;
    [Tooltip("Bar height at silence (metres) — bars stay visible so 'mic hot' still reads while quiet.")]
    [SerializeField] private float barMinHeight = 0.02f;
    [Tooltip("Bar height at full volume (metres).")]
    [SerializeField] private float barMaxHeight = 0.16f;
    [Tooltip("How fast the bars ripple (phase speed).")]
    [SerializeField] private float waveSpeed = 9f;
    [Tooltip("Shape MicLevel before it drives the bars. <1 boosts quiet sounds (more reactive); >1 means only " +
             "loud sounds grow much.")]
    [SerializeField] private float waveResponseExponent = 0.6f;
    [Tooltip("Idle ripple floor — a minimum 'drive' so the bars ripple even in silence. 0 (default) = the bars " +
             "stay FLAT while listening and only fluctuate once real sound is heard; they don't auto-wave just " +
             "because the mic went hot (e.g. right after the \"lego\" wake word).")]
    [SerializeField] private float waveIdleFloor = 0f;
    [Tooltip("Noise gate on MicLevel (0–1) before it drives the bars / model. Loudness at or below this counts " +
             "as silence, so quiet room ambience doesn't make the bars twitch — they only move for real speech. " +
             "Raise if ambient noise still stirs them; lower if soft speech is ignored.")]
    [SerializeField] private float waveNoiseGate = 0.05f;
    [Tooltip("Wave colour.")]
    [SerializeField] private Color waveColor = new(0.965f, 0.302f, 0.153f, 1f);

    // ─────────────────────── runtime ───────────────────────
    private Transform _idleModel;          // default centre model (shown when NOT lego-activated)
    private Vector3   _idleBaseScale = Vector3.one;
    private Transform _activeModel;        // optional model shown after the "lego" wake word (null if unassigned)
    private Vector3   _activeBaseScale = Vector3.one;
    private Transform _processingModel;    // optional model shown while transcribing (Working); null if unassigned
    private Vector3   _processingBaseScale = Vector3.one;
    private float     _spinAngle;          // accumulated "thinking" spin for the processing model
    private bool      _legoSession;        // true only within a confirmed "lego" wake session — models swap ONLY here
    private bool      _vlmBusy;            // a VLM round-trip (verify OR chat) is awaiting its reply = "thinking"
    private float     _vlmBusyDeadline;    // unscaled-time safety cap so a lost reply can't stick the thinking model
    private IDisposable _busySub;          // bus subscription for AssistantBusyChanged (via CompositionRoot)
    private Transform _shownModel;         // whichever model is currently active
    private float     _modelPulse = 1f;    // current smoothed pulse factor (1 = rest), shared across both models
    private Material  _modelMat;           // only set for the placeholder sphere (we own it; user models keep theirs)
    private float     _wakePopAt = -999f;  // Time.unscaledTime when the wake word last landed (drives the react pop)
    private bool      _subscribed;
    private readonly List<Material> _ownedModelMats = new();   // material instances we made for render-on-top

    private const float WakePopSeconds = 0.5f;   // how long the wake-word scale pop takes to fade

    private Transform   _waveRoot;
    private Transform[] _bars;
    private Renderer[]  _barRenderers;
    private int[]       _barRank;          // distance index from centre (0 = innermost); left/right share a rank
    private bool        _wavesBuilt;
    private bool        _wavesShown;
    private Material    _waveMat;
    private MaterialPropertyBlock _mpb;

    private static readonly int ColorId         = Shader.PropertyToID("_Color");        // Built-in / Standard
    private static readonly int BaseColorId     = Shader.PropertyToID("_BaseColor");    // URP Lit
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
    private static readonly int ZTestId         = Shader.PropertyToID("_ZTest");        // depth-test override (if exposed)

    void Start()
    {
        if (voiceController == null) voiceController = FindAnyObjectByType<VoiceController>();
        _mpb = new MaterialPropertyBlock();
        BuildModel();
        Subscribe();
        SubscribeBusy();
    }

    void LateUpdate()
    {
        // Late-bind in case the VoiceController spawned after us.
        if (voiceController == null) voiceController = FindAnyObjectByType<VoiceController>();
        Subscribe();         // hook the wake-cue listener if the controller only just appeared
        SubscribeBusy();   // hook the AssistantBusyChanged bus fact if the composition root only just appeared

        if (followCamera)
        {
            Camera cam = ResolveCamera();
            if (cam != null)
            {
                Transform c = cam.transform;
                // RIGID head-lock (SetPositionAndRotation, no smoothing) — glued to the view, snaps back the
                // instant you look down, exactly like ScreenshotViewfinder.Refresh.
                Vector3 target = c.position + c.forward * distance + c.up * verticalOffset + c.right * horizontalOffset;
                transform.SetPositionAndRotation(target, Quaternion.LookRotation(c.forward, c.up));
            }
        }

        float level = voiceController != null ? Mathf.Clamp01(voiceController.MicLevel) : 0f;

        // Waves appear whenever the assistant is listening — text-field dictation OR a wake-word command.
        bool wavesOn = ShouldShowWaves();
        if (wavesOn != _wavesShown) SetWavesShown(wavesOn);
        if (wavesOn) AnimateBars(level);

        bool dictating = voiceController != null && voiceController.IsDictating;
        VoiceController.VoicePhase phase = voiceController != null ? voiceController.Phase : VoiceController.VoicePhase.Disabled;

        // Safety: if a VLM reply was ever lost, drop the busy flag after the timeout so the processing state
        // (and the session it keeps alive) can't stick forever.
        if (_vlmBusy && Time.unscaledTime > _vlmBusyDeadline) _vlmBusy = false;

        // Track the "lego session": it BEGINS only when the wake word is CONFIRMED (Phase → Awake) and lasts
        // through the follow-up command(s) AND the VLM round-trip they fire (verify) until the listener sleeps.
        // It is NOT entered by merely Hearing a sound (the VAD catches sound before knowing it's "lego") nor by
        // dictation. Models are swapped ONLY inside this session; every other time shows the default, untouched.
        // _vlmBusy only KEEPS an already-open session alive past the ~8 s wake-window (so a slow verify, 60 s+,
        // stays covered) — it must NOT create one, or a non-voice verify (control-panel/gesture Check) would
        // wrongly hijack the HUD.
        if (dictating) _legoSession = false;                                        // dictation is never a lego session
        else if (phase == VoiceController.VoicePhase.Awake) _legoSession = true;    // only confirmed "lego" STARTS a session
        else if (phase == VoiceController.VoicePhase.Asleep ||
                 phase == VoiceController.VoicePhase.Disabled)
            _legoSession = _legoSession && _vlmBusy;   // sleep ends it UNLESS this session's own verify is still running
        // Hearing / Working (non-dictation): keep the flag — a follow-up command inside the wake window stays in.

        // The model reacts to your voice ONLY inside a lego session; outside it the default model stays calm
        // (the waves still ripple to sound as the listening cue).
        bool commandListening = _legoSession && !dictating;

        // Inside the session there are two sub-states:
        //   • THINKING (_vlmBusy) — a VLM round-trip is in flight (a "lego check" verify or a "lego chat …"
        //     answer, until it lands in the chat panel) → the "thinking" model. Only VLM commands reach this;
        //     the mic is paused meanwhile (VoiceController), so this is the whole quiet processing window.
        //   • LISTENING (everything else in-session: Awake armed / Hearing / the command's own transcribe)
        //     → the "listening" model.
        // Outside the session — or when a slot is unassigned — the default model.
        bool thinking = _legoSession && _vlmBusy;
        Transform show; Vector3 baseScale;
        if (thinking && _processingModel != null)
        {
            show = _processingModel; baseScale = _processingBaseScale;
        }
        else if (_legoSession && _activeModel != null)
        {
            show = _activeModel; baseScale = _activeBaseScale;
        }
        else
        {
            show = _idleModel; baseScale = _idleBaseScale;
        }

        if (show != _shownModel)
        {
            if (_shownModel != null) _shownModel.gameObject.SetActive(false);
            if (show != null) show.gameObject.SetActive(true);
            _shownModel = show;
        }
        DriveModel(show, baseScale, level, dictating, commandListening);

        // "Thinking" spin while the processing model is up (mic is off during upload, so it can't voice-react —
        // a slow turntable spin keeps it from looking frozen).
        if (show == _processingModel && show != null && processingSpinDegPerSec != 0f)
        {
            _spinAngle += processingSpinDegPerSec * Time.unscaledDeltaTime;
            show.localRotation = Quaternion.AngleAxis(_spinAngle, Vector3.up) * Quaternion.Euler(modelEuler);
        }
    }

    /// <summary>
    /// The waves show only while the assistant is actively listening for a command: an explicit tap-to-talk
    /// capture window (chat/search dictation or Passive push-to-talk), or — in Active always-on mode — while
    /// the listener is Hearing speech (and, if <see cref="showWavesWhileAwake"/>, the whole armed Awake window).
    /// Asleep / Disabled / Working ⇒ no waves, just the model.
    /// </summary>
    bool ShouldShowWaves()
    {
        if (!showWaves || voiceController == null) return false;
        if (_vlmBusy) return false;   // "thinking" (VLM round-trip) → no waves, just the spinning processing model
        if (voiceController.IsCaptureWindowOpen) return true;                 // tap-to-talk "speak now"
        VoiceController.VoicePhase p = voiceController.Phase;
        if (p == VoiceController.VoicePhase.Hearing) return true;             // VAD caught speech
        if (showWavesWhileAwake && p == VoiceController.VoicePhase.Awake) return true;  // armed, waiting for a command
        return false;
    }

    Camera ResolveCamera()
    {
        if (headCamera != null) return headCamera;
        headCamera = Camera.main;
        return headCamera;
    }

    // ─────────────────────── centre model ───────────────────────

    void BuildModel()
    {
        if (_idleModel != null) return;

        // Default model (always exists — falls back to a placeholder sphere) + optional activated / processing.
        _idleModel       = BuildOneModel(modelInstance,           modelPrefab,           "VoiceCenterModel",             true,  out _idleBaseScale);
        _activeModel     = BuildOneModel(activeModelInstance,     activeModelPrefab,     "VoiceCenterModel (active)",     false, out _activeBaseScale);
        _processingModel = BuildOneModel(processingModelInstance, processingModelPrefab, "VoiceCenterModel (processing)", false, out _processingBaseScale);

        // Same scene object dropped into more than one slot → drop the duplicates, so deactivating an optional
        // slot below doesn't hide a model that is also the default/active one (they'd be the same GameObject).
        if (_activeModel == _idleModel) _activeModel = null;
        if (_processingModel == _idleModel || _processingModel == _activeModel) _processingModel = null;

        _modelPulse = 1f;
        _shownModel = _idleModel;
        if (_activeModel != null)     _activeModel.gameObject.SetActive(false);       // hidden until "lego" activates
        if (_processingModel != null) _processingModel.gameObject.SetActive(false);   // hidden until transcribing
    }

    /// <summary>
    /// Build one centre-slot model from a scene instance (reparented in place), a prefab (instantiated), or —
    /// only when <paramref name="allowPlaceholder"/> — a placeholder sphere. Applies the shared placement,
    /// auto-fit, rotation and render-on-top, strips colliders, and returns the root plus its resting scale.
    /// Returns null when nothing is assigned and no placeholder is allowed (the optional activated model).
    /// </summary>
    Transform BuildOneModel(Transform sceneInstance, GameObject prefab, string label, bool allowPlaceholder, out Vector3 baseScale)
    {
        baseScale = Vector3.one;
        Transform root;
        bool placeholder = false;

        if (sceneInstance != null)
        {
            root = sceneInstance;
            root.SetParent(transform, false);
        }
        else if (prefab != null)
        {
            var go = Instantiate(prefab);
            go.name = label;
            root = go.transform;
            root.SetParent(transform, false);
        }
        else if (allowPlaceholder)
        {
            placeholder = true;
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = label + " (placeholder)";
            root = go.transform;
            root.SetParent(transform, false);
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                _modelMat = BuildEmissiveMaterial(new Color(0.30f, 0.45f, 0.70f, 1f));
                r.sharedMaterial = _modelMat;
            }
        }
        else
        {
            return null;   // no activated model assigned — keep the default one the whole time
        }

        // Must be active before we measure: a scene instance authored DISABLED (the natural way to hide the
        // activated model until "lego") reports a degenerate zero Renderer.bounds while inactive, which would
        // make the auto-fit silently skip and the model pop in at its raw size. BuildModel re-hides it after.
        root.gameObject.SetActive(true);

        root.localPosition = modelOffset;
        StripColliders(root);   // passive visual — never block pointer rays

        // Auto-fit against the model's UN-rotated world AABB. A rotated AABB is inflated (a 45° box reports up
        // to ~1.41× its true extent), which would shrink the model below autoFitSize — so neutralise ALL
        // rotation (parent pose + modelEuler) while measuring, then apply the rotation afterward.
        if (autoFitSize > 0f)
        {
            root.rotation = Quaternion.identity;
            FitToSize(root, autoFitSize);
        }
        root.localScale *= Mathf.Max(0.0001f, modelScale);
        root.localRotation = Quaternion.Euler(modelEuler);
        baseScale = root.localScale;

        // The placeholder sphere already draws on top (its material is queue 4000). A user model uses its own
        // materials, so push those above the panels too.
        if (renderOnTop && !placeholder) ApplyRenderOnTop(root);
        return root;
    }

    /// <summary>
    /// Push the model's materials above the world-space panels so they can never paint over it. Panels render
    /// in the transparent queue (~3000) without writing depth, so an ordinary opaque model (queue ~2000) is
    /// drawn first and then covered — bumping the model to <see cref="onTopRenderQueue"/> (4000, after the UI)
    /// fixes that, exactly like the waves. Materials are instanced (so the source asset is untouched) and where
    /// the shader exposes <c>_ZTest</c> we also force it to draw over solid geometry. Instances are freed in
    /// OnDestroy so nothing leaks.
    /// </summary>
    void ApplyRenderOnTop(Transform root)
    {
        var rends = root.GetComponentsInChildren<Renderer>(true);
        foreach (Renderer r in rends)
        {
            if (r == null) continue;
            Material[] mats = r.materials;   // getter instantiates owned copies the renderer now uses
            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null) continue;
                m.renderQueue = onTopRenderQueue;
                if (m.HasProperty(ZTestId))
                    m.SetInt(ZTestId, (int)UnityEngine.Rendering.CompareFunction.Always);
                _ownedModelMats.Add(m);
            }
            r.materials = mats;
        }
    }

    void OnDestroy()
    {
        if (voiceController != null && _subscribed) voiceController.CueFired -= OnCue;
        _busySub?.Dispose();
        // Runtime-created Materials are unmanaged Unity objects — free them so scene reloads don't leak.
        DestroyMaterial(_waveMat);
        DestroyMaterial(_modelMat);
        foreach (Material m in _ownedModelMats) DestroyMaterial(m);
        _ownedModelMats.Clear();
    }

    static void DestroyMaterial(Material m)
    {
        if (m == null) return;
        if (Application.isPlaying) Destroy(m);
        else DestroyImmediate(m);
    }

    static void StripColliders(Transform root)
    {
        foreach (Collider col in root.GetComponentsInChildren<Collider>(true))
            if (col != null) Destroy(col);
    }

    /// <summary>Uniformly scale <paramref name="root"/> so its largest world-space AABB dimension equals
    /// <paramref name="targetSize"/> metres. No-op if the model has no renderers or degenerate bounds.</summary>
    void FitToSize(Transform root, float targetSize)
    {
        var rends = root.GetComponentsInChildren<Renderer>(true);
        if (rends == null || rends.Length == 0) return;
        Bounds b = rends[0].bounds;
        for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
        float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
        if (maxDim <= 1e-5f) return;
        root.localScale *= targetSize / maxDim;
    }

    /// <summary>
    /// Drive the currently-shown model's scale for the frame. Three cases:
    ///   • dictating (text-field voice input) → hold at rest (asleep); the model must NOT move, only the waves.
    ///   • commandListening (wake word / push-to-talk) → REACT: pulse with mic loudness + a wake-word pop.
    ///   • idle → still, unless <see cref="modelReactsToVolumeWhenIdle"/> opts into a gentle pulse.
    /// A single smoothed pulse factor eases between all three, so transitions never hard-snap.
    /// </summary>
    void DriveModel(Transform model, Vector3 baseScale, float level, bool dictating, bool commandListening)
    {
        if (model == null) return;

        float target = 1f;   // rest / asleep
        if (dictating)
        {
            target = 1f;     // text input → held still, only the waves move
        }
        else if (commandListening && modelReactsWhileListening)
        {
            target = 1f + ShapedLevel(level) * modelReactAmount + WakePop();   // "lego" command → react to your voice
        }
        else if (modelReactsToVolumeWhenIdle)
        {
            target = 1f + ShapedLevel(level) * modelPulseAmount;
        }

        float k = 1f - Mathf.Exp(-modelPulseSharpness * Time.unscaledDeltaTime);
        _modelPulse = Mathf.Lerp(_modelPulse, target, k);
        model.localScale = baseScale * _modelPulse;
    }

    /// <summary>Gate + shape a raw 0–1 mic level into the drive used by the bars and the model reaction: loudness
    /// at/below <see cref="waveNoiseGate"/> becomes 0 (silence), the rest is renormalised to 0–1 and passed
    /// through <see cref="waveResponseExponent"/>. Shared so bars and model react to sound identically.</summary>
    float ShapedLevel(float level)
    {
        float gated = waveNoiseGate > 0f
            ? Mathf.Clamp01((level - waveNoiseGate) / Mathf.Max(1e-3f, 1f - waveNoiseGate))
            : Mathf.Clamp01(level);
        return Mathf.Pow(gated, Mathf.Max(0.01f, waveResponseExponent));
    }

    /// <summary>Decaying one-shot scale bump for the instant the "lego" wake word lands (0 once faded).</summary>
    float WakePop()
    {
        if (modelWakePop <= 0f) return 0f;
        float remain = _wakePopAt + WakePopSeconds - Time.unscaledTime;
        if (remain <= 0f) return 0f;
        return (remain / WakePopSeconds) * modelWakePop;
    }

    void Subscribe()
    {
        if (voiceController == null || _subscribed) return;
        voiceController.CueFired += OnCue;
        _subscribed = true;
    }

    // The wake word "lego" landed → punch a brief scale pop so the model visibly reacts as recognition begins.
    void OnCue(VoiceController.VoiceCue cue)
    {
        if (cue == VoiceController.VoiceCue.Wake) _wakePopAt = Time.unscaledTime;
    }

    // Subscribe to the coalesced VLM-busy fact so "awaiting the VLM reply" (a "lego check" verify OR a
    // "lego chat …" answer, until it lands in the chat panel) counts as the THINKING state — the round-trip
    // happens off the VoiceController phase, so this is the only signal for it. Null-safe: does nothing until a
    // CompositionRoot is live (legacy scenes).
    void SubscribeBusy()
    {
        if (_busySub != null) return;
        CompositionRoot root = CompositionRoot.Active;
        if (root == null) return;
        _busySub = root.Subscribe<AssistantBusyChanged>(OnAssistantBusy);
    }

    // A VLM round-trip (verify or chat) is in flight = the assistant is "thinking".
    void OnAssistantBusy(AssistantBusyChanged e)
    {
        _vlmBusy = e.Busy;
        if (e.Busy) _vlmBusyDeadline = Time.unscaledTime + Mathf.Max(1f, vlmWaitTimeout);
    }

    // ─────────────────────── flanking waves ───────────────────────

    void SetWavesShown(bool on)
    {
        _wavesShown = on;
        if (on && !_wavesBuilt) BuildWaves();
        if (_waveRoot != null) _waveRoot.gameObject.SetActive(on);
    }

    void BuildWaves()
    {
        _wavesBuilt = true;
        int per = Mathf.Max(1, barsPerSide);

        var rootGo = new GameObject("VoiceWaveform");
        rootGo.transform.SetParent(transform, false);   // inherits the head-locked pose + camera facing
        _waveRoot = rootGo.transform;

        int total = per * 2;
        _bars         = new Transform[total];
        _barRenderers = new Renderer[total];
        _barRank      = new int[total];

        _waveMat = BuildEmissiveMaterial(waveColor);
        float pitch = barWidth + barGap;
        float start = modelHalfWidth + barWidth * 0.5f;   // centre of each side's innermost bar

        int idx = 0;
        for (int rank = 0; rank < per; rank++)
        {
            float x = start + rank * pitch;
            idx = AddBar(idx, +x, rank);   // right
            idx = AddBar(idx, -x, rank);   // left (mirrors the right at the same rank)
        }
    }

    int AddBar(int idx, float x, int rank)
    {
        var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
        bar.name = $"Bar_{rank}_{(x >= 0f ? "R" : "L")}";
        bar.transform.SetParent(_waveRoot, false);
        bar.transform.localPosition = new Vector3(x, 0f, 0f);
        bar.transform.localScale = new Vector3(barWidth, barMinHeight, barWidth);

        var col = bar.GetComponent<Collider>();
        if (col != null) Destroy(col);   // passive visual — never block pointer rays

        var r = bar.GetComponent<Renderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.sharedMaterial = _waveMat;

        _bars[idx]         = bar.transform;
        _barRenderers[idx] = r;
        _barRank[idx]      = rank;
        return idx + 1;
    }

    /// <summary>
    /// Drive the bars from the single live loudness value: each rank rides its own phase-shifted sine, scaled
    /// by the mic level and a centre-heavy envelope (inner bars taller, so it looks like sound radiating from
    /// the model). Left and right bars of the same rank get the same height ⇒ a symmetric equaliser. With the
    /// default <see cref="waveIdleFloor"/> of 0 the bars sit FLAT in silence and only fluctuate once real sound
    /// arrives — so they don't auto-wave just because the mic went hot (e.g. right after the "lego" wake word).
    /// </summary>
    void AnimateBars(float level)
    {
        if (_bars == null) return;

        float shaped = ShapedLevel(level);
        float drive  = Mathf.Max(shaped, Mathf.Max(0f, waveIdleFloor));   // 0 floor ⇒ flat until real sound
        int   per    = Mathf.Max(1, barsPerSide);
        float t      = Time.unscaledTime * waveSpeed;

        for (int i = 0; i < _bars.Length; i++)
        {
            if (_bars[i] == null) continue;
            int rank       = _barRank[i];
            float envelope = 1f - (rank / (float)per) * 0.45f;                        // inner bars taller
            float wave     = 0.25f + 0.75f * Mathf.Abs(Mathf.Sin(t + rank * 1.1f));   // per-rank phase offset
            float h        = Mathf.Lerp(barMinHeight, barMaxHeight, drive * wave * envelope);
            _bars[i].localScale = new Vector3(barWidth, h, barWidth);
        }

        // Wave colour, brightening with real sound and steady when silent (no self-running flicker, so quiet
        // bars read as calm rather than auto-pulsing).
        if (_barRenderers != null)
        {
            float glow = 0.5f + 0.5f * shaped;
            _mpb ??= new MaterialPropertyBlock();
            foreach (Renderer r in _barRenderers)
            {
                if (r == null) continue;
                r.GetPropertyBlock(_mpb);
                _mpb.SetColor(ColorId, waveColor);
                _mpb.SetColor(BaseColorId, waveColor);
                _mpb.SetColor(EmissionColorId, waveColor * glow);
                r.SetPropertyBlock(_mpb);
            }
        }
    }

    // Pick whatever lit shader the active render pipeline ships, so it renders in Built-in or URP.
    static Material BuildEmissiveMaterial(Color c)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        if (shader == null) shader = Shader.Find("Sprites/Default");
        var mat = new Material(shader);
        if (mat.HasProperty(ColorId))     mat.SetColor(ColorId, c);
        if (mat.HasProperty(BaseColorId)) mat.SetColor(BaseColorId, c);
        if (mat.HasProperty(EmissionColorId))
        {
            mat.EnableKeyword("_EMISSION");
            mat.SetColor(EmissionColorId, c * 0.6f);
        }
        // Draw AFTER all world-space UI (transparent queue ~3000). Panels don't write depth, so rendering later
        // means no panel can hide the waves — a status indicator must stay visible. Still depth-tests against
        // real geometry (the LEGO model), so world occlusion stays physically correct.
        mat.renderQueue = 4000;
        return mat;
    }
}
