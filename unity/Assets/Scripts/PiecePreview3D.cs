using System.Collections.Generic;
using UnityEngine;
using TMPro;
using HighlightPlus;        // current-leaf outline highlight (matches the main body's HighlightConfig profile)
using Oculus.Interaction;   // PointableElement / PointerEvent (grab) + IInteractableView (ray-only select)
using Lego.Study;

/// <summary>
/// Shows a single LEGO piece as a LIVE world-space 3D object inside the piece-list popup / tray. Clones the
/// piece's source GameObject (like <see cref="PieceThumbnailRenderer"/>), centers + scales it to fit, and:
///   • auto-rotates it around a configurable axis/speed (turntable);
///   • lets a finger/ray SWIPE it (via <see cref="Swipe"/>) — spin carries momentum then decays;
///   • is ray-clickable when a <see cref="grabRigPrefab"/> with a Meta ISDK RayInteractable (and/or Grabbable)
///     is assigned: a ray select fires <see cref="Clicked"/> (the tray opens the popup); a Grabbable rig also
///     grabs to move/zoom and eases home on release;
///   • floats its own SIMPLE id label PINNED above the piece (not the main-body PieceIdVisualizer) — billboarded
///     to the headset, controllable via <see cref="showId"/>/<see cref="idFontSize"/>/<see cref="idHeight"/>;
///   • syncs its display size to the window via <see cref="SetDisplayScale"/>.
/// </summary>
[DisallowMultipleComponent]
public class PiecePreview3D : MonoBehaviour
{
    [Header("Framing")]
    [Tooltip("World size (largest dimension, metres) the piece fills at display scale 1.")]
    [SerializeField] private float fitSize = 0.12f;
    [Tooltip("Resting 3/4-view tilt the piece spins around and resets to.")]
    [SerializeField] private Vector3 restEuler = new Vector3(15f, -25f, 0f);

    [Header("Auto-rotate")]
    [Tooltip("Axis the piece spins around (direction = sign; e.g. (0,1,0) yaw, (0,-1,0) reverse, (1,0,0) pitch).")]
    [SerializeField] private Vector3 autoRotateAxis = Vector3.up;
    [Tooltip("Spin speed (deg/sec). 0 = no auto-rotate.")]
    [SerializeField] private float autoRotateSpeed = 35f;
    [Tooltip("How fast swipe momentum decays back to the auto-rotate baseline (higher = snappier settle).")]
    [SerializeField] private float spinDecay = 3.5f;

    [Header("Swipe")]
    [SerializeField] private float swipeSensitivity = 0.4f;
    [SerializeField] private float maxSpinSpeed = 1400f;
    [Tooltip("Invert the left/right (yaw) swipe direction.")]
    [SerializeField] private bool swipeInvertX = false;
    [Tooltip("Invert the up/down (pitch) swipe direction.")]
    [SerializeField] private bool swipeInvertY = false;

    [Header("Grab rotation")]
    [Tooltip("Rotation-rate multiplier while the piece is GRABBED: degrees the piece turns per degree of hand " +
             "rotation (1 = the hand's rate, 0.5 = half speed, 2 = double, 0 = don't spin while grabbed). " +
             "Move/zoom stay 1:1 — only the rotation rate scales.")]
    [SerializeField] private float grabRotationRate = 1f;
    [Tooltip("Raw ISDK rigid follow while grabbed (legacy): sweeping the hand right yaws the piece WITH the " +
             "hand, so its near face swings LEFT — opposite to the panel drag surface's swipe. OFF (default) " +
             "mirrors the SWEEP (yaw/pitch) component so the near face follows the hand, matching the swipe; " +
             "wrist ROLL (about the panel normal) stays 1:1 either way. Polarity-inverted so existing scene " +
             "instances pick up the fix.")]
    [SerializeField] private bool rigidGrabRotation = false;
    [Tooltip("ON = a grabbed piece KEEPS its hovered (enlarged) size for the whole grab instead of snapping back " +
             "to rest — the tray uses this so a picked-up item stays readable. The hover-scale grow is skipped " +
             "during a grab (Update early-outs) and the grab transformer would otherwise hold the un-grown scale, " +
             "so this re-asserts the hover size each LateUpdate while held. It therefore also pins scale (2-hand " +
             "zoom is suppressed while held — fine for the tray). OFF (default) = the grab controls scale freely.")]
    [SerializeField] private bool keepHoverScaleWhileGrabbed = false;

    [Header("Reset (matches the ArUco recenter feel)")]
    [SerializeField] private float resetDuration = 0.5f;
    [Tooltip("ON = releasing a grab eases the piece back to its rest pose (the tray uses this to keep its grid " +
             "tidy). OFF (popup default) = the piece STAYS where you dropped it — position, rotation and zoom " +
             "kept, auto-rotate continuing from there; it re-centres on the next piece load / ResetNow. " +
             "Polarity chosen so existing scene instances default to stay-put.")]
    [SerializeField] private bool easeHomeOnRelease = false;

