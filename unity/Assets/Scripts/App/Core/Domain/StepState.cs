using System;

namespace Lego.Core.Domain
{
    /// <summary>
    /// The CLIENT-OWNED source of truth for navigation. Navigates the flattened SUB-STEP sequence (every
    /// leaf-only "step_" group, incl. nested sub-submodels) — <see cref="CurrentIndex"/> is the sub-step
    /// index. The SERVER, however, only tracks the coarse top-level steps (coordinates.json / RAG are per
    /// top-level step), so <see cref="TopLevelIndex"/>/<see cref="ServerStep"/> map the current sub-step
    /// back to its owning top-level step via the injected <c>navToTop</c> map. The only place navigation
    /// rules live (clamp, the "ignore the initial server sync once the user has moved" reconcile rule).
    /// Mutated through a single guarded API — modules call TryNext/TryPrev/TryJumpToServerStep; nobody pokes
    /// the index. Pure C#, unit-testable headless.
    ///
    /// A FLAT model (no submodels — e.g. the easy car) reconfigures with an IDENTITY map, so sub-step ==
    /// top-level and every derived value collapses to the pre-submodel behavior (ServerStep == index + 1).
    /// </summary>
    public sealed class StepState
    {
        /// <summary>Server numbers top-level steps from 1; topLevelIndex = serverStep - StepOffset.</summary>
        public const int StepOffset = 1;

        // NOT readonly: a model switch re-points this same shared instance via Reconfigure (it is held by
        // reference across NavigationModule/ActionDispatch/Verification/ChatPanelView, so it must mutate
        // in place rather than be replaced).
        int[] _navToTop;                 // sub-step index -> owning top-level step index (monotonic non-decreasing)
        StepPosition[] _positions;       // sub-step index -> hierarchical breadcrumb
        bool[] _isAttach;                // sub-step index -> true if this is a slide/attach stop (not a reveal)
        string[] _nodeNames;             // sub-step index -> scene node name (reveal leaf / slide boundary), "" if flat
        int _topLevelCount;              // distinct top-level step count (server's step space)

        public int CurrentIndex { get; private set; }   // SUB-STEP index (navigation cursor)
        public bool UserHasMoved { get; private set; }

        /// <summary>The top-level step (0-based) that owns the current sub-step — the server's step space.</summary>
        public int TopLevelIndex => _navToTop.Length == 0 ? 0 : _navToTop[CurrentIndex];

        /// <summary>The server step (1-based) for the current sub-step. Changes only at top-level boundaries.</summary>
        public int ServerStep => TopLevelIndex + StepOffset;

        /// <summary>Hierarchical breadcrumb for the current sub-step (top-level first). Default when empty.</summary>
        public StepPosition CurrentPosition =>
            _positions.Length == 0 ? default : _positions[CurrentIndex];

        /// <summary>Scene node name of the current sub-step (reveal leaf group or slide boundary) — the key the
        /// server uses to answer GET /instructions/{step}?sub=&lt;node&gt; with just this sub-step's text. "" on a
        /// flat model or when node names weren't supplied.</summary>
        public string CurrentNode =>
            _nodeNames != null && CurrentIndex >= 0 && CurrentIndex < _nodeNames.Length && _nodeNames[CurrentIndex] != null
                ? _nodeNames[CurrentIndex] : "";

        /// <summary>True when the current nav stop is a SLIDE/attach stop (a fully-assembled submodel sliding
        /// into its parent — its own trigger), not a piece reveal. Always false on a flat model.</summary>
        public bool CurrentIsAttach =>
            _isAttach.Length != 0 && _isAttach[CurrentIndex];

        /// <summary>True when the current sub-step is the LAST sub-step of its top-level step — i.e. the
        /// top-level step is complete and nothing is mid-assembly (verify/reverse/replay are meaningful).</summary>
        public bool AtTopLevelBoundary =>
            _navToTop.Length == 0 ||
            CurrentIndex == _navToTop.Length - 1 ||
            _navToTop[CurrentIndex + 1] != _navToTop[CurrentIndex];

        /// <summary>Flat (identity) construction: sub-step == top-level. Used for the empty placeholder and
        /// kept for the headless unit tests, whose 1:1 ServerStep == index + 1 contract this preserves.</summary>
        public StepState(int stepCount, int startIndex = 0)
        {
            BuildIdentity(Math.Max(0, stepCount));
            CurrentIndex = Clamp(startIndex);
        }

