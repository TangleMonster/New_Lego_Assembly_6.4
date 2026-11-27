// Copyright (c) Takashi Yoshinaga. All rights reserved.

using System;
using System.Collections;
using System.Collections.Generic;
using Lego.Study;           // StudyLog (user-study instrumentation)
using Meta.XR;
using Oculus.Interaction;   // PointableElement / PointerEvent / PointerEventType (grab hooks)
using UnityEngine;
using UnityEngine.Events;

namespace TryAR.MarkerTracking
{
    public class ArUcoTrackingAppCoordinator : MonoBehaviour
    {
        /// <summary>
        /// Serializable class for mapping marker IDs to GameObjects in the Inspector.
        /// </summary>
        [Serializable]
        public class MarkerGameObjectPair
        {
            /// <summary>
            /// The unique ID of the AR marker to track.
            /// </summary>
            public int markerId;

            /// <summary>
            /// The GameObject to associate with this marker.
            /// </summary>
            public GameObject gameObject;

            /// <summary>
            /// Position offset (meters) applied each frame in the marker's local frame
            /// (before the rotation offset). +X = marker right, +Y = marker up,
            /// +Z = out of the marker plane (away from camera).
            /// </summary>
            [Tooltip("Applied after the marker pose, in the marker's local frame (meters). " +
                     "+Z = out of the marker plane.")]
            public Vector3 positionOffset = Vector3.zero;

            /// <summary>
            /// Local scale applied to the GameObject each frame after the marker pose is set.
            /// (1,1,1) = the size implied by the physical marker; smaller/larger to shrink/enlarge.
            /// </summary>
            [Tooltip("Applied after the marker pose. (1,1,1) = native marker-implied size.")]
            public Vector3 scale = Vector3.one;

            /// <summary>
            /// Local rotation offset (Euler degrees) applied each frame after the marker pose
            /// is set. Use this to correct the model's orientation relative to the marker
            /// (e.g. model's forward axis doesn't match the marker's +Z).
            /// </summary>
            [Tooltip("Applied after the marker pose. Euler degrees in the marker's local frame.")]
            public Vector3 rotationOffsetEuler = Vector3.zero;
        }

        [Header("Passthrough Camera")]
        [SerializeField]
        private PassthroughCameraAccess m_passthroughCameraAccess;

        [Header("Marker Tracking")]
        [SerializeField] private ArUcoMarkerTracking m_arucoMarkerTracking;
        [SerializeField, Tooltip("ACTIVE-MODEL pair(s). DO NOT hand-edit for the LEGO models: " +
                                 "CompositionRoot.SetActiveModel CLEARS this and re-adds ONE pair for the " +
                                 "active model on startup and on every model switch, so anything you type " +
                                 "here is wiped at runtime. Also keyed by Marker Id in the per-marker " +
                                 "fallback, so two entries with the same id collapse. For board gizmos use " +
                                 "'Extra Board Objects' below instead.")]
        private List<MarkerGameObjectPair> m_markerGameObjectPairs = new List<MarkerGameObjectPair>();
        [SerializeField, Tooltip("PERSISTENT board-anchored objects posed on the shared baseplate ALONGSIDE " +
                                 "the active model — e.g. an origin/Axis gizmo. UNLIKE the list above these " +
                                 "are NEVER auto-cleared, so they survive model switches. Each rides the " +
                                 "SAME fused board pose with its own Position/Rotation/Scale offsets (Marker " +
                                 "Id is ignored on the board path). The object can live anywhere in the scene " +
                                 "(e.g. under 'Guide'); ArUco drives its world transform directly, so it must " +
                                 "NOT also be driven by something else (remove/disable CornerMarkerFollow on it).")]
        private List<MarkerGameObjectPair> m_extraBoardObjects = new List<MarkerGameObjectPair>();
        [SerializeField] MeshRenderer m_debugRenderer;

        [Header("Board Pose (4-corner ArUco)")]
        [SerializeField, Tooltip("Localize the model from ALL detected corner markers jointly " +
                                 "(stable + occlusion-robust) instead of a single marker. The fused " +
                                 "frame coincides with the origin marker's pose, so the per-marker " +
                                 "offsets above stay valid. The model's size/placement come only from " +
                                 "those offsets — never from the physical marker size.")]
        private bool m_useBoardPose = true;
        [SerializeField, Tooltip("Minimum corner markers visible to update the board pose. " +
                                 "1 = also track from a single marker (old behavior) as a fallback.")]
        private int m_minMarkersForBoardPose = 1;
        [SerializeField, Tooltip("Which corner-marker id defines the board-frame origin (its " +
                                 "centroid). Must exist in the board layout. 0 = top-left, matching " +
                                 "the existing tuned offsets.")]
        private int m_boardOriginMarkerId = 0;
        // Inverted polarity (new serialized bool → type-default false survives scene migration): the DESIRED
        // default (fuse ALL corner markers, now that k_boardLayoutUnits is EXACT) equals false.
        [SerializeField, Tooltip("OPT-IN fallback: tick to localize from the ORIGIN marker ALONE. Default " +
                                 "(unticked) = fuse ALL detected corner markers into ONE solvePnP board pose " +
                                 "(stable + occlusion-robust) — correct now that k_boardLayoutUnits matches the " +
                                 "physical print (ArUco_A4_4corners.pdf). Use origin-only ONLY if the layout is " +
                                 "stale/mismatched again (a wrong layout twists the fused orientation).")]
        private bool m_originMarkerOnly = false;

        // ─────────────────────── Recenter / Grab ───────────────────────

        /// <summary>
        /// How the model returns to the board after the user has grabbed/moved it.
        /// Runtime-switchable (button / gesture) via <see cref="ToggleResetMode"/>.
        /// </summary>
        public enum ResetMode
        {
            /// <summary>Grab to move/scale freely; on RELEASE the model animates back onto the
            /// board automatically. The user always ends up calibrated. (Default.)</summary>
            AutoResetOnRelease = 0,

            /// <summary>Grab to move/scale freely; on release the model STAYS where it was put
            /// (ArUco stays suspended). It only animates back when the user explicitly triggers
            /// <see cref="RecenterToBoard"/> (button / gesture).</summary>
            ManualReset = 1,
        }

        [Header("Recenter / Grab")]
        [SerializeField, Tooltip("The Grabbable (PointableElement) on the model. While it is grabbed " +
                                 "ArUco stops writing the transform so the grab can move/scale it. " +
                                 "Leave empty to drive grab state manually via NotifyGrabbed/NotifyReleased " +
                                 "(wire those to an InteractableUnityEventWrapper's Select/Unselect).")]
        private PointableElement m_grabbable;
        [SerializeField, Tooltip("AutoResetOnRelease: snap back to the board when released. " +
                                 "ManualReset: stay put after release until Recenter is triggered.")]
        private ResetMode m_resetMode = ResetMode.AutoResetOnRelease;
        [SerializeField, Tooltip("Seconds for the move+rotate+scale reset animation back onto the board. " +
                                 "Matches the fly-in timing (~0.5s).")]
        private float m_resetDuration = 0.5f;
        [SerializeField, Tooltip("Log recenter state transitions to the Console.")]
        private bool m_logRecenter = true;