    [Header("Display scale")]
    [Tooltip("OFF = fit the piece to fitSize (popup). ON = render at a FIXED world scale (the model's actual " +
             "scale, e.g. 0.0005) so the tray shows real-size pieces.")]
    [SerializeField] private bool useFixedScale = false;
    [SerializeField] private float fixedScale = 0.0005f;
    [Tooltip("ON = the click collider is a FIXED world-size cube (independent of the piece) so colliders stay " +
             "uniform and don't overlap — control the gap via the tray spacing. OFF = auto-fit to the piece " +
             "bounds × clickColliderPadding.")]
    [SerializeField] private bool useFixedColliderSize = false;
    [Tooltip("World side length of the fixed click collider (when useFixedColliderSize is ON).")]
    [SerializeField] private float fixedColliderSize = 0.05f;
    [Tooltip("Multiplies the auto-fitted click collider (when useFixedColliderSize is OFF). The collider is " +
             "re-fitted each SetPiece, so editing the rig collider by hand won't stick — use this instead.")]
    [SerializeField] private float clickColliderPadding = 1f;

    [Header("Hover scale (grows the piece slightly while a ray hovers it)")]
    [Tooltip("Smoothly scale the piece UP while a ray hovers it, easing back on unhover.")]
    [SerializeField] private bool enableHoverScale = true;
    [Tooltip("Scale multiplier applied on hover (e.g. 1.15 = 15% bigger). 1 = no growth.")]
    [SerializeField] private float hoverScaleMultiplier = 1.15f;
    [Tooltip("How fast the hover scale eases in/out (higher = snappier).")]
    [SerializeField] private float hoverScaleLerp = 12f;

    [Header("Ray / Grab (VR)")]
    [Tooltip("Optional ISDK rig prefab. RAY-ONLY = a BoxCollider + ColliderSurface + RayInteractable (NO " +
             "Grabbable) → ray select fires Clicked. A full Grabbable rig additionally grabs to move/zoom + " +
             "eases home on release. When set it becomes the pivot; its collider is auto-fitted to the piece.")]
    [SerializeField] private GameObject grabRigPrefab;
    [Tooltip("Also accept a PointableElement placed directly on this anchor (instead of a rig prefab).")]
    [SerializeField] private PointableElement grabbable;

    [Header("ID label (self-contained — floats PINNED above the piece)")]
    [SerializeField] private bool showId = true;
    [Tooltip("World font size of the floating id.")]
    [SerializeField] private float idFontSize = 0.03f;
    [Tooltip("World height above the piece centre the id floats at. PINNED — does not spin with the piece.")]
    [SerializeField] private float idHeight = 0.06f;
    [SerializeField] private Color idColor = Color.yellow;
    [SerializeField] private Color idOutlineColor = Color.black;
    [Range(0f, 1f)][SerializeField] private float idOutlineWidth = 0.25f;

    Transform _pivot;       // carries all motion; sits at the piece's visual centre
    GameObject _clone;

    float _displayScale = 1f;
    float _baseFitScale = 1f;
    Vector3 _restPos; Quaternion _restRot; Vector3 _restScale;

    float _yawVel, _pitchVel;
    Quaternion _grabRawRot, _grabScaledRot, _grabWrittenRot;   // grab rotation-rate rescale (LateUpdate)
    bool _dragging, _manipulating, _resetting;

    // Study logging: snapshot at episode start, one ui/popup_drag event per swipe / grab episode at its end.
    bool _swipeEpisode;
    float _swipeT0, _swipeYawAccum;
    float _grabT0, _grabStartScale;
    Vector3 _grabStartPos;
    float _resetElapsed;
    Vector3 _resetStartPos; Quaternion _resetStartRot; Vector3 _resetStartScale;
    float _hoverScaleCur = 1f;   // eased hover-scale multiplier applied on top of _restScale (1 = rest size)

    PointableElement _runtimeGrab;          // Grabbable on the rig (grab + click)
    IInteractableView _runtimeView;         // bare RayInteractable on the rig (ray-only click)
    bool _runtimeGrabSub, _runtimeViewSub, _anchorGrabSub, _grabbed;

    GameObject _idGo; TextMeshPro _idTmp;
    int _id = -1;
    bool _idVisible = true;

    // _hovered: a ray is pointing at the piece — drives ONLY the hover-scale grow (Update); hover applies NO
    // highlight. _leafHighlighted: the piece belongs to the sub-step being built now → shows the SAME
    // HighlightEffect the main body uses (leafHighlightProfile, wired to the body's HighlightConfig profile).
    // Persistent (driven by the tray); the lone HighlightEffect on the clone is owned entirely by the leaf state.
    bool _hovered, _leafHighlighted;
    HighlightProfile _leafHighlightProfile;
    HighlightProfile _loadedProfile;   // last profile pushed to the effect — avoids redundant ProfileLoad churn

