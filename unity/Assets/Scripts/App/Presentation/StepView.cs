using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Core.Ports;

namespace Lego.Presentation
{
    /// <summary>
    /// FEATURE 1 render + the scene's step-geometry authority. Builds TWO parallel views of the build tree:
    /// the per-TOP-LEVEL-step GameObject array (server-aligned — coordinates.json / RAG / verification key off
    /// it), and the flattened SUB-STEP sequence (every leaf-only "step_" group, incl. nested sub-submodels)
    /// that NAVIGATION walks so each sub-step pauses. Shows/hides sub-steps cumulatively on
    /// <see cref="StepChanged"/> (0..Index active), captures each leaf's authored body home (for the staging
    /// animation's residual snap), resolves each step's new-piece GameObjects, and implements
    /// <see cref="IStepCoordinateSource"/>. No navigation logic.
    /// </summary>
    public sealed class StepView : MonoBehaviour, IStepCoordinateSource
    {
        [Tooltip("Parent whose children are the per-TOP-LEVEL-step assembly GameObjects.")]
        [SerializeField] private GameObject stepsRoot;

        GameObject[] _steps;
        IDisposable _sub;
        int _currentIndex;   // SUB-STEP index (navigation cursor)
        bool _inited;

        // ─────────────────────── sub-step model (built per model) ───────────────────────

        /// <summary>An ancestor submodel/sub-submodel GROUP that STAGES externally then SLIDES into its parent.
        /// Its slide into the parent is its OWN navigation stop (<see cref="SlideStopIndex"/>), reached only by
        /// a separate trigger after all the boundary's reveal + nested-slide stops. A leaf-only sub-step is NOT
        /// a boundary; its leaves stage at its deepest boundary's spot.</summary>
        public sealed class Boundary
        {
            public readonly string GroupName;
            public readonly int Depth;            // 1 = top-level submodel, 2 = sub-submodel, …
            public readonly Transform Node;
            public readonly int FirstStopIndex;   // first nav stop under this boundary (for container visibility)
            public int SlideStopIndex;            // the nav stop at which this boundary slides into its parent
            public StepPosition slidePos;         // breadcrumb captured for the slide stop (used when the attach is deferred)
            public Boundary(string name, int depth, Transform node, int first)
            { GroupName = name; Depth = depth; Node = node; FirstStopIndex = first; SlideStopIndex = first; }
        }

        /// <summary>One navigation stop: either a REVEAL (a leaf-only group's pieces fly into staging, or a flat
        /// top-level step's straight-to-home fly-in) or a SLIDE (one or more fully-assembled sibling
        /// <see cref="SlideBoundaries"/> rigidly slide into their shared parent — a SINGLE trigger; when a passive
        /// container holds several submodels they all attach here in sequence). <see cref="Boundaries"/> on a
        /// reveal are its ancestor staging boundaries, OUTERMOST first.</summary>
        public sealed class SubStep
        {
            /// <summary>One coherent slice of a reveal stop: its leaf-only group node, its leaves, and the
            /// ancestor boundary CHAIN those leaves stage under. A normal reveal has exactly one part; a
            /// LOCKSTEP reveal (symmetric siblings built in step-k unison) has one part PER sibling, each
            /// with its own chain — so each side's leaves resolve their own staging offset.</summary>
            public sealed class Part
            {
                public readonly Transform Node;
                public readonly GameObject[] Leaves;
                public readonly Boundary[] Chain;       // ancestor staging boundaries, OUTERMOST first
                public Part(Transform node, GameObject[] leaves, Boundary[] chain)
                { Node = node; Leaves = leaves ?? Array.Empty<GameObject>(); Chain = chain ?? Array.Empty<Boundary>(); }
            }

            public readonly bool IsSlide;
            public readonly Transform Node;             // reveal: the (first part's) leaf-only group; slide: null
            public readonly GameObject[] Leaves;        // reveal: all parts' leaves; slide: empty
            public readonly int TopLevelIndex;
            public readonly Boundary[] Boundaries;      // reveal: FIRST part's ancestor chain; slide: empty
            public readonly Boundary[] SlideBoundaries; // slide: the 1+ sibling boundaries sliding here, in order; reveal: empty
            public readonly Part[] Parts;               // reveal: 1+ parts (lockstep ⇒ one per sibling); slide: empty
            public readonly StepPosition Position;
            public SubStep(bool isSlide, Transform node, GameObject[] leaves, int topLevel, Boundary[] boundaries,
                           Boundary[] slideBoundaries, StepPosition pos)
            { IsSlide = isSlide; Node = node; Leaves = leaves; TopLevelIndex = topLevel; Boundaries = boundaries;
              SlideBoundaries = slideBoundaries ?? Array.Empty<Boundary>(); Position = pos;
              Parts = isSlide ? Array.Empty<Part>() : new[] { new Part(node, leaves, boundaries) }; }