        [Header("Recenter Events (optional UI / SFX hooks)")]
        [SerializeField, Tooltip("Raised when a grab starts and ArUco tracking is suspended.")]
        private UnityEvent onTrackingSuspended;
        [SerializeField, Tooltip("Raised when a grab ends in ManualReset mode (model left free).")]
        private UnityEvent onLeftFree;
        [SerializeField, Tooltip("Raised when a reset-to-board animation begins.")]
        private UnityEvent onResetStarted;
        [SerializeField, Tooltip("Raised when the model is back on the board and tracking resumes.")]
        private UnityEvent onResetComplete;
        [SerializeField, Tooltip("Raised whenever the reset mode is switched (e.g. to update a label).")]
        private UnityEvent onModeChanged;

        private Dictionary<int, MarkerGameObjectPair> m_markerGameObjectDictionary = new Dictionary<int, MarkerGameObjectPair>();

        /// <summary>
        /// All objects the FUSED BOARD path poses each frame = the active-model pair(s)
        /// (<see cref="m_markerGameObjectPairs"/>) PLUS the persistent <see cref="m_extraBoardObjects"/>.
        /// A flat list (not keyed by marker id) so several objects can share the board — the board pose
        /// is one fused solve applied to every entry. Rebuilt by <see cref="BuildMarkerDictionary"/>.
        /// </summary>
        private readonly List<MarkerGameObjectPair> _boardPairs = new List<MarkerGameObjectPair>();

        /// <summary>
        /// Measured 4-corner board layout — MUST stay in sync with server/cropper.py BOARD_LAYOUT.
        /// id -> 4 corners (ArUco detection order) in BOARD UNITS (1 unit = marker 0's side).
        /// Re-calibrated 2026-07-05 from the actual print `ArUco_A4_4corners.pdf` (rasterized at 300 DPI,
        /// DICT_4X4_50, exact axis-aligned grid). SCALE-INVARIANT: units are ratios, so the print DPI / paper
        /// scaling doesn't matter. If the physical markers are rebuilt or moved, re-run
        /// `python cropper.py aruco-calibrate ...` and paste the block both there and here.
        /// (The prior 2026-06-13 photo calibration was ~2× off in spacing + tilted → the 4-marker fused pose
        /// twisted the model's orientation; this exact layout fixes that.)
        /// </summary>
        private static readonly Dictionary<int, Vector2[]> k_boardLayoutUnits = new Dictionary<int, Vector2[]>
        {
            { 0, new[] { new Vector2(0.000f, 0.000f), new Vector2(1.000f, 0.000f), new Vector2(1.000f, 1.000f), new Vector2(0.000f, 1.000f) } },
            { 1, new[] { new Vector2(2.958f, 0.000f), new Vector2(3.959f, 0.000f), new Vector2(3.959f, 1.000f), new Vector2(2.958f, 1.000f) } },
            { 2, new[] { new Vector2(0.000f, 4.772f), new Vector2(1.000f, 4.772f), new Vector2(1.000f, 5.772f), new Vector2(0.000f, 5.772f) } },
            { 3, new[] { new Vector2(2.959f, 4.772f), new Vector2(3.959f, 4.772f), new Vector2(3.959f, 5.772f), new Vector2(2.959f, 5.772f) } },
        };

        private Texture2D m_resultTexture;

        [Header("Performance")]
        [SerializeField, Tooltip("DIAGNOSTIC: uncheck to DISABLE all per-frame OpenCV ArUco work " +
                                 "(camera GPU→CPU readback + marker detect). Use it to test whether " +
                                 "OpenCV is the framerate bottleneck. When off, the model simply holds " +
                                 "its current pose (no marker tracking). Re-tick to restore tracking.")]
        private bool m_runMarkerDetection = true;
        [SerializeField, Tooltip("Run the (expensive) ArUco camera detection once every N frames " +
                                 "instead of every frame. The GPU→CPU camera readback + OpenCV detect " +
                                 "is the dominant on-device cost; the cached pose is re-applied on the " +
                                 "in-between frames so tracking stays smooth. 1 = every frame (old behavior).")]
        [Min(1)] private int m_detectEveryNFrames = 3;
        // Counts ProcessMarkerTracking calls so detection runs only every m_detectEveryNFrames-th frame.
        private int m_detectFrameCounter = 0;
        // Rising-edge tracker for the detection gate: when detection (re)starts (a recenter / real-time toggle)
        // reset the frame counter so it detects promptly rather than waiting up to N frames.
        private bool _wasDetecting = false;

        [SerializeField, Tooltip("Stop the passthrough camera STREAM (PassthroughCameraAccess component) " +
                                 "whenever marker detection isn't needed — NORMAL mode at rest. The stream " +
                                 "acquires + uploads a camera image EVERY frame even when nobody reads it " +
                                 "(CPU + GPU upload + OS-side ISP power), so gating it off is pure savings. " +
                                 "It restarts automatically (~0.5s) for REAL-TIME mode, recenters and the " +
                                 "debug recognition overlay; recenter already waits for the first detection, " +
                                 "so the warm-up is absorbed.")]
        private bool m_gateCameraStream = true;
        [SerializeField, Tooltip("Hysteresis: seconds the camera keeps streaming after the last frame that " +
                                 "needed it, so quick state flips don't thrash the (slow) camera restart.")]
        private float m_cameraStreamOffDelay = 2f;
        private float _cameraStreamLastNeeded;

        private Transform m_cameraAnchor;


        private bool m_showRecogResult = false;

        // ─────────────────────── Recenter / Grab runtime state ───────────────────────

        /// <summary>What the per-frame loop does with the model's transform.</summary>
        private enum WriteState
        {
            /// <summary>Continuous tracking — ArUco writes the live board pose every frame (default).</summary>
            Locked,
            /// <summary>Grabbed (or held free in manual mode) — ArUco does NOT write; the grab owns it.</summary>
            Free,
            /// <summary>Animating the model from where it was released back onto the live board pose.</summary>
            Resetting,
        }

        // DEFAULT = Free: ArUco writes NOTHING until the user positions (auto-positioning is OFF by default —
        // a one-shot settle is queued at startup / model switch; continuous tracking only in real-time mode).
        private WriteState _writeState = WriteState.Free;
        private bool       _grabbed    = false;   // ≥1 selecting pointer on m_grabbable

        /// <summary>The user grabbed (true) / released (false) the model. Fires on EVERY _grabbed transition —
        /// pointer-driven, manual Notify hooks, and the model-switch drop alike — so a subscriber's cached state
        /// never goes stale. Bridged onto the message bus (<c>ModelGrabChanged</c>) by the composition root.</summary>
        public event Action<bool> GrabbedChanged;