    public bool HasPiece => _clone != null;
    public bool IdVisible => _idVisible;

    /// <summary>Fired when the piece is selected by a ray/hand (needs an ISDK rig). The tray opens the popup.</summary>
    public event System.Action Clicked;

    void OnEnable()  { SubscribeAnchorGrab(); }
    void OnDisable() { UnsubscribeAnchorGrab(); }
    void OnDestroy() { UnsubscribeAnchorGrab(); ClearPiece(); if (_idGo != null) Destroy(_idGo); }

    // ─────────────────────── Piece lifecycle ───────────────────────

    /// <summary>Clone <paramref name="source"/>, frame it, start the turntable, and float its id (-1 = none).</summary>
    public void SetPiece(GameObject source, int id = -1)
    {
        ClearPiece();
        if (source == null) { SetId(-1); return; }

        if (grabRigPrefab != null) { _pivot = Instantiate(grabRigPrefab).transform; _pivot.name = "_PreviewRig"; }
        else                       { _pivot = new GameObject("_PreviewPivot").transform; }
        _pivot.SetParent(transform, false);
        _pivot.localPosition = Vector3.zero;
        _pivot.localRotation = Quaternion.identity;
        _pivot.localScale = Vector3.one;

        _clone = Instantiate(source);
        _clone.name = "_PreviewClone";
        _clone.transform.SetParent(_pivot, false);
        _clone.transform.localPosition = Vector3.zero;
        _clone.transform.localRotation = Quaternion.identity;
        _clone.transform.localScale = Vector3.one;
        _clone.SetActive(true);
        foreach (var r in _clone.GetComponentsInChildren<Renderer>()) r.enabled = true;
        StripBodyIdLabels(_clone);          // drop any main-body PieceIdVisualizer label the source carries
        StripInheritedHighlights(_clone);   // drop any main-body HighlightEffect the source carries (see below)

        Bounds b = ComputeBounds(_clone);
        float maxDim = Mathf.Max(b.size.x, b.size.y, b.size.z, 1e-4f);
        _baseFitScale = fitSize / maxDim;
        _clone.transform.localPosition = -_pivot.InverseTransformPoint(b.center);

        ApplyRestPose();
        SizeGrabCollider();
        WireInteraction();
        SetId(id);
    }

    void ApplyRestPose()
    {
        if (_pivot == null) return;
        _pivot.localPosition = Vector3.zero;
        _pivot.localRotation = Quaternion.Euler(restEuler);
        _pivot.localScale = Vector3.one * (BaseScale() * _displayScale);
        _restPos = _pivot.localPosition;
        _restRot = _pivot.localRotation;
        _restScale = _pivot.localScale;
        _yawVel = 0f; _pitchVel = 0f;
        _resetting = false; _manipulating = false; _dragging = false;
        _hoverScaleCur = 1f;   // a freshly-posed piece starts at rest size (hover re-grows it if still hovered)
    }

    public void ClearPiece()
    {
        UnwireInteraction();
        if (_pivot != null) Destroy(_pivot.gameObject);
        _pivot = null; _clone = null;
        _resetting = _manipulating = _dragging = _grabbed = false;
        // The HighlightEffect lived on the destroyed clone — reset state so a reused item starts un-highlighted
        // (the tray/panel re-applies the leaf highlight after the next SetPiece).
        _hovered = _leafHighlighted = false; _loadedProfile = null;
        RefreshIdLabel();
    }

    // ─────────────────────── Per-frame motion ───────────────────────

    void Update()
    {
        if (_pivot == null) return;
        float dt = Time.deltaTime;

        if (_resetting) { TickReset(dt); return; }
        if (_manipulating || _dragging) return;

        // Hover-scale overlay: ease the pivot to _restScale × the hover multiplier while hovered, back to rest
        // otherwise. Lives in the free branch only (reset/manipulate/drag already returned), so it never fights
        // their transforms; scale and the auto-rotate below are independent. The id label tracks pivot POSITION
        // only, so growing the piece never displaces it.
        float hoverTarget = (enableHoverScale && _hovered) ? Mathf.Max(1f, hoverScaleMultiplier) : 1f;
        _hoverScaleCur = Mathf.Lerp(_hoverScaleCur, hoverTarget, 1f - Mathf.Exp(-Mathf.Max(0.01f, hoverScaleLerp) * dt));
        _pivot.localScale = _restScale * _hoverScaleCur;

        if (autoRotateSpeed != 0f && autoRotateAxis.sqrMagnitude > 1e-6f)
            _pivot.Rotate(autoRotateAxis.normalized, autoRotateSpeed * dt, Space.World);

        float k = 1f - Mathf.Exp(-spinDecay * dt);
        _yawVel = Mathf.Lerp(_yawVel, 0f, k);
        _pitchVel = Mathf.Lerp(_pitchVel, 0f, k);
        if (Mathf.Abs(_yawVel) > 0.01f)   _pivot.Rotate(Vector3.up,    _yawVel * dt,   Space.World);
        if (Mathf.Abs(_pitchVel) > 0.01f) _pivot.Rotate(Vector3.right, _pitchVel * dt, Space.World);
    }

