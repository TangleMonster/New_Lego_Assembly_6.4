using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// A square "viewfinder" frame that outlines the region the server's metacam
/// screenshot (<c>/capture-screenshot</c>) will actually capture, so the wearer can
/// aim the headset and position the LEGO build inside the shot.
///
/// WHY IT'S NEEDED: the metacam screenshot is a single-eye (LEFT, <c>eyeSelection=0</c>),
/// square, composited frame — NOT the fused stereo view the wearer perceives. So what
/// lands in the screenshot is shifted (left-eye parallax) and cropped (square FOV)
/// relative to what you see with both eyes. This frame is drawn FROM the capture eye at
/// the capture FOV, so "inside the frame" ≈ "inside the screenshot".
///
/// SELF-CONTAINED: drop this component on an empty GameObject — it builds its own
/// <see cref="LineRenderer"/>s. Toggle from a UI Button via <see cref="Toggle"/>.
///
/// CALIBRATION: because metacam also captures the virtual layer, this frame appears in
/// the screenshot itself. Take ONE capture with the frame on and tune
/// <see cref="captureHalfFovDegrees"/> until the frame hugs the image border — after
/// that the on-screen frame is an accurate guide. See [[screenshot-cropping]] /
/// [[quest-composited-screenshot]].
///
/// Mirrors <see cref="PieceIdVisualizer"/>: <c>[ExecuteAlways]</c> + a dual-camera
/// <c>GetViewCamera()</c> so the frame also previews in the Scene view, and a
/// ZTest-Always material so it is never occluded by the build or passthrough.
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Lego/Screenshot Viewfinder")]
public class ScreenshotViewfinder : MonoBehaviour
{
    // ─────────────────────── Inspector ───────────────────────

    [Header("Capture geometry")]
    [Tooltip("Which eye the screenshot uses. Quest metacam = Left (eyeSelection=0).")]
    public Camera.StereoscopicEye captureEye = Camera.StereoscopicEye.Left;

    [Tooltip("HALF of the metacam capture's field of view, in degrees (the frame is square). " +
             "CALIBRATE: capture once with the frame on, then tune until it hugs the image edge.")]
    [Range(5f, 80f)] public float captureHalfFovDegrees = 45f;

    [Tooltip("How far in front of the eye to draw the frame (metres). Affects only the perceived " +
             "depth/comfort — NOT what the screenshot captures (that is fixed by the FOV angle).")]
    [Min(0.05f)] public float distance = 0.5f;

    [Tooltip("Fallback half-IPD (metres) used to offset to the chosen eye when the exact stereo " +
             "eye pose isn't available (e.g. the Scene-view preview). Quest 3 IPD ≈ 63mm → 0.0315.")]
    public float halfIpd = 0.0315f;

    [Header("Aim offset")]
    [Tooltip("Shift the frame within the view (metres, in the eye plane): +x = right, +y = up. Line the " +
             "frame up with the real capture region, then set CROP_FIXED_RECT to match. Adjust live via " +
             "the Nudge*() methods (wire to Buttons/gestures) or the arrow keys in Play mode.")]
    public Vector2 aimOffset = Vector2.zero;
    [Tooltip("Metres moved per Nudge() call / arrow-key press.")]
    [Min(0.0001f)] public float nudgeStep = 0.01f;
    [Tooltip("Arrow keys nudge the frame in Play mode (new Input System) — for Editor/desktop " +
             "calibration. On-device there is no keyboard: drive Nudge*() from Buttons or gestures.")]
    public bool arrowKeyNudge = true;

    [Header("Appearance")]
    [Tooltip("Frame colour. MAGENTA by default on purpose: it is distinct from any LEGO/pile " +
             "colour and its hue sits OUTSIDE the lime-pile band the cropper excludes, so a " +
             "calibration capture can segment the frame cleanly (green/cyan collide with it).")]
    public Color color = new Color(1f, 0f, 1f, 0.95f);
    [Min(0.0005f)] public float lineWidth = 0.0025f;
    [Tooltip("Draw on top of the build / passthrough (never occluded by depth).")]
    public bool bypassOcclusion = true;
    [Tooltip("Add a small centre cross-hair to mark the optical axis.")]
    public bool crosshair = true;