        /// <summary>Live grab state (see <see cref="GrabbedChanged"/>).</summary>
        public bool IsGrabbed => _grabbed;
        private float      _resetElapsed = 0f;
        // Study snapshot taken at grab start; the grab-end diff against it is the ONLY way to count
        // and classify model moves/rotates/scales — the ISDK grab transformer writes transforms
        // silently (no events).
        private Vector3    _grabStartPos;
        private Quaternion _grabStartRot   = Quaternion.identity;
        private Vector3    _grabStartScale = Vector3.one;
        private double     _grabStartTime;
        private bool       _grabSnapshotValid = false;
        // External pose hold (EXPLODED-VIEW mode): an outside component owns the model's position/scale,
        // so the coordinator must write NOTHING — the gate is parked in Free and RecenterToBoard is refused
        // until the hold is released.
        private bool       _externalPoseHold = false;

        // ─────────────────────── Positioning mode (NORMAL one-shot vs REAL-TIME) ───────────────────────
        // false (DEFAULT) = NORMAL: no continuous tracking; Recenter does a one-shot settle onto the board then
        // releases the model for free interaction (ManualReset); the three-quarter auto-rotate reveal is allowed.
        // true = REAL-TIME: continuous live board tracking every frame; grab-release flies the model back onto the
        // board (AutoResetOnRelease); the auto-rotate reveal is suppressed (positioning wins). Toggled ONLY by a
        // LONG-PRESS on the Recenter button (never a gesture).
        private bool _realtime = false;
        // A one-shot auto-position is queued (startup / model switch while in NORMAL mode): the first Update with a
        // ready board layout kicks a settle-onto-board reset, then the model is released for free interaction.
        private bool _pendingAutoPosition = false;

        /// <summary>Where a finished reset lands the write gate: Free (NORMAL one-shot — release for interaction)
        /// or Locked (REAL-TIME — resume continuous tracking).</summary>
        private WriteState PositioningEndState => _realtime ? WriteState.Locked : WriteState.Free;

        /// <summary>One per pair being animated home: its start pose and the latest live target.</summary>
        private class ResetEntry
        {
            public MarkerGameObjectPair pair;
            public Vector3    startPos,   targetPos;
            public Quaternion startRot,   targetRot;
            public Vector3    startScale, targetScale;
            public bool       hasTarget;   // a live board target has been observed at least once
        }
        private readonly List<ResetEntry> _resetEntries = new List<ResetEntry>();

        // Where FinishReset lands the write gate (Free / Locked), decided by whoever calls BeginReset.
        private WriteState _resetEndState = WriteState.Free;
        // Hold the reset's animation clock until the board is FIRST seen, so a recenter fired before the markers
        // are visible waits for them (then animates) instead of finishing onto nothing. Bounded by k_resetMaxWait.
        private bool  _resetWaitFirstTarget = false;
        private float _resetWaitElapsed = 0f;
        private const float k_resetMaxWait = 8f;

        /// <summary>
        /// Initializes the camera anchor, camera, and marker tracking system.
        /// </summary>
        private IEnumerator Start()
        {
        
            if(m_passthroughCameraAccess==null)
            {
                Debug.LogError("PassthroughCameraAccess reference is missing.");
                yield break;
            }

            // Create camera anchor dynamically
            CreateCameraAnchor();

            // Initialize camera
            yield return InitializeCamera();

             
            //======================================================================================
            // CORE SETUP: Initialize the marker tracking system with camera parameters
            // This configures the ArUco detection with proper camera calibration values
            // and prepares the marker-to-GameObject mapping dictionary
            //======================================================================================
            InitializeMarkerTracking();
            
            // Set initial visibility states
            if(m_debugRenderer!=null){
                m_debugRenderer.gameObject.SetActive(m_showRecogResult);
            }
            SetMarkerObjectsVisibility(!m_showRecogResult);
        }



        /// <summary>
        /// Creates a camera anchor GameObject dynamically at runtime.
        /// </summary>
        private void CreateCameraAnchor()
        {
            GameObject anchorObject = new GameObject("CameraAnchor");
            m_cameraAnchor = anchorObject.transform;
        }

        /// <summary>
        /// Initializes the camera with appropriate resolution and waits until ready.
        /// </summary>
        private IEnumerator InitializeCamera()
        {
            while (!m_passthroughCameraAccess.IsPlaying)
            {
                yield return null;
            }
            yield return null; // Wait one frame to ensure camera is fully initialized
        }

        /// <summary>
        /// Updates camera poses, processes marker tracking, and handles input for toggling visualization mode.
        /// </summary>
        private void Update()
        {
            // Camera-stream gate runs BEFORE the readiness early-return: once the gate has stopped the
            // camera, IsPlaying is false and this call is the only thing that can start it again.
            UpdateCameraStreamGate();

            // Skip if camera or tracking system isn't ready
            if(m_passthroughCameraAccess==null || !m_passthroughCameraAccess.IsPlaying || !m_arucoMarkerTracking.IsReady)
                return;

            // Toggle between camera view and AR visualization on button press
            HandleVisualizationToggle();
            
            // Update tracking and visualization
            UpdateCameraPoses();

            // Queued one-shot auto-position (startup / model switch in NORMAL mode): once the board layout is
            // ready, settle the model onto the board a SINGLE time, then release it for free interaction. Kicked
            // here (not in SetActiveModel) so it waits for the camera + board layout to come up first.
            if (_pendingAutoPosition && !_realtime && !_grabbed && !_externalPoseHold
                && _writeState == WriteState.Free
                && m_useBoardPose && m_arucoMarkerTracking.HasBoardLayout)
            {
                _pendingAutoPosition = false;
                BeginReset(WriteState.Free, waitFirstTarget: true);
            }

            //======================================================================================
            // CORE FUNCTIONALITY: Process marker detection and positioning of 3D objects
            // This is where ArUco markers are detected in the camera frame and 3D objects
            // are positioned in the scene according to marker positions
            //======================================================================================
            ProcessMarkerTracking();

            // Lowest-plane pinning ABOLISHED (user request): the model's bottom face is no longer floored onto the
            // marker plane every frame. Height comes purely from the ArUco board pose + the per-pair positionOffset.
        }

        // ─────────────────────── Grab subscription ───────────────────────

        // True once OnEnable has run (so SetActiveModel, which may be called from CompositionRoot.Awake
        // BEFORE this component's OnEnable, knows whether to wire the grab now or let OnEnable do it).
        private bool _enableRan = false;
        // Dedup guard so the grab event is never subscribed twice (Awake-time re-point + OnEnable).
        private bool _grabSubscribed = false;

        /// <summary>Subscribe to the model's Grabbable so grab/release flips the write gate.</summary>
        private void OnEnable()
        {
            _enableRan = true;
            SubscribeGrab();
        }

