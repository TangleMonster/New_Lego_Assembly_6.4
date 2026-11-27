using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using HighlightPlus;
using Lego.Core.Config;
using Lego.Core.Domain;
using Lego.Core.Messaging;

namespace Lego.Presentation
{
    /// <summary>
    /// FEATURES 5/6/10/11 — ALL piece tweening in one place: fly-in (flat AND the per-sub-step external-staging
    /// assembly), reverse/explode, placement correction, and replay, plus the shared interrupt-safe snap-home
    /// registry. The ONLY MonoBehaviour that moves pieces.
    ///
    /// Sub-step navigation: a flat top-level step keeps the original straight-to-home fly-in. A submodel step
    /// is split into one trigger PER leaf-only sub-step (incl. nested sub-submodels): each Next flies that
    /// sub-step's new leaves into the submodel's external STAGING spot, and a dedicated SLIDE trigger rigidly
    /// slides the assembled (sub-)submodel into its parent — cascading inner→outer for nested boundaries, and
    /// (when a passive container holds several sibling submodels) sliding them all in ONE trigger, one after
    /// another with <see cref="FlyInConfig.submodelSlideStagger"/>. Non-advancing changes (Prev / jump / initial sync)
    /// SNAP every revealed leaf to its deterministic residual-staging position. The staging geometry and the
    /// boundary tree come from <see cref="StepView"/>; the per-group offsets from <see cref="FlyInConfig"/>.
    ///
    /// Subscription order note: StepView must run BEFORE this view on StepChanged so the sub-step nodes are
    /// active before fly-in starts (the composition root subscribes them in that order).
    /// </summary>
    public sealed class AnimationView : MonoBehaviour
    {
        [SerializeField] private StepView stepView;
        [SerializeField] private FlyInConfig flyInConfig;
        [SerializeField] private CorrectionConfig correctionConfig;
        [Tooltip("Profile for the highlight shown on a piece while it animates back into place.")]
        [SerializeField] private HighlightConfig highlightConfig;

        [Header("Fly-in lead-in (piece 'comes out of' the piece-list popup)")]
        [Tooltip("When enabled AND assigned, each flat-step piece first travels from this world point (e.g. the " +
                 "piece-list 3D-preview anchor) to its NORMAL fly-in start, then does the usual directional " +
                 "fly-in. Null point = unchanged behavior, so this is safe to leave enabled until you wire it.")]
        [SerializeField] private Transform flyInLeadInPoint;
        [SerializeField] private bool leadInFromPoint = true;
        [Tooltip("Duration / stagger of just the popup → fly-in-start lead-in segment.")]
        [SerializeField] private float flyInLeadInDuration = 0.45f;
        [SerializeField] private float flyInLeadInStagger = 0.05f;

        [Header("Three-quarter presentation reveal (35° bird's-eye of the WHOLE model)")]
        [Tooltip("Master switch. When on, EVERY advancing fly-in first rotates the WHOLE model to a fixed " +
                 "top-down three-quarter bird's-eye, then plays the fly-in. WHICH three-quarter (right-front / " +
                 "right-rear / left-front / left-rear) is chosen by the step's new-piece distribution " +
                 "(symmetric→right; one-sided→that side; bottom-to-up→a 180° nose-tail roll). 'Skip when already " +
                 "close' is automatic. Requires the per-model body axes (LegoModelProfile.modelFront/Right/UpLocal); " +
                 "off (or axes unset) ⇒ no reveal rotation — the fly-in plays from the current pose.")]
        [SerializeField] private bool threeQuarterReveal = true;
        [Tooltip("Seconds for the reveal rotation to the three-quarter pose (ease-out, matching the fly-in).")]
        [SerializeField] private float autoRotateDuration = 0.6f;
        [Tooltip("Top-down tilt of the presentation pose: how far the model's roof tips toward the headset.")]
        [Range(0f, 80f)]
        [SerializeField] private float threeQuarterPitchDeg = 35f;
        [Tooltip("Azimuth blend of the three-quarter: 45 = a true corner (front and side equally), " +
                 "0 = the chosen face dead-on, 90 = the chosen side dead-on.")]
        [Range(0f, 90f)]
        [SerializeField] private float threeQuarterYawDeg = 45f;
        [Tooltip("Fraction of the body's lateral half-size a piece must clear to count as 'to one side' " +
                 "(vs. straddling the centreline = symmetric). Also scales the from-below dead-band.")]
        [Range(0.02f, 0.5f)]
        [SerializeField] private float threeQuarterSideFraction = 0.12f;
        [Tooltip("Add a 180° nose-tail roll for a 'from-below' step (new pieces added UNDER the body — " +
                 "building the underside), so the user sees the underside. A piece merely landing on TOP " +
                 "does NOT flip. Off = never flip.")]
        [SerializeField] private bool threeQuarterBottomUpFlip = true;

        // Per-model body axes for the three-quarter reveal, re-pointed by CompositionRoot on every model
        // switch (SetRevealAxisMap). Default = the easy car (60399, steps-root frame: +Z nose, +X right,
        // +Y up). Invalid ⇒ the feature falls back to the occlusion turntable.
        RevealOrientation.AxisMap _revealAxes =
            new RevealOrientation.AxisMap(new Vector3(0, 0, 1), new Vector3(1, 0, 0), new Vector3(0, 1, 0));
        // Scratch list for the new pieces' model-local centroids (the distribution the choice reads). Reused.
        readonly List<Vector3> _localCentroidBuf = new List<Vector3>();
        // Authored per-node viewpoints (node name → three-quarter choice + per-step angle fine-tuning),
        // re-pointed by CompositionRoot on every switch — from the model's ViewpointConfig asset when it has
        // one (editable/overridable, the fly-in-config pattern), else parsed straight from the raw viewpoint
        // table (ModelCatalog.Entry.viewpointCsv, zero offsets). A step whose node has an entry uses it
        // verbatim (OVERRIDES the geometric Choose); nodes without one fall back to geometry.
        struct AuthoredViewpoint
        {
            public RevealOrientation.Choice choice;
            public float pitchOffsetDeg, yawOffsetDeg;   // added to the global threeQuarterPitch/YawDeg
        }
        readonly Dictionary<string, AuthoredViewpoint> _viewpoints =
            new Dictionary<string, AuthoredViewpoint>();

        // REAL-TIME ArUco positioning is on ⇒ SUPPRESS the three-quarter reveal so positioning wins (the model
        // stays board-aligned instead of spinning to a presentation view). Driven by RealtimePositioningChanged.
        bool _suppressReveal = false;
        // The hand is holding the model (ModelGrabChanged) ⇒ the GRAB wins over the auto-rotate reveal: no new
        // reveal spin starts (navigation plays its fly-in from wherever the model is held), and a spin already
        // in flight is cancelled AT ITS CURRENT ANGLE (no snap-to-target — that would twist the model in the
        // user's hand) with the forward path's deferred fly-in dispatched immediately.
        bool _grabHold = false;
        // The model's board-aligned "home" local pose (stepsRoot), captured the FIRST time each model root syncs
        // (before any reveal has rotated it). Restored when real-time positioning turns ON so the model snaps back
        // to board alignment from whatever presentation angle it was left at. Cached PER ROOT (models are
        // persistent GameObjects toggled via SetActive, never re-instantiated, and a switched-away model keeps its
        // residual reveal rotation) so a switch-back never re-captures a rotated pose as the "home".
        bool _hasRevealBase = false;
        Vector3 _revealBaseLocalPos;
        Quaternion _revealBaseLocalRot = Quaternion.identity;
        readonly Dictionary<Transform, HomePose> _revealBaseByRoot = new Dictionary<Transform, HomePose>();

        MessageBus _bus;
        bool _inited;
        // Baseline study mode: suppress ALL guidance motion (fly-in / staging / reproduce / reverse / replay).
        // Cached from BaselineModeChanged; the highlight (HighlightView) keeps running, so the step still shows.
        bool _baseline;
        // PRACTICE dialect (per-model, pushed by CompositionRoot from LegoModelProfile.practiceNeutralGuidance):
        // Replay and failed-verify feedback both RE-APPEAR the pieces (brief vanish + reappear in place) in
        // EITHER Set, so practice on the training model never previews a condition's real feedback form.
        bool _practiceNeutral;
        readonly List<IDisposable> _subs = new List<IDisposable>();

        readonly struct HomePose
        {
            public readonly Transform t;
            public readonly Vector3 pos;
            public readonly Quaternion rot;
            public HomePose(Transform t, Vector3 pos, Quaternion rot) { this.t = t; this.pos = pos; this.rot = rot; }
        }

        // Pieces mid-flight paired with their authored BODY home, so an interrupted fly-in / correction snaps home.
        readonly List<HomePose> _flyInPieces = new List<HomePose>();
        // Pieces flown OUT and left hovering (explode view); kept until assembled or settled.
        readonly List<HomePose> _hoveringPieces = new List<HomePose>();
        // Whether the current hover came from a slide-stop reverse: the assemble-back must then be RIGID
        // (zero stagger, slide duration) so the boundary slides home as one body, not piece-by-piece.
        bool _hoverIsSlide;
        Coroutine _flyInCo, _flyOutCo;
        // The reveal turntable spin that runs BEFORE an advancing fly-in when its destination is occluded.
        Coroutine _autoRotateCo;
        // The sub-step whose new leaves are HELD VISIBLE at their fly-in origin for the duration of an in-flight
        // reveal spin (-1 = none) — at the lead-in anchor (flat reveal with lead-in on, world-pinned every spin
        // frame) or at their authored start offsets riding the model (staging / no lead-in). Replaces the old
        // hide-during-spin behavior, whose "pieces vanish for the spin then pop in" read as a stutter. The held
        // pieces' settled poses are recorded so EndPendingReveal restores them; StopAutoRotate calls it so EVERY
        // cancellation path leaves the build settled (verify-reproduce reads live poses as homes — critical).
        int _pendingRevealSub = -1;
        readonly List<HomePose> _revealHoldPieces = new List<HomePose>();
        bool _revealHoldAtAnchor;   // pin held pieces to flyInLeadInPoint every spin frame
        // The in-flight spin's destination, so an interrupt SNAPS straight to it — a clean reveal pose, never a
        // half-finished skew. Non-null only while a spin is running.
        Transform _spinRoot;
        Vector3 _spinTargetLocalPos;
        Quaternion _spinTargetLocalRot;
        // Reused by the reveal bounds math (body / leaf centres) so the per-Next renderer sweep allocates nothing.
        readonly List<Renderer> _rendererBuf = new List<Renderer>();
        // Placement-correction coroutines (one per misplaced piece) — tracked so a model switch can stop them.
        readonly List<Coroutine> _reproduceCos = new List<Coroutine>();

        // Cached from the last StepChanged: whether the current sub-step is the last of its top-level step
        // (nothing staged). Placement-correction (and its replay) is only safe there — it reproduces against
        // body-home coords. Reverse is NAV-STOP aware and does not use this gate.
        bool _atTopLevelBoundary = true;

        // S2 incremental-snap state: the cursor of the last SnapSubStepState pass and whether it is still valid for
        // the CURRENT model. SnapSubStepState only needs to re-place sub-steps up to max(_lastSnappedIndex, k) —
        // any leaf above that is provably hidden (StepView deactivated it for i > k) AND its position is read only
        // through the _bodyHomeLocal dict, never live, so skipping its rewrite is invisible. Cleared on a model
        // switch (StopAllAndSnapHome) so the first snap after a switch is a full pass over the new model.
        int _lastSnappedIndex;
        bool _snapValid;

        // Most-recent animation, for replay.
        enum LastAnimKind { None, FlyIn, SubmodelFlyIn, Reproduce }
        LastAnimKind _lastAnimKind = LastAnimKind.None;
        List<GameObject> _lastFlyInPieces;
        WrongPieceData[] _lastWrongPieces;
        int _lastAnimSubIndex = -1;       // sub-step index for FlyIn / SubmodelFlyIn replay
        int _lastReproStepIndex = -1;     // TOP-LEVEL step index for Reproduce replay

        // Open animation-exposure window (a FlyInStarted fact was published; its FlyInFinished is pending).
        // One window at a time — every animation path settles the previous motion (StopFlyIn / StopFlyOut,
        // which close the window as interrupted) before starting its own.
        string _animWindowKind;           // null = no window open
        int _animWindowSub;
        int _animWindowPieces;
        // Placement-correction exposure window. The batch id guards the remaining-count against a STALE
        // ReproduceRoutine landing: a superseded batch's coroutines are cleared but not stopped (snap-home
        // catches their pieces), so without the id they would decrement the NEW batch's count.
        int _correctionBatch;
        int _correctionRemaining;         // routines of the CURRENT batch still flying (0 = no window open)
        int _correctionStep;
        int _correctionPieces;

        [Header("Replay (two-beat)")]
        [Tooltip("Hold between the replay's synchronized fly-OUT beat and the staggered fly back IN, as a " +
                 "FRACTION of that animation family's stagger interval (flat = stagger, staging = " +
                 "submodelLeafStagger, slide = the stop's slide stagger). 1 = a full interval, 0 = no hold.")]
        [SerializeField] private float replayHoldFactor = 0.6f;

        float ReplayHold(float interval) => Mathf.Max(0f, interval) * Mathf.Max(0f, replayHoldFactor);

        [Header("Exploded view (X-toggled mode: two-hand fist→open explodes, open→fist collapses)")]
        [Tooltip("Radial spread of the exploded layout about the build's centre: 2 = every piece's distance " +
                 "to the centre doubles. Gap enforcement then pushes stacked/nested pieces further apart.")]
        [SerializeField] private float explodedSpread = 2.0f;
        [Tooltip("Minimum WORLD gap (metres) guaranteed between every pair of exploded pieces.")]
        [SerializeField] private float explodedGapMeters = 0.006f;
        [Tooltip("Seconds for the explode / collapse flight (all pieces move together, ease-out).")]
        [SerializeField] private float explodedDuration = 0.6f;

        // Exploded-view state. The snapshot registry is SEPARATE from _hoveringPieces on purpose — the
        // reverse-hover feature shares the 'explode' vocabulary but is a different mechanic, and letting the
        // two share a registry would tangle SettleHovering/AssembleHovering into this mode.
        readonly List<HomePose> _explodedPieces = new List<HomePose>();
        Coroutine _explodedCo;
        bool _explodedModeOn;          // X-toggled mode: hands tracked, screenshot blocked, position locked
        bool _exploded;                // pieces out (stays true through the collapse flight)
        bool _modeOffAfterCollapse;    // X pressed while exploded: drop the mode once everything lands

        /// <summary>Exploded-view mode is armed (X). Broadcast on the bus as <see cref="ExplodedViewChanged"/>.</summary>
        public bool ExplodedModeOn => _explodedModeOn;
        /// <summary>Pieces are currently out (or mid explode/collapse flight).</summary>
        public bool IsExploded => _exploded;