    [Header("Visibility")]
    [Tooltip("Is the frame shown? Toggle at runtime via Show/Hide/Toggle (wire to a Button).")]
    public bool visible = true;
    [Tooltip("Auto-hide the frame during a /capture-screenshot so it is NOT baked into the shot " +
             "the VLM/cropper reads (ScreenshotCapture drives this). Turn OFF to CALIBRATE the " +
             "'fixed' crop: the frame then stays visible in the capture so you can read its rect.")]
    public bool suppressDuringCapture = true;

    // ─────────────────────── State ───────────────────────

    LineRenderer _border;   // closed square outlining the capture region
    LineRenderer _crossH;   // centre cross-hair (horizontal arm)
    LineRenderer _crossV;   // centre cross-hair (vertical arm)
    Material     _mat;      // shared unlit, always-on-top material
    bool         _suppressed;   // temporarily hidden for a capture (SuppressForCapture)

    static ScreenshotViewfinder _active;
    /// <summary>Most-recently-enabled viewfinder, so capture code can auto-hide it. Null if none.</summary>
    public static ScreenshotViewfinder Active => _active;

    /// <summary>The enabled viewfinder if there is one; otherwise wake an inactive one so it can draw the aim
    /// frame. Null only when the scene has no ScreenshotViewfinder at all. Shared by the verify aim flow and the
    /// manual screenshot button so both surface the SAME aiming frame from one place.</summary>
    public static ScreenshotViewfinder Resolve()
    {
        if (_active != null) return _active;
        var vf = FindAnyObjectByType<ScreenshotViewfinder>(FindObjectsInactive.Include);
        if (vf != null && !vf.gameObject.activeSelf) vf.gameObject.SetActive(true);
        return vf;
    }

    /// <summary>Resolve (waking an inactive one) and show the aiming frame. No-op if the scene has no viewfinder.
    /// Called from <c>MicrogestureCommandRouter.EnterScreenshotMode</c> so EVERY screenshot-mode entry (fist,
    /// controller, chat button) reveals the metacam capture region without depending on scene event wiring.</summary>
    public static void ShowNow()
    {
        var vf = Resolve();
        if (vf != null) vf.Show();
    }

    /// <summary>Hide the currently-active aiming frame (no-op if none is enabled). Called from
    /// <c>MicrogestureCommandRouter.ExitScreenshotMode</c> so leaving screenshot mode drops the frame.</summary>
    public static void HideNow()
    {
        if (_active != null) _active.Hide();
    }

    // ─────────────────────── Public API (wire to a Button) ───────────────────────

    public void Show()   => SetVisible(true);
    public void Hide()   => SetVisible(false);
    public void Toggle() => SetVisible(!visible);

    public void SetVisible(bool on)
    {
        visible = on;
        ApplyVisibility();
    }

    /// <summary>
    /// Temporarily hide the frame for a screenshot WITHOUT changing the user's
    /// <see cref="visible"/> preference — so the magenta frame is not baked into the
    /// metacam capture the VLM/cropper reads. Call <c>SuppressForCapture(true)</c> just
    /// before triggering <c>/capture-screenshot</c> and <c>SuppressForCapture(false)</c>
    /// after. Driven by <see cref="ScreenshotCapture"/>.
    /// </summary>
    public void SuppressForCapture(bool on)
    {
        // suppressDuringCapture OFF = calibration mode: keep the frame visible in the capture
        // so its rectangle can be read off the screenshot to set CROP_FIXED_FRAC/RECT.
        _suppressed = on && suppressDuringCapture;
        ApplyVisibility();
    }

    // ── Aim controls: shift the frame within the view. Wire to UI Buttons or gestures
    //    (e.g. screenshot-mode swipes), or use the arrow keys in Play mode. ──────────────

    /// <summary>Shift the frame within the eye plane: +right, +up (metres).</summary>
    public void Nudge(float right, float up) => aimOffset += new Vector2(right, up);
    public void NudgeRight() => Nudge( nudgeStep, 0f);
    public void NudgeLeft()  => Nudge(-nudgeStep, 0f);
    public void NudgeUp()    => Nudge(0f,  nudgeStep);
    public void NudgeDown()  => Nudge(0f, -nudgeStep);
    /// <summary>Re-centre the frame on the eye axis (aimOffset = 0).</summary>
    public void ResetAim()   => aimOffset = Vector2.zero;

    // ─────────────────────── Unity callbacks ───────────────────────