        private void OnDisable()
        {
            _enableRan = false;
            UnsubscribeGrab();
        }

        private void SubscribeGrab()
        {
            if (_grabSubscribed || m_grabbable == null) return;
            m_grabbable.WhenPointerEventRaised += OnPointerEvent;
            _grabSubscribed = true;
        }

        private void UnsubscribeGrab()
        {
            if (!_grabSubscribed || m_grabbable == null) return;
            m_grabbable.WhenPointerEventRaised -= OnPointerEvent;
            _grabSubscribed = false;
        }

        /// <summary>
        /// Re-point board tracking at a different LEGO model on a model switch: the single marker pair now
        /// poses <paramref name="modelRoot"/> with the supplied per-model offsets/scale/rotation, and the
        /// grab gate follows the new model's Grabbable (if it has one). The fused 4-corner board layout
        /// (<see cref="k_boardLayoutUnits"/>) is the physical baseplate and is shared across models, so it
        /// is left untouched. Re-establishes the write gate per the current positioning mode (drops any
        /// in-progress grab/reset).
        /// </summary>
        public void SetActiveModel(GameObject modelRoot, int markerId, Vector3 positionOffset,
                                   Vector3 scale, Vector3 rotationOffsetEuler)
        {
            if (modelRoot == null) { Debug.LogWarning("[ArUco] SetActiveModel called with null root."); return; }

            UnsubscribeGrab();   // detach from the previous model's grabbable

            m_markerGameObjectPairs.Clear();
            m_markerGameObjectPairs.Add(new MarkerGameObjectPair
            {
                markerId            = markerId,
                gameObject          = modelRoot,
                positionOffset      = positionOffset,
                scale               = scale,
                rotationOffsetEuler = rotationOffsetEuler,
            });
            BuildMarkerDictionary();

            // One-time startup/switch confirmation — read it in logcat to verify the NEW code is on the device.
            // If this line is absent, the device is running a STALE build.
            Debug.Log($"[ArUco] SetActiveModel '{modelRoot.name}': posOffset={positionOffset} " +
                      $"rotOffset={rotationOffsetEuler} scale={scale}");

            // Follow the new model's grab interaction (null = this model isn't grabbable, e.g. car_hard).
            m_grabbable = modelRoot.GetComponentInChildren<PointableElement>(true);

            // Dropping an in-progress grab on a switch is a real release for subscribers too.
            if (_grabbed) { _grabbed = false; GrabbedChanged?.Invoke(false); }
            _resetEntries.Clear();
            _externalPoseHold = false;   // a model switch drops exploded-view mode (its lock Released first)

            // Keep the current positioning mode across a switch. REAL-TIME resumes continuous tracking on the
            // switched-in model immediately; NORMAL (the default) writes nothing but QUEUES a one-shot settle onto
            // the board so the model auto-positions ONCE, then releases for free interaction (grab stays put).
            m_resetMode = _realtime ? ResetMode.AutoResetOnRelease : ResetMode.ManualReset;
            if (_realtime)
            {
                _writeState = WriteState.Locked;
                _pendingAutoPosition = false;
            }
            else
            {
                _writeState = WriteState.Free;
                _pendingAutoPosition = true;   // fired by Update once the board layout is ready
            }

            if (_enableRan) SubscribeGrab();   // else OnEnable will subscribe the new grabbable
        }

        /// <summary>
        /// The Grabbable re-emits every pointer event. We only care about select/unselect
        /// transitions and read <see cref="PointableElement.SelectingPointsCount"/> directly, so a
        /// two-hand grab only counts as "released" once BOTH hands let go.
        /// </summary>
        private void OnPointerEvent(PointerEvent evt)
        {
            if (m_grabbable == null) return;
            if (evt.Type != PointerEventType.Select &&
                evt.Type != PointerEventType.Unselect &&
                evt.Type != PointerEventType.Cancel)
                return;

            bool grabbedNow = m_grabbable.SelectingPointsCount > 0;
            if (grabbedNow == _grabbed) return;
            _grabbed = grabbedNow;
            if (_grabbed) OnGrabStart(); else OnGrabEnd();
        }

        /// <summary>Manual grab hook for when <see cref="m_grabbable"/> is left empty — wire to an
        /// InteractableUnityEventWrapper's WhenSelect.</summary>
        public void NotifyGrabbed()
        {
            if (m_grabbable != null || _grabbed) return;   // automatic path owns it when assigned
            _grabbed = true;
            OnGrabStart();
        }

        /// <summary>Manual release hook — wire to WhenUnselect. See <see cref="NotifyGrabbed"/>.</summary>
        public void NotifyReleased()
        {
            if (m_grabbable != null || !_grabbed) return;
            _grabbed = false;
            OnGrabEnd();
        }

        /// <summary>
        /// Handles button input to toggle between recognition result display and AR marker objects.
        /// </summary>
        private void HandleVisualizationToggle()
        {
            if(m_debugRenderer==null)
                return;

            if (OVRInput.GetDown(OVRInput.Button.One))
            {
                m_showRecogResult = !m_showRecogResult;
                m_debugRenderer.gameObject.SetActive(m_showRecogResult);
                SetMarkerObjectsVisibility(m_showRecogResult);
            }
        }

        /// <summary>
        /// True whenever the ArUco pipeline actually consumes camera frames. Mirrors the needDetection
        /// gate in <see cref="ProcessMarkerTracking"/> plus the queued one-shot auto-position (which is
        /// about to enter Resetting and needs the stream up to find the board).
        /// </summary>
        private bool CameraStreamNeeded =>
               _writeState == WriteState.Locked
            || _writeState == WriteState.Resetting
            || _pendingAutoPosition
            || m_showRecogResult;

        /// <summary>
        /// Starts/stops the passthrough camera STREAM to match <see cref="CameraStreamNeeded"/> (with
        /// hysteresis). PassthroughCameraAccess acquires + GPU-uploads an image EVERY frame while enabled,
        /// even if nothing reads it — in NORMAL mode at rest that is pure waste. Disabling the component
        /// stops the camera cleanly (its OnDisable), re-enabling restarts it asynchronously (~0.5s);
        /// callers that need frames (recenter, real-time mode) already wait for the first detection.
        /// </summary>
        private void UpdateCameraStreamGate()
        {
            if (!m_gateCameraStream || m_passthroughCameraAccess == null) return;
            // Never gate before initialization finished: Start() blocks on IsPlaying and then reads the
            // camera intrinsics — cutting the stream during that window would deadlock init. (In the
            // Editor the camera never plays, so the gate correctly never engages there either.)
            if (m_arucoMarkerTracking == null || !m_arucoMarkerTracking.IsReady) return;

            if (CameraStreamNeeded)
            {
                _cameraStreamLastNeeded = Time.unscaledTime;
                if (!m_passthroughCameraAccess.enabled)
                    m_passthroughCameraAccess.enabled = true;
            }
            else if (m_passthroughCameraAccess.enabled
                     && Time.unscaledTime - _cameraStreamLastNeeded > Mathf.Max(0f, m_cameraStreamOffDelay))
            {
                m_passthroughCameraAccess.enabled = false;
            }
        }