        public void Init(MessageBus bus, StepView sv)
        {
            if (_inited) return;   // subscriptions are not idempotent — Init runs exactly once
            _inited = true;
            _bus = bus;
            if (sv != null) stepView = sv;
            _subs.Add(bus.Subscribe<StepChanged>(OnStepChanged));
            _subs.Add(bus.Subscribe<PlacementResult>(OnPlacementResult));
            _subs.Add(bus.Subscribe<PlayReverseCommand>(_ => PlayReverse()));
            _subs.Add(bus.Subscribe<ReplayLastCommand>(_ => ReplayLastAnimation()));
            _subs.Add(bus.Subscribe<BaselineModeChanged>(e => OnBaselineChanged(e.On)));
            _subs.Add(bus.Subscribe<ToggleExplodedModeCommand>(_ => ToggleExplodedMode()));
            _subs.Add(bus.Subscribe<ExplodeAllCommand>(_ => ExplodeAll()));
            _subs.Add(bus.Subscribe<CollapseAllCommand>(_ => CollapseAll(animated: true)));
            _subs.Add(bus.Subscribe<RealtimePositioningChanged>(e => OnRealtimePositioning(e.Active)));
            _subs.Add(bus.Subscribe<ModelGrabChanged>(e => OnModelGrab(e.Grabbed)));
            // A Recenter (short-press button / gesture / voice) re-aligns ORIENTATION too, not just position: ArUco
            // re-poses the model ROOT, but a three-quarter reveal tilt lives on the stepsRoot CHILD — undo it here
            // so the model snaps board-aligned (like the always-correct Axis). Nav still tilts; recenter straightens.
            _subs.Add(bus.Subscribe<RecenterCommand>(_ => ResetRevealToBase()));
        }

        /// <summary>The user grabbed / released the model. GRAB WINS over the auto-rotate reveal: on grab start,
        /// a reveal spin already in flight is cancelled at its CURRENT angle (never snapped to the reveal target —
        /// that would visibly twist the model in the user's hand) and, when it was a forward spin, its deferred
        /// fly-in is dispatched immediately so navigation guidance still plays (piece motion is model-local, so it
        /// composes with the grab). While held, <see cref="ResolveRevealTarget"/> refuses new reveal targets, so
        /// nav during a grab plays fly-ins from wherever the model is held. Release changes nothing retroactively —
        /// the reveal simply resumes on the next navigation.</summary>
        void OnModelGrab(bool grabbed)
        {
            _grabHold = grabbed;
            if (!grabbed || _autoRotateCo == null) return;

            int pendingSub = _pendingRevealSub;   // ≥0 ⇒ a forward spin holding a deferred fly-in
            StopAutoRotate(completeSpin: false);  // freeze at the current angle; settles any held reveal pieces
            if (pendingSub >= 0) DispatchAdvanceAnimation(pendingSub, afterSpin: true);
        }

        /// <summary>Real-time ArUco positioning turned on/off. While ON the three-quarter auto-rotate reveal is
        /// SUPPRESSED so positioning wins — and the model is snapped back to its board-aligned home. Turning OFF
        /// just lets the reveal resume on the next navigation.</summary>
        void OnRealtimePositioning(bool active)
        {
            _suppressReveal = active;
            if (active) ResetRevealToBase();   // snap board-aligned so positioning isn't stuck at a reveal angle
        }

        /// <summary>Snap the model (stepsRoot) back to its board-aligned home orientation, undoing any three-quarter
        /// reveal tilt so the model matches the physical board — exactly like the always-correct Axis gizmo. Called
        /// when real-time positioning turns on AND on every Recenter. No-op during exploded view (must not fight the
        /// exploded layout) or before the board-aligned base has been captured.</summary>
        void ResetRevealToBase()
        {
            if (_explodedModeOn || _exploded) return;
            StopAutoRotate();   // kill any in-flight reveal spin
            Transform root = stepView != null ? stepView.StepsRootTransform() : null;
            if (root != null && _hasRevealBase)
            {
                root.localPosition = _revealBaseLocalPos;
                root.localRotation = _revealBaseLocalRot;
            }
        }

        /// <summary>Snapshot the model's board-aligned home local pose (stepsRoot at its initial, un-revealed sync)
        /// so real-time positioning can restore it. Refreshed on every model switch's initial sync.</summary>
        void CaptureRevealBase()
        {
            Transform root = stepView != null ? stepView.StepsRootTransform() : null;
            if (root == null) return;
            // Capture ONCE per root — the first sync is the clean, un-revealed pose. On a switch-back the same
            // persistent root may still carry a residual reveal rotation, so DON'T overwrite the cached home.
            if (!_revealBaseByRoot.TryGetValue(root, out HomePose home))
            {
                home = new HomePose(root, root.localPosition, root.localRotation);
                _revealBaseByRoot[root] = home;
            }
            _revealBaseLocalPos = home.pos;
            _revealBaseLocalRot = home.rot;
            _hasRevealBase = true;
        }

        /// <summary>Baseline study mode flipped. Cache the flag (it gates fly-in via <see cref="EnableFlyIn"/> and
        /// the reproduce/reverse/replay paths). Entering baseline immediately settles any in-flight or exploded
        /// motion to the deterministic current-step state so the build is clean for the no-animation condition.</summary>
        void OnBaselineChanged(bool on)
        {
            _baseline = on;
            if (on && stepView != null)
            {
                SnapExplodedHome();     // exploded pieces snap back; the mode drops below
                DropExplodedMode("baseline mode");
                StopAutoRotate();   // drop a pending reveal spin so its deferred fly-in can't play in baseline mode
                SettleHovering();
                SnapSubStepState(stepView.CurrentIndex);
            }
        }

        // ─────────────────────── Model switch re-point (no re-subscription) ───────────────────────

        /// <summary>Swap the model-specific config assets on a switch. Snaps any in-flight motion home first,
        /// then swaps refs. CorrectionConfig is optional — null keeps the previously-active one.</summary>
        public void SetConfigs(FlyInConfig fly, CorrectionConfig correction)
        {
            StopAllAndSnapHome();
            flyInConfig = fly;
            if (correction != null) correctionConfig = correction;
            if (fly != null) fly.RebuildMap();
            RebuildPartialSeats();   // resolves against the CURRENT sub-step model (SetStepsRoot ran first)
            RebuildFlips();
        }

        /// <summary>Per-model practice dialect (LegoModelProfile.practiceNeutralGuidance), pushed by
        /// CompositionRoot on every model switch. See <see cref="_practiceNeutral"/>.</summary>
        public void SetPracticeNeutral(bool on) => _practiceNeutral = on;

        // ─────────────────────── Flipped submodel build (FlyInSubmodelEntry.buildFlipped) ───────────────────────

        /// <summary>Runtime data of one flipped-build boundary: while staged (FirstStop ≤ k &lt; SlideStop) its
        /// NODE carries a 180° rotation about AxisStep through the staged assembly's center; the slide stop
        /// animates the rotation back to the captured home pose first, then slides. Leaf placement stays
        /// correct because every placement path converts step-frame offsets through the LIVE parent
        /// (StepToLeafLocal), and leaves are re-placed whenever the angle changes.</summary>
        sealed class FlipState
        {
            public StepView.Boundary B;
            public Vector3 AxisStep;
            public Vector3 HomeLocalPos;
            public Quaternion HomeLocalRot;
            public int TopLevel;
            public StepView.Boundary[] Chain;   // the boundary's own chain (ancestors + self)
        }

        readonly List<FlipState> _flips = new List<FlipState>();

        /// <summary>Resolve <see cref="FlyInConfig"/>'s buildFlipped entries against the current sub-step
        /// model. A flagged boundary that nests a deeper boundary is skipped with a warning (the flip's
        /// single-residual leaf re-placement can't model nested staging).</summary>
        void RebuildFlips()
        {
            _flips.Clear();
            if (stepView == null || flyInConfig == null) return;
            foreach (StepView.Boundary b in stepView.AllBoundaries)
            {
                if (b == null || b.Node == null || !flyInConfig.TryGetFlip(b.GroupName, out Vector3 axis)) continue;
                bool nested = false;
                foreach (Transform c in b.Node)
                    if (StepHierarchy.IsGroupNode(c) && StepHierarchy.HasGroupChild(c)) { nested = true; break; }
                if (nested)
                { Debug.LogWarning($"[FlipBuild] '{b.GroupName}' nests a deeper submodel — flipped build unsupported, ignored."); continue; }
                if (axis.sqrMagnitude < 1e-6f)
                { Debug.LogWarning($"[FlipBuild] '{b.GroupName}' has a zero flip axis — ignored."); continue; }

                // The boundary's own chain: from its first stop's part whose chain ends in this boundary.
                StepView.Boundary[] chain = null;
                foreach (StepView.SubStep.Part p in stepView.SubStepParts(b.FirstStopIndex))
                    if (p.Chain.Length > 0 && p.Chain[p.Chain.Length - 1] == b) { chain = p.Chain; break; }
                if (chain == null)
                { Debug.LogWarning($"[FlipBuild] '{b.GroupName}': no part chain found — ignored."); continue; }

                _flips.Add(new FlipState
                {
                    B = b, AxisStep = axis.normalized,
                    HomeLocalPos = b.Node.localPosition, HomeLocalRot = b.Node.localRotation,
                    TopLevel = stepView.SubStepTopLevel(b.FirstStopIndex), Chain = chain,
                });
            }
        }

        /// <summary>Set every flip boundary's NODE pose for nav stop <paramref name="k"/>: 180° about the
        /// staged center while staged, home pose otherwise. Call BEFORE placing leaves for k.</summary>
        void ApplyFlipStates(int k)
        {
            foreach (FlipState f in _flips)
            {
                if (f.B.Node == null) continue;
                bool staged = k >= f.B.FirstStopIndex && k < f.B.SlideStopIndex;
                ApplyFlip(f, staged ? 180f : 0f, k);
            }
        }

        /// <summary>Pose the boundary node at <paramref name="angleDeg"/> about its staged-center flip axis
        /// (0 = the captured home pose). Deterministic for a given (angle, k).</summary>
        void ApplyFlip(FlipState f, float angleDeg, int k)
        {
            Transform node = f.B.Node;
            node.localPosition = f.HomeLocalPos;
            node.localRotation = f.HomeLocalRot;
            if (Mathf.Approximately(angleDeg, 0f)) return;
            if (!TryStagedCenterWorld(f, k, out Vector3 center)) return;
            Transform stepFrame = stepView.StepTransform(f.TopLevel);
            Vector3 axisWorld = stepFrame != null ? stepFrame.TransformDirection(f.AxisStep) : f.AxisStep;
            Quaternion r = Quaternion.AngleAxis(angleDeg, axisWorld);
            node.rotation = r * node.rotation;
            node.position = center + r * (node.position - center);
        }

        /// <summary>World center of the boundary's WHOLE sub-assembly at its staged spot (node at home pose) —
        /// the flip pivot. Uses body homes + the boundary chain's residual at <paramref name="k"/> (clamped
        /// into the staged window so the pivot never jumps mid-build).</summary>
        bool TryStagedCenterWorld(FlipState f, int k, out Vector3 center)
        {
            center = Vector3.zero;
            Transform stepFrame = stepView.StepTransform(f.TopLevel);
            Vector3 residual = ResidualStaging(f.Chain, Mathf.Min(k, f.B.SlideStopIndex - 1));
            var leaves = new List<GameObject>();
            StepHierarchy.CollectLeaves(f.B.Node, leaves);
            Vector3 sum = Vector3.zero; int n = 0;
            foreach (GameObject g in leaves)
            {
                if (g == null) continue;
                Transform t = g.transform;
                Vector3 staged = BodyHome(t) + StepToLeafLocal(t, stepFrame, residual);
                sum += t.parent != null ? t.parent.TransformPoint(staged) : staged;
                n++;
            }
            if (n == 0) return false;
            center = sum / n;
            return true;
        }

        /// <summary>Re-place every leaf of a flip boundary at its staged residual for <paramref name="k"/> —
        /// run after each flip-angle change so the step-frame staging offset never rotates with the node.</summary>
        void RePlaceFlipLeaves(FlipState f, int k)
        {
            Transform stepFrame = stepView.StepTransform(f.TopLevel);
            Vector3 residual = ResidualStaging(f.Chain, k);
            var leaves = new List<GameObject>();
            StepHierarchy.CollectLeaves(f.B.Node, leaves);
            foreach (GameObject g in leaves)
            {
                if (g == null || !g.activeSelf) continue;
                Transform t = g.transform;
                t.localPosition = BodyHome(t) + StepToLeafLocal(t, stepFrame, residual + PartialOffset(t, k));
            }
        }

        /// <summary>The un-flip phase of a slide stop: every flagged boundary sliding here rotates 180° → 0
        /// about its staged center (leaves re-placed each frame), so the sub-assembly turns upright at its
        /// staging spot BEFORE the rigid slide into the body.</summary>
        IEnumerator UnflipRoutine(StepView.Boundary[] slides, int subIndex)
        {
            List<FlipState> due = null;
            foreach (FlipState f in _flips)
                foreach (StepView.Boundary b in slides)
                    if (b == f.B && f.B.Node != null) { (due ?? (due = new List<FlipState>())).Add(f); break; }
            if (due == null) yield break;

            int k = subIndex - 1;   // the settled pre-slide state
            float dur = Mathf.Max(0.0001f, RigidSlideDuration);
            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float p = Mathf.Clamp01(t / dur);
                p = 1f - (1f - p) * (1f - p);   // ease-out quad
                foreach (FlipState f in due)
                {
                    ApplyFlip(f, Mathf.Lerp(180f, 0f, p), k);
                    RePlaceFlipLeaves(f, k);
                }
                yield return null;
            }
            foreach (FlipState f in due) { ApplyFlip(f, 0f, k); RePlaceFlipLeaves(f, k); }
        }

        // ─────────────────────── Partial inserts (multi-stage placement) ───────────────────────

        /// <summary>Runtime data of one partially-inserted piece: while the nav index is BEFORE SeatStop the
        /// piece rests OffsetStep (step-local) out of its final pose; landing on SeatStop animates it seated.</summary>
        sealed class PartialSeat
        {
            public GameObject Piece;
            public Vector3 OffsetStep;                 // step-local partial offset (direction × distance)
            public int SeatStop;                       // nav stop whose completion seats the piece
            public StepView.Boundary[] Chain;          // the piece's own staging chain (for the seated residual)
            public int TopLevel;                       // the piece's step frame
        }

        readonly List<PartialSeat> _partialSeats = new List<PartialSeat>();
        readonly Dictionary<Transform, PartialSeat> _partialByLeaf = new Dictionary<Transform, PartialSeat>();
        Coroutine _seatCo;

        /// <summary>Resolve <see cref="FlyInConfig.partialInserts"/> against the current sub-step model:
        /// find each named piece (+ its chain/frame/reveal stop) and its seat trigger stop (the LAST nav stop
        /// whose node name equals seatAfterNode). Entries that don't resolve are skipped with a warning (the
        /// piece then just behaves normally).</summary>
        void RebuildPartialSeats()
        {
            _partialSeats.Clear();
            _partialByLeaf.Clear();
            if (stepView == null || flyInConfig == null || flyInConfig.partialInserts == null ||
                flyInConfig.partialInserts.Count == 0) return;

            int n = stepView.SubStepCount;
            foreach (PartialInsertEntry e in flyInConfig.partialInserts)
            {
                if (e == null || string.IsNullOrEmpty(e.pieceName) || string.IsNullOrEmpty(e.seatAfterNode)) continue;

                int seatStop = -1;
                for (int k = 0; k < n; k++)
                    if (stepView.SubStepNodeName(k) == e.seatAfterNode) seatStop = k;   // LAST match = completion
                if (seatStop < 0)
                {
                    // TOP-LEVEL fallback: "step_13" (a build-step container, never a nav-stop node itself)
                    // means "once the whole top-level step 13 completes" — its LAST nav stop.
                    for (int i = 0; i < stepView.StepCount; i++)
                    {
                        GameObject s = stepView.StepObject(i);
                        if (s == null || s.name != e.seatAfterNode) continue;
                        for (int k = 0; k < n; k++)
                            if (stepView.SubStepTopLevel(k) == i) seatStop = k;
                        break;
                    }
                }
                if (seatStop < 0)
                { Debug.LogWarning($"[PartialInsert] seatAfterNode '{e.seatAfterNode}' matches no nav stop or top-level step — '{e.pieceName}' behaves normally."); continue; }

                bool found = false;
                for (int k = 0; k < n && !found; k++)
                    foreach (StepView.SubStep.Part part in stepView.SubStepParts(k))
                    {
                        foreach (GameObject g in part.Leaves)
                            if (g != null && g.name == e.pieceName)
                            {
                                if (seatStop <= k)
                                { Debug.LogWarning($"[PartialInsert] '{e.pieceName}': seat stop {seatStop} ('{e.seatAfterNode}') is not after its reveal stop {k} — ignored."); }
                                else
                                {
                                    var ps = new PartialSeat { Piece = g, OffsetStep = e.Offset, SeatStop = seatStop,
                                                               Chain = part.Chain, TopLevel = stepView.SubStepTopLevel(k) };
                                    _partialSeats.Add(ps);
                                    _partialByLeaf[g.transform] = ps;
                                }
                                found = true; break;
                            }
                        if (found) break;
                    }
                if (!found)
                    Debug.LogWarning($"[PartialInsert] piece '{e.pieceName}' not found in the sub-step model — entry ignored.");
            }
        }

