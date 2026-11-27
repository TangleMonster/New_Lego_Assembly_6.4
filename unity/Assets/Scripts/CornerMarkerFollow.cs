using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Holds a marker / gizmo on its ArUco-posed parent. TWO modes:
///
/// <b>Static anchor (DEFAULT).</b> The marker simply sits at <see cref="staticLocalPosition"/> in
/// its parent's local frame and rides whatever pose the parent has (e.g. the ArUco board pose), so
/// it marks the baseplate / ArUco origin without any camera dependence — no view-following, no
/// billboard. This is the default; the marker does NOT chase the car or the viewer.
///
/// <b>View-follow (opt-in via <see cref="enableViewFollow"/>).</b> The legacy behaviour: keep the
/// marker pinned to the <i>top-left of the target from whatever angle the viewer is looking</i>.
/// "Top-left" is a property of the CURRENT VIEW, so the offset is built from the camera's own
/// <c>right</c> / <c>up</c> vectors; the marker rides the upper-left of the car's silhouette and the
/// offset is scaled by the target's bounding-sphere radius. Borrows <see cref="PieceIdVisualizer"/>'s
/// dual-camera trick (Scene View camera in edit mode, <c>Camera.main</c> in play mode).
///
/// NOTE: this component only ever writes the MARKER's own transform (a child of the model root). It
/// never writes the model root, so it does NOT affect the model's ArUco pose either way.
/// </summary>
[ExecuteAlways]
public class CornerMarkerFollow : MonoBehaviour
{
    // ─────────────────────── Inspector ───────────────────────

    [Header("Target")]
    [Tooltip("The car root (lego_car_60399). All child Renderers are combined for the bounds.")]
    public Transform target;
    [Tooltip("Viewing camera. Leave empty to auto-use the Scene View camera in edit mode and " +
             "Camera.main in play mode.")]
    public Camera viewCamera;

    [Header("Placement (multiples of the target's radius)")]
    [Tooltip("How far LEFT of the target centre, as a multiple of its radius. 0 = centred.")]
    public float leftFactor = 1.0f;
    [Tooltip("How far UP from the target centre, as a multiple of its radius. 0 = centred.")]
    public float upFactor = 1.0f;
    [Tooltip("Extra world-space offset added after the camera-relative placement.")]
    public Vector3 extraWorldOffset = Vector3.zero;

    [Header("Mode")]
    // Inverted polarity on purpose: the DESIRED default (static anchor) must equal a bool's
    // type-default (false) so it survives Unity's "new serialized field on an existing scene
    // component → migrated to type-default, NOT the C# initializer" behaviour. Ticking this OPTS IN
    // to the legacy camera-relative top-left follow + billboard.
    [Tooltip("OPT-IN: tick to restore the legacy camera-relative top-left FOLLOW (+ optional " +
             "billboard). Default (unticked) = STATIC anchor: the marker just sits at " +
             "staticLocalPosition on its ArUco-posed parent (the baseplate / ArUco origin), " +
             "ignoring the camera.")]
    public bool enableViewFollow = false;
    [Tooltip("Static-anchor mode only: the marker's LOCAL position under its parent (the " +
             "ArUco-posed model root). (0,0,0) = the model's pose origin on the baseplate. " +
             "Nudge to move the gizmo elsewhere on the plate.")]
    public Vector3 staticLocalPosition = Vector3.zero;

    [Header("View-follow behaviour (only when enableViewFollow)")]
    [Tooltip("Rotate the marker to face the viewing camera every frame (billboard).")]
    public bool faceCamera = false;
    [Tooltip("Keep a constant on-screen size by scaling with distance to the camera. " +
             "0 = leave scale untouched.")]
    [Min(0f)] public float constantScreenSize = 0f;

    // ─────────────────────── State ───────────────────────

    // The orientation the marker returns to when NOT billboarding (its "rest" pose, in LOCAL space
    // so it keeps tracking the parent car). Snapshotted right before billboarding begins and
    // restored the moment faceCamera is switched off — otherwise the marker would stay stuck facing
    // the camera. Serialized + hidden so it survives domain reloads (script recompiles) that happen
    // while billboard is on.
    [SerializeField, HideInInspector] Quaternion _restLocalRotation = Quaternion.identity;
    [SerializeField, HideInInspector] bool _restValid;
    [SerializeField, HideInInspector] bool _wasFacingCamera;