            /// <summary>LOCKSTEP reveal: several sibling parts revealed by ONE nav stop.</summary>
            public SubStep(Part[] parts, int topLevel, StepPosition pos)
            {
                IsSlide = false; Parts = parts ?? Array.Empty<Part>();
                Node = Parts.Length > 0 ? Parts[0].Node : null;
                Boundaries = Parts.Length > 0 ? Parts[0].Chain : Array.Empty<Boundary>();
                SlideBoundaries = Array.Empty<Boundary>();
                int n = 0; foreach (Part p in Parts) n += p.Leaves.Length;
                var all = new GameObject[n]; int w = 0;
                foreach (Part p in Parts) { Array.Copy(p.Leaves, 0, all, w, p.Leaves.Length); w += p.Leaves.Length; }
                Leaves = all;
                TopLevelIndex = topLevel; Position = pos;
            }

            /// <summary>The primary (first) sliding boundary — for visibility/viewpoint queries that need one
            /// representative node. Null on a reveal stop.</summary>
            public Boundary SlideBoundary => SlideBoundaries.Length > 0 ? SlideBoundaries[0] : null;
        }

        SubStep[] _subSteps = Array.Empty<SubStep>();
        Boundary[] _boundaries = Array.Empty<Boundary>();
        readonly Dictionary<Transform, Vector3> _bodyHomeLocal = new Dictionary<Transform, Vector3>();

        public int StepCount => _steps?.Length ?? 0;          // TOP-LEVEL step count (server step space)
        public int SubStepCount => _subSteps.Length;
        public int CurrentIndex => _currentIndex;             // SUB-STEP index

        /// <summary>Builds the TOP-LEVEL step array AND the sub-step model from stepsRoot's children.
        /// Idempotent — safe to call before Init. (No name-search fallback under multi-model.)</summary>
        public void BuildSteps()
        {
            if (_steps != null) return;
            if (stepsRoot == null)
            {
                Debug.LogError("[StepView] stepsRoot not assigned — assign it or call SetStepsRoot.");
                _steps = Array.Empty<GameObject>();
                BuildSubStepModel();
                return;
            }
            int n = stepsRoot.transform.childCount;
            _steps = new GameObject[n];
            for (int i = 0; i < n; i++) _steps[i] = stepsRoot.transform.GetChild(i).gameObject;
            BuildSubStepModel();
        }

        readonly HashSet<string> _lockstepGroups = new HashSet<string>();

        /// <summary>Group names (submodel boundary nodes, e.g. "step_75_01") flagged to build IN LOCKSTEP with
        /// their siblings (FlyInConfig.FlyInSubmodelEntry.lockstepSiblings). Must be set BEFORE
        /// <see cref="SetStepsRoot"/> — the zip decision is baked into the sub-step model. The composition
        /// root passes the active profile's set on every model load.</summary>
        public void SetLockstepGroups(IEnumerable<string> groupNames)
        {
            _lockstepGroups.Clear();
            if (groupNames != null)
                foreach (string n in groupNames)
                    if (!string.IsNullOrEmpty(n)) _lockstepGroups.Add(n);
        }

        /// <summary>Re-point at a different model's step hierarchy (model switch). Nulls the cached array FIRST
        /// so BuildSteps' idempotent guard doesn't make the rebuild a no-op, and resets the current sub-step
        /// to 0. Re-point only — does NOT touch the StepChanged subscription (set up once in Init).</summary>
        public void SetStepsRoot(GameObject root)
        {
            if (root == null) { Debug.LogError("[StepView] SetStepsRoot called with null."); return; }
            stepsRoot = root;
            _steps = null;
            _currentIndex = 0;
            BuildSteps();
        }

        /// <summary>Per-TOP-LEVEL-step LEAF-piece NAMES (recursing through submodel group nodes), for
        /// AssemblyModel construction by the composition root. DFS pre-order so ids stay aligned with the
        /// server.</summary>
        public IReadOnlyList<IReadOnlyList<string>> AllStepChildNames()
        {
            BuildSteps();
            var result = new List<IReadOnlyList<string>>(_steps.Length);
            foreach (GameObject step in _steps)
            {
                var names = new List<string>();
                if (step != null) CollectLeafNames(step.transform, names);
                result.Add(names);
            }
            return result;
        }