    void LateUpdate()
    {
        // After the ISDK grab transformer wrote its raw 1:1 pose (interactors run in Update), remap the
        // rotation: mirror the sweep (unless rigidGrabRotation) + scale to grabRotationRate. Rigid at rate 1
        // skips entirely — exact legacy behaviour.
        if (_manipulating && _pivot != null && (!rigidGrabRotation || !Mathf.Approximately(grabRotationRate, 1f)))
            ApplyGrabRotationRate();

        // Hold the hovered (enlarged) size for the whole grab. The transformer wrote scale this frame (interactors
        // run in Update; single-grab just reads localScale back, so this is the final, un-fought word); Update's
        // hover-scale line is skipped while manipulating. Re-assert here so a grabbed piece stays readable and can't
        // drift. EndManipulate flips _manipulating off before StartReset, so the release eases back to _restScale.
        if (_manipulating && _pivot != null && keepHoverScaleWhileGrabbed && enableHoverScale)
            _pivot.localScale = _restScale * Mathf.Max(1f, hoverScaleMultiplier);

        if (_idGo == null || !_idGo.activeSelf || _pivot == null) return;
        // Pinned straight above the piece centre (world-up), billboarded to the headset — never spins.
        _idGo.transform.position = _pivot.position + Vector3.up * idHeight;
        Camera cam = Camera.main;
        if (cam != null) _idGo.transform.rotation = Quaternion.LookRotation(cam.transform.forward, cam.transform.up);
    }

    // ─────────────────────── Swipe ───────────────────────

    public void BeginSwipe() { if (_pivot != null) { _dragging = true; _resetting = false; BeginSwipeEpisode(); } }

    public void Swipe(Vector2 deltaPixels)
    {
        if (_pivot == null) return;
        _dragging = true;
        if (!_swipeEpisode) BeginSwipeEpisode();   // Swipe can arrive without a BeginSwipe
        float yaw   = (swipeInvertX ?  deltaPixels.x : -deltaPixels.x) * swipeSensitivity;
        float pitch = (swipeInvertY ? -deltaPixels.y :  deltaPixels.y) * swipeSensitivity;
        _swipeYawAccum += yaw;
        if (Mathf.Abs(yaw) > 0f)   _pivot.Rotate(Vector3.up,    yaw,   Space.World);
        if (Mathf.Abs(pitch) > 0f) _pivot.Rotate(Vector3.right, pitch, Space.World);
        float dt = Mathf.Max(Time.deltaTime, 1e-4f);
        _yawVel   = Mathf.Clamp(yaw / dt,   -maxSpinSpeed, maxSpinSpeed);
        _pitchVel = Mathf.Clamp(pitch / dt, -maxSpinSpeed, maxSpinSpeed);
    }

    public void EndSwipe()
    {
        _dragging = false;
        if (!_swipeEpisode) return;
        _swipeEpisode = false;
        StudyLog.Event("ui/popup_drag", data: StudyLog.Kv(
            "kind", "swipe",
            "duration_ms", Mathf.RoundToInt((Time.realtimeSinceStartup - _swipeT0) * 1000f),
            "delta_yaw_deg", Mathf.Round(_swipeYawAccum * 10f) / 10f));
    }

    void BeginSwipeEpisode() { _swipeEpisode = true; _swipeT0 = Time.realtimeSinceStartup; _swipeYawAccum = 0f; }

    // ─────────────────────── Grab → move/zoom → ease home ───────────────────────

    public void BeginManipulate()
    {
        if (_pivot == null) return;
        _manipulating = true; _resetting = false; _dragging = false;
        // Lock in the hovered (enlarged) size at grab start so it never flashes back to rest for a frame; LateUpdate
        // then holds it for the whole grab. Skipped (kept 1:1) when the feature is off — the popup's move/zoom feel.
        if (keepHoverScaleWhileGrabbed && enableHoverScale)
        {
            _hoverScaleCur = Mathf.Max(1f, hoverScaleMultiplier);
            _pivot.localScale = _restScale * _hoverScaleCur;
        }
        _grabRawRot = _grabScaledRot = _grabWrittenRot = _pivot.localRotation;   // rate-rescale baseline
        _grabT0 = Time.realtimeSinceStartup;
        _grabStartPos = _pivot.position;
        _grabStartScale = _pivot.localScale.x;
    }