        /// <summary>
        /// Performs marker detection and pose estimation.
        /// This is the core functionality that processes camera frames to detect markers
        /// and position virtual objects in 3D space.
        /// </summary>
        private void ProcessMarkerTracking()
        {
            // Step 1: Detect ArUco markers in the current camera frame — THROTTLED. The GPU→CPU camera
            // readback + OpenCV detect is the dominant per-frame cost on-device, so run it only once
            // every N frames; the cached detection is re-applied below on every frame (Step 2), so the
            // pose stays smooth. Also skip the result-texture writeback unless the recognition overlay
            // is actually being shown.
            //
            // IMPORTANT: a [SerializeField] ADDED after a scene was saved deserializes to the type
            // default (int 0), NOT the C# initializer (3) — same gotcha CornerMarkerFollow documents.
            // So treat any value < 1 as the intended default; otherwise the throttle silently
            // degrades to "detect every frame" (Mathf.Max(1,0)==1) and does nothing. (1 = every frame.)
            // DIAGNOSTIC kill-switch: skip ALL per-frame OpenCV work (camera readback + detect) so we
            // can see whether OpenCV is what's stalling the frame. The model just holds its pose.
            // Gate the expensive OpenCV detection (camera GPU→CPU readback + detectMarkers — the dominant
            // on-device frame cost, spiking the MAIN THREAD 86–600ms) to ONLY when the detected pose is
            // actually consumed:
            //   • Locked    — REAL-TIME continuous tracking (ApplyLivePose writes the live pose every frame),
            //   • Resetting — an in-progress recenter / one-shot settle animation (TickReset targets the live pose),
            //   • overlay   — the debug recognition view (m_showRecogResult) needs fresh detections to draw.
            // In NORMAL mode at rest (Free, not resetting) the model simply HOLDS its settled pose, so running
            // detection there is pure waste — it doesn't write anything, yet it was the frame-drop root cause.
            // m_runMarkerDetection stays as a hard master kill-switch on top of this gate.
            bool needDetection = m_runMarkerDetection
                              && (_writeState == WriteState.Locked
                                  || _writeState == WriteState.Resetting
                                  || m_showRecogResult);
            if (needDetection && !_wasDetecting) m_detectFrameCounter = 0;   // detect promptly when it (re)starts
            _wasDetecting = needDetection;

            if (needDetection)
            {
                int detectEvery = m_detectEveryNFrames >= 1 ? m_detectEveryNFrames : 3;
                if (m_detectFrameCounter % detectEvery == 0)
                {
                    m_arucoMarkerTracking.DetectMarker(
                        m_passthroughCameraAccess.GetTexture(),
                        m_showRecogResult ? m_resultTexture : null);
                }
                m_detectFrameCounter++;
            }

            // Step 2: What we do with the detected pose depends on the write gate.
            switch (_writeState)
            {
                case WriteState.Locked:
                    ApplyLivePose();   // continuous tracking — the original behavior
                    break;
                case WriteState.Free:
                    // Grabbed (or held free in manual mode): the grab transformer owns the
                    // transform. Writing the marker pose here would fight it, so we do nothing.
                    break;
                case WriteState.Resetting:
                    TickReset();       // animate from the released pose back onto the live board
                    break;
            }
        }

        /// <summary>
        /// Writes the live marker/board pose straight onto the model(s) — the continuous-tracking behavior used in
        /// REAL-TIME positioning mode (the only mode that enters WriteState.Locked). Prefers the fused multi-marker
        /// board pose (one solvePnP over every visible corner marker → stable); falls back to independent per-marker
        /// poses if board mode is off or no layout was supplied. Re-solves EVERY frame so the model follows the
        /// physical board live (the user chose live tracking over an acquire-once/occlusion-freeze).
        /// </summary>
        private void ApplyLivePose()
        {
            // Per-marker fallback (no fused board) — continuous per-marker tracking.
            if (!(m_useBoardPose && m_arucoMarkerTracking.HasBoardLayout))
            {
                m_arucoMarkerTracking.EstimatePoseCanonicalMarker(m_markerGameObjectDictionary, m_cameraAnchor);
                return;
            }

            // Board pose (fused 4-corner by default, or origin-marker-only if m_originMarkerOnly), re-solved and
            // applied every frame. minMarkers=1 → a single visible marker is enough (recenter / tracking work even
            // when only one corner is detected).
            m_arucoMarkerTracking.EstimateBoardPose(
                _boardPairs, m_cameraAnchor, m_minMarkersForBoardPose, out _, out _);
        }

        /// <summary>
        /// EXPLODED-VIEW (or any external pose lock): while held, the coordinator writes NOTHING to the
        /// model — an in-flight reset is completed instantly (never leaving a mid-air pose for the caller
        /// to capture), the write gate parks in Free, and <see cref="RecenterToBoard"/> is refused.
        /// Releasing the hold does NOT move anything by itself:
        /// the gate stays Free until a grab/recenter/reset-mode change takes over (the exploded-view lock
        /// restores AutoReset on exit, which auto-recenters from Free).
        /// </summary>
        public void SetExternalPoseHold(bool hold)
        {
            if (_externalPoseHold == hold) return;
            _externalPoseHold = hold;
            if (hold)
            {
                if (_writeState == WriteState.Resetting) FinishReset();   // land cleanly, don't freeze mid-flight
                _writeState = WriteState.Free;
                if (m_logRecenter) Debug.Log("[Recenter] external pose hold ON → Free (ArUco writes suspended)");
            }
            else if (m_logRecenter)
            {
                Debug.Log("[Recenter] external pose hold OFF (gate stays Free until grab / recenter / mode change)");
            }
        }

        // ─────────────────────── Recenter state machine ───────────────────────

        private void OnGrabStart()
        {
            // Suspend ArUco writes so the grab transformer can translate/rotate/scale the model
            // freely. Abort any in-flight reset — the user is taking over again.
            _resetEntries.Clear();
            _writeState = WriteState.Free;

            Transform model = ActiveModelTransform();
            _grabSnapshotValid = model != null;
            if (_grabSnapshotValid)
            {
                _grabStartPos   = model.position;
                _grabStartRot   = model.rotation;
                _grabStartScale = model.localScale;
            }
            _grabStartTime = Time.realtimeSinceStartupAsDouble;
            StudyLog.Event("model/grab", data: StudyLog.Kv("phase", "start"));

            if (m_logRecenter) Debug.Log("[Recenter] grab start → Free (tracking suspended)");
            onTrackingSuspended?.Invoke();
            GrabbedChanged?.Invoke(true);
        }