        // ─────────────────────── leaf / group-node enumeration (nested-submodel aware) ───────────────────────
        // The nesting rule + leaf enumeration live in the shared Lego.Presentation.StepHierarchy.

        static bool IsGroupNode(Transform t) => StepHierarchy.IsGroupNode(t);
        static void CollectLeaves(Transform root, List<GameObject> outLeaves) => StepHierarchy.CollectLeaves(root, outLeaves);
        static void CollectLeafNames(Transform root, List<string> outNames) => StepHierarchy.CollectLeafNames(root, outNames);
        static void CollectLeafNames(Transform root, HashSet<string> outNames) => StepHierarchy.CollectLeafNames(root, outNames);
        static bool HasGroupChild(Transform t) => StepHierarchy.HasGroupChild(t);

        public void Init(MessageBus bus)
        {
            if (_inited) return;   // subscriptions are not idempotent — Init runs exactly once
            _inited = true;
            BuildSteps();
            _sub = bus.Subscribe<StepChanged>(OnStepChanged);
        }

        /// <summary>Cumulative SUB-STEP visibility: reveal every sub-step ≤ Index; activate each staging
        /// boundary once its first descendant sub-step is reached. (Position of staged pieces is the
        /// AnimationView's job — this view only toggles active state.)</summary>
        void OnStepChanged(StepChanged e)
        {
            _currentIndex = e.Index;
            if (_subSteps.Length == 0) return;
            int k = e.Index;
            // Reveal stops toggle their leaf-only group node(s) by index — EVERY part of a lockstep stop;
            // slide stops have no node (no new geometry).
            for (int i = 0; i < _subSteps.Length; i++)
                foreach (SubStep.Part p in _subSteps[i].Parts)
                    if (p.Node != null) p.Node.gameObject.SetActive(i <= k);
            // Boundaries (submodel/sub-submodel containers + top-level submodel roots): active once entered.
            for (int b = 0; b < _boundaries.Length; b++)
                if (_boundaries[b].Node != null) _boundaries[b].Node.gameObject.SetActive(_boundaries[b].FirstStopIndex <= k);
        }

        // ─────────────────────── geometry queries (used by Animation/Highlight/PieceId views) ───────────────────────

        public GameObject StepObject(int index) =>
            _steps != null && index >= 0 && index < _steps.Length ? _steps[index] : null;

        public Transform StepTransform(int index)
        {
            GameObject go = StepObject(index);
            return go != null ? go.transform : null;
        }

        public Transform CurrentStepTransform() => StepTransform(SubStepTopLevel(_currentIndex));

        /// <summary>The WHOLE assembled model's transform (the parent of every step) — a descendant of the
        /// ArUco-posed modelRoot, so a localScale/rotation here composes under the board pose instead of being
        /// overwritten by it. Re-pointed per model (it IS stepsRoot). Used by view manipulation (zoom/rotate).</summary>
        public Transform StepsRootTransform() => stepsRoot != null ? stepsRoot.transform : null;

        /// <summary>TOP-LEVEL step visibility (server-aligned). Whether the step container is active in
        /// the hierarchy.</summary>
        public bool IsStepVisible(int index)
        {
            GameObject go = StepObject(index);
            return go != null && go.activeInHierarchy;
        }

        /// <summary>NAV-STOP visibility — whether the stop's geometry is active (used by replay). For a reveal
        /// that's its leaf-only group; for a slide it's the sliding boundary's container.</summary>
        public bool IsSubStepVisible(int subIndex)
        {
            if (subIndex < 0 || subIndex >= _subSteps.Length) return false;
            SubStep s = _subSteps[subIndex];
            Transform n = s.IsSlide ? (s.SlideBoundary != null ? s.SlideBoundary.Node : null) : s.Node;
            return n != null && n.gameObject.activeInHierarchy;
        }

        /// <summary>New LEAF pieces at TOP-LEVEL <paramref name="index"/> = leaves not present in step index-1
        /// (all at step 0), recursing through submodel group nodes in DFS pre-order. Matches the monolith's
        /// GetNewPiecesAt so on-screen ids stay aligned with coordinates.json. Used by coords export and the
        /// placement-correction reproduce path (NOT by sub-step navigation).</summary>
        public List<GameObject> NewPieces(int index)
        {
            var list = new List<GameObject>();
            if (_steps == null || index < 0 || index >= _steps.Length || _steps[index] == null) return list;

            if (index == 0) { CollectLeaves(_steps[index].transform, list); return list; }

            var prevNames = new HashSet<string>();
            if (_steps[index - 1] != null) CollectLeafNames(_steps[index - 1].transform, prevNames);

            var cur = new List<GameObject>();
            CollectLeaves(_steps[index].transform, cur);
            foreach (GameObject g in cur)
                if (!prevNames.Contains(g.name)) list.Add(g);
            return list;
        }