        /// <summary>The piece's step-local PARTIAL offset at nav stop <paramref name="k"/> — its authored
        /// out-of-pose offset while k is before its seat stop, zero otherwise (or for a normal piece).</summary>
        Vector3 PartialOffset(Transform t, int k) =>
            _partialByLeaf.Count > 0 && t != null && _partialByLeaf.TryGetValue(t, out PartialSeat ps) && k < ps.SeatStop
                ? ps.OffsetStep : Vector3.zero;

        /// <summary>Landing animation of nav stop <paramref name="finishedSub"/> completed — animate every
        /// partial piece whose seat trigger is THIS stop from its partial pose into its final pose.</summary>
        void MaybeSeatPartials(int finishedSub)
        {
            if (_partialSeats.Count == 0 || stepView == null || stepView.CurrentIndex != finishedSub) return;
            List<PartialSeat> due = null;
            foreach (PartialSeat ps in _partialSeats)
                if (ps.SeatStop == finishedSub && ps.Piece != null && ps.Piece.activeInHierarchy)
                    (due ?? (due = new List<PartialSeat>())).Add(ps);
            if (due == null) return;
            if (_seatCo != null) StopCoroutine(_seatCo);
            _seatCo = StartCoroutine(SeatPartialsRoutine(due, finishedSub));
        }

        IEnumerator SeatPartialsRoutine(List<PartialSeat> due, int k)
        {
            var moving = new List<Transform>(due.Count);
            var starts = new List<Vector3>(due.Count);
            var targets = new List<Vector3>(due.Count);
            foreach (PartialSeat ps in due)
            {
                Transform t = ps.Piece.transform;
                Transform stepFrame = stepView.StepTransform(ps.TopLevel);
                // Seated = body home + whatever staging residual its chain still has at k (partial expired).
                Vector3 seated = BodyHome(t) + StepToLeafLocal(t, stepFrame, ResidualStaging(ps.Chain, k));
                moving.Add(t); starts.Add(t.localPosition); targets.Add(seated);
            }
            DebugLog.Log($"[PartialInsert] seating {moving.Count} piece(s) after stop {k}");
            yield return MoveSet(moving, starts, targets, reverseStagger: false,
                                 staggerOverride: 0f, durationOverride: RigidSlideDuration);
            _seatCo = null;
        }

        /// <summary>Re-point the per-model body axes the three-quarter reveal reasons in (nose / right /
        /// roof, in the model's own local frame). Called by CompositionRoot.LoadModel on every switch — the
        /// easy and hard cars disagree on which local axis is length vs vertical. A zero axis ⇒ the
        /// three-quarter reveal is skipped for this model (it falls back to the occlusion turntable).</summary>
        public void SetRevealAxisMap(Vector3 frontLocal, Vector3 rightLocal, Vector3 upLocal)
        {
            _revealAxes = new RevealOrientation.AxisMap(frontLocal, rightLocal, upLocal);
        }