        private void OnGrabEnd()
        {
            LogGrabEnd();
            // Grab-release behavior derives from the SINGLE source of truth (_realtime), NOT m_resetMode — the
            // latter can be transiently desynced by ExplodedRotationLock / ToggleResetMode, and branching on it
            // would break req6 (real-time must fly back) / req7 (normal must stay put).
            if (_realtime)
            {
                BeginReset(PositioningEndState, waitFirstTarget: true);   // real-time: fly back onto the board
            }
            else
            {
                _writeState = WriteState.Free;   // normal: stay where released for free interaction (one-shot only)
                if (m_logRecenter) Debug.Log("[Recenter] grab end → Free (normal mode; stays put, no auto fly-back)");
                onLeftFree?.Invoke();
            }
            GrabbedChanged?.Invoke(false);
        }

        /// <summary>The grabbed model root — the single active-model pair's object (null if none).</summary>
        private Transform ActiveModelTransform()
        {
            foreach (var pair in m_markerGameObjectPairs)
                if (pair != null && pair.gameObject != null) return pair.gameObject.transform;
            return null;
        }

        /// <summary>Diff the release pose against the grab-start snapshot and log the classified
        /// grab ("model/grab" phase=end). Kind = the change most dominant relative to its own
        /// threshold (move >0.02 m, rotate >5°, scale |ratio-1|>0.05); "touch" if none exceeded.</summary>
        private void LogGrabEnd()
        {
            double durationMs = (Time.realtimeSinceStartupAsDouble - _grabStartTime) * 1000.0;
            Transform model = ActiveModelTransform();
            if (!_grabSnapshotValid || model == null)
            {
                StudyLog.Event("model/grab", data: StudyLog.Kv(
                    "phase", "end", "duration_ms", Math.Round(durationMs)));
                return;
            }
            _grabSnapshotValid = false;

            float dpos = Vector3.Distance(model.position, _grabStartPos);
            float drot = Quaternion.Angle(model.rotation, _grabStartRot);
            float startMag = _grabStartScale.magnitude;
            float dscale = startMag > 1e-6f ? model.localScale.magnitude / startMag : 1f;

            const float posThreshold = 0.02f, rotThreshold = 5f, scaleThreshold = 0.05f;
            float posScore   = dpos / posThreshold;
            float rotScore   = drot / rotThreshold;
            float scaleScore = Mathf.Abs(dscale - 1f) / scaleThreshold;
            string kind = "touch";
            if (posScore > 1f || rotScore > 1f || scaleScore > 1f)
                kind = posScore >= rotScore && posScore >= scaleScore ? "move"
                     : rotScore >= scaleScore ? "rotate" : "scale";

            StudyLog.Event("model/grab", data: StudyLog.Kv(
                "phase", "end", "duration_ms", Math.Round(durationMs),
                "dpos_m", Math.Round((double)dpos, 3), "drot_deg", Math.Round((double)drot, 1),
                "dscale_ratio", Math.Round((double)dscale, 3), "kind", kind));
        }

        /// <summary>
        /// Animate the model back onto the board. Public — wire to a control-panel button or a
        /// gesture. No-op while the model is physically grabbed (can't fight the transformer);
        /// works from either Free or Locked otherwise.
        /// </summary>
        public void RecenterToBoard()
        {
            // Logged here (not in a command handler) so BOTH trigger paths are counted — the bus
            // RecenterCommand and the direct GestureControlButtons call that bypasses the bus.
            StudyLog.Event("model/recenter");
            if (_grabbed)
            {
                if (m_logRecenter) Debug.Log("[Recenter] ignored — model is currently grabbed");
                return;
            }
            if (_externalPoseHold)
            {
                if (m_logRecenter) Debug.Log("[Recenter] ignored — external pose hold (exploded-view mode) owns the pose");
                return;
            }
            // One-shot: settle onto the board, then NORMAL releases the model for free interaction (Free) while
            // REAL-TIME resumes continuous tracking (Locked). Waits for the board if it isn't visible yet.
            BeginReset(PositioningEndState, waitFirstTarget: true);
        }

        private void BeginReset(WriteState endState, bool waitFirstTarget)
        {
            _resetEndState        = endState;
            _resetWaitFirstTarget = waitFirstTarget;
            _resetWaitElapsed     = 0f;
            _resetEntries.Clear();
            foreach (var pair in _boardPairs)
            {
                if (pair == null || pair.gameObject == null) continue;
                Transform t = pair.gameObject.transform;
                _resetEntries.Add(new ResetEntry
                {
                    pair       = pair,
                    startPos   = t.localPosition,
                    startRot   = t.localRotation,
                    startScale = t.localScale,
                    hasTarget  = false,
                });
            }

            if (_resetEntries.Count == 0)
            {
                _writeState = _resetEndState;   // nothing to animate — land in the target gate directly
                return;
            }

            _resetElapsed = 0f;
            _writeState   = WriteState.Resetting;
            StudyLog.Event("model/reset", data: StudyLog.Kv("phase", "begin"));
            if (m_logRecenter) Debug.Log($"[Recenter] reset started ({_resetEntries.Count} object(s), {m_resetDuration:F2}s)");
            onResetStarted?.Invoke();
        }

        /// <summary>
        /// One frame of the reset animation: write the LIVE board pose into every pair, read it
        /// back as this frame's target, then ease the transform from its captured start pose toward
        /// that target. Position, rotation AND scale move together. Retargeting the live pose every
        /// frame keeps the animation correct while the head (and thus the camera-relative board
        /// pose) moves; as the eased fraction → 1 the model lands exactly on the current board pose.
        /// </summary>
        private void TickReset()
        {
            // The read-back-target trick needs the fused board write. Without it (per-marker
            // fallback) there's no cheap live target, so relock immediately and let Locked snap.
            if (!(m_useBoardPose && m_arucoMarkerTracking.HasBoardLayout))
            {
                FinishReset();
                return;
            }

            // Write the live board target into every pair's transform; used == 0 means no markers
            // were visible this frame, so we keep animating toward the last observed target.
            int used = m_arucoMarkerTracking.EstimateBoardPose(
                _boardPairs, m_cameraAnchor, m_minMarkersForBoardPose,
                out _, out _);

            // Capture this frame's live target into every entry whenever the board is visible.
            bool anyTarget = false;
            foreach (var e in _resetEntries)
            {
                if (e.pair == null || e.pair.gameObject == null) continue;
                if (used > 0)   // t now holds the fresh live target (pose + per-pair offsets + scale)
                {
                    Transform t = e.pair.gameObject.transform;
                    e.targetPos   = t.localPosition;
                    e.targetRot   = t.localRotation;
                    e.targetScale = t.localScale;
                    e.hasTarget   = true;
                }
                if (e.hasTarget) anyTarget = true;
            }

            // Recenter fired before the board is visible: HOLD the model at its start pose and don't advance the
            // animation clock until the board is first seen (bounded by k_resetMaxWait so it can't wait forever).
            if (_resetWaitFirstTarget && !anyTarget)
            {
                _resetWaitElapsed += Time.deltaTime;
                if (_resetWaitElapsed >= k_resetMaxWait) FinishReset();   // gave up — the model stays where it is
                return;
            }
            _resetWaitFirstTarget = false;   // board seen — from here the normal timed ease runs

            _resetElapsed += Time.deltaTime;
            float dur = Mathf.Max(0.0001f, m_resetDuration);
            float p   = Mathf.Clamp01(_resetElapsed / dur);
            p = 1f - (1f - p) * (1f - p);   // ease-out quad (matches the fly-in / reproduce easing)

            foreach (var e in _resetEntries)
            {
                if (e.pair == null || e.pair.gameObject == null || !e.hasTarget) continue;
                Transform t = e.pair.gameObject.transform;
                t.localPosition = Vector3.LerpUnclamped(e.startPos,   e.targetPos,   p);
                t.localRotation = Quaternion.SlerpUnclamped(e.startRot, e.targetRot, p);
                t.localScale    = Vector3.LerpUnclamped(e.startScale, e.targetScale, p);
            }

            if (_resetElapsed >= dur)
                FinishReset();
        }