        /// <summary>Leaf piece by name anywhere within a TOP-LEVEL step (recurses through submodel group
        /// nodes) — name-fallback for placement correction.</summary>
        public GameObject FindPieceByName(int stepIndex, string name)
        {
            Transform stepTr = StepTransform(stepIndex);
            if (stepTr == null || string.IsNullOrEmpty(name)) return null;
            var leaves = new List<GameObject>();
            CollectLeaves(stepTr, leaves);
            foreach (GameObject g in leaves) if (g.name == name) return g;
            return null;
        }

        // ─────────────────────── sub-step accessors (drive the per-sub-step staging animation) ───────────────────────

        /// <summary>The leaf parts introduced at SUB-STEP <paramref name="k"/> (its leaf-only group's parts) —
        /// exactly what the user must place now. No name-diff (each leaf lives in one sub-step), so recurring
        /// part names across sub-steps are never dropped.</summary>
        public IReadOnlyList<GameObject> SubStepLeaves(int k) =>
            k >= 0 && k < _subSteps.Length ? _subSteps[k].Leaves : Array.Empty<GameObject>();

        /// <summary>The ancestor staging boundaries of SUB-STEP <paramref name="k"/>, OUTERMOST first. Empty
        /// for a flat top-level step. On a LOCKSTEP stop this is the FIRST part's chain — use
        /// <see cref="SubStepParts"/> for per-part chains.</summary>
        public Boundary[] SubStepBoundaries(int k) =>
            k >= 0 && k < _subSteps.Length ? _subSteps[k].Boundaries : Array.Empty<Boundary>();

        /// <summary>Every staging boundary of the current sub-step model (for per-boundary features like the
        /// flipped build).</summary>
        public IReadOnlyList<Boundary> AllBoundaries => _boundaries;

        /// <summary>The PARTS of reveal stop <paramref name="k"/> — one per sibling on a lockstep stop, one on
        /// a normal reveal (node + leaves + own ancestor chain), none on a slide stop. The parts-aware way to
        /// resolve per-leaf staging.</summary>
        public IReadOnlyList<SubStep.Part> SubStepParts(int k) =>
            k >= 0 && k < _subSteps.Length ? _subSteps[k].Parts : Array.Empty<SubStep.Part>();

        /// <summary>The TOP-LEVEL step index that owns SUB-STEP <paramref name="k"/> (its step-local frame).</summary>
        public int SubStepTopLevel(int k) =>
            k >= 0 && k < _subSteps.Length ? _subSteps[k].TopLevelIndex : 0;

        /// <summary>True if nav stop <paramref name="k"/> is a SLIDE (assembled boundary → parent), not a reveal.</summary>
        public bool IsSlideStop(int k) => k >= 0 && k < _subSteps.Length && _subSteps[k].IsSlide;

        /// <summary>The primary boundary that slides at nav stop <paramref name="k"/> (null if it isn't a slide
        /// stop). For a combined multi-submodel slide this is the FIRST of them — use <see cref="SlideBoundariesAt"/>
        /// for the whole set.</summary>
        public Boundary SlideBoundaryAt(int k) =>
            k >= 0 && k < _subSteps.Length ? _subSteps[k].SlideBoundary : null;

        /// <summary>ALL sibling boundaries that slide at nav stop <paramref name="k"/>, in attach order (usually
        /// one; several when a passive container's submodels attach together). Empty if it isn't a slide stop.</summary>
        public Boundary[] SlideBoundariesAt(int k) =>
            k >= 0 && k < _subSteps.Length ? _subSteps[k].SlideBoundaries : Array.Empty<Boundary>();

        /// <summary>The scene NODE name of nav stop <paramref name="k"/> — the leaf-only group for a reveal, or
        /// the sliding boundary's node for a slide. Used to look up the authored per-step viewpoint. Empty when
        /// out of range or the node is missing.</summary>
        public string SubStepNodeName(int k)
        {
            if (k < 0 || k >= _subSteps.Length) return string.Empty;
            SubStep s = _subSteps[k];
            Transform n = s.IsSlide ? (s.SlideBoundary != null ? s.SlideBoundary.Node : null) : s.Node;
            return n != null ? n.name : string.Empty;
        }