        /// <summary>Re-point the AUTHORED per-step viewpoints from this model's viewpoint table (a TextAsset —
        /// header <c>node&lt;TAB&gt;viewpoint_direction</c>, then one row per nav-stop node with a token
        /// RightFront/RightRear/LeftFront/LeftRear + optional <c>+Flip</c>). Called by CompositionRoot.LoadModel
        /// on every switch. Null / empty ⇒ every step uses the geometric auto-decision.</summary>
        public void SetViewpointTable(TextAsset table)
        {
            _viewpoints.Clear();
            if (table == null || string.IsNullOrEmpty(table.text)) return;
            string[] lines = table.text.Split('\n');
            int parsed = 0;
            foreach (string raw in lines)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string line = raw.Trim();
                int tab = line.IndexOf('\t');
                if (tab <= 0 && line.IndexOf(',') > 0) tab = line.IndexOf(',');   // tolerate a comma-separated table
                if (tab <= 0) continue;
                string node = line.Substring(0, tab).Trim();
                string token = line.Substring(tab + 1).Trim();
                if (node.Length == 0 || node.Equals("node", System.StringComparison.OrdinalIgnoreCase)) continue;
                if (RevealOrientation.TryParseToken(token, out RevealOrientation.Choice c))
                    { _viewpoints[node] = new AuthoredViewpoint { choice = c }; parsed++; }
            }
            DebugLog.Log($"[ThreeQuarter] viewpoint table '{(table != null ? table.name : "-")}': {parsed} authored nodes");
        }

        /// <summary>Re-point the AUTHORED per-step viewpoints from this model's <see cref="ViewpointConfig"/>
        /// asset (the editable counterpart of the raw viewpoint txt — same pattern as FlyInConfig). Entries
        /// carry the quarter/flip PLUS per-step pitch/yaw fine-tuning added to the global three-quarter
        /// angles. Called by CompositionRoot.LoadModel on every switch; wins over the raw table when the
        /// profile has one. Null / empty ⇒ every step uses the geometric auto-decision.</summary>
        public void SetViewpointConfig(ViewpointConfig config)
        {
            _viewpoints.Clear();
            if (config == null) return;
            config.RebuildMap();
            int parsed = 0;
            foreach (ViewpointEntry e in config.entries)
            {
                if (e == null || string.IsNullOrEmpty(e.node)) continue;
                _viewpoints[e.node] = new AuthoredViewpoint
                {
                    choice = new RevealOrientation.Choice(e.quarter, e.flip),
                    pitchOffsetDeg = e.pitchOffsetDeg,
                    yawOffsetDeg = e.yawOffsetDeg,
                };
                parsed++;
            }
            DebugLog.Log($"[ThreeQuarter] viewpoint config '{config.name}': {parsed} authored nodes");
        }

        /// <summary>Halt EVERY piece tween, turn off any correction highlight, snap all tracked pieces back to
        /// their authored body home (incl. every leaf left parked at a staging spot mid-submodel), and clear
        /// the replay state. Call BEFORE deactivating the old model root on a switch.</summary>
        public void StopAllAndSnapHome()
        {
            // Exploded view first: restore the out pieces and drop the mode — leaving pieces displaced here
            // would let SetStepsRoot recapture EXPLODED positions as the model's authored body homes.
            SnapExplodedHome();
            DropExplodedMode("model switch");

            StopAutoRotate();   // drop any pending reveal spin so it can't dispatch a fly-in onto the old model
            StopReproduce();
            StopReappear();     // restore practice-dialect hidden pieces before the root is swapped

            StopFlyIn();        // snaps + clears _flyInPieces (incl. correction pieces)
            // Reset EVERY leaf to its authored home — covers pieces parked at staging across triggers that the
            // per-sub-step coroutines no longer track once finished (else switch-back recaptures a wrong home).
            if (stepView != null) stepView.SnapAllLeavesHome();
            StopFlyOut();
            SettleHovering();   // snaps + clears _hoveringPieces

            // The new model's sub-step set is different; force the next SnapSubStepState to be a full pass.
            _snapValid = false;
            _lastSnappedIndex = 0;

            _lastAnimKind = LastAnimKind.None;
            _lastFlyInPieces = null;
            _lastWrongPieces = null;
            _lastAnimSubIndex = -1;
            _lastReproStepIndex = -1;
        }

        // config helpers
        float Duration => flyInConfig != null ? flyInConfig.duration : 0.5f;
        float Stagger => flyInConfig != null ? flyInConfig.stagger : 1f;
        // Step-entry hover: on an ADVANCING fly-in/staging the pieces appear at their start offsets and hold
        // this long before the motion begins (replay uses replayHoldFactor instead; slides are unaffected).
        float EntryDelay => flyInConfig != null ? Mathf.Max(0f, flyInConfig.entryDelay) : 0f;
        // Baseline forces the no-animation snap path (OnStepChanged → SnapSubStepState) regardless of the config.
        bool EnableFlyIn => !_baseline && flyInConfig != null && flyInConfig.enableFlyIn;
        Vector3 ResolveOffset(string name) => flyInConfig != null ? flyInConfig.ResolveOffset(name) : Vector3.up * 20f;
        Vector3 ResolveGroupOffset(string name, int depth) => flyInConfig != null ? flyInConfig.ResolveGroupOffset(name, depth) : Vector3.up * 150f;
        float SubmodelLeafDuration => flyInConfig != null ? flyInConfig.submodelLeafDuration : 0.35f;
        float SubmodelLeafStagger => flyInConfig != null ? flyInConfig.submodelLeafStagger : 0.06f;
        float RigidSlideDuration => flyInConfig != null ? flyInConfig.rigidSlideDuration : 0.45f;
        // Delay between consecutive sibling submodels in a combined slide stop (0 ⇒ they slide together).
        // Per-stop: each sliding boundary's SiblingSlideMode overrides the global toggle — any Sequential
        // makes the stop staggered; else any Together makes it simultaneous; all Global ⇒ the config bool.
        float SlideStaggerFor(StepView.Boundary[] slides)
        {
            if (flyInConfig == null) return 0f;
            bool parallel = flyInConfig.parallelSiblingSubmodels;
            bool anySequential = false, anyTogether = false;
            if (slides != null)
                foreach (StepView.Boundary b in slides)
                {
                    if (b == null) continue;
                    SiblingSlideMode m = flyInConfig.SiblingSlideModeOf(b.GroupName);
                    if (m == SiblingSlideMode.Sequential) anySequential = true;
                    else if (m == SiblingSlideMode.Together) anyTogether = true;
                }
            if (anySequential) parallel = false;
            else if (anyTogether) parallel = true;
            return parallel ? 0f : Mathf.Max(0f, flyInConfig.submodelSlideStagger);
        }
        Vector3 SpinAxis => correctionConfig != null ? correctionConfig.reproduceSpinAxisLocal : Vector3.forward;
        float HoldSeconds => correctionConfig != null ? correctionConfig.holdSeconds : 1f;
        float MoveDuration => correctionConfig != null ? correctionConfig.moveDuration : 0.8f;
        bool HighlightDuringReproduce => correctionConfig != null && correctionConfig.highlightDuringReproduce;
        HighlightProfile Profile => highlightConfig != null ? highlightConfig.profile : null;

        Vector3 BodyHome(Transform t) =>
            stepView != null && stepView.TryBodyHome(t, out Vector3 h) ? h : t.localPosition;

        // ─────────────────────── StepChanged → settle hovering, then fly-in / snap ───────────────────────

        void OnStepChanged(StepChanged e)
        {
            SnapExplodedHome(); // navigation collapses the exploded view instantly (the mode stays armed)
            SettleHovering();   // never navigate away from an exploded/hovering build
            if (stepView == null) return;
            _atTopLevelBoundary = e.AtTopLevelBoundary;

            if (e.Advancing && EnableFlyIn)
            {
                // Advancing reveal: rotate the WHOLE model to this step's three-quarter presentation pose
                // FIRST (if it isn't already there), then play the fly-in. (ScheduleAdvanceReveal decides;
                // DispatchAdvanceAnimation is the original dispatch.)
                ScheduleAdvanceReveal(e.Index);
                return;
            }

            // Non-advancing: no fly-in — deterministically place the staged state. A manual Prev ALSO
            // re-orients the model to the target step's three-quarter presentation pose (the SAME pose the
            // forward reveal uses), so stepping backward frames the step just like stepping forward did.
            // The initial sync / model-switch republish (IsInitialSync) never rotates — startup shows the
            // step with no motion — and baseline mode is already excluded (EnableFlyIn is false there).
            StopAutoRotate();

            // Prev / backward nav lands on a NEW current step — make Replay target THIS step's fly-in.
            // Without this, _lastAnim* still describes the step we just left (whose sub-step is now hidden),
            // so ReplayLastAnimation's IsSubStepVisible guard silently no-ops — the reported bug where replay
            // only worked after a reverse (reverse replays through the separate hovering path). Forward nav
            // records this in DispatchAdvanceAnimation; the initial sync deliberately leaves the target None.
            if (!e.Advancing && !e.IsInitialSync)
                RecordReplayTarget(e.Index);

            if (!e.Advancing && !e.IsInitialSync && EnableFlyIn)
                SnapAndRotateToReveal(e.Index);
            else
            {
                SnapSubStepState(e.Index);
                // The initial (un-revealed) sync IS the board-aligned home — snapshot it for real-time positioning.
                if (e.IsInitialSync) CaptureRevealBase();
            }
        }

        // ─────────────────────── Auto-rotate an occluded reveal into view ───────────────────────

        /// <summary>Advancing-reveal entry point. If the new sub-step's destination is occluded by the
        /// already-assembled body (on the build's back relative to the headset), turntable-spin the whole model
        /// so the destination faces the user FIRST, then dispatch the normal fly-in; otherwise dispatch
        /// immediately. A slide stop (an assembled submodel rejoining its parent) is never pre-rotated.</summary>
        void ScheduleAdvanceReveal(int subIndex)
        {
            StopAutoRotate();

            // Settle the build into its correct pre-reveal configuration FIRST (prior pieces at their
            // staging/home spots; any in-flight fly-in snapped home). This makes the occlusion test read true
            // home/staging positions and, when we defer the fly-in behind the spin, keeps the build looking
            // right during the spin. It is exactly what AnimateSubStepStaging/AnimateSlide do at their start,
            // so the dispatch re-runs it idempotently; the flat fly-in overwrites these positions anyway.
            SnapSubStepState(subIndex - 1);

            Transform root = stepView.StepsRootTransform();
            if (root == null || !ResolveRevealTarget(subIndex, root, out Vector3 tgtPos, out Quaternion tgtRot))
            {
                DispatchAdvanceAnimation(subIndex);
                return;
            }

            // Re-orient to this step's reveal pose every time, animating from wherever the model currently is.
            // If it is already there (e.g. a piece at the same angle as the previous one), skip the animation
            // and just play the fly-in.
            if (PoseApproximately(root.localPosition, root.localRotation, tgtPos, tgtRot))
            {
                DispatchAdvanceAnimation(subIndex);
                return;
            }

            // Hold this reveal's new pieces VISIBLE at their fly-in origin while the model re-orients (at the
            // lead-in anchor, or at their authored start offsets riding the model) — never assembled at home
            // (avoids the home-flash the old hide prevented) and never invisible (the old hide read as the
            // pieces stuttering into existence). The dispatch re-teleports them to the same origin within the
            // completion frame, so the hold flows seamlessly into the fly-in.
            _pendingRevealSub = subIndex;
            HoldRevealLeavesVisible(subIndex);
            _autoRotateCo = StartCoroutine(AutoRotateThenAnimate(tgtPos, tgtRot, subIndex));
        }

        /// <summary>Computes the model-root local pose this step should re-orient TO: the fixed 35° three-quarter
        /// bird's-eye — the step's AUTHORED viewpoint when present, else chosen from its new-piece distribution
        /// (see <see cref="TryComputeThreeQuarterTarget"/>). The model root is left at its ORIGINAL live pose so
        /// the caller can animate to the target. Returns false (⇒ play the fly-in/slide with no rotation) when the
        /// three-quarter reveal is disabled, has no per-model body axes, has no headset camera, or the step has
        /// nothing to present (a reveal with no leaves, or a slide with no authored viewpoint).</summary>
        bool ResolveRevealTarget(int subIndex, Transform root, out Vector3 tgtPos, out Quaternion tgtRot)
        {
            tgtPos = root.localPosition; tgtRot = root.localRotation;

            // REAL-TIME positioning owns the orientation — never rotate away from board alignment (positioning
            // wins over the auto-rotate reveal). The fly-in/slide simply plays from the current pose.
            // A GRAB owns it too: never spin the model in the user's hand — the fly-in plays where it is held.
            if (_suppressReveal || _grabHold) return false;

            // Rotate the WHOLE model to a fixed bird's-eye three-quarter (authored viewpoint, else geometric).
            // Slides re-orient too, but ONLY when they carry an authored viewpoint (TryComputeThreeQuarterTarget
            // gates that). When nothing applies, the fly-in/slide simply plays from the current pose (no rotation).
            if (threeQuarterReveal && _revealAxes.IsValid && Camera.main != null
                && TryComputeThreeQuarterTarget(subIndex, root, out tgtPos, out tgtRot))
                return true;

            tgtPos = root.localPosition; tgtRot = root.localRotation;
            return false;
        }

        /// <summary>The world-space combined renderer-bounds centre of one leaf's mesh sub-tree. False for an
        /// empty group (no enabled renderer). Same bounds read the occlusion test uses, for one object.</summary>
        bool TryGetLeafWorldCenter(GameObject g, out Vector3 center)
        {
            center = Vector3.zero;
            Bounds b = default;
            if (!EncapsulateRenderers(g, ref b, false)) return false;
            center = b.center;
            return true;
        }

        /// <summary>FEATURE — the 35° three-quarter presentation reveal. Computes the model-root LOCAL pose
        /// that shows the WHOLE model at a fixed bird's-eye three-quarter. The quarter (+ optional 180° nose-tail
        /// roll) is the step's AUTHORED viewpoint (keyed by node) when present, else the geometric decision from
        /// this step's new-piece distribution (<see cref="_revealAxes"/>). A SLIDE stop adds no new leaves, so it
        /// re-orients ONLY when it has an authored viewpoint (framing around the body it slides INTO). The headset
        /// (Camera.main) fixes "toward the viewer"; the ArUco lowest-plane pin keeps the tilted build seated. Reads
        /// the live transform read-only (rotates to measure the target local pose, then restores). False ⇒ nothing
        /// to present ⇒ the fly-in/slide plays from the current pose with no rotation.</summary>
        bool TryComputeThreeQuarterTarget(int subIndex, Transform root, out Vector3 tgtPos, out Quaternion tgtRot)
        {
            tgtPos = root.localPosition; tgtRot = root.localRotation;

            // Authored viewpoint for THIS step's node (if any). It wins over the geometric decision, and is what
            // lets a SLIDE stop (which adds no new leaves to reason about) re-orient at all.
            AuthoredViewpoint authored = default;
            string node = stepView.SubStepNodeName(subIndex);
            bool hasAuthored = !string.IsNullOrEmpty(node) && _viewpoints.TryGetValue(node, out authored);
            bool isSlide = stepView.IsSlideStop(subIndex);

            // New pieces of this step → centroids in the model's LOCAL frame (empty for a slide stop). Pose-
            // invariant: the local coords of a world bounds centre are the same whatever pose the root holds.
            _localCentroidBuf.Clear();
            foreach (GameObject g in stepView.SubStepLeaves(subIndex))
                if (g != null && TryGetLeafWorldCenter(g, out Vector3 wc))
                    _localCentroidBuf.Add(root.InverseTransformPoint(wc));

            // Pivot the model frames around, + a body reference for the geometric decision.
            Vector3 pivotWorld, bodyLocal; float worldRadius;
            if (isSlide)
            {
                // A slide adds no new leaves — only an authored viewpoint can re-orient it. Frame around the body
                // it slides INTO (exclude the submodel itself: it sits at its external staging spot, which would
                // drag the pivot far off the model).
                if (!hasAuthored) return false;
                if (!TryGetSettledBodyCenter(subIndex, out pivotWorld, out worldRadius)) return false;
                bodyLocal = root.InverseTransformPoint(pivotWorld);
            }
            else if (_localCentroidBuf.Count == 0)
            {
                return false;   // a reveal with nothing renderable — nothing to present
            }
            else if (TryGetBodyCenter(subIndex, out pivotWorld, out worldRadius))
            {
                bodyLocal = root.InverseTransformPoint(pivotWorld);
            }
            else
            {
                Vector3 sum = Vector3.zero;
                foreach (Vector3 v in _localCentroidBuf) sum += v;
                bodyLocal = sum / _localCentroidBuf.Count;
                pivotWorld = root.TransformPoint(bodyLocal);
                worldRadius = 0f;
                foreach (Vector3 v in _localCentroidBuf)
                    worldRadius = Mathf.Max(worldRadius, root.TransformVector(v - bodyLocal).magnitude);
            }

            // Decision: authored viewpoint wins; otherwise geometric (needs the new leaves gathered above).
            RevealOrientation.Choice choice;
            if (hasAuthored)
            {
                choice = authored.choice;
            }
            else
            {
                float lossy = Mathf.Max(1e-6f, Mathf.Abs(root.lossyScale.x));
                float localRadius = Mathf.Max(1e-4f, worldRadius / lossy);
                choice = RevealOrientation.Choose(_localCentroidBuf, bodyLocal, _revealAxes,
                                                  threeQuarterSideFraction * localRadius,
                                                  threeQuarterSideFraction * 0.5f * localRadius,
                                                  threeQuarterBottomUpFlip);   // toggle gates the GEOMETRIC flip only
            }
            // (An AUTHORED '+Flip' token is explicit user intent — it is NOT gated by threeQuarterBottomUpFlip.)

            // Target world rotation → rotate the model about the pivot (so it stays framed) → read back the LOCAL
            // pose the reveal animates to. Restore the live pose so the spin starts from where it is.
            Vector3 camDirWorld = Camera.main.transform.position - pivotWorld;
            if (camDirWorld.sqrMagnitude < 1e-8f) return false;   // headset on the pivot — undefined
            // Per-step angle fine-tuning (ViewpointConfig entries only — the raw table and the geometric
            // decision use the global angles verbatim). Yaw stays in [0,90] so the blend never leaves the corner.
            float pitchDeg = threeQuarterPitchDeg + (hasAuthored ? authored.pitchOffsetDeg : 0f);
            float yawDeg = Mathf.Clamp(threeQuarterYawDeg + (hasAuthored ? authored.yawOffsetDeg : 0f), 0f, 90f);
            Quaternion targetWorld = RevealOrientation.TargetWorldRotation(
                choice, _revealAxes, camDirWorld, Vector3.up, pitchDeg, yawDeg);

            Quaternion liveRot = root.rotation; Vector3 livePos = root.position;
            Quaternion deltaWorld = targetWorld * Quaternion.Inverse(liveRot);
            root.rotation = targetWorld;
            root.position = pivotWorld + deltaWorld * (livePos - pivotWorld);
            tgtPos = root.localPosition; tgtRot = root.localRotation;
            root.rotation = liveRot; root.position = livePos;     // restore — no net transform change this frame

            DebugLog.Log($"[ThreeQuarter] sub={subIndex} node={node} {(isSlide ? "SLIDE " : "")}quarter={choice.quarter} " +
                         $"flip={choice.flipBottomUp}{(hasAuthored ? " (authored)" : "")}");
            return true;
        }

        /// <summary>World renderer-bounds centre + horizontal radius of the assembled body a slide feeds INTO:
        /// every revealed leaf before <paramref name="subIndex"/> EXCEPT those under the sliding boundary (that
        /// submodel sits at its external staging spot, so including it would drag the pivot far off the model).
        /// False when nothing is settled yet.</summary>
        bool TryGetSettledBodyCenter(int subIndex, out Vector3 center, out float horizRadius)
        {
            center = Vector3.zero; horizRadius = 0f;
            StepView.Boundary[] slides = stepView.SlideBoundariesAt(subIndex);   // exclude EVERY submodel sliding here
            bool any = false; Bounds b = default;
            for (int i = 0; i < subIndex; i++)
                foreach (GameObject g in stepView.SubStepLeaves(i))
                {
                    if (g == null) continue;
                    bool underSlide = false;
                    foreach (StepView.Boundary sb in slides)
                        if (sb != null && sb.Node != null && g.transform.IsChildOf(sb.Node)) { underSlide = true; break; }
                    if (underSlide) continue;   // sits at its external staging spot — would drag the pivot off-model
                    any = EncapsulateRenderers(g, ref b, any);
                }
            if (!any) return false;
            center = b.center;
            horizRadius = new Vector2(b.extents.x, b.extents.z).magnitude;
            return true;
        }

        /// <summary>The original advancing-fly-in dispatch (flat straight-to-home, submodel external staging,
        /// or rigid slide) plus the replay bookkeeping. Called directly when no reveal rotation is needed, or by
        /// <see cref="AutoRotateThenAnimate"/> once the rotation finishes.</summary>
        void DispatchAdvanceAnimation(int subIndex, bool afterSpin = false)
        {
            if (stepView == null) return;
            // The reveal spin is deferred, so re-check the gate it passed at schedule time: baseline could have
            // been toggled on, or the fly-in config swapped, while the spin was running. If so, leave the build
            // in its settled state (EndPendingReveal already restored the held pieces to their settled poses).
            if (_baseline || !EnableFlyIn) return;

            if (stepView.IsSlideStop(subIndex))
            {
                // A dedicated SLIDE trigger: rigidly slide the assembled boundary into its parent.
                AnimateSlide(subIndex, "flyin");
                _lastAnimKind = LastAnimKind.SubmodelFlyIn;
                _lastAnimSubIndex = subIndex;
            }
            else if (stepView.SubStepBoundaries(subIndex).Length == 0)
            {
                // Flat reveal → original straight-to-home fly-in (preserves lead-in + timing + replay).
                // afterSpin: the reveal spin (with the pieces held visible at their origin) already gave the
                // step its entry beat — skip the entryDelay hover so the two pauses don't stack.
                List<GameObject> pieces = new List<GameObject>(stepView.SubStepLeaves(subIndex));
                if (pieces.Count > 0)
                {
                    AnimateFlyIn(pieces, subIndex, "flyin", skipEntryHold: afterSpin);
                    _lastAnimKind = LastAnimKind.FlyIn;
                    _lastFlyInPieces = pieces;
                    _lastAnimSubIndex = subIndex;
                }
            }
            else
            {
                // Submodel reveal → fly this sub-step's pieces into the external staging spot (the slide into
                // the body is a separate trigger).
                AnimateSubStepStaging(subIndex, "flyin", skipEntryHold: afterSpin);
                _lastAnimKind = LastAnimKind.SubmodelFlyIn;
                _lastAnimSubIndex = subIndex;
            }
        }

        /// <summary>Record the replay target for a NON-advancing landing (Prev / backward jump) so a subsequent
        /// Replay re-plays the step you LANDED on, not the one you left (whose sub-step is now hidden, which
        /// makes ReplayLastAnimation's IsSubStepVisible guard no-op). Mirrors <see cref="DispatchAdvanceAnimation"/>'s
        /// kind decision but starts NO animation — it only sets <c>_lastAnim*</c>. A flat step with no leaves
        /// leaves the previous target untouched (there is nothing to fly in there anyway).</summary>
        void RecordReplayTarget(int subIndex)
        {
            if (stepView == null) return;
            if (stepView.IsSlideStop(subIndex))
            {
                _lastAnimKind = LastAnimKind.SubmodelFlyIn;
                _lastAnimSubIndex = subIndex;
            }
            else if (stepView.SubStepBoundaries(subIndex).Length == 0)
            {
                List<GameObject> pieces = new List<GameObject>(stepView.SubStepLeaves(subIndex));
                if (pieces.Count == 0) return;   // nothing to fly in here — keep the prior replay target
                _lastAnimKind = LastAnimKind.FlyIn;
                _lastFlyInPieces = pieces;
                _lastAnimSubIndex = subIndex;
            }
            else
            {
                _lastAnimKind = LastAnimKind.SubmodelFlyIn;
                _lastAnimSubIndex = subIndex;
            }
        }

        IEnumerator AutoRotateThenAnimate(Vector3 tgtPos, Quaternion tgtRot, int subIndex)
        {
            yield return AutoRotateRoutine(tgtPos, tgtRot);
            _autoRotateCo = null;
            // Restore the held pieces' settled poses; the dispatch re-teleports them to the same fly-in origin
            // within THIS frame, so the hold flows seamlessly into the fly-in (no flash, no jump).
            EndPendingReveal();
            DispatchAdvanceAnimation(subIndex, afterSpin: true);
        }

        /// <summary>Prev / backward-nav presentation: re-orient the WHOLE model to the target step's
        /// three-quarter bird's-eye — the SAME pose a forward reveal uses — while snapping the pieces into
        /// place with NO fly-in (going back removes pieces, it doesn't fly them in). The reveal pose is decided
        /// from the step's new pieces at BODY HOME (mirroring <see cref="ScheduleAdvanceReveal"/>, which decides
        /// before the pieces leave for their staging spots), then the actual staged state is snapped and the
        /// model eased to the pose. Nothing is hidden — the pieces stay visible the whole rotation. Falls back
        /// to a plain snap when the step has no reveal target or the model is already at that pose. Caller must
        /// have called <see cref="StopAutoRotate"/> first.</summary>
        void SnapAndRotateToReveal(int subIndex)
        {
            Transform root = stepView.StepsRootTransform();
            Vector3 tgtPos = default; Quaternion tgtRot = default;
            bool hasTarget = false;

            if (root != null)
            {
                // Pre-reveal state: this step's new leaves at body home, the prior body at its residual —
                // exactly what the forward reveal reads, so Prev picks the identical three-quarter.
                SnapSubStepState(subIndex - 1);
                hasTarget = ResolveRevealTarget(subIndex, root, out tgtPos, out tgtRot)
                            && !PoseApproximately(root.localPosition, root.localRotation, tgtPos, tgtRot);
            }

            SnapSubStepState(subIndex);   // final visible state (pieces at their residual positions, no fly-in)

            if (hasTarget)
                _autoRotateCo = StartCoroutine(AutoRotateOnly(tgtPos, tgtRot));
        }

        /// <summary>Eases the model to a reveal pose with NO fly-in afterward (the Prev/backward path). The
        /// forward path uses <see cref="AutoRotateThenAnimate"/>, which dispatches the fly-in on completion.</summary>
        IEnumerator AutoRotateOnly(Vector3 tgtPos, Quaternion tgtRot)
        {
            yield return AutoRotateRoutine(tgtPos, tgtRot);
            _autoRotateCo = null;
        }

        /// <summary>Eases the whole model from its current local pose to <paramref name="tgtPos"/>/
        /// <paramref name="tgtRot"/> over <see cref="autoRotateDuration"/>, ease-out. VERTICAL (local Y) is
        /// intentionally KEPT at the model's current base height: the reveal is a rotate-in-place, and the
        /// lowest-plane pin that used to own Y has been abolished, so writing the pivot-rotated tgtPos.y here
        /// would translate the model off its seated height with nothing to correct it. Keeping the live Y makes
        /// the model rotate/tilt in place at a stable height. (CompleteSpin mirrors this on an interrupt.)</summary>
        IEnumerator AutoRotateRoutine(Vector3 tgtPos, Quaternion tgtRot)
        {
            Transform root = stepView != null ? stepView.StepsRootTransform() : null;
            if (root == null) yield break;

            // Record the destination so an interrupt can snap straight to it (a clean reveal pose, no skew).
            _spinRoot = root;
            _spinTargetLocalPos = tgtPos;
            _spinTargetLocalRot = tgtRot;

            Vector3 startPos = root.localPosition;
            Quaternion startRot = root.localRotation;

            float dur = Mathf.Max(0.0001f, autoRotateDuration);
            float elapsed = 0f;
            while (elapsed < dur)
            {
                elapsed += Time.deltaTime;
                float p = Mathf.Clamp01(elapsed / dur);
                p = 1f - (1f - p) * (1f - p);   // ease-out quad (matches the fly-in)
                Vector3 pos = Vector3.LerpUnclamped(startPos, tgtPos, p);
                pos.y = root.localPosition.y;   // keep base vertical (see summary) — rotate in place, no pin to reclaim Y
                root.localPosition = pos;
                root.localRotation = Quaternion.SlerpUnclamped(startRot, tgtRot, p);
                PinRevealHoldToAnchor();   // anchor-held reveal pieces stay AT the world-fixed lead-in point
                yield return null;
            }
            Vector3 endPos = tgtPos; endPos.y = root.localPosition.y;
            root.localPosition = endPos;
            root.localRotation = tgtRot;
            _spinRoot = null;   // completed normally
        }

        /// <param name="completeSpin">Default true: an interrupted spin snaps to its reveal target (clean pose).
        /// The GRAB path passes false — snapping would twist the model in the user's hand, so it freezes at the
        /// current (slerp-clean) angle instead.</param>
        void StopAutoRotate(bool completeSpin = true)
        {
            if (_autoRotateCo != null)
            {
                StopCoroutine(_autoRotateCo);
                _autoRotateCo = null;
                if (completeSpin) CompleteSpin();   // land on the reveal target so an interrupted reveal leaves a clean pose, not skew
                else _spinRoot = null;              // grab interrupt: keep the current angle (the hand owns the pose now)
            }
            EndPendingReveal();   // a cancelled spin must settle whatever it held (restores the recorded poses)
        }

        /// <summary>Snap the model root straight to the in-flight spin's destination when the spin is cancelled
        /// mid-flight, so the build is left at the intended (clean) reveal pose rather than a half-finished angle.
        /// No-op once the spin has completed (the routine nulls <see cref="_spinRoot"/>).</summary>
        void CompleteSpin()
        {
            if (_spinRoot == null) return;
            // Keep the live (base) Y — same as AutoRotateRoutine's per-frame/end handling — so an INTERRUPTED
            // reveal lands at the exact height a COMPLETED one would (there is no lowest-plane pin to reconcile a
            // difference now that it's abolished; snapping the pivot-rotated tgtPos.y would jump the model).
            Vector3 pos = _spinTargetLocalPos;
            pos.y = _spinRoot.localPosition.y;
            _spinRoot.localPosition = pos;
            _spinRoot.localRotation = _spinTargetLocalRot;
            _spinRoot = null;
        }

        static bool PoseApproximately(Vector3 aPos, Quaternion aRot, Vector3 bPos, Quaternion bRot) =>
            (aPos - bPos).sqrMagnitude < 1e-8f && Quaternion.Angle(aRot, bRot) < 0.5f;

        /// <summary>End the reveal hold: restore the held pieces to their recorded SETTLED poses (body home /
        /// residual, as SnapSubStepState left them before the hold moved them to their fly-in origin). Idempotent
        /// (-1 = none). On the spin's NORMAL completion the dispatch re-teleports them to the same origin within
        /// the same frame (no visible flash); on every CANCELLATION path (grab, verify reply, baseline toggle,
        /// model switch — all via StopAutoRotate) this leaves the build settled, which verify-reproduce relies on
        /// (it reads live poses as homes).</summary>
        void EndPendingReveal()
        {
            if (_pendingRevealSub < 0) return;
            foreach (HomePose hp in _revealHoldPieces)
                if (hp.t != null) { hp.t.localPosition = hp.pos; hp.t.localRotation = hp.rot; }
            _revealHoldPieces.Clear();
            _revealHoldAtAnchor = false;
            _pendingRevealSub = -1;
        }

        /// <summary>Place the reveal's new pieces at their FLY-IN ORIGIN, visible, for the duration of the spin —
        /// mirroring where the dispatched animation will start them: the lead-in anchor for a flat reveal with
        /// lead-in on (world point — re-pinned every spin frame by <see cref="PinRevealHoldToAnchor"/>), else the
        /// authored start offsets (model-local — they ride the rotation). A slide stop presents no new leaves, so
        /// nothing is held. Settled poses are recorded first for <see cref="EndPendingReveal"/> to restore.</summary>
        void HoldRevealLeavesVisible(int subIndex)
        {
            _revealHoldPieces.Clear();
            _revealHoldAtAnchor = false;
            if (stepView == null || stepView.IsSlideStop(subIndex)) return;
            Transform stepFrame = stepView.StepTransform(stepView.SubStepTopLevel(subIndex));

            if (stepView.SubStepBoundaries(subIndex).Length == 0)
            {
                // Flat reveal — mirrors FlyInRoutine's start math (raw authored offset / lead-in point).
                bool anchor = leadInFromPoint && flyInLeadInPoint != null;
                _revealHoldAtAnchor = anchor;
                foreach (GameObject g in stepView.SubStepLeaves(subIndex))
                {
                    if (g == null) continue;
                    Transform t = g.transform;
                    _revealHoldPieces.Add(new HomePose(t, t.localPosition, t.localRotation));
                    if (anchor) t.position = flyInLeadInPoint.position;
                    else t.localPosition = BodyHome(t) + StepToLeafLocal(t, stepFrame, PartialOffset(t, subIndex))
                                           + ResolveOffset(g.name);
                }
            }
            else
            {
                // Submodel staging reveal — mirrors SubStepStagingRoutine's start math.
                foreach (StepView.SubStep.Part part in stepView.SubStepParts(subIndex))
                {
                    Vector3 staging = ResidualStaging(part.Chain, subIndex);
                    foreach (GameObject g in part.Leaves)
                    {
                        if (g == null) continue;
                        Transform t = g.transform;
                        Vector3 home = BodyHome(t);
                        Vector3 stagedHome = home + StepToLeafLocal(t, stepFrame, staging + PartialOffset(t, subIndex));
                        _revealHoldPieces.Add(new HomePose(t, t.localPosition, t.localRotation));
                        t.localPosition = stagedHome + StepToLeafLocal(t, stepFrame, ResolveOffset(g.name));
                    }
                }
            }
        }

        /// <summary>Keep anchor-held pieces AT the (world-fixed) lead-in point while the model rotates under
        /// them — called every spin frame. No-op for model-local holds (they ride the rotation by parenting).</summary>
        void PinRevealHoldToAnchor()
        {
            if (!_revealHoldAtAnchor || flyInLeadInPoint == null) return;
            foreach (HomePose hp in _revealHoldPieces)
                if (hp.t != null) hp.t.position = flyInLeadInPoint.position;
        }

        /// <summary>Combined world Renderer-bounds centre of the body assembled BEFORE <paramref name="subIndex"/>
        /// (every revealed leaf in earlier sub-steps) and its horizontal radius. False when nothing is placed
        /// yet — there is no body to occlude the reveal.</summary>
        bool TryGetBodyCenter(int subIndex, out Vector3 center, out float horizRadius)
        {
            center = Vector3.zero; horizRadius = 0f;
            bool any = false; Bounds b = default;
            for (int i = 0; i < subIndex; i++)
                foreach (GameObject g in stepView.SubStepLeaves(i))
                    any = EncapsulateRenderers(g, ref b, any);
            if (!any) return false;
            center = b.center;
            horizRadius = new Vector2(b.extents.x, b.extents.z).magnitude;
            return true;
        }

        /// <summary>Encapsulates every enabled Renderer under an active <paramref name="g"/> into
        /// <paramref name="b"/>; returns the running 'has any bounds yet' flag.</summary>
        bool EncapsulateRenderers(GameObject g, ref Bounds b, bool any)
        {
            if (g == null || !g.activeInHierarchy) return any;
            g.transform.GetComponentsInChildren(false, _rendererBuf);   // List overload lives on Component
            foreach (Renderer r in _rendererBuf)
            {
                if (r == null || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return any;
        }

        // ─────────────────────── Animation-exposure facts (study manipulation check) ───────────────────────

        /// <summary>Open a guidance-animation window: publish <see cref="FlyInStarted"/> and remember it so the
        /// matching <see cref="FlyInFinished"/> carries the same step/kind/count. A window still open here means
        /// its animation was superseded without passing a Stop — close it as interrupted first.</summary>
        void BeginAnimWindow(string kind, int subIndex, int pieceCount)
        {
            EndAnimWindow(false);
            _animWindowKind = kind;
            _animWindowSub = subIndex;
            _animWindowPieces = pieceCount;
            _bus?.Publish(new FlyInStarted(subIndex, kind, pieceCount));
        }

        /// <summary>Close the open window (no-op when none): completed=true from the routine's own last line,
        /// false from the Stop paths, where the pieces were snapped instead of landing.</summary>
        void EndAnimWindow(bool completed)
        {
            if (_animWindowKind == null) return;
            string kind = _animWindowKind;
            _animWindowKind = null;
            _bus?.Publish(new FlyInFinished(_animWindowSub, kind, _animWindowPieces, completed));
            // A forward guidance animation that LANDED (not replay, not interrupted) may auto-chain into the
            // following slide/attach stop — the designer toggle on the fly-in config — and may seat any
            // partially-inserted pieces whose trigger is this stop.
            if (completed && kind == "flyin")
            {
                MaybeAutoAdvanceIntoSlide(_animWindowSub);
                MaybeSeatPartials(_animWindowSub);
            }
        }

        // ─────────────────────── Slide auto-play (FlyInConfig.autoPlaySlide) ───────────────────────

        Coroutine _autoSlideCo;

        /// <summary>When the fly-in that just finished sits directly before a SLIDE stop and
        /// <see cref="FlyInConfig.autoPlaySlide"/> is on, advance into that stop automatically after the
        /// configured delay (chains through consecutive slide stops — each slide's own completion re-enters
        /// here). All gates are re-checked when the delay fires, so a manual navigation, baseline toggle or
        /// config swap during the delay simply cancels the auto-advance.</summary>
        void MaybeAutoAdvanceIntoSlide(int finishedSub)
        {
            if (flyInConfig == null || _baseline || !EnableFlyIn) return;
            if (stepView == null || stepView.CurrentIndex != finishedSub) return;
            int next = finishedSub + 1;
            if (next >= stepView.SubStepCount || !AutoSlideAllowed(next)) return;
            if (_autoSlideCo != null) StopCoroutine(_autoSlideCo);
            _autoSlideCo = StartCoroutine(AutoSlideRoutine(finishedSub));
        }

        IEnumerator AutoSlideRoutine(int finishedSub)
        {
            float delay = flyInConfig != null ? Mathf.Max(0f, flyInConfig.autoPlaySlideDelay) : 0f;
            if (delay > 0f) yield return new WaitForSeconds(delay);
            _autoSlideCo = null;
            if (flyInConfig == null || _baseline || !EnableFlyIn) yield break;
            if (stepView == null || stepView.CurrentIndex != finishedSub) yield break;   // user navigated meanwhile
            int next = finishedSub + 1;
            if (next >= stepView.SubStepCount || !AutoSlideAllowed(next)) yield break;
            DebugLog.Log($"[AutoSlide] sub {finishedSub} landed → auto-advancing into slide stop {next}");
            _bus?.Publish(new NextStepCommand());
        }

        /// <summary>True when nav stop <paramref name="subIndex"/> is a SLIDE stop whose EVERY sliding
        /// boundary allows auto-play (per-submodel Auto Slide, falling back to the config's global toggle) —
        /// in a combined attach stop a single Off blocks the whole stop (it still plays on manual advance).</summary>
        bool AutoSlideAllowed(int subIndex)
        {
            if (!stepView.IsSlideStop(subIndex)) return false;
            StepView.Boundary[] sliding = stepView.SlideBoundariesAt(subIndex);
            if (sliding == null || sliding.Length == 0) return flyInConfig.autoPlaySlide;
            foreach (StepView.Boundary b in sliding)
                if (b == null || !flyInConfig.AutoSlideEnabled(b.GroupName)) return false;
            return true;
        }

        void BeginCorrectionWindow(int stepIndex, int pieceCount)
        {
            EndCorrectionWindow(false);
            _correctionStep = stepIndex;
            _correctionPieces = pieceCount;
            _correctionRemaining = pieceCount;
            _bus?.Publish(new CorrectionStarted(stepIndex, pieceCount));
        }

        void EndCorrectionWindow(bool completed)
        {
            if (_correctionRemaining <= 0) return;
            _correctionRemaining = 0;
            _bus?.Publish(new CorrectionFinished(_correctionStep, _correctionPieces, completed));
        }

        /// <summary>One ReproduceRoutine landed its piece — the batch's window completes when the LAST one does.
        /// A stale routine (superseded batch, never stopped) fails the id check and counts toward nothing.</summary>
        void OnReproducePieceLanded(int batch)
        {
            if (batch != _correctionBatch || _correctionRemaining <= 0) return;
            if (--_correctionRemaining == 0)
                _bus?.Publish(new CorrectionFinished(_correctionStep, _correctionPieces, completed: true));
        }

        // ─────────────────────── Flat fly-in ───────────────────────

        void AnimateFlyIn(List<GameObject> pieces, int subIndex, string kind, bool skipEntryHold = false)
        {
            StopFlyIn();
            if (pieces == null || pieces.Count == 0) return;
            _flyInCo = StartCoroutine(FlyInRoutine(pieces, subIndex, kind, skipEntryHold));
        }

        void StopFlyIn()
        {
            if (_seatCo != null) { StopCoroutine(_seatCo); _seatCo = null; }   // a snap will place partials deterministically
            if (_flyInCo != null) { StopCoroutine(_flyInCo); _flyInCo = null; EndAnimWindow(false); }
            foreach (HomePose hp in _flyInPieces)
                if (hp.t != null) { hp.t.localPosition = hp.pos; hp.t.localRotation = hp.rot; }
            _flyInPieces.Clear();
        }

        IEnumerator FlyInRoutine(List<GameObject> pieces, int subIndex, string kind, bool skipEntryHold = false)
        {
            var starts = new List<Vector3>(pieces.Count);
            var targets = new List<Vector3>(pieces.Count);
            var moving = new List<Transform>(pieces.Count);
            for (int i = 0; i < pieces.Count; i++)
            {
                if (pieces[i] == null) continue;
                Transform t = pieces[i].transform;
                Transform stepFrame = stepView.StepTransform(stepView.SubStepTopLevel(subIndex));
                // A partially-inserted piece lands OUT of its final pose (it seats at its later trigger stop).
                Vector3 target = BodyHome(t) + StepToLeafLocal(t, stepFrame, PartialOffset(t, subIndex));
                Vector3 start = target + ResolveOffset(pieces[i].name);   // authored fly-in start (per-piece dir)
                moving.Add(t); starts.Add(start); targets.Add(target);
                _flyInPieces.Add(new HomePose(t, target, t.localRotation));   // snap-home target = (partial) body home
            }
            if (moving.Count == 0) { _flyInCo = null; yield break; }
            BeginAnimWindow(kind, subIndex, moving.Count);

            // REPLAY is a two-beat action: the landed pieces first fly OUT from home to their authored start
            // ("reverse"), then fly back IN — a pull-out + re-place, never an instant teleport. Skips the
            // popup lead-in (the pieces are already in the build, not in the tray). The out beat moves ALL
            // pieces TOGETHER (no stagger), then holds one stagger interval before the staggered rebuild.
            if (kind == "replay")
            {
                yield return MoveSet(moving, targets, starts, reverseStagger: false, staggerOverride: 0f);
                float hold = ReplayHold(Stagger);
                if (hold > 0f) yield return new WaitForSeconds(hold);
            }
            // Optional lead-in: travel from a world point (the piece-list popup) to the authored fly-in start.
            else if (leadInFromPoint && flyInLeadInPoint != null)
            {
                Vector3 originWorld = flyInLeadInPoint.position;
                var leadStarts = new List<Vector3>(moving.Count);
                for (int i = 0; i < moving.Count; i++)
                {
                    Transform parent = moving[i].parent;
                    Vector3 leadLocal = parent != null ? parent.InverseTransformPoint(originWorld) : originWorld;
                    leadStarts.Add(leadLocal);
                    moving[i].localPosition = leadLocal;
                }
                // Step-entry hover (pieces wait at the lead-in point before travelling). Skipped after a
                // reveal spin — the spin already held them visible there for its duration.
                if (kind == "flyin" && !skipEntryHold && EntryDelay > 0f) yield return new WaitForSeconds(EntryDelay);
                yield return MoveSet(moving, leadStarts, starts, reverseStagger: false,
                                     staggerOverride: flyInLeadInStagger, durationOverride: flyInLeadInDuration);
            }
            else
            {
                for (int i = 0; i < moving.Count; i++) moving[i].localPosition = starts[i];
                // Step-entry hover: the new pieces sit at their authored start offsets for a beat before
                // flying in — so entering a step reads as "pieces appear, pause, assemble". Skipped after a
                // reveal spin (the spin already gave the beat, pieces held visible at these offsets).
                if (kind == "flyin" && !skipEntryHold && EntryDelay > 0f) yield return new WaitForSeconds(EntryDelay);
            }

            yield return MoveSet(moving, starts, targets, reverseStagger: false);

            _flyInPieces.Clear();
            _flyInCo = null;
            EndAnimWindow(true);
        }

        /// <summary>Wire the fly-in lead-in at runtime (e.g. to the piece-list 3D-preview anchor). Pass a null
        /// point to disable. Equivalent to the serialized fields, for code-driven setup.</summary>
        public void SetFlyInLeadIn(Transform point, bool enabled)
        {
            flyInLeadInPoint = point;
            leadInFromPoint = enabled;
        }

        /// <summary>Eases a set of pieces from starts to targets with the shared fly-in timing (per-piece
        /// stagger delay, ease-out). reverseStagger makes the LAST piece move first (used by reverse).
        /// staggerOverride / durationOverride (when >= 0) replace the config's stagger/duration — the staging
        /// fly-in uses them for its assembly (small stagger) and rigid slides (zero stagger, own duration).
        /// startDelays (when non-null) gives EACH piece its own start delay directly, overriding the uniform
        /// per-index stagger — the combined submodel slide uses it so all leaves of one submodel share a delay
        /// (move rigidly together) while different submodels are offset from each other.</summary>
        IEnumerator MoveSet(List<Transform> moving, List<Vector3> starts, List<Vector3> targets, bool reverseStagger,
                            float staggerOverride = -1f, float durationOverride = -1f, IReadOnlyList<float> startDelays = null)
        {
            int n = moving.Count;
            float duration = durationOverride >= 0f ? durationOverride : Duration;
            float stagger = Mathf.Max(0f, staggerOverride >= 0f ? staggerOverride : Stagger);
            float maxDelay = 0f;
            if (startDelays != null) { for (int i = 0; i < n; i++) if (startDelays[i] > maxDelay) maxDelay = startDelays[i]; }
            else maxDelay = (n - 1) * stagger;
            float total = maxDelay + Mathf.Max(0.0001f, duration);

            float elapsed = 0f;
            while (elapsed < total)
            {
                elapsed += Time.deltaTime;
                for (int i = 0; i < n; i++)
                {
                    if (moving[i] == null) continue;
                    float delay = startDelays != null ? startDelays[i] : (reverseStagger ? (n - 1 - i) : i) * stagger;
                    float local = elapsed - delay;
                    if (local <= 0f) continue;
                    float p = Mathf.Clamp01(local / Mathf.Max(0.0001f, duration));
                    p = 1f - (1f - p) * (1f - p);   // ease-out quad
                    moving[i].localPosition = Vector3.LerpUnclamped(starts[i], targets[i], p);
                }
                yield return null;
            }
            for (int i = 0; i < n; i++) if (moving[i] != null) moving[i].localPosition = targets[i];
        }

        // ─────────────────────── Per-sub-step external-staging assembly ───────────────────────

        void AnimateSubStepStaging(int subIndex, string kind, bool skipEntryHold = false)
        {
            // Settle the PRIOR sub-step's state deterministically (also stops any in-flight fly-in) so that
            // advancing faster than a staging animation completes can't leave an interrupted sub-step's pieces
            // snapped to body home instead of their staging spot — they're placed at residual(subIndex-1),
            // exactly where the cascade slide expects to find them.
            SnapSubStepState(subIndex - 1);
            ApplyFlipStates(subIndex);   // entering a flip boundary's FIRST stop: pose its node before targets
            _flyInCo = StartCoroutine(SubStepStagingRoutine(subIndex, kind, skipEntryHold));
        }

        IEnumerator SubStepStagingRoutine(int subIndex, string kind, bool skipEntryHold = false)
        {
            Transform stepFrame = stepView.StepTransform(stepView.SubStepTopLevel(subIndex));
            IReadOnlyList<StepView.SubStep.Part> parts = stepView.SubStepParts(subIndex);

            int count = 0;
            foreach (StepView.SubStep.Part p in parts)
                foreach (GameObject g in p.Leaves) if (g != null) count++;
            if (count > 0) BeginAnimWindow(kind, subIndex, count);

            // Fly this reveal's new leaves from their authored direction into the FULL staging spot (no ancestor
            // boundary has slid yet — every slide is its own later trigger). residual at this reveal == full.
            // PER PART: a lockstep stop stages each sibling's leaves under its OWN boundary chain, all parts
            // streaming concurrently (each part's pieces staggered within the part, parts in unison).
            var moving = new List<Transform>();
            var starts = new List<Vector3>();
            var targets = new List<Vector3>();
            var delays = new List<float>();
            foreach (StepView.SubStep.Part part in parts)
            {
                Vector3 staging = ResidualStaging(part.Chain, subIndex);
                int idx = 0;
                foreach (GameObject g in part.Leaves)
                {
                    if (g == null) continue;
                    Transform t = g.transform;
                    Vector3 home = BodyHome(t);
                    Vector3 stagedHome = home + StepToLeafLocal(t, stepFrame, staging + PartialOffset(t, subIndex));
                    Vector3 start = stagedHome + StepToLeafLocal(t, stepFrame, ResolveOffset(g.name));
                    if (kind != "replay") t.localPosition = start;   // replay tweens OUT instead (below)
                    moving.Add(t); starts.Add(start); targets.Add(stagedHome);
                    delays.Add(idx++ * SubmodelLeafStagger);
                    _flyInPieces.Add(new HomePose(t, home, t.localRotation));   // snap-home target = BODY home
                }
            }
            if (moving.Count > 0)
            {
                // REPLAY two-beat: the staged pieces first fly OUT to their authored starts ("reverse"),
                // then back in — instead of teleporting out (see FlyInRoutine's replay beat). The out beat
                // moves ALL leaves TOGETHER (no per-piece delays), then holds one stagger interval.
                if (kind == "replay")
                {
                    yield return MoveSet(moving, targets, starts, reverseStagger: false,
                                         staggerOverride: 0f, durationOverride: SubmodelLeafDuration);
                    float hold = ReplayHold(SubmodelLeafStagger);
                    if (hold > 0f) yield return new WaitForSeconds(hold);
                }
                // Step-entry hover (see FlyInRoutine): the staged pieces sit at their start offsets a beat
                // before assembling at the staging spot. Skipped after a reveal spin (the spin held them there).
                else if (kind == "flyin" && !skipEntryHold && EntryDelay > 0f) yield return new WaitForSeconds(EntryDelay);
                yield return MoveSet(moving, starts, targets, reverseStagger: false,
                                     staggerOverride: 0f, durationOverride: SubmodelLeafDuration, startDelays: delays);
            }

            _flyInPieces.Clear();   // leaves are parked at staging until this boundary's slide trigger
            _flyInCo = null;
            EndAnimWindow(true);
        }

        // ─────────────────────── Slide-into-parent (its own trigger) ───────────────────────

        void AnimateSlide(int subIndex, string kind)
        {
            // Forward: settle the PRE-slide state (boundary still out) and slide it in. REPLAY: the boundary
            // has already slid — settle the CURRENT (slid-in) state instead, and SlideRoutine animates it
            // back OUT first (an animated reverse beat, not the forward path's teleport-out).
            SnapSubStepState(kind == "replay" ? subIndex : subIndex - 1);
            _flyInCo = StartCoroutine(SlideRoutine(subIndex, kind));
        }

        /// <summary>Rigidly slides the assembled boundaries of this slide stop into their parent: every revealed
        /// leaf under a sliding boundary moves from its residual at <c>subIndex-1</c> (boundary still out) to its
        /// residual at <c>subIndex</c> (boundary's offset removed). Per-leaf residual handles nested boundaries
        /// that have already slid in. When a passive container attaches SEVERAL sibling submodels here, they slide
        /// one after another (each rigid, offset by <see cref="SubmodelSlideStagger"/>) — a single trigger, like a
        /// flat step's multiple root pieces flying in in sequence.</summary>
        IEnumerator SlideRoutine(int subIndex, string kind)
        {
            StepView.Boundary[] slides = stepView.SlideBoundariesAt(subIndex);
            if (slides == null || slides.Length == 0) { _flyInCo = null; yield break; }
            Transform stepFrame = stepView.StepTransform(stepView.SubStepTopLevel(subIndex));

            // Order each sliding boundary (for the sequential stagger) and find the earliest reveal stop to sweep
            // from. Boundaries share the same SlideStopIndex, so their reveal-stop ranges overlap in index space —
            // we sweep the union ONCE and attribute each stop's leaves to the sliding boundary in their ancestor
            // chain (they're disjoint subtrees, so exactly one matches), which also picks the stagger slot.
            var order = new Dictionary<StepView.Boundary, int>(slides.Length);
            int minFirst = int.MaxValue;
            for (int j = 0; j < slides.Length; j++)
            {
                if (slides[j] == null) continue;
                order[slides[j]] = j;
                if (slides[j].FirstStopIndex < minFirst) minFirst = slides[j].FirstStopIndex;
            }
            if (minFirst == int.MaxValue) { _flyInCo = null; yield break; }
            float stagger = SlideStaggerFor(slides);

            // Flipped builds turn upright at their staging spot FIRST, then the rigid slide begins.
            // REPLAY skips the flip beat entirely: the node is already at home rotation, and UnflipRoutine
            // would snap it back to 180° AND re-place the leaves at the pre-slide residual every frame —
            // teleporting them out and destroying the animated reverse beat below.
            if (kind != "replay") yield return UnflipRoutine(slides, subIndex);

            var moving = new List<Transform>();
            var starts = new List<Vector3>();
            var targets = new List<Vector3>();
            var delays = new List<float>();
            for (int i = minFirst; i < subIndex; i++)
            {
                if (stepView.IsSlideStop(i)) continue;   // nested slide stops carry no leaves of their own
                foreach (StepView.SubStep.Part part in stepView.SubStepParts(i))   // per part: own chain (lockstep)
                {
                StepView.Boundary[] bnds = part.Chain;
                int ownerOrder = -1;                      // which sliding boundary owns this reveal part
                for (int bi = 0; bi < bnds.Length; bi++)
                    if (order.TryGetValue(bnds[bi], out int o)) { ownerOrder = o; break; }
                if (ownerOrder < 0) continue;             // not under any boundary sliding here — leave it settled
                Vector3 fromOff = ResidualStaging(bnds, subIndex - 1);
                Vector3 toOff = ResidualStaging(bnds, subIndex);
                float delay = ownerOrder * stagger;
                foreach (GameObject g in part.Leaves)
                {
                    if (g == null) continue;
                    Transform t = g.transform;
                    Vector3 home = BodyHome(t);
                    moving.Add(t);
                    starts.Add(home + StepToLeafLocal(t, stepFrame, fromOff + PartialOffset(t, subIndex - 1)));
                    targets.Add(home + StepToLeafLocal(t, stepFrame, toOff + PartialOffset(t, subIndex)));
                    delays.Add(delay);
                    _flyInPieces.Add(new HomePose(t, home, t.localRotation));   // snap-home target = body home
                }
                }
            }
            if (moving.Count == 0) { _flyInCo = null; yield break; }
            BeginAnimWindow(kind, subIndex, moving.Count);
            // REPLAY two-beat: the slid-in boundary(ies) rigidly slide back OUT to staging TOGETHER (the
            // forward path teleports out via the pre-slide snap in AnimateSlide instead), hold one stagger
            // interval, then the normal (per-boundary staggered) slide home.
            if (kind == "replay")
            {
                yield return MoveSet(moving, targets, starts, reverseStagger: false,
                                     staggerOverride: 0f, durationOverride: RigidSlideDuration);
                // Hold before sliding home (replayHoldFactor × the stagger interval). Parallel-sibling
                // stops report stagger 0 — fall back to the config's slide stagger so the beat still reads.
                float hold = ReplayHold(stagger > 0f ? stagger
                    : (flyInConfig != null ? Mathf.Max(0f, flyInConfig.submodelSlideStagger) : 0f));
                if (hold > 0f) yield return new WaitForSeconds(hold);
            }
            yield return MoveSet(moving, starts, targets, reverseStagger: false,
                                 staggerOverride: 0f, durationOverride: RigidSlideDuration, startDelays: delays);

            _flyInPieces.Clear();
            _flyInCo = null;
            EndAnimWindow(true);
        }

        /// <summary>The residual staging offset for a leaf with the given ancestor <paramref name="boundaries"/>
        /// at navigation stop <paramref name="k"/>: a boundary's offset is dropped once its SLIDE stop has been
        /// reached (k ≥ its SlideStopIndex).</summary>
        Vector3 ResidualStaging(StepView.Boundary[] boundaries, int k)
        {
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < boundaries.Length; i++)
                if (k < boundaries[i].SlideStopIndex)
                    sum += ResolveGroupOffset(boundaries[i].GroupName, boundaries[i].Depth);
            return sum;
        }

        /// <summary>Deterministically SNAP (no animation) every revealed leaf to its residual-staging position
        /// for sub-step <paramref name="k"/>; pieces in not-yet-reached sub-steps are reset to body home (they
        /// are hidden). Used on Prev / jump / initial sync, where replaying the assembly isn't appropriate.</summary>
        void SnapSubStepState(int k)
        {
            StopFlyIn();
            if (stepView == null) return;
            int count = stepView.SubStepCount;
            // Only sub-steps 0..upper can have moved since the last snap: a leaf above max(_lastSnappedIndex, k)
            // is hidden (i > k ⇒ StepView deactivated it) and was last left at body home, so re-placing it is a
            // no-op. After a switch (_snapValid == false) sweep the whole new model once.
            int upper = _snapValid ? Mathf.Min(Mathf.Max(_lastSnappedIndex, k), count - 1) : count - 1;
            ApplyFlipStates(k);   // flip-node poses first — leaf placement converts through the live parents
            for (int i = 0; i <= upper; i++)
            {
                Transform stepFrame = stepView.StepTransform(stepView.SubStepTopLevel(i));
                foreach (StepView.SubStep.Part part in stepView.SubStepParts(i))   // per part: own chain (lockstep)
                {
                    Vector3 off = i <= k ? ResidualStaging(part.Chain, k) : Vector3.zero;
                    foreach (GameObject g in part.Leaves)
                    {
                        if (g == null) continue;
                        Transform t = g.transform;
                        Vector3 home = BodyHome(t);
                        Vector3 tot = i <= k ? off + PartialOffset(t, k) : off;   // partially-inserted pieces rest out of pose
                        t.localPosition = home + StepToLeafLocal(t, stepFrame, tot);
                    }
                }
            }
            _lastSnappedIndex = k;
            _snapValid = true;
        }

        /// <summary>Converts a STEP-LOCAL offset vector into a leaf's PARENT-local space (so it can be added to
        /// the leaf's localPosition). With identity group transforms this is the identity; written generally so
        /// it stays correct if a future model's group nodes carry rotation/scale.</summary>
        static Vector3 StepToLeafLocal(Transform leaf, Transform stepFrame, Vector3 vStep)
        {
            if (leaf == null || leaf.parent == null || stepFrame == null) return vStep;
            return leaf.parent.InverseTransformVector(stepFrame.TransformVector(vStep));
        }

        // ─────────────────────── Reverse playback ───────────────────────

        public bool PiecesHovering => _hoveringPieces.Count > 0;

        void PlayReverse()
        {
            if (_baseline) return;   // baseline: no guidance motion (explode is a fly-out animation)
            if (_exploded) return;   // exploded view owns the build — collapse first (open→fist / X)
            if (stepView == null || PiecesHovering) return;
            int cur = stepView.CurrentIndex;

            // Settle deterministically first: cancel a pending reveal spin (its deferred fly-in must not land
            // on an exploded build) and snap every leaf to its residual for THIS stop, so the fly-out reads
            // true settled positions (staged mid-submodel, body home otherwise). SnapSubStepState stops any
            // in-flight fly-in as part of that.
            StopAutoRotate();
            SnapSubStepState(cur);
            StopFlyOut();

            if (stepView.IsSlideStop(cur))
            {
                // Reverse of a SLIDE stop = the slide played backward: rigidly move the boundary(ies) that
                // slid at this stop back OUT to their staging spot — not a per-piece explode of the submodel.
                _flyOutCo = StartCoroutine(SlideOutRoutine(cur));
                return;
            }

            // Reveal stop: explode ONLY this nav stop's new leaves. Works mid-submodel too — FlyOutRoutine
            // hovers each piece relative to its CURRENT position, which is its staged home there.
            List<GameObject> pieces = stepView.SubStepLeaves(cur).Where(p => p != null).ToList();
            if (pieces.Count == 0) return;
            _flyOutCo = StartCoroutine(FlyOutRoutine(pieces, cur));
        }

        void StopFlyOut() { if (_flyOutCo != null) { StopCoroutine(_flyOutCo); _flyOutCo = null; EndAnimWindow(false); } }

        IEnumerator FlyOutRoutine(List<GameObject> pieces, int subIndex)
        {
            var starts = new List<Vector3>(pieces.Count);
            var targets = new List<Vector3>(pieces.Count);
            var moving = new List<Transform>(pieces.Count);
            _hoveringPieces.Clear();
            _hoverIsSlide = false;
            foreach (GameObject piece in pieces)
            {
                if (piece == null) continue;
                Transform t = piece.transform;
                Vector3 home = t.localPosition;
                Vector3 hover = home + ResolveOffset(piece.name);
                moving.Add(t); starts.Add(home); targets.Add(hover);
                _hoveringPieces.Add(new HomePose(t, home, t.localRotation));
            }
            if (moving.Count == 0) { _flyOutCo = null; _hoveringPieces.Clear(); yield break; }
            BeginAnimWindow("reverse", subIndex, moving.Count);

            yield return MoveSet(moving, starts, targets, reverseStagger: true);

            _flyOutCo = null;   // pieces LEFT hovering; _hoveringPieces is kept
            EndAnimWindow(true);
            _bus.Publish(new ReverseStateChanged(true));
        }

        /// <summary>Reverse of a SLIDE stop: rigidly slides every boundary that slid at <paramref name="subIndex"/>
        /// back OUT to its staging spot (its residual at <c>subIndex-1</c>) and leaves it hovering there — the
        /// exact inverse of <see cref="SlideRoutine"/>'s sweep. Each leaf's hover home is its slid-IN position,
        /// so assemble (replay) / settle returns the boundary into the body. Handles nested inner slides too:
        /// the residual difference is only that boundary's own offset, so an inner submodel backs out to its own
        /// staging spot within the outer staging area.</summary>
        IEnumerator SlideOutRoutine(int subIndex)
        {
            StepView.Boundary[] slides = stepView.SlideBoundariesAt(subIndex);
            if (slides == null || slides.Length == 0) { _flyOutCo = null; yield break; }
            Transform stepFrame = stepView.StepTransform(stepView.SubStepTopLevel(subIndex));

            var order = new Dictionary<StepView.Boundary, int>(slides.Length);
            int minFirst = int.MaxValue;
            for (int j = 0; j < slides.Length; j++)
            {
                if (slides[j] == null) continue;
                order[slides[j]] = j;
                if (slides[j].FirstStopIndex < minFirst) minFirst = slides[j].FirstStopIndex;
            }
            if (minFirst == int.MaxValue) { _flyOutCo = null; yield break; }
            float stagger = SlideStaggerFor(slides);

            _hoveringPieces.Clear();
            _hoverIsSlide = true;
            var moving = new List<Transform>();
            var starts = new List<Vector3>();
            var targets = new List<Vector3>();
            var delays = new List<float>();
            for (int i = minFirst; i < subIndex; i++)
            {
                if (stepView.IsSlideStop(i)) continue;   // nested slide stops carry no leaves of their own
                foreach (StepView.SubStep.Part part in stepView.SubStepParts(i))   // per part: own chain (lockstep)
                {
                    StepView.Boundary[] bnds = part.Chain;
                    int ownerOrder = -1;                  // which sliding boundary owns this reveal part
                    for (int bi = 0; bi < bnds.Length; bi++)
                        if (order.TryGetValue(bnds[bi], out int o)) { ownerOrder = o; break; }
                    if (ownerOrder < 0) continue;         // not under any boundary that slid here — leave it settled
                    Vector3 fromOff = ResidualStaging(bnds, subIndex);       // slid in (the current, settled state)
                    Vector3 toOff = ResidualStaging(bnds, subIndex - 1);     // staged out (the hover destination)
                    float delay = ownerOrder * stagger;
                    foreach (GameObject g in part.Leaves)
                    {
                        if (g == null) continue;
                        Transform t = g.transform;
                        Vector3 home = BodyHome(t);
                        Vector3 from = home + StepToLeafLocal(t, stepFrame, fromOff + PartialOffset(t, subIndex));
                        moving.Add(t);
                        starts.Add(from);
                        targets.Add(home + StepToLeafLocal(t, stepFrame, toOff + PartialOffset(t, subIndex - 1)));
                        delays.Add(delay);
                        _hoveringPieces.Add(new HomePose(t, from, t.localRotation));   // hover home = slid-in spot
                    }
                }
            }
            if (moving.Count == 0) { _flyOutCo = null; _hoverIsSlide = false; yield break; }
            BeginAnimWindow("reverse", subIndex, moving.Count);

            yield return MoveSet(moving, starts, targets, reverseStagger: false,
                                 staggerOverride: 0f, durationOverride: RigidSlideDuration, startDelays: delays);

            _flyOutCo = null;   // boundary LEFT hovering at its staging spot; _hoveringPieces is kept
            EndAnimWindow(true);
            _bus.Publish(new ReverseStateChanged(true));
        }

        /// <summary>Assembles hovering pieces back home — the "forward" half of replay. Returns false (no-op)
        /// when nothing is hovering, so ReplayLastAnimation falls through to a normal replay.</summary>
        bool AssembleHovering()
        {
            if (!PiecesHovering) return false;
            StopFlyOut();
            StopFlyIn();

            var starts = new List<Vector3>(_hoveringPieces.Count);
            var targets = new List<Vector3>(_hoveringPieces.Count);
            var moving = new List<Transform>(_hoveringPieces.Count);
            foreach (HomePose hp in _hoveringPieces)
            {
                if (hp.t == null) continue;
                moving.Add(hp.t);
                starts.Add(hp.t.localPosition);   // wherever it currently hovers
                targets.Add(hp.pos);              // authored home
                _flyInPieces.Add(hp);             // snap-home safety if interrupted
            }
            bool rigid = _hoverIsSlide;           // a slide backs in as ONE body, not piece-by-piece
            _hoveringPieces.Clear();
            _hoverIsSlide = false;
            if (moving.Count == 0) return false;

            BeginAnimWindow("replay", stepView != null ? stepView.CurrentIndex : -1, moving.Count);
            _flyInCo = StartCoroutine(AssembleRoutine(moving, starts, targets, rigid));
            _bus.Publish(new ReverseStateChanged(false));
            return true;
        }

        IEnumerator AssembleRoutine(List<Transform> moving, List<Vector3> starts, List<Vector3> targets, bool rigid)
        {
            yield return MoveSet(moving, starts, targets, reverseStagger: false,
                                 staggerOverride: rigid ? 0f : -1f,
                                 durationOverride: rigid ? RigidSlideDuration : -1f);
            _flyInPieces.Clear();
            _flyInCo = null;
            EndAnimWindow(true);
        }

        /// <summary>Instantly returns hovering pieces home and clears the hovering state.</summary>
        void SettleHovering()
        {
            StopFlyOut();
            bool was = PiecesHovering;
            foreach (HomePose hp in _hoveringPieces)
                if (hp.t != null) { hp.t.localPosition = hp.pos; hp.t.localRotation = hp.rot; }
            _hoveringPieces.Clear();
            _hoverIsSlide = false;
            if (was) _bus.Publish(new ReverseStateChanged(false));
        }

        // ─────────────────────── Exploded view (whole-build, X-toggled mode) ───────────────────────

        /// <summary>X (left controller) — arm/drop exploded-view mode. Arming only flips the flag (the hands
        /// then drive explode/collapse); dropping while pieces are out collapses them first and the mode
        /// falls once everything lands. Subscribers of <see cref="ExplodedViewChanged"/> do the rest
        /// (screenshot block, position lock, collider refit).</summary>
        void ToggleExplodedMode()
        {
            if (!_explodedModeOn)
            {
                if (_baseline) { DebugLog.Log("[Exploded] ignored — baseline mode"); return; }
                _explodedModeOn = true;
                SettleHovering();   // a reverse-hover build and exploded mode don't mix
                DebugLog.Log("[Exploded] mode ON — fist→open explodes, open→fist collapses, X exits");
                PublishExplodedState();
            }
            else if (_exploded)
            {
                _modeOffAfterCollapse = true;   // collapse first; DropModeIfPending fires when it lands
                CollapseAll(animated: true);
            }
            else
            {
                _explodedModeOn = false;
                DebugLog.Log("[Exploded] mode OFF");
                PublishExplodedState();
            }
        }

        /// <summary>Both hands fist→open — fly every currently-assembled piece outward into the exploded
        /// layout (radial spread + guaranteed gaps, computed by the pure <see cref="ExplodedLayout"/> kernel
        /// from renderer bounds in the steps-root frame). Pieces keep their orientation; the snapshot of the
        /// settled pose they left is what the collapse returns them to.</summary>
        void ExplodeAll()
        {
            if (!_explodedModeOn || _exploded || _baseline || stepView == null) return;

            // Settle deterministically first (the PlayReverse preamble, plus the reproduce teardown):
            // cancel a reveal spin, kill placement-correction tweens (they would keep writing their
            // piece's transform through the whole explode), snap every leaf to its residual for this
            // stop (stops in-flight fly-ins), drop any reverse hover.
            StopAutoRotate();
            StopReproduce();
            SnapSubStepState(stepView.CurrentIndex);
            StopFlyOut();
            SettleHovering();

            Transform root = stepView.StepsRootTransform();
            if (root == null) return;

            // Currently-assembled leaves = every reveal up to the nav cursor (deduped; slides add none).
            // The kernel boxes are shifted into BODY-HOME space (each box centre minus the piece's residual
            // staging offset): mid-submodel, an in-progress boundary's leaves sit at their external staging
            // spot far beside the build, and feeding those bimodal positions to the radial spread would
            // scale the body↔staging separation itself — shoving BOTH clusters off the board instead of
            // bursting each in place. Laying out at home keeps the residual verbatim: the offsets are added
            // to the pieces' CURRENT settled positions below, so a staged cluster explodes around its
            // staging spot and the assembled body around the board.
            var seen = new HashSet<Transform>();
            var moving = new List<Transform>();
            var boxes = new List<ExplodedLayout.Box>();
            for (int i = 0; i <= stepView.CurrentIndex; i++)
                foreach (GameObject g in stepView.SubStepLeaves(i))
                {
                    if (g == null || !g.activeInHierarchy) continue;
                    Transform t = g.transform;
                    if (!seen.Add(t)) continue;
                    if (!TryGetRootLocalBox(root, g, out ExplodedLayout.Box box)) continue;
                    Vector3 residualLeaf = t.localPosition - BodyHome(t);   // staging residual (parent-local)
                    Vector3 residualRoot = t.parent != null
                        ? root.InverseTransformVector(t.parent.TransformVector(residualLeaf))
                        : residualLeaf;
                    moving.Add(t);
                    boxes.Add(new ExplodedLayout.Box(box.Center - residualRoot, box.Extents));
                }
            if (moving.Count == 0) { DebugLog.Log("[Exploded] nothing assembled to explode"); return; }

            // Kernel gap is in steps-root local units; the Inspector gap is world metres.
            float lossy = Mathf.Max(1e-6f, Mathf.Abs(root.lossyScale.x));
            Vector3[] offsets = ExplodedLayout.ComputeOffsets(boxes, explodedSpread, explodedGapMeters / lossy);

            _explodedPieces.Clear();
            var starts = new List<Vector3>(moving.Count);
            var targets = new List<Vector3>(moving.Count);
            for (int i = 0; i < moving.Count; i++)
            {
                Transform t = moving[i];
                Vector3 settled = t.localPosition;   // residual-aware settled pose, NOT raw body home
                starts.Add(settled);
                targets.Add(settled + StepToLeafLocal(t, root, offsets[i]));
                _explodedPieces.Add(new HomePose(t, settled, t.localRotation));
            }

            _exploded = true;
            DebugLog.Log($"[Exploded] exploding {moving.Count} piece(s), spread={explodedSpread:F2}, gap={explodedGapMeters * 1000f:F0}mm");
            PublishExplodedState();
            _explodedCo = StartCoroutine(ExplodeRoutine(moving, starts, targets));
        }

        IEnumerator ExplodeRoutine(List<Transform> moving, List<Vector3> starts, List<Vector3> targets)
        {
            yield return MoveSet(moving, starts, targets, reverseStagger: false,
                                 staggerOverride: 0f, durationOverride: explodedDuration);
            _explodedCo = null;
        }

        /// <summary>Both hands open→fist (or X / replay while out) — fly every exploded piece back to the
        /// settled pose it left. <paramref name="animated"/> false = instant snap (the interrupt path:
        /// navigation, model switch, baseline, verify reply).</summary>
        void CollapseAll(bool animated)
        {
            if (!_exploded)
            {
                if (_modeOffAfterCollapse) { DropModeIfPending(); PublishExplodedState(); }
                return;
            }
            if (_explodedCo != null) { StopCoroutine(_explodedCo); _explodedCo = null; }

            if (!animated)
            {
                foreach (HomePose hp in _explodedPieces)
                    if (hp.t != null) { hp.t.localPosition = hp.pos; hp.t.localRotation = hp.rot; }
                FinishCollapse("snapped home");
                return;
            }

            var moving = new List<Transform>(_explodedPieces.Count);
            var starts = new List<Vector3>(_explodedPieces.Count);
            var targets = new List<Vector3>(_explodedPieces.Count);
            foreach (HomePose hp in _explodedPieces)
            {
                if (hp.t == null) continue;
                moving.Add(hp.t);
                starts.Add(hp.t.localPosition);   // wherever it is now — mid-explode-flight safe
                targets.Add(hp.pos);
            }
            if (moving.Count == 0) { FinishCollapse("nothing left to collapse"); return; }

            DebugLog.Log($"[Exploded] collapsing {moving.Count} piece(s)");
            _explodedCo = StartCoroutine(CollapseRoutine(moving, starts, targets));
        }

        IEnumerator CollapseRoutine(List<Transform> moving, List<Vector3> starts, List<Vector3> targets)
        {
            yield return MoveSet(moving, starts, targets, reverseStagger: false,
                                 staggerOverride: 0f, durationOverride: explodedDuration);
            foreach (HomePose hp in _explodedPieces)
                if (hp.t != null) { hp.t.localPosition = hp.pos; hp.t.localRotation = hp.rot; }
            _explodedCo = null;
            FinishCollapse("collapsed");
        }

        void FinishCollapse(string reason)
        {
            _explodedPieces.Clear();
            _exploded = false;
            DebugLog.Log($"[Exploded] {reason}");
            DropModeIfPending();
            PublishExplodedState();
        }

        /// <summary>Interrupt path — instantly restore every exploded piece (no-op when nothing is out).
        /// The MODE stays armed; callers that must also drop it use <see cref="DropExplodedMode"/>.</summary>
        void SnapExplodedHome()
        {
            if (!_exploded) return;
            CollapseAll(animated: false);
        }

        /// <summary>Force the mode off (model switch / baseline). Publishes only on an actual flip.</summary>
        void DropExplodedMode(string reason)
        {
            _modeOffAfterCollapse = false;
            if (!_explodedModeOn) return;
            _explodedModeOn = false;
            DebugLog.Log($"[Exploded] mode OFF ({reason})");
            PublishExplodedState();
        }

        void DropModeIfPending()
        {
            if (!_modeOffAfterCollapse) return;
            _modeOffAfterCollapse = false;
            _explodedModeOn = false;
            DebugLog.Log("[Exploded] mode OFF");
        }

        void PublishExplodedState() => _bus?.Publish(new ExplodedViewChanged(_explodedModeOn, _exploded));

        /// <summary>One leaf's axis-aligned box in the steps-root frame: its world renderer bounds' corners
        /// mapped into root-local space (slightly loose under rotation — fine for gap spacing).</summary>
        bool TryGetRootLocalBox(Transform root, GameObject g, out ExplodedLayout.Box box)
        {
            box = default;
            Bounds wb = default;
            if (!EncapsulateRenderers(g, ref wb, false)) return false;
            Vector3 c = wb.center, e = wb.extents;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 local = root.InverseTransformPoint(c + new Vector3(sx * e.x, sy * e.y, sz * e.z));
                min = Vector3.Min(min, local);
                max = Vector3.Max(max, local);
            }
            box = new ExplodedLayout.Box((min + max) * 0.5f, (max - min) * 0.5f);
            return true;
        }

        // ─────────────────────── Placement correction ───────────────────────

        void OnPlacementResult(PlacementResult r)
        {
            if (r.WrongPieces == null || r.WrongPieces.Length == 0) return;   // all-correct: nothing to reproduce
            // PRACTICE model: neutral re-appear of the wrong pieces in either Set — no corrective motion
            // (Set A form), no red flash (Set B form; HighlightView also skips when practice).
            if (_practiceNeutral) { ReappearWrong(r); return; }
            if (_baseline) return;   // baseline: HighlightView red-flashes the step instead of reproducing
            if (!_atTopLevelBoundary) return;   // mid-submodel: pieces are staged, correcting vs home is wrong
            // A verify reply can land while the build is exploded (voice check) — the reproduce tween would
            // capture EXPLODED positions as the pieces' homes, so restore the build first.
            SnapExplodedHome();
            // A verify reply can land mid reveal-spin (the user advanced with a verify outstanding). Cancel the
            // spin and drop its deferred fly-in so it can't fight the correction tween over the same pieces; the
            // held reveal pieces are settled back to home by StopAutoRotate, exactly where reproduce expects them.
            StopAutoRotate();
            // Also settle any fly-in already in flight (a reveal that finished its spin and is now flying in, or
            // a normal fly-in) home before reproducing, so the two don't tween the same pieces at once.
            StopFlyIn();
            ReproduceAndCorrect(r.WrongPieces, r.StepIndex);
        }

        /// <summary>Kill every in-flight placement-correction tween and turn off its highlight. The
        /// coroutines write their piece's transform every frame independent of <see cref="_flyInPieces"/>,
        /// so any flow that takes ownership of ALL piece transforms (model switch, whole-build explode)
        /// must stop them — a survivor would keep dragging its piece for up to hold+move seconds.</summary>
        void StopReproduce()
        {
            foreach (Coroutine co in _reproduceCos) if (co != null) StopCoroutine(co);
            _reproduceCos.Clear();
            foreach (HomePose hp in _flyInPieces)
            {
                if (hp.t == null) continue;
                var fx = hp.t.GetComponent<HighlightEffect>();
                if (fx != null) fx.SetHighlighted(false);
            }
            EndCorrectionWindow(false);
        }

        void ReproduceAndCorrect(WrongPieceData[] pieces, int stepIndex)
        {
            if (stepView == null || pieces == null || pieces.Length == 0 ||
                stepIndex < 0 || stepIndex >= stepView.StepCount) return;

            _lastAnimKind = LastAnimKind.Reproduce;
            _lastWrongPieces = pieces;
            _lastReproStepIndex = stepIndex;

            _reproduceCos.Clear();   // new correction batch — prior batch (if any) is caught by snap-home
            _correctionBatch++;      // a superseded batch's still-running routines stop counting toward the window
            List<GameObject> newPieces = stepView.NewPieces(stepIndex);   // for id-based lookup
            foreach (WrongPieceData wp in pieces)
            {
                if (wp == null || !wp.HasValidCoords) continue;

                // Resolve by piece_id FIRST (authoritative link to coordinates.json), name as fallback.
                GameObject piece = wp.PieceId >= 0 && wp.PieceId < newPieces.Count
                    ? newPieces[wp.PieceId]
                    : stepView.FindPieceByName(stepIndex, wp.PieceName);
                if (piece == null) continue;

                _reproduceCos.Add(StartCoroutine(ReproduceRoutine(
                    piece.transform, wp.CorrectCoord, wp.WrongCoord, wp.SnappedRotationDeg, _correctionBatch)));
            }
            if (_reproduceCos.Count > 0) BeginCorrectionWindow(stepIndex, _reproduceCos.Count);
        }

        IEnumerator ReproduceRoutine(Transform t, Vector3 correctLocal, Vector3 wrongLocal, int rotDeg, int batch)
        {
            Vector3 homePos = t.localPosition;
            Quaternion homeRot = t.localRotation;

            PlacementMath.ComputeDisplacedPose(homePos, homeRot, correctLocal, wrongLocal, rotDeg, SpinAxis,
                out Vector3 displacedPos, out Quaternion displacedRot);

            _flyInPieces.Add(new HomePose(t, homePos, homeRot));   // snap-home safety (shared with fly-in)

            HighlightEffect effect = null;
            if (HighlightDuringReproduce)
            {
                effect = t.GetComponent<HighlightEffect>() ?? t.gameObject.AddComponent<HighlightEffect>();
                if (Profile != null) effect.ProfileLoad(Profile);
                effect.SetHighlighted(true);
            }

            t.localPosition = displacedPos;
            t.localRotation = displacedRot;
            if (HoldSeconds > 0f) yield return new WaitForSeconds(HoldSeconds);

            float dur = Mathf.Max(0.0001f, MoveDuration);
            float elapsed = 0f;
            while (elapsed < dur)
            {
                elapsed += Time.deltaTime;
                float p = Mathf.Clamp01(elapsed / dur);
                p = 1f - (1f - p) * (1f - p);   // ease-out quad (matches fly-in)
                t.localPosition = Vector3.LerpUnclamped(displacedPos, homePos, p);
                t.localRotation = Quaternion.SlerpUnclamped(displacedRot, homeRot, p);
                yield return null;
            }

            t.localPosition = homePos;
            t.localRotation = homeRot;
            if (effect != null) effect.SetHighlighted(false);
            _flyInPieces.RemoveAll(hp => hp.t == t);
            OnReproducePieceLanded(batch);
        }

        // ─────────────────────── Replay ───────────────────────

        void ReplayLastAnimation()
        {
            // PRACTICE model: Replay = neutral re-appear of the CURRENT sub-step's pieces, in either Set —
            // never the fly-in replay (Set A form) nor the highlight re-trigger (Set B form).
            if (_practiceNeutral) { ReappearCurrent(); return; }
            if (_baseline) return;   // Set B: HighlightView re-highlights on ReplayLastCommand instead

            // Cancel any in-flight reveal spin first: its deferred fly-in hasn't run yet, so _lastAnim* still
            // describe the PREVIOUS step. Without this, replay would re-play that prior step's fly-in, and the
            // spin's later dispatch would abort the replay's tween. StopAutoRotate settles the held reveal
            // pieces back to their recorded poses, leaving a settled, deterministic build to replay against.
            StopAutoRotate();

            // Exploded view out? The forward action collapses it back instead of replaying.
            if (_exploded) { CollapseAll(animated: true); return; }

            // If the build is exploded, the forward action assembles it back instead of replaying.
            if (AssembleHovering()) return;

            if (_lastAnimKind == LastAnimKind.None) return;

            switch (_lastAnimKind)
            {
                case LastAnimKind.FlyIn:
                {
                    if (!stepView.IsSubStepVisible(_lastAnimSubIndex)) return;   // sub-step hidden — nothing to replay
                    List<GameObject> pieces = _lastFlyInPieces?.Where(p => p != null).ToList();
                    if (pieces == null || pieces.Count == 0) return;
                    AnimateFlyIn(pieces, _lastAnimSubIndex, "replay");
                    break;
                }
                case LastAnimKind.SubmodelFlyIn:
                {
                    if (!stepView.IsSubStepVisible(_lastAnimSubIndex)) return;
                    if (stepView.IsSlideStop(_lastAnimSubIndex)) AnimateSlide(_lastAnimSubIndex, "replay");
                    else AnimateSubStepStaging(_lastAnimSubIndex, "replay");
                    break;
                }
                case LastAnimKind.Reproduce:
                {
                    if (!_atTopLevelBoundary) return;
                    if (!stepView.IsStepVisible(_lastReproStepIndex)) return;
                    if (_lastWrongPieces == null || _lastWrongPieces.Length == 0) return;
                    ReproduceAndCorrect(_lastWrongPieces, _lastReproStepIndex);
                    break;
                }
            }
        }

        // ─────────────────────── Practice re-appear dialect ───────────────────────

        Coroutine _reappearCo;
        readonly List<GameObject> _reappearHidden = new List<GameObject>();
        const float k_reappearHiddenSeconds = 0.45f;

        /// <summary>Practice "show again": the current sub-step's pieces briefly vanish and re-appear in
        /// place. Deliberately shows neither condition's real feedback form (no motion, no glow).</summary>
        void ReappearCurrent()
        {
            if (stepView == null) return;
            List<GameObject> pieces = stepView.SubStepLeaves(stepView.CurrentIndex).Where(p => p != null).ToList();
            StartReappear(pieces, stepView.CurrentIndex);
        }

        /// <summary>Practice failed-verify feedback: re-appear ONLY the pieces the verify reported wrong
        /// (same piece resolution as <see cref="ReproduceAndCorrect"/> / HighlightView's red flash, whole
        /// step as fallback so a bad id/name still yields an error signal).</summary>
        void ReappearWrong(PlacementResult r)
        {
            if (stepView == null || r.StepIndex < 0 || r.StepIndex >= stepView.StepCount) return;
            List<GameObject> stepPieces = stepView.NewPieces(r.StepIndex);
            var pieces = new List<GameObject>();
            foreach (WrongPieceData wp in r.WrongPieces)
            {
                if (wp == null) continue;
                GameObject p = wp.PieceId >= 0 && wp.PieceId < stepPieces.Count
                    ? stepPieces[wp.PieceId]
                    : stepView.FindPieceByName(r.StepIndex, wp.PieceName);
                if (p != null && !pieces.Contains(p)) pieces.Add(p);
            }
            if (pieces.Count == 0) pieces = stepPieces;
            StartReappear(pieces, stepView.CurrentIndex);
        }

        void StartReappear(List<GameObject> pieces, int subIndex)
        {
            if (pieces == null || pieces.Count == 0) return;
            StopReappear();
            _reappearCo = StartCoroutine(ReappearRoutine(pieces, subIndex));
        }

        /// <summary>Interrupt an in-flight re-appear and restore its hidden pieces. Called before a new
        /// re-appear and from <see cref="StopAllAndSnapHome"/> so a model switch can't strand pieces hidden.</summary>
        void StopReappear()
        {
            if (_reappearCo != null)
            {
                StopCoroutine(_reappearCo);
                _reappearCo = null;
                // Close OUR window as interrupted — never a fly-in's (one window at a time; while the
                // coroutine is alive the open window is the one it began).
                if (_animWindowKind == "reappear") EndAnimWindow(false);
            }
            RestoreReappear();
        }

        void RestoreReappear()
        {
            foreach (GameObject g in _reappearHidden) if (g != null) g.SetActive(true);
            _reappearHidden.Clear();
        }

        IEnumerator ReappearRoutine(List<GameObject> pieces, int subIndex)
        {
            _reappearHidden.Clear();
            foreach (GameObject g in pieces)
                if (g != null && g.activeSelf) { g.SetActive(false); _reappearHidden.Add(g); }
            if (_reappearHidden.Count == 0) { _reappearCo = null; yield break; }
            // Same exposure-window facts as every guidance animation (Kind "reappear") so the practice dose
            // lands in the study log; analysis filters by Kind / the vr_practice condition.
            BeginAnimWindow("reappear", subIndex, _reappearHidden.Count);
            try
            {
                yield return new WaitForSeconds(k_reappearHiddenSeconds);
            }
            finally
            {
                RestoreReappear();   // StopCoroutine runs this too — pieces can never be stranded hidden
            }
            _reappearCo = null;
            EndAnimWindow(true);
        }

        void OnDestroy() { foreach (IDisposable s in _subs) s.Dispose(); }
    }
}