        private void FinishReset()
        {
            // Snap every entry that ever saw a target exactly onto it, then resume tracking.
            foreach (var e in _resetEntries)
            {
                if (!e.hasTarget || e.pair == null || e.pair.gameObject == null) continue;
                Transform t = e.pair.gameObject.transform;
                t.localPosition = e.targetPos;
                t.localRotation = e.targetRot;
                t.localScale    = e.targetScale;
            }
            _resetEntries.Clear();
            _resetWaitFirstTarget = false;
            _writeState = _resetEndState;   // Free (NORMAL one-shot) or Locked (REAL-TIME continuous)
            StudyLog.Event("model/reset", data: StudyLog.Kv("phase", "finish", "gate", _resetEndState.ToString()));
            if (m_logRecenter) Debug.Log($"[Recenter] reset complete → {_resetEndState} " +
                                         $"({(_resetEndState == WriteState.Locked ? "continuous tracking" : "released for free interaction")})");
            onResetComplete?.Invoke();
        }

        // ─────────────────────── Mode control (button / gesture) ───────────────────────

        /// <summary>Current reset mode.</summary>
        public ResetMode Mode => m_resetMode;
        /// <summary>True in ManualReset mode (released grabs stay put until Recenter is triggered).</summary>
        public bool IsManualMode => m_resetMode == ResetMode.ManualReset;

        /// <summary>Switch reset mode. If switching to AutoReset while the model is sitting free
        /// (released, not currently grabbed), it snaps back so the user isn't left detached.</summary>
        public void SetResetMode(ResetMode mode)
        {
            if (m_resetMode == mode) return;
            m_resetMode = mode;
            // on = manual-reset mode engaged (AutoResetOnRelease is the default-off state).
            StudyLog.Event("model/reset_mode", data: StudyLog.Kv(
                "on", mode == ResetMode.ManualReset, "mode", mode));
            if (m_logRecenter) Debug.Log($"[Recenter] mode → {mode}");
            onModeChanged?.Invoke();

            if (mode == ResetMode.AutoResetOnRelease && _writeState == WriteState.Free && !_grabbed)
                BeginReset(PositioningEndState, waitFirstTarget: true);
        }

        /// <summary>Toggle between the two reset modes. Public — wire to a button / gesture.</summary>
        public void ToggleResetMode()
            => SetResetMode(m_resetMode == ResetMode.AutoResetOnRelease
                            ? ResetMode.ManualReset
                            : ResetMode.AutoResetOnRelease);

        // ─────────────────────── Real-time positioning mode (LONG-PRESS Recenter only) ───────────────────────

        /// <summary>True while REAL-TIME positioning is on (continuous board tracking + grab-release fly-back +
        /// suppressed auto-rotate reveal). False = NORMAL one-shot positioning (the default).</summary>
        public bool IsRealtimePositioning => _realtime;

        /// <summary>Flip real-time positioning on/off. LONG-PRESS the Recenter button ONLY — never a gesture
        /// (per spec). The composition root re-broadcasts the new state so the views can suppress / restore the
        /// three-quarter auto-rotate reveal.</summary>
        public void ToggleRealtimePositioning() => SetRealtimePositioning(!_realtime);

        /// <summary>
        /// Set real-time positioning explicitly. ON: continuous live board tracking (AutoResetOnRelease so a
        /// grab flies back onto the board). OFF: stop writing and release the model where it is for free
        /// interaction (ManualReset). Either way the model first SETTLES onto the current board pose (animated,
        /// waiting for the board if it isn't visible yet), so the transition is never a hard jump.
        /// </summary>
        public void SetRealtimePositioning(bool on)
        {
            if (_realtime == on) return;
            _realtime = on;
            _pendingAutoPosition = false;   // an explicit mode change supersedes any queued startup one-shot
            m_resetMode = on ? ResetMode.AutoResetOnRelease : ResetMode.ManualReset;
            StudyLog.Event("aruco/realtime", data: StudyLog.Kv("on", on));
            if (m_logRecenter) Debug.Log($"[Recenter] real-time positioning → {(on ? "ON (continuous)" : "OFF (one-shot / free)")}");

            // Settle onto the board, then land in the mode's gate (Locked = keep tracking, Free = released). A grab
            // or an external hold owns the transform — don't fight it; the mode still flips for the next release.
            if (!_grabbed && !_externalPoseHold)
                BeginReset(PositioningEndState, waitFirstTarget: true);
        }

        /// <summary>
        /// Toggles the visibility of all marker-associated GameObjects in the dictionary.
        /// </summary>
        /// <param name="isVisible">Whether the marker objects should be visible or not.</param>
        private void SetMarkerObjectsVisibility(bool isVisible)
        {
            // Toggle visibility for all GameObjects in the marker dictionary
            foreach (var pair in _boardPairs)
            {
                if (pair != null && pair.gameObject != null)
                {
                    var rendererList = pair.gameObject.GetComponentsInChildren<Renderer>(true);
                    foreach (var meshRenderer in rendererList)
                    {
                        meshRenderer.enabled = isVisible;
                    }
                }
            }
        }
    