        /// <summary>Each leaf's authored body-home localPosition (captured at build, when nothing is staged).
        /// The single source of truth for the staging residual snap and slide endpoints.</summary>
        public bool TryBodyHome(Transform leaf, out Vector3 home) => _bodyHomeLocal.TryGetValue(leaf, out home);

        /// <summary>Snap EVERY leaf back to its authored body home. Called before a model switch so no leaf is
        /// left displaced at a staging spot (which would corrupt the next body-home capture on switch-back).</summary>
        public void SnapAllLeavesHome()
        {
            foreach (KeyValuePair<Transform, Vector3> kv in _bodyHomeLocal)
                if (kv.Key != null) kv.Key.localPosition = kv.Value;
        }

        /// <summary>The sub-step→top-level map for <see cref="StepState"/>.Reconfigure.</summary>
        public int[] BuildNavToTop()
        {
            var arr = new int[_subSteps.Length];
            for (int i = 0; i < _subSteps.Length; i++) arr[i] = _subSteps[i].TopLevelIndex;
            return arr;
        }

        /// <summary>The per-sub-step breadcrumbs for <see cref="StepState"/>.Reconfigure / the counter.</summary>
        public StepPosition[] BuildPositions()
        {
            var arr = new StepPosition[_subSteps.Length];
            for (int i = 0; i < _subSteps.Length; i++) arr[i] = _subSteps[i].Position;
            return arr;
        }

        /// <summary>Per-nav-stop "is a slide/attach stop" flags for <see cref="StepState"/>.Reconfigure (so the
        /// counter can mark it as an "Attach" step).</summary>
        public bool[] BuildIsAttach()
        {
            var arr = new bool[_subSteps.Length];
            for (int i = 0; i < _subSteps.Length; i++) arr[i] = _subSteps[i].IsSlide;
            return arr;
        }

        /// <summary>Per-nav-stop scene NODE names for <see cref="StepState"/>.Reconfigure — the key the
        /// Step-Summary panel sends as ?sub=&lt;node&gt; so the server returns just this sub-step's text
        /// (matches the CSV/xlsx `node` column). Parallel to <see cref="BuildNavToTop"/>.</summary>
        public string[] BuildNodeNames()
        {
            var arr = new string[_subSteps.Length];
            for (int i = 0; i < _subSteps.Length; i++) arr[i] = SubStepNodeName(i);
            return arr;
        }

        // ─────────────────────── sub-step model build ───────────────────────

        void BuildSubStepModel()
        {
            var subs = new List<SubStep>();
            var bounds = new List<Boundary>();
            _bodyHomeLocal.Clear();

            if (_steps != null)
            {
                int topCount = _steps.Length;
                var path = new List<StepPosition.Level>();
                var chain = new List<Boundary>();
                for (int ti = 0; ti < topCount; ti++)
                {
                    if (_steps[ti] == null) continue;
                    path.Add(new StepPosition.Level(ti, topCount));
                    Walk(_steps[ti].transform, ti, depth: 1, path, chain, subs, bounds, null);
                    path.RemoveAt(path.Count - 1);
                }
            }

            _subSteps = subs.ToArray();
            _boundaries = bounds.ToArray();
            CaptureBodyHomes();
        }