    public void EndManipulate()
    {
        bool wasManipulating = _manipulating;
        _manipulating = false;
        if (_pivot == null) return;
        // The release event lands in Update-time, where the transformer may already have written this frame's
        // RAW pose — snap back to the displayed (remapped) rotation so neither path starts from an invisible
        // jump. _grabScaledRot is always valid here (initialised in BeginManipulate).
        if (!rigidGrabRotation || !Mathf.Approximately(grabRotationRate, 1f))
            _pivot.localRotation = _grabScaledRot;
        if (easeHomeOnRelease) StartReset();
        else KeepReleasedPose();

        // Log BEFORE any reset moves the pivot (TickReset runs next Update, so the released pose is intact).
        if (wasManipulating)
            StudyLog.Event("ui/popup_drag", data: StudyLog.Kv(
                "kind", "grab",
                "duration_ms", Mathf.RoundToInt((Time.realtimeSinceStartup - _grabT0) * 1000f),
                "dpos_m", Mathf.Round((_pivot.position - _grabStartPos).magnitude * 1000f) / 1000f,
                "dscale", Mathf.Round((_grabStartScale > 1e-6f ? _pivot.localScale.x / _grabStartScale : 1f) * 100f) / 100f));
    }

    public void ResetNow() { if (_pivot != null) StartReset(); }

    /// <summary>Stay where the grab dropped it: position/rotation are simply left alone (the free branch never
    /// touches position, and auto-rotate continues from the current orientation), while the zoom is folded into
    /// <see cref="_restScale"/> — the free branch re-asserts _restScale × hover every frame, so without the
    /// rebase a two-hand zoom would snap back instantly. The frozen hover factor is divided out so a grab that
    /// STARTED hovered doesn't compound 1.15× per grab-release cycle.</summary>
    void KeepReleasedPose()
    {
        _restScale = _pivot.localScale / Mathf.Max(0.01f, _hoverScaleCur);
        _yawVel = 0f; _pitchVel = 0f;   // stale pre-grab swipe momentum shouldn't kick in on release
    }

    /// <summary>Remap the grab transformer's raw 1:1 rotation: mirror the SWEEP so the near face follows the
    /// hand (same sense as the swipe surface — unless <see cref="rigidGrabRotation"/>), scaled to
    /// <see cref="grabRotationRate"/>. Safe to overwrite here: GrabFreeTransformer accumulates rotation
    /// internally and never reads it back from the transform, so the raw pose it writes next frame is
    /// unaffected. Per-frame deltas are remapped then re-accumulated, so the mapping holds over any total
    /// rotation (no 180° angle-axis wrap) and position/zoom stay 1:1.</summary>
    void ApplyGrabRotationRate()
    {
        Quaternion raw = _pivot.localRotation;
        if (raw == _grabWrittenRot) return;   // transformer didn't run this frame — nothing new to remap
        Quaternion delta = raw * Quaternion.Inverse(_grabRawRot);   // per-frame hand rotation, parent frame
        _grabRawRot = raw;

        // Twist-swing split about the parent's Z (the panel normal): twist = wrist roll (kept 1:1 in sign,
        // a natural "knob turn"), swing = the sweep (yaw/pitch), mirrored so the near face follows the hand.
        Vector3 v = new Vector3(delta.x, delta.y, delta.z);
        Vector3 p = Vector3.Project(v, Vector3.forward);
        Quaternion twist = NormalizeOrIdentity(new Quaternion(p.x, p.y, p.z, delta.w));
        Quaternion swing = delta * Quaternion.Inverse(twist);
        float swingRate = rigidGrabRotation ? grabRotationRate : -grabRotationRate;
        _grabScaledRot = ScaleRotation(swing, swingRate) * ScaleRotation(twist, grabRotationRate) * _grabScaledRot;
        _pivot.localRotation = _grabWrittenRot = _grabScaledRot;
    }

    static Quaternion NormalizeOrIdentity(Quaternion q)
    {
        float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return m < 1e-6f ? Quaternion.identity : new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
    }

    /// <summary>Rotation scaled to <paramref name="rate"/> degrees per raw degree (negative = mirrored).</summary>
    static Quaternion ScaleRotation(Quaternion q, float rate)
    {
        q.ToAngleAxis(out float angle, out Vector3 axis);
        if (angle > 180f) angle -= 360f;
        if (Mathf.Abs(angle) < 1e-4f || float.IsNaN(axis.x) || float.IsInfinity(axis.x)) return Quaternion.identity;
        return Quaternion.AngleAxis(angle * rate, axis);
    }

    void StartReset()
    {
        _resetStartPos = _pivot.localPosition;
        _resetStartRot = _pivot.localRotation;
        _resetStartScale = _pivot.localScale;
        _resetElapsed = 0f;
        _resetting = true;
    }

    void TickReset(float dt)
    {
        _resetElapsed += dt;
        float dur = Mathf.Max(0.0001f, resetDuration);
        float p = Mathf.Clamp01(_resetElapsed / dur);
        p = 1f - (1f - p) * (1f - p);
        _pivot.localPosition = Vector3.LerpUnclamped(_resetStartPos, _restPos, p);
        _pivot.localRotation = Quaternion.SlerpUnclamped(_resetStartRot, _restRot, p);
        _pivot.localScale    = Vector3.LerpUnclamped(_resetStartScale, _restScale, p);
        if (_resetElapsed >= dur) { _resetting = false; _yawVel = 0f; _pitchVel = 0f; _hoverScaleCur = 1f; }
    }