        /// <summary>
        /// Initializes the marker tracking system with camera parameters and builds the marker dictionary.
        /// This method configures the ArUco marker detection system with the correct camera parameters
        /// for accurate pose estimation.
        /// </summary>
        private void InitializeMarkerTracking()
        {
            // Step 1: Get camera intrinsic parameters
            // These intrinsic parameters are essential for accurate marker pose estimation
            var intrinsics = m_passthroughCameraAccess.Intrinsics;
            var cx = intrinsics.PrincipalPoint.x;  // Principal point X (optical center)
            var cy = intrinsics.PrincipalPoint.y;  // Principal point Y (optical center)
            var fx = intrinsics.FocalLength.x;     // Focal length X
            var fy = intrinsics.FocalLength.y;     // Focal length Y
            var width = intrinsics.SensorResolution.x;   // Image width
            var height = intrinsics.SensorResolution.y;  // Image height
            
            // Step 2: Scale parameters to match current camera resolution.
            // The SDK may crop the sensor when the requested aspect ratio differs from the sensor.
            // We must use a uniform scale factor (same for x and y) and account for the crop offset,
            // matching the logic in PassthroughCameraAccess.CalcSensorCropRegion().
            var currentResolution = m_passthroughCameraAccess.CurrentResolution;
            Debug.Log($"Camera Intrinsics - fx: {fx}, fy: {fy}, cx: {cx}, cy: {cy}, width: {width}, height: {height}");
            Debug.Log($"Current Camera Resolution - width: {currentResolution.x}, height: {currentResolution.y}");

            if (currentResolution.x != width || currentResolution.y != height)
            {
                // Raw scale per axis (may differ if aspect ratios don't match)
                float rawScaleX = (float)currentResolution.x / width;
                float rawScaleY = (float)currentResolution.y / height;
                // The SDK scales uniformly by the larger axis and crops the smaller axis
                float uniformScale = Mathf.Max(rawScaleX, rawScaleY);
                float normalizedScaleX = rawScaleX / uniformScale;
                float normalizedScaleY = rawScaleY / uniformScale;
                // Crop offset in sensor pixels (centered crop on the smaller axis)
                float cropX = width  * (1f - normalizedScaleX) * 0.5f;
                float cropY = height * (1f - normalizedScaleY) * 0.5f;
                // Focal lengths scale uniformly (same pixel density in both axes after crop)
                fx *= uniformScale;
                fy *= uniformScale;
                // Principal point shifts by the crop offset then scales uniformly
                cx = (cx - cropX) * uniformScale;
                cy = (cy - cropY) * uniformScale;
                width = currentResolution.x;
                height = currentResolution.y;
                Debug.Log($"Corrected Intrinsics - fx: {fx}, fy: {fy}, cx: {cx}, cy: {cy}, cropX: {cropX}, cropY: {cropY}");
            }

            // Step 3: Initialize the ArUco tracking with camera parameters
            m_arucoMarkerTracking.Initialize(width, height, cx, cy, fx, fy);
            
            // Step 4: Build marker dictionary from serialized list
            // This maps marker IDs to the GameObjects that should be positioned at each marker
            BuildMarkerDictionary();

            // Step 4b: Supply the board layout. By DEFAULT all corner markers are fused (k_boardLayoutUnits now
            // matches the physical print, so the fused pose is accurate + occlusion-robust). m_originMarkerOnly
            // falls back to the origin marker alone. Either way the frame is centered on the origin marker, so
            // the per-marker offsets remain valid.
            if (m_useBoardPose)
                m_arucoMarkerTracking.SetBoardLayout(BuildBoardLayout(), ComputeBoardOriginUnits());

            // Step 5: Set up texture for visualization
            ConfigureResultTexture(width, height);
        }

        /// <summary>
        /// The board-unit corner layout handed to <see cref="ArUcoMarkerTracking.SetBoardLayout"/>. By default
        /// ALL corner markers are fused (the layout matches the physical print, so the fused pose is accurate +
        /// occlusion-robust). Tick <see cref="m_originMarkerOnly"/> to fall back to the ORIGIN marker alone (only
        /// useful if <see cref="k_boardLayoutUnits"/> ever goes stale again — a wrong layout twists the fused pose).
        /// </summary>
        private Dictionary<int, Vector2[]> BuildBoardLayout()
        {
            if (!m_originMarkerOnly) return k_boardLayoutUnits;
            var single = new Dictionary<int, Vector2[]>();
            if (k_boardLayoutUnits.TryGetValue(m_boardOriginMarkerId, out Vector2[] corners) && corners != null)
                single[m_boardOriginMarkerId] = corners;
            return single;
        }

        /// <summary>
        /// Centroid (in board units) of the marker chosen as the board-frame origin. Passing this
        /// to <see cref="ArUcoMarkerTracking.SetBoardLayout"/> makes the fused board frame coincide
        /// with that marker's own pose, so a single-marker fallback matches the old behavior and the
        /// tuned per-marker offsets stay valid. Falls back to the layout origin if the id is missing.
        /// </summary>
        private Vector2 ComputeBoardOriginUnits()
        {
            if (k_boardLayoutUnits.TryGetValue(m_boardOriginMarkerId, out Vector2[] corners)
                && corners != null && corners.Length > 0)
            {
                Vector2 sum = Vector2.zero;
                foreach (Vector2 c in corners)
                    sum += c;
                return sum / corners.Length;
            }
            return Vector2.zero;
        }

        /// <summary>
        /// Builds the per-marker id→object dictionary (per-marker fallback path) AND the flat
        /// <see cref="_boardPairs"/> list the fused-board path iterates (active model + persistent extras).
        /// </summary>
        private void BuildMarkerDictionary()
        {
            m_markerGameObjectDictionary.Clear();
            foreach (var pair in m_markerGameObjectPairs)
            {
                if (pair.gameObject != null)
                {
                    m_markerGameObjectDictionary[pair.markerId] = pair;
                }
            }

            // Board path: every object on the shared baseplate, not keyed by marker id (so the active
            // model AND persistent gizmos with the same id all get the fused pose, none overwritten).
            _boardPairs.Clear();
            foreach (var pair in m_markerGameObjectPairs)
                if (pair != null && pair.gameObject != null) _boardPairs.Add(pair);
            // Axis / extra board objects NO LONGER auto-added to positioning (user request 2026-07-05): the Axis
            // gizmo is not needed, so the persistent m_extraBoardObjects are no longer posed/driven by ArUco.
            // Re-enable this loop to drive board gizmos on the shared baseplate again.
            // foreach (var pair in m_extraBoardObjects)
            //     if (pair != null && pair.gameObject != null) _boardPairs.Add(pair);
        }

        /// <summary>
        /// Configures the texture for displaying camera and tracking results.
        /// </summary>
        /// <param name="width">Width of the camera resolution</param>
        /// <param name="height">Height of the camera resolution</param>
        private void ConfigureResultTexture(int width, int height)
        {
            int divideNumber = m_arucoMarkerTracking.DivideNumber;
            m_resultTexture = new Texture2D(width/divideNumber, height/divideNumber, TextureFormat.RGB24, false);
            if (m_debugRenderer != null)
            {
                m_debugRenderer.material.mainTexture = m_resultTexture;
            }
        }

        /// <summary>
        /// Updates the camera anchor position and rotation based on the camera pose.
        /// </summary>
        private void UpdateCameraPoses()
        {
            // Update camera anchor position and rotation
            var cameraPose = m_passthroughCameraAccess.GetCameraPose();
            m_cameraAnchor.position = cameraPose.position;
            m_cameraAnchor.rotation = cameraPose.rotation;
        }
    }
}