        /// <summary>DFS pre-order. A "step_" group with no group children is a REVEAL stop (emit it). A group
        /// WITH group children is a staging BOUNDARY: emit its children, then emit a SLIDE stop (its own
        /// trigger) for the boundary. A MIXED TOP-LEVEL step (direct parts AND group children, e.g. 77243
        /// step_69) is NOT a boundary — the step container is the body frame itself, so its direct parts fly
        /// STRAIGHT to their body home in child order, and each submodel child builds at staging then slides
        /// in on its own (a leaf-only submodel child is forced to be a boundary so it still attaches as an
        /// assembled unit). A NESTED mixed node stays a boundary like any submodel: its direct parts reveal at
        /// its staging spot and ride its slide.</summary>
        void Walk(Transform node, int topLevel, int depth, List<StepPosition.Level> path,
                  List<Boundary> chain, List<SubStep> subs, List<Boundary> bounds, List<Boundary> deferSlides)
        {
            var groupChildren = new List<Transform>();
            bool hasPart = false;
            foreach (Transform c in node)
                if (IsGroupNode(c)) groupChildren.Add(c); else hasPart = true;

            if (groupChildren.Count == 0)
            {
                // Leaf-only group → a reveal stop.
                var leaves = new List<GameObject>();
                CollectLeaves(node, leaves);
                subs.Add(new SubStep(false, node, leaves.ToArray(), topLevel, chain.ToArray(), Array.Empty<Boundary>(),
                                     new StepPosition(path.ToArray())));
                return;
            }

            // Does this node introduce its OWN pieces — a direct part, or a direct leaf-only sub-step
            // group? If NOT (all its children are themselves submodel containers) it is a PASSIVE
            // build-step grouping: e.g. a top-level step that just holds its submodel(s), or a
            // submodel's internal step that only places a sub-submodel. A passive node is NOT a
            // staging boundary — it neither slides nor joins the staging chain — so its submodels
            // slide individually and every real submodel sits at a uniform fly-in depth.
            bool hasOwnReveal = hasPart;
            for (int gi = 0; !hasOwnReveal && gi < groupChildren.Count; gi++)
                if (!HasGroupChild(groupChildren[gi])) hasOwnReveal = true;

            if (!hasOwnReveal)
            {
                // LOCKSTEP: when EVERY sibling submodel of this passive container is flagged (config's
                // lockstepSiblings — symmetric left/right assemblies) and none nests a deeper submodel, ZIP
                // their build sub-steps: nav stop k reveals the k-th sub-step of every sibling at once (each
                // side staging under its OWN boundary), a shorter sibling simply sits finished, and the
                // combined slide still comes only after all columns — one advance drives both sides.
                if (groupChildren.Count >= 2 && LockstepZippable(groupChildren))
                {
                    EmitLockstep(groupChildren, topLevel, path, chain, subs, bounds);
                    return;
                }
                // Passive build-step container. BUILD-THEN-ATTACH: when it holds 2+ submodels, reveal ALL
                // of them first and only THEN attach them — as a SINGLE nav stop where they slide into the
                // body one after another (like a flat step's multiple root pieces flying in in sequence),
                // instead of one manual trigger per submodel. So every sub-assembly is fully built before any
                // attaches, and each stages on its own fly-in side so the simultaneously-staged sub-assemblies
                // don't overlap. (A single submodel: unchanged — it keeps its own slide via the boundary branch.)
                if (groupChildren.Count >= 2)
                {
                    var built = new List<Boundary>();
                    for (int gi = 0; gi < groupChildren.Count; gi++)
                    {
                        path.Add(new StepPosition.Level(gi, groupChildren.Count));
                        Walk(groupChildren[gi], topLevel, depth + 1, path, chain, subs, bounds, built);
                        path.RemoveAt(path.Count - 1);
                    }
                    if (built.Count > 0)
                    {
                        int slideIndex = subs.Count;
                        foreach (Boundary b in built) b.SlideStopIndex = slideIndex;   // all share ONE combined slide stop
                        // Breadcrumb = the passive container's own path (this stop attaches all its submodels).
                        subs.Add(new SubStep(true, null, Array.Empty<GameObject>(), topLevel,
                                             Array.Empty<Boundary>(), built.ToArray(), new StepPosition(path.ToArray())));
                    }
                    return;
                }
                for (int gi = 0; gi < groupChildren.Count; gi++)
                {
                    path.Add(new StepPosition.Level(gi, groupChildren.Count));
                    Walk(groupChildren[gi], topLevel, depth + 1, path, chain, subs, bounds, null);
                    path.RemoveAt(path.Count - 1);
                }
                return;
            }

            // MIXED TOP-LEVEL step (direct parts AND submodel children, e.g. 77243 step_69 = loose
            // 20482 + submodel step_69_01). The step container IS the body frame, so staging the loose
            // parts under a step-wide boundary would hold everything back for one combined end-of-step
            // slide. Instead the step behaves like the flat-step + submodel steps it is composed of:
            // direct parts fly STRAIGHT to their body home in child order, and each submodel child
            // builds at staging then slides in on its own. A LEAF-ONLY submodel child is forced to be
            // a boundary (EmitBoundary) so it still builds aside and attaches as an assembled unit.
            if (depth == 1 && hasPart)
            {
                var topUnits = ChildUnits(node);
                for (int ui = 0; ui < topUnits.Count; ui++)
                {
                    path.Add(new StepPosition.Level(ui, topUnits.Count));
                    if (topUnits[ui] is Transform g)
                    {
                        if (HasGroupChild(g)) Walk(g, topLevel, depth + 1, path, chain, subs, bounds, null);
                        else EmitBoundary(g, topLevel, depth + 1, path, chain, subs, bounds, null);
                    }
                    else
                        subs.Add(new SubStep(false, node, ((List<GameObject>)topUnits[ui]).ToArray(), topLevel,
                                             chain.ToArray(), Array.Empty<Boundary>(), new StepPosition(path.ToArray())));
                    path.RemoveAt(path.Count - 1);
                }
                return;
            }

            // Staging boundary (a submodel): reveal/slide its children first, then emit its own
            // slide-into-parent stop. A NESTED mixed node (direct parts AND submodel groups) is a
            // boundary like any other: its direct parts reveal at the staging area as their own nav
            // stop(s), keyed by the boundary node, in scene child order.
            EmitBoundary(node, topLevel, depth, path, chain, subs, bounds, deferSlides);
        }