    void OnEnable()
    {
        _active = this;
        EnsureBuilt();
        ApplyAppearance();
        ApplyVisibility();
        Refresh();   // set initial pose/geometry now so the frame isn't a degenerate default line
    }

    // Tear down the procedural children every disable/recompile so an [ExecuteAlways]
    // domain reload can't leak orphaned (DontSave) LineRenderers. Rebuilt in OnEnable.
    void OnDisable()
    {
        if (_active == this) _active = null;
        DestroyChild(ref _border);
        DestroyChild(ref _crossH);
        DestroyChild(ref _crossV);
        DestroyObj(_mat); _mat = null;
    }

    void LateUpdate()
    {
        HandleArrowKeyNudge();
        Refresh();
    }

    // Arrow keys nudge the frame at runtime (new Input System) — handy for Editor/desktop
    // calibration. Play-mode only so it can't fight the editor's own arrow-key navigation.
    void HandleArrowKeyNudge()
    {
        if (!arrowKeyNudge || !Application.isPlaying) return;
        var kb = Keyboard.current;
        if (kb == null) return;
        if (kb.leftArrowKey.wasPressedThisFrame)  NudgeLeft();
        if (kb.rightArrowKey.wasPressedThisFrame) NudgeRight();
        if (kb.upArrowKey.wasPressedThisFrame)    NudgeUp();
        if (kb.downArrowKey.wasPressedThisFrame)  NudgeDown();
    }

    /// <summary>
    /// Reposition the frame at the capture eye and resize it to the capture FOV. Driven every
    /// frame by <see cref="LateUpdate"/>; also called from <see cref="OnEnable"/> so the geometry
    /// is correct immediately (never the LineRenderer default) without waiting for a tick. Public
    /// so a caller can force a refresh after changing fields at runtime.
    /// </summary>
    public void Refresh()
    {
        var cam = GetViewCamera();
        if (cam == null) return;
        EnsureBuilt();

        // Pin to the capture eye, looking where the head looks, `distance` ahead. aimOffset shifts
        // the frame within the eye plane (+x right, +y up) so it can be lined up with the real
        // capture region without moving the head.
        GetEyePose(cam, out Vector3 eyePos, out Quaternion eyeRot);
        transform.SetPositionAndRotation(
            eyePos + eyeRot * new Vector3(aimOffset.x, aimOffset.y, distance), eyeRot);

        // Half-size that subtends captureHalfFovDegrees from the eye (which sits `distance` behind).
        float half = distance * Mathf.Tan(captureHalfFovDegrees * Mathf.Deg2Rad);
        UpdateGeometry(half);
    }

#if UNITY_EDITOR
    // Re-apply look/visibility when tweaked in the Inspector. Does NOT build objects
    // (instantiating during OnValidate is illegal) — OnEnable/LateUpdate handle that.
    void OnValidate()
    {
        if (_border == null) return;
        ApplyAppearance();
        ApplyVisibility();
    }
#endif

    // ─────────────────────── Eye pose ───────────────────────

    /// <summary>
    /// World pose of the capture eye. In play mode with active XR the exact eye position
    /// comes from the stereo view matrix; otherwise the head is offset by half-IPD toward
    /// the chosen eye. Orientation = head orientation (Quest eyes render parallel).
    /// </summary>
    void GetEyePose(Camera cam, out Vector3 pos, out Quaternion rot)
    {
        rot = cam.transform.rotation;

        if (Application.isPlaying && cam.stereoEnabled)
        {
            // GetStereoViewMatrix = world→eye; the inverse's 4th column is the eye's world origin.
            Matrix4x4 eyeToWorld = cam.GetStereoViewMatrix(captureEye).inverse;
            pos = eyeToWorld.GetColumn(3);
            return;
        }

        float sign = captureEye == Camera.StereoscopicEye.Left ? -1f : 1f;
        pos = cam.transform.position + cam.transform.right * (sign * halfIpd);
    }

    // ─────────────────────── Build / update geometry ───────────────────────

    void EnsureBuilt()
    {
        if (_mat    == null) _mat    = MakeMaterial();
        if (_border == null) _border = MakeLine("_Border", 4, loop: true);
        if (_crossH == null) _crossH = MakeLine("_CrossH", 2, loop: false);
        if (_crossV == null) _crossV = MakeLine("_CrossV", 2, loop: false);
    }