        /// <summary>Re-point the SAME instance at a FLAT model (identity map). Back-compat overload.</summary>
        public void Reconfigure(int stepCount)
        {
            BuildIdentity(Math.Max(0, stepCount));
            CurrentIndex = 0;
            UserHasMoved = false;
        }

        /// <summary>Re-point the SAME instance at a SUB-STEP sequence: <paramref name="navToTop"/> maps each
        /// sub-step to its owning top-level step, <paramref name="positions"/> are the per-sub-step
        /// breadcrumbs, and <paramref name="topLevelCount"/> is the server's step count. Back to sub-step 0,
        /// UserHasMoved cleared so the post-switch reconcile can position the new model.</summary>
        public void Reconfigure(int[] navToTop, int topLevelCount, StepPosition[] positions, bool[] isAttach,
                                string[] nodeNames = null)
        {
            _navToTop = navToTop ?? Array.Empty<int>();
            _positions = positions ?? Array.Empty<StepPosition>();
            _isAttach = isAttach ?? Array.Empty<bool>();
            _nodeNames = nodeNames ?? Array.Empty<string>();
            _topLevelCount = Math.Max(0, topLevelCount);
            CurrentIndex = 0;
            UserHasMoved = false;
        }

        public bool CanNext => CurrentIndex < _navToTop.Length - 1;
        public bool CanPrev => CurrentIndex > 0;

        /// <summary>Advance one sub-step. Returns false (no change) at the last sub-step.</summary>
        public bool TryNext(out int newIndex)
        {
            if (!CanNext) { newIndex = CurrentIndex; return false; }
            UserHasMoved = true;
            CurrentIndex++;
            newIndex = CurrentIndex;
            return true;
        }

        /// <summary>Go back one sub-step. Returns false (no change) at sub-step 0.</summary>
        public bool TryPrev(out int newIndex)
        {
            if (!CanPrev) { newIndex = CurrentIndex; return false; }
            UserHasMoved = true;
            CurrentIndex--;
            newIndex = CurrentIndex;
            return true;
        }

        /// <summary>
        /// Initial sync to the server's TOP-LEVEL step: jump to that step's FIRST sub-step. Ignored once the
        /// user has navigated manually, so a late sync never yanks them back. Returns false when ignored or
        /// the server step is out of range.
        /// </summary>
        public bool TryJumpToServerStep(int serverStep)
        {
            if (UserHasMoved) return false;
            int top = serverStep - StepOffset;
            if (top < 0 || top >= _topLevelCount) return false;
            int idx = FirstSubStepOfTopLevel(top);
            if (idx < 0) return false;
            CurrentIndex = idx;
            return true;
        }

        /// <summary>Experimenter-driven jump to a top-level step's FIRST sub-step — unlike
        /// <see cref="TryJumpToServerStep"/> this works after the user has navigated (remote /monitor
        /// control, segment-start positioning). Counts as user movement so a late startup-style sync can
        /// never yank the participant away from where the experimenter put them.</summary>
        public bool TryForceJumpToServerStep(int serverStep)
        {
            int top = serverStep - StepOffset;
            if (top < 0 || top >= _topLevelCount) return false;
            int idx = FirstSubStepOfTopLevel(top);
            if (idx < 0) return false;
            UserHasMoved = true;
            CurrentIndex = idx;
            return true;
        }

        int FirstSubStepOfTopLevel(int top)
        {
            for (int i = 0; i < _navToTop.Length; i++)
                if (_navToTop[i] == top) return i;
            return -1;
        }

        void BuildIdentity(int count)
        {
            _navToTop = new int[count];
            _positions = new StepPosition[count];
            _isAttach = new bool[count];   // a flat model has no slide/attach stops
            _nodeNames = new string[count]; // no submodel nodes on an identity/flat map → sub lookup falls back
            for (int i = 0; i < count; i++)
            {
                _navToTop[i] = i;
                _positions[i] = new StepPosition(new[] { new StepPosition.Level(i, count) });
                _nodeNames[i] = "";
            }
            _topLevelCount = count;
        }

        int Clamp(int idx) => _navToTop.Length == 0 ? 0 : Math.Min(Math.Max(0, idx), _navToTop.Length - 1);
    }
}