        /// <summary>Emits <paramref name="node"/> as a staging BOUNDARY: its children reveal/slide first (part
        /// runs share one stop, group children recurse), then its own slide-into-parent stop. Depth = ancestor
        /// boundary count + 1 = the submodel NESTING depth (EXCLUDING passive build-step levels), used to scale
        /// the fly-in staging distance. Works on a leaf-only node too (one reveal stop + its slide) — used to
        /// force a mixed top-level step's leaf-only submodel child to attach as an assembled unit.</summary>
        void EmitBoundary(Transform node, int topLevel, int depth, List<StepPosition.Level> path,
                          List<Boundary> chain, List<SubStep> subs, List<Boundary> bounds, List<Boundary> deferSlides)
        {
            var boundary = new Boundary(node.name, chain.Count + 1, node, subs.Count);
            bounds.Add(boundary);
            chain.Add(boundary);
            var units = ChildUnits(node);
            for (int ui = 0; ui < units.Count; ui++)
            {
                path.Add(new StepPosition.Level(ui, units.Count));
                if (units[ui] is Transform g)
                    Walk(g, topLevel, depth + 1, path, chain, subs, bounds, null);
                else
                    subs.Add(new SubStep(false, node, ((List<GameObject>)units[ui]).ToArray(), topLevel,
                                         chain.ToArray(), Array.Empty<Boundary>(), new StepPosition(path.ToArray())));
                path.RemoveAt(path.Count - 1);
            }
            chain.RemoveAt(chain.Count - 1);
            boundary.slidePos = new StepPosition(path.ToArray());
            // If a passive parent is deferring its children's attaches (build-then-attach), hand it this
            // boundary instead of emitting the slide now — it attaches all its sub-assemblies after they
            // are all built. Otherwise attach immediately (normal depth-first order).
            if (deferSlides != null) { deferSlides.Add(boundary); return; }
            boundary.SlideStopIndex = subs.Count;
            subs.Add(new SubStep(true, null, Array.Empty<GameObject>(), topLevel, Array.Empty<Boundary>(),
                                 new[] { boundary }, boundary.slidePos));
        }

        /// <summary>Splits <paramref name="node"/>'s children, in scene child order, into build UNITS: each
        /// element is either a Transform (a "step_" group child) or a List&lt;GameObject&gt; (a run of
        /// consecutive direct parts, which share one reveal stop).</summary>
        static List<object> ChildUnits(Transform node)
        {
            var units = new List<object>();
            List<GameObject> partRun = null;
            foreach (Transform c in node)
            {
                if (IsGroupNode(c)) { partRun = null; units.Add(c); }
                else
                {
                    if (partRun == null) { partRun = new List<GameObject>(); units.Add(partRun); }
                    partRun.Add(c.gameObject);
                }
            }
            return units;
        }

        /// <summary>All of <paramref name="children"/> are flagged lockstep AND simple boundaries (their group
        /// children are all leaf-only — a nested sub-submodel would put slide stops inside the zip, which the
        /// lockstep merge doesn't model).</summary>
        bool LockstepZippable(List<Transform> children)
        {
            foreach (Transform c in children)
            {
                if (!_lockstepGroups.Contains(c.name)) return false;
                foreach (Transform gc in c)
                    if (IsGroupNode(gc) && HasGroupChild(gc)) return false;   // nested boundary — unsupported
            }
            return true;
        }