    // ─────────────────────── Display scale / config ───────────────────────

    public void SetDisplayScale(float scale)
    {
        _displayScale = Mathf.Max(0.05f, scale);
        if (_pivot == null) return;
        _restScale = Vector3.one * (BaseScale() * _displayScale);
        if (!_manipulating && !_resetting) _pivot.localScale = _restScale;
    }

    float BaseScale() => useFixedScale ? fixedScale : _baseFitScale;

    /// <summary>Assign the ISDK ray/grab rig prefab BEFORE <see cref="SetPiece"/>. Null = display only.</summary>
    public void SetGrabRig(GameObject rig) { grabRigPrefab = rig; }

    /// <summary>Render at a FIXED world scale (e.g. 0.0005 = the model's actual size) instead of fitting to
    /// fitSize. Call BEFORE <see cref="SetPiece"/> (the tray uses this for real-size pieces).</summary>
    public void SetFixedScale(bool useFixed, float scale) { useFixedScale = useFixed; fixedScale = scale; }

    /// <summary>Multiply the auto-fitted click collider (e.g. 2 = double size). Call BEFORE SetPiece.</summary>
    public void SetColliderPadding(float padding) { clickColliderPadding = Mathf.Max(0.01f, padding); }

    /// <summary>Use a FIXED world-size click collider (uniform across pieces, no overlap) instead of auto-fit.
    /// Call BEFORE SetPiece (the tray uses this).</summary>
    public void SetFixedColliderSize(bool useFixed, float size) { useFixedColliderSize = useFixed; fixedColliderSize = Mathf.Max(1e-4f, size); }

    /// <summary>Rotation-rate multiplier while grabbed (1 = follow the hand 1:1, 0.5 = half, 2 = double,
    /// 0 = no spin). Takes effect immediately, including mid-grab.</summary>
    public void SetGrabRotationRate(float rate) { grabRotationRate = rate; }

    /// <summary>ON = releasing a grab eases the piece home (tray grid); OFF = it stays where dropped
    /// (popup default). Call BEFORE the release you want it to apply to.</summary>
    public void SetEaseHomeOnRelease(bool ease) { easeHomeOnRelease = ease; }

    /// <summary>ON = a grabbed piece keeps its hovered (enlarged) size for the whole grab (the tray uses this so a
    /// picked-up item stays readable, at the cost of 2-hand zoom while held); OFF = the grab controls scale freely
    /// (popup move/zoom). Needs hover-scale enabled. Call BEFORE the grab.</summary>
    public void SetKeepHoverScaleWhileGrabbed(bool keep) { keepHoverScaleWhileGrabbed = keep; }

    /// <summary>Enable + set the on-hover grow (the piece scales up while a ray hovers it). multiplier ≤ 1 or
    /// enable=false disables the growth. The tray pushes its own values before SetPiece.</summary>
    public void SetHoverScale(bool enable, float multiplier)
    {
        enableHoverScale = enable;
        hoverScaleMultiplier = Mathf.Max(1f, multiplier);
    }

    void SetHovered(bool on)
    {
        _hovered = on;   // drives ONLY the hover-scale grow (Update); hover applies no highlight
    }

    /// <summary>Persistent highlight marking this piece as part of the CURRENT sub-step (leaf) — the pieces to
    /// place NOW. The tray drives this so, within a top-level step's tray of all its pieces, the current
    /// sub-step's pieces stand out. Pass the SAME HighlightProfile the main body uses so the tray matches it;
    /// null = the HighlightPlus default outline.</summary>
    public void SetLeafHighlight(bool on, HighlightProfile profile)
    {
        _leafHighlighted = on;
        _leafHighlightProfile = profile;
        RefreshHighlight();
    }

    /// <summary>Drive the lone HighlightEffect purely from the leaf state (hover no longer highlights). The
    /// effect is added lazily and its profile is only (re)loaded when it actually changes.</summary>
    void RefreshHighlight()
    {
        if (_clone == null) return;
        var fx = _clone.GetComponent<HighlightEffect>();
        if (fx == null)
        {
            if (!_leafHighlighted) return;   // don't add the effect just to turn it off
            fx = _clone.AddComponent<HighlightEffect>();
            _loadedProfile = null;
        }
        if (_leafHighlightProfile != null && _leafHighlightProfile != _loadedProfile)
        { fx.ProfileLoad(_leafHighlightProfile); _loadedProfile = _leafHighlightProfile; }
        fx.SetHighlighted(_leafHighlighted);
    }