    void UpdateGeometry(float half)
    {
        // Border: square in the local XY plane (z = 0 == `distance` ahead of the eye).
        _border.SetPosition(0, new Vector3(-half,  half, 0f));
        _border.SetPosition(1, new Vector3( half,  half, 0f));
        _border.SetPosition(2, new Vector3( half, -half, 0f));
        _border.SetPosition(3, new Vector3(-half, -half, 0f));

        float arm = half * 0.08f; // cross-hair arm length
        _crossH.SetPosition(0, new Vector3(-arm, 0f, 0f));
        _crossH.SetPosition(1, new Vector3( arm, 0f, 0f));
        _crossV.SetPosition(0, new Vector3(0f, -arm, 0f));
        _crossV.SetPosition(1, new Vector3(0f,  arm, 0f));
    }

    LineRenderer MakeLine(string childName, int count, bool loop)
    {
        var go = new GameObject(childName) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, worldPositionStays: false);

        var lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace       = false;          // positions are local to this oriented transform
        lr.loop                = loop;
        lr.positionCount       = count;
        lr.alignment           = LineAlignment.View;
        lr.numCornerVertices   = 2;
        lr.numCapVertices      = 0;
        lr.textureMode         = LineTextureMode.Stretch;
        lr.shadowCastingMode   = ShadowCastingMode.Off;
        lr.receiveShadows      = false;
        lr.sharedMaterial      = _mat;
        return lr;
    }

    Material MakeMaterial()
    {
        // Hidden/Internal-Colored exposes _ZTest/_ZWrite/_Cull/_SrcBlend/_DstBlend — the standard
        // way to draw unlit, always-on-top primitives (same role PieceIdVisualizer's Overlay shader
        // plays for text). Fall back to an unlit shader if it has been stripped from the build.
        var sh = Shader.Find("Hidden/Internal-Colored")
              ?? Shader.Find("Sprites/Default")
              ?? Shader.Find("Unlit/Color");
        var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
        ConfigureMaterial(m);
        return m;
    }

    void ConfigureMaterial(Material m)
    {
        if (m == null) return;
        if (m.HasProperty("_ZTest"))
            m.SetInt("_ZTest", (int)(bypassOcclusion ? CompareFunction.Always : CompareFunction.LessEqual));
        if (m.HasProperty("_ZWrite"))   m.SetInt("_ZWrite", 0);
        if (m.HasProperty("_Cull"))     m.SetInt("_Cull", (int)CullMode.Off);
        if (m.HasProperty("_SrcBlend")) m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        if (m.HasProperty("_DstBlend")) m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        if (m.HasProperty("_Color"))    m.SetColor("_Color", color);
        m.renderQueue = bypassOcclusion ? 5000 : 3000;
    }

    // ─────────────────────── Appearance / visibility ───────────────────────

    void ApplyAppearance()
    {
        ConfigureMaterial(_mat);
        SetLine(_border);
        SetLine(_crossH);
        SetLine(_crossV);
    }

    void SetLine(LineRenderer lr)
    {
        if (lr == null) return;
        lr.widthMultiplier = lineWidth;
        lr.startColor = lr.endColor = color;
        lr.sharedMaterial = _mat;
    }

    void ApplyVisibility()
    {
        bool show = visible && !_suppressed;
        if (_border != null) _border.enabled = show;
        if (_crossH != null) _crossH.enabled = show && crosshair;
        if (_crossV != null) _crossV.enabled = show && crosshair;
    }

    // ─────────────────────── Teardown helpers ───────────────────────

    void DestroyChild(ref LineRenderer lr)
    {
        if (lr == null) return;
        var go = lr.gameObject;
        lr = null;
        DestroyObj(go);
    }

    static void DestroyObj(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o);
        else                       DestroyImmediate(o);
    }

    // ─────────────────────── View camera (mirrors PieceIdVisualizer) ───────────────────────

    Camera GetViewCamera()
    {
#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            // Prefer the Scene-view camera for an interactive edit-mode preview, but fall back to
            // Camera.main (the CenterEyeAnchor) when no Scene view is focused — e.g. when driven
            // headlessly — so the frame still positions instead of freezing at the origin.
            var sv = SceneView.lastActiveSceneView;
            if (sv != null && sv.camera != null) return sv.camera;
        }
#endif
        return Camera.main;
    }
}