    // ─────────────────────── Unity callbacks ───────────────────────

    // LateUpdate: run after the camera has moved this frame, so the marker never lags / jitters.
    void LateUpdate() => UpdatePlacement();

    /// <summary>
    /// Reposition (and optionally re-orient / re-scale) the marker for the current view. Runs every
    /// frame via <see cref="LateUpdate"/>; exposed as public so it can be driven manually — e.g. from
    /// an editor tool or a verification script — without waiting for the next frame.
    /// </summary>
    public void UpdatePlacement()
    {
        // Static-anchor mode (default): no camera, no follow, no billboard. The marker just sits at
        // a fixed local spot on its ArUco-posed parent, so it marks the baseplate / ArUco origin and
        // rides the board pose. Reset the billboard latch so re-enabling follow restores cleanly.
        if (!enableViewFollow)
        {
            transform.localPosition = staticLocalPosition;
            _wasFacingCamera = false;
            return;
        }

        var cam = GetViewCamera();
        if (cam == null || target == null) return;

        // 1. Target centre + a view-independent radius (bounding sphere of all child renderers).
        //    The marker's own renderers are excluded, so placing it as a child of the target can't
        //    feed back into the bounds.
        Bounds b      = GetWorldBounds(target);
        Vector3 center = b.center;
        float radius   = b.extents.magnitude;
        if (radius <= 0f) radius = 0.5f; // fallback for an empty / point target

        // 2. "Left" and "up" come from the CAMERA — this is what makes it track any view.
        Vector3 left = -cam.transform.right;
        Vector3 up   =  cam.transform.up;

        // 3. Pin to the top-left, just outside the car.
        transform.position = center
                           + left * (radius * leftFactor)
                           + up   * (radius * upFactor)
                           + extraWorldOffset;

        // 4. Optional: face the viewer (billboard). Turning this OFF restores the orientation the
        //    marker had before billboarding, so it never stays stuck facing the camera.
        if (faceCamera)
        {
            if (!_wasFacingCamera)
            {
                // Entering billboard mode: remember the current rest pose to restore later.
                _restLocalRotation = transform.localRotation;
                _restValid         = true;
                _wasFacingCamera   = true;
            }
            transform.rotation = cam.transform.rotation;
        }
        else if (_wasFacingCamera)
        {
            // Leaving billboard mode: snap back to the remembered rest pose.
            if (_restValid) transform.localRotation = _restLocalRotation;
            _wasFacingCamera = false;
        }

        // 5. Optional: hold a constant apparent size.
        if (constantScreenSize > 0f)
        {
            float dist = Vector3.Distance(cam.transform.position, transform.position);
            transform.localScale = Vector3.one * (dist * constantScreenSize);
        }
    }

    // ─────────────────────── Helpers ───────────────────────

    /// <summary>
    /// World-space bounds of the target, combining every child Renderer EXCEPT the marker's own
    /// (so a marker parented under the target can't inflate / chase its own bounds).
    /// </summary>
    Bounds GetWorldBounds(Transform root)
    {
        var renderers = root.GetComponentsInChildren<Renderer>();
        bool has = false;
        Bounds b = default;
        foreach (var r in renderers)
        {
            // Skip this marker and anything beneath it.
            if (r.transform == transform || r.transform.IsChildOf(transform)) continue;
            if (!has) { b = r.bounds; has = true; }
            else        b.Encapsulate(r.bounds);
        }
        if (!has) return new Bounds(root.position, Vector3.zero);
        return b;
    }

    /// <summary>
    /// Scene View camera in edit mode, Camera.main in play mode, or the explicit override.
    /// Mirrors <see cref="PieceIdVisualizer.GetViewCamera"/>.
    /// </summary>
    Camera GetViewCamera()
    {
        if (viewCamera != null) return viewCamera;
#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            var sv = SceneView.lastActiveSceneView;
            return sv != null ? sv.camera : null;
        }
#endif
        return Camera.main;
    }

#if UNITY_EDITOR
    /// <summary>Define the marker's CURRENT orientation as the rest pose to return to after billboarding.</summary>
    [ContextMenu("Capture Rest Rotation")]
    void CaptureRestRotation()
    {
        _restLocalRotation = transform.localRotation;
        _restValid = true;
    }
#endif
}