    /// <summary>Set fit size + spin + id-label params BEFORE <see cref="SetPiece"/> (the tray uses this to push
    /// the id config onto every item).</summary>
    public void Configure(float fit, float rotSpeed, Vector3 axis, bool showIdLabel, float idFont, float idLift)
    {
        fitSize = Mathf.Max(0.001f, fit);
        autoRotateSpeed = rotSpeed;
        autoRotateAxis = axis;
        showId = showIdLabel;
        idFontSize = idFont;
        idHeight = idLift;
    }

    // ─────────────────────── ID label (self-contained) ───────────────────────

    public void SetId(int id) { _id = id; RefreshIdLabel(); }
    public void SetIdVisible(bool visible) { _idVisible = visible; RefreshIdLabel(); }

    void RefreshIdLabel()
    {
        bool show = showId && _idVisible && _id >= 0 && _clone != null;
        if (show && _idGo == null) BuildIdLabel();
        if (_idGo != null)
        {
            _idGo.SetActive(show);
            if (show) { _idTmp.text = _id.ToString(); _idTmp.fontSize = idFontSize; }
        }
    }

    void BuildIdLabel()
    {
        _idGo = new GameObject("_PreviewIdLabel");
        _idGo.transform.SetParent(transform, false);   // anchor (non-rotating) — independent of the piece scale
        _idTmp = _idGo.AddComponent<TextMeshPro>();
        _idTmp.alignment        = TextAlignmentOptions.Center;
        _idTmp.color            = idColor;
        _idTmp.fontSize         = idFontSize;
        _idTmp.fontStyle        = FontStyles.Bold;
        _idTmp.textWrappingMode = TextWrappingModes.NoWrap;

        // Occlusion-bypass overlay material + outline — same look as the main-body labels, drawn on top.
        // A TMP created under an INACTIVE ancestor (a tray item built while the panel is minimized or mid
        // model-switch) hasn't run Awake/OnEnable yet, so fontSharedMaterial is still null. Fall back to the
        // default font's material (what an awake TMP would report); if even that is missing, leave the stock
        // look rather than throwing in `new Material(null)`. That throw used to abort PiecePreviewTray.Show
        // and, via the PieceListPanel.Start catch-up call, starve the ModelSwitched subscription so the piece
        // list never rebuilt on a model switch. Mirrors PieceIdVisualizer.GetSharedLabelMaterial.
        Material fontSrc = _idTmp.fontSharedMaterial;
        if (fontSrc == null && TMP_Settings.defaultFontAsset != null) fontSrc = TMP_Settings.defaultFontAsset.material;
        if (fontSrc == null) return;
        var fontMat = new Material(fontSrc) { hideFlags = HideFlags.HideAndDontSave };
        var overlay = Shader.Find("TextMeshPro/Mobile/Distance Field Overlay")
                   ?? Shader.Find("TextMeshPro/Distance Field Overlay");
        if (overlay != null) fontMat.shader = overlay;
        fontMat.SetFloat("_ZTestMode", 8f);   // CompareFunction.Always
        fontMat.renderQueue = 5000;
        if (idOutlineWidth > 0f)
        {
            fontMat.EnableKeyword("OUTLINE_ON");
            fontMat.SetColor("_OutlineColor", idOutlineColor);
            fontMat.SetFloat("_OutlineWidth", idOutlineWidth);
        }
        _idTmp.fontMaterial = fontMat;
        if (idOutlineWidth > 0f) { _idTmp.UpdateMeshPadding(); _idTmp.ForceMeshUpdate(); }
    }

    // ─────────────────────── Interaction (ray select + optional grab) ───────────────────────

    void SubscribeAnchorGrab()
    {
        if (_anchorGrabSub || grabbable == null) return;
        grabbable.WhenPointerEventRaised += OnPointerEvent;
        _anchorGrabSub = true;
    }

    void UnsubscribeAnchorGrab()
    {
        if (!_anchorGrabSub || grabbable == null) return;
        grabbable.WhenPointerEventRaised -= OnPointerEvent;
        _anchorGrabSub = false;
    }

    void WireInteraction()
    {
        UnwireInteraction();
        if (_pivot == null) return;
        // Prefer a Grabbable (PointableElement) → grab + click; else a bare RayInteractable → ray-only click.
        _runtimeGrab = _pivot.GetComponentInChildren<PointableElement>(true);
        if (_runtimeGrab != null) { _runtimeGrab.WhenPointerEventRaised += OnPointerEvent; _runtimeGrabSub = true; return; }
        _runtimeView = _pivot.GetComponentInChildren<IInteractableView>(true);
        if (_runtimeView != null) { _runtimeView.WhenStateChanged += OnInteractableStateChanged; _runtimeViewSub = true; }
    }

    void UnwireInteraction()
    {
        if (_runtimeGrabSub && _runtimeGrab != null) _runtimeGrab.WhenPointerEventRaised -= OnPointerEvent;
        if (_runtimeViewSub && _runtimeView != null) _runtimeView.WhenStateChanged -= OnInteractableStateChanged;
        _runtimeGrab = null; _runtimeView = null; _runtimeGrabSub = _runtimeViewSub = false;
    }