        /// <summary>Emits the LOCKSTEP nav stops for sibling boundaries: column k = one multi-part reveal stop
        /// holding the k-th leaf-only sub-step of every sibling (each part carrying its own boundary chain),
        /// then ONE combined slide stop attaching all siblings (the normal build-then-attach ending). A
        /// sibling's trailing direct parts (rare mixed node) become its last column.</summary>
        void EmitLockstep(List<Transform> children, int topLevel, List<StepPosition.Level> path,
                          List<Boundary> chain, List<SubStep> subs, List<Boundary> bounds)
        {
            var sibBoundaries = new List<Boundary>(children.Count);
            var sibUnits = new List<List<SubStep.Part>>(children.Count);
            foreach (Transform child in children)
            {
                var b = new Boundary(child.name, chain.Count + 1, child, subs.Count);
                bounds.Add(b); sibBoundaries.Add(b);
                var chainWithB = new Boundary[chain.Count + 1];
                chain.CopyTo(chainWithB); chainWithB[chain.Count] = b;

                var units = new List<SubStep.Part>();
                var looseParts = new List<GameObject>();
                foreach (Transform gc in child)
                {
                    if (IsGroupNode(gc))
                    {
                        var lv = new List<GameObject>();
                        CollectLeaves(gc, lv);
                        units.Add(new SubStep.Part(gc, lv.ToArray(), chainWithB));
                    }
                    else looseParts.Add(gc.gameObject);
                }
                if (looseParts.Count > 0)
                    units.Add(new SubStep.Part(child, looseParts.ToArray(), chainWithB));
                sibUnits.Add(units);
            }

            int columns = 0;
            foreach (List<SubStep.Part> u in sibUnits) columns = Mathf.Max(columns, u.Count);

            for (int k = 0; k < columns; k++)
            {
                var parts = new List<SubStep.Part>(children.Count);
                foreach (List<SubStep.Part> u in sibUnits)
                    if (k < u.Count) parts.Add(u[k]);   // a finished sibling contributes nothing — it waits
                path.Add(new StepPosition.Level(k, columns));
                subs.Add(new SubStep(parts.ToArray(), topLevel, new StepPosition(path.ToArray())));
                path.RemoveAt(path.Count - 1);
            }

            // The combined attach: all siblings share ONE slide stop, exactly like build-then-attach.
            int slideIndex = subs.Count;
            var slidePos = new StepPosition(path.ToArray());
            foreach (Boundary b in sibBoundaries) { b.SlideStopIndex = slideIndex; b.slidePos = slidePos; }
            subs.Add(new SubStep(true, null, Array.Empty<GameObject>(), topLevel,
                                 Array.Empty<Boundary>(), sibBoundaries.ToArray(), slidePos));
        }

        /// <summary>Captures every sub-step leaf's authored localPosition (pieces are at body home at build —
        /// the model was just loaded/snapped home before this runs).</summary>
        void CaptureBodyHomes()
        {
            foreach (SubStep s in _subSteps)
                foreach (GameObject g in s.Leaves)
                    if (g != null) _bodyHomeLocal[g.transform] = g.transform.localPosition;
        }

        // ─────────────────────── IStepCoordinateSource (TOP-LEVEL) ───────────────────────

        /// <summary>One representative (rotation-invariant) step-local centroid per new piece, every TOP-LEVEL
        /// step. Step is 1-based (index + StepOffset) and ids are new-piece enumeration order.</summary>
        public List<StepCoordinates> BuildAllStepCoordinates()
        {
            BuildSteps();
            var steps = new List<StepCoordinates>(_steps.Length);
            for (int i = 0; i < _steps.Length; i++)
            {
                Transform stepTr = _steps[i] != null ? _steps[i].transform : null;
                var pieces = new List<CoordItem>();
                int id = 0;
                foreach (GameObject piece in NewPieces(i))
                {
                    if (piece == null || stepTr == null) continue;
                    Vector3 c = RepresentativeCoord(piece, stepTr);
                    pieces.Add(new CoordItem { Id = id++, Name = piece.name, Coord = new[] { c.x, c.y, c.z } });
                }
                steps.Add(new StepCoordinates { Step = i + StepState.StepOffset, Pieces = pieces });
            }
            return steps;
        }

        /// <summary>The piece's mesh-local bounds CENTER (rotation-invariant) in step-local space.</summary>
        static Vector3 RepresentativeCoord(GameObject piece, Transform stepTr)
        {
            var mf = piece.GetComponentInChildren<MeshFilter>(true);
            if (mf != null && mf.sharedMesh != null)
            {
                Vector3 world = mf.transform.TransformPoint(mf.sharedMesh.bounds.center);
                return stepTr.InverseTransformPoint(world);
            }
            var r = piece.GetComponentInChildren<Renderer>(true);
            if (r != null) return stepTr.InverseTransformPoint(r.bounds.center);
            return stepTr.InverseTransformPoint(piece.transform.position);
        }

        void OnDestroy() => _sub?.Dispose();
    }
}