    /// <summary>Ray-only rig: hover highlights, a select is just a click (no grab/manipulate).</summary>
    void OnInteractableStateChanged(InteractableStateChangeArgs args)
    {
        SetHovered(args.NewState == InteractableState.Hover || args.NewState == InteractableState.Select);
        if (args.NewState == InteractableState.Select) Clicked?.Invoke();
    }

    /// <summary>Grabbable rig: hover highlights, select-start = click + begin grab; release = ease home.</summary>
    void OnPointerEvent(PointerEvent evt)
    {
        if (evt.Type == PointerEventType.Hover)        SetHovered(true);
        else if (evt.Type == PointerEventType.Unhover) SetHovered(false);

        PointableElement g = _runtimeGrab != null ? _runtimeGrab : grabbable;
        if (g == null) return;
        bool grabbed = g.SelectingPointsCount > 0;
        if (grabbed == _grabbed) return;
        _grabbed = grabbed;
        if (grabbed) { Clicked?.Invoke(); BeginManipulate(); }
        else EndManipulate();
    }

    void SizeGrabCollider()
    {
        if (_pivot == null || _clone == null) return;
        var col = _pivot.GetComponentInChildren<BoxCollider>(true);
        if (col == null) return;
        Bounds b = ComputeBounds(_clone);
        Transform ct = col.transform;
        col.center = ct.InverseTransformPoint(b.center);
        Vector3 ls = ct.lossyScale;
        if (useFixedColliderSize)
        {
            // A uniform world-size cube on every piece — control the gap via the tray spacing, not the model.
            float side = Mathf.Max(1e-4f, fixedColliderSize);
            col.size = new Vector3(side / Mathf.Max(1e-4f, Mathf.Abs(ls.x)),
                                   side / Mathf.Max(1e-4f, Mathf.Abs(ls.y)),
                                   side / Mathf.Max(1e-4f, Mathf.Abs(ls.z)));
        }
        else
        {
            float pad = Mathf.Max(0.01f, clickColliderPadding);
            col.size = new Vector3(b.size.x / Mathf.Max(1e-4f, Mathf.Abs(ls.x)) * pad,
                                   b.size.y / Mathf.Max(1e-4f, Mathf.Abs(ls.y)) * pad,
                                   b.size.z / Mathf.Max(1e-4f, Mathf.Abs(ls.z)) * pad);
        }
    }

    // HighlightView.Prewarm adds a HighlightEffect to EVERY leaf piece ROOT of the model (for the step highlight +
    // shader prewarm), so a clone Instantiated from a body piece INHERITS that component — the preview would then
    // show the body's outline. The popup wants no highlight at all, and the tray owns its current-leaf highlight
    // explicitly (RefreshHighlight adds a fresh effect when the clone has none). Strip any inherited effect so the
    // clone starts clean.
    //
    // DestroyImmediate — NOT Destroy: a deferred Destroy leaves the doomed (but not-yet-null) component attached for
    // the rest of the frame, and RefreshHighlight — which runs SAME-FRAME via the tray's HighlightLeafPieces right
    // after SetPiece — finds it with GetComponent, takes the "effect already present" branch, and calls
    // SetHighlighted on a disabled, about-to-be-destroyed effect: the current-leaf highlight silently vanishes.
    // (Symptom: entering a top-level step FORWARD rebuilds every tray clone and mis-fires the leaf highlight, while
    // navigating INTO the same step from a sibling sub-step reuses the already-clean clones and highlights fine.)
    // Destroying synchronously makes "the clone has no HighlightEffect after strip" true immediately, so
    // RefreshHighlight reliably adds a fresh, working effect.
    static void StripInheritedHighlights(GameObject clone)
    {
        foreach (var fx in clone.GetComponentsInChildren<HighlightEffect>(true))
        {
            if (fx == null) continue;
            fx.SetHighlighted(false);
            DestroyImmediate(fx);
        }
    }

    // The main-body PieceIdVisualizer parents "_PieceId*" labels onto pieces; the clone inherits them, so strip
    // them — the preview shows its OWN id (or none), never the cloned body label. SetActive(false) first so
    // ComputeBounds (active renderers only) ignores them before the deferred Destroy runs.
    static void StripBodyIdLabels(GameObject clone)
    {
        List<GameObject> labels = null;
        foreach (var t in clone.GetComponentsInChildren<Transform>(true))
            if (t != clone.transform && t.name.StartsWith("_PieceId"))
                (labels ??= new List<GameObject>()).Add(t.gameObject);
        if (labels == null) return;
        foreach (var go in labels) { go.SetActive(false); Destroy(go); }
    }

    // ─────────────────────── helpers ───────────────────────

    static Bounds ComputeBounds(GameObject go)
    {
        var rs = go.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return new Bounds(go.transform.position, Vector3.one * 0.01f);
        var b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        return b;
    }
}
