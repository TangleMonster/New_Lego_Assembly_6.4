using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Networking;
using TMPro;
using Meta.XR.BuildingBlocks.AIBlocks;
using Newtonsoft.Json;
using HighlightPlus;

/// <summary>
/// Controls the Lego assembly step display and responds to AI action commands
/// broadcast by CustomBackendProvider via LlmAgent.
///
/// Add to any scene GameObject. Wire Inspector fields and it handles:
///   - Step visibility (show/hide step GameObjects)
///   - New-piece highlighting
///   - Zoom / rotate of the current step model
///   - Server step synchronisation
///   - Control panel buttons
/// </summary>
public class AssemblyStepController : MonoBehaviour
{
    // ─────────────────────── Inspector ───────────────────────

    [Header("Server")]
    [Tooltip("Shared server address. Create via Assets -> Create -> Lego -> Server Config.")]
    [SerializeField] private ServerConfig serverConfig;

    [Header("Assembly Steps Root")]
    [Tooltip("Parent GameObject whose children are the per-step assembly GameObjects")]
    [SerializeField] private GameObject stepsRoot;

    [Header("UI")]
    [SerializeField] private TextMeshProUGUI currentStepText;
    [SerializeField] private TextMeshProUGUI totalStepsText;
    [SerializeField] private int             totalSteps = 32;

    [Header("Control Panel Buttons")]
    [SerializeField] private Button nextStepButton;
    [SerializeField] private Button prevStepButton;
    [SerializeField] private Button zoomInButton;
    [SerializeField] private Button zoomOutButton;
    [SerializeField] private Button rotateLeftButton;
    [SerializeField] private Button rotateRightButton;
    [SerializeField] private Button repeatButton;
    [SerializeField] private Button checkButton;
    [Tooltip("Replays the most recent animation — the latest step's fly-in, or the latest " +
             "placement-correction (wrong→right) move, whichever happened last.")]
    [SerializeField] private Button replayLastAnimationButton;

    [Header("Highlight")]
    [Tooltip("Optional profile applied to dynamically-added HighlightEffect components")]
    [SerializeField] private HighlightProfile highlightProfile;
    [Tooltip("How long (seconds) new pieces stay highlighted")]
    [SerializeField] private float highlightDuration = 2f;

    [Header("Fly-In Animation")]
    [Tooltip("Animate each step's new pieces flying into place when advancing")]
    [SerializeField] private bool          enableFlyInAnimation = true;
    [Tooltip("Global DEFAULT fly-in direction. Used for any piece NOT listed in Fly In Overrides below. " +
             "Different Lego pieces attach from different sides — set per-piece exceptions in the overrides.")]
    [SerializeField] private FlyInDirection flyInDirection = FlyInDirection.Top;
    [Tooltip("Default distance (in the step's local units) each piece travels in. " +
             "Can be overridden per piece in Fly In Overrides below.")]
    [SerializeField] private float         flyInDistance = 20f;
    [Tooltip("Seconds for a single piece's fly-in")]
    [SerializeField] private float         flyInDuration = 0.5f;
    [Tooltip("Seconds of delay between consecutive pieces (0 = all together)")]
    [SerializeField] private float         flyInStagger = 1f;
    [Tooltip("Per-piece fly-in direction overrides, keyed by piece NAME (e.g. \"3710_1\", exactly as in " +
             "the step hierarchy / coordinates.json). A piece not listed here uses the global Fly In " +
             "Direction / Distance above. Give several pieces the same direction to fly a group in together.")]
    [SerializeField] private List<FlyInPieceOverride> flyInOverrides = new();

    /// <summary>Side the pieces fly in from. Serialized as int, so order must stay stable.
    /// Custom uses a free Vector3 (see <see cref="FlyInPieceOverride.customDirection"/>).</summary>
    public enum FlyInDirection { Top = 0, Bottom = 1, Left = 2, Right = 3, Front = 4, Back = 5, Custom = 6 }

    /// <summary>
    /// One per-piece fly-in override. The mechanism is identical to the global default — the piece
    /// starts displaced by (direction * distance) in STEP-LOCAL space and eases to its authored spot —
    /// only the direction/distance differ. Lives on the controller (not on the GLB child objects) so it
    /// survives a model re-import, and is the natural place a future auto-detect pass would write into.
    /// </summary>
    [System.Serializable]
    public class FlyInPieceOverride
    {
        [Tooltip("Piece GameObject name, exactly as it appears in the step hierarchy / coordinates.json " +
                 "(e.g. \"3710_1\"). Names are unique per piece, so one entry applies wherever that piece " +
                 "first flies in.")]
        public string pieceName;

        [Tooltip("Direction this piece flies IN from (step-local). Pick Custom to use Custom Direction.")]
        public FlyInDirection direction = FlyInDirection.Top;

        [Tooltip("Step-local direction used ONLY when Direction == Custom. Need not be normalized.")]
        public Vector3 customDirection = Vector3.up;

        [Tooltip("Per-piece travel distance in step-local units. Leave <= 0 to use the global Fly In Distance.")]
        public float distance = 0f;
    }

    [Header("Chat UI")]
    [SerializeField] private LlmAgent       llmAgent;
    [SerializeField] private TMP_InputField chatInputField;
    [SerializeField] private TMP_Text       chatOutputText;
    [SerializeField] private Button         sendChatButton;
    [Tooltip("Submit path used by VerifyPlacement to capture a frame + send the placement " +
             "check through the normal VLM pipeline. Falls back to LlmAgent if unassigned.")]
    [SerializeField] private ImageUploader  imageUploader;

    [Header("Placement Correction")]
    [Tooltip("Seconds the misplaced piece is held at the wrong spot before animating home.")]
    [SerializeField] private float reproduceHoldSeconds   = 1.0f;
    [Tooltip("Seconds for the piece to slide from the wrong spot back to its correct position.")]
    [SerializeField] private float reproduceMoveDuration  = 0.8f;
    [Tooltip("Highlight the misplaced piece while it animates back into place.")]
    [SerializeField] private bool  highlightDuringReproduce = true;
    [Tooltip("Model-RELATIVE (step-local) axis a piece spins about to reproduce a quarter-turn rotation " +
             "error. Default = (0,0,1): this build's vertical/stud axis is its local Z (the GLB is imported " +
             "with a baked orientation, so local Y is a horizontal). Because the axis is LOCAL, the spin " +
             "rides the model's current pose — it stays correct after you GRAB and tilt the model in AR. " +
             "If the spin axis still looks wrong, try (0,0,1) / (0,1,0) / (1,0,0) or their negatives here.")]
    [SerializeField] private Vector3 reproduceSpinAxisLocal = Vector3.forward;

    [Header("Piece Id Labels")]
    [Tooltip("Optional. Floats each new piece's id (matching coordinates.json) over the piece. " +
             "Driven here with GetNewPieces() so the ids stay aligned with the server.")]
    [SerializeField] private PieceIdVisualizer pieceIdViz;
    [Tooltip("Show piece-id labels on the latest step's new pieces when the step changes.")]
    [SerializeField] private bool showPieceIds = true;

    [Header("Debug")]
    [SerializeField] private bool enableDebugLogs = false;

    // ─────────────────────── Events ───────────────────────

    /// <summary>Fired when the displayed step changes. Args: stepIndex, new-piece name list.</summary>
    public static event System.Action<int, List<string>> OnStepChanged;

    // ─────────────────────── State ───────────────────────

    private GameObject[] _steps;
    private int  _currentIndex = 0;  // index into _steps[]
    private int  _serverStep   = 1; // step number as tracked by the server (offset from index)
    private bool _isSyncing        = false;
    private bool _userHasMoved     = false;   // true once the user navigates manually
    // Wall-clock stamp set when VerifyPlacement() fires; -1 when no check is in flight.
    // Used to log the total round-trip time once the placement reply arrives.
    private float _verifyStartTime = -1f;
    private Coroutine _highlightCoroutine = null;
    private readonly List<HighlightEffect> _highlightedEffects = new();
    private Coroutine _flyInCoroutine = null;
    // Pieces currently mid-flight, paired with their authored home pose so an interrupted
    // fly-in OR reproduce can snap them home (position + rotation) instead of stranding
    // them off-screen or left rotated.
    private readonly List<HomePose> _flyInPieces = new();
    // Reverse-playback ("reverse") state: the current step's pieces flown back OUT and LEFT
    // hovering in the air (a disassembly / explode view), each paired with the authored home
    // pose so the forward action can assemble it again. Unlike _flyInPieces — which snaps a
    // piece home the instant its animation is interrupted — hovering pieces are meant to STAY.
    private readonly List<HomePose> _hoveringPieces = new();
    private Coroutine _flyOutCoroutine = null;
    // pieceName -> per-piece fly-in override, built from flyInOverrides. Lazily (re)built so
    // edits to the list in the Inspector during Play mode are picked up.
    private Dictionary<string, FlyInPieceOverride> _flyInOverrideMap;

    private readonly struct HomePose
    {
        public readonly Transform  t;
        public readonly Vector3    pos;
        public readonly Quaternion rot;
        public HomePose(Transform t, Vector3 pos, Quaternion rot) { this.t = t; this.pos = pos; this.rot = rot; }
    }

    // ── Replay-last-animation state ──
    // Remembers the most recent animation so the replay button can re-play it: either a
    // step fly-in (the pieces that flew in) or a placement correction (the wrong_pieces
    // report). _lastAnimStepIndex is the step it played on, so replay is skipped when that
    // step has since been hidden (the user navigated back past it).
    private enum LastAnimKind { None, FlyIn, Reproduce }
    private LastAnimKind _lastAnimKind = LastAnimKind.None;
    private List<GameObject> _lastFlyInPieces;
    private CustomBackendProvider.WrongPiece[] _lastWrongPieces;
    private int _lastAnimStepIndex = -1;

    // Steps are numbered 0-21 on the server; index = serverStep - StepOffset
    private const int StepOffset = 1;

    // ─────────────────────── Lifecycle ───────────────────────

    void Start()
    {
        BuildStepsArray();
        BuildFlyInOverrideMap();
        SetupControlPanel();
        SetupChatUI();

        CustomBackendProvider.OnAssemblyAction += HandleAssemblyAction;

        if (totalStepsText != null)
            totalStepsText.text = totalSteps.ToString();

        StartCoroutine(SyncStepFromServer());
        StartCoroutine(PrewarmHighlightEffects());
    }

    void OnDestroy()
    {
        CustomBackendProvider.OnAssemblyAction -= HandleAssemblyAction;
    }

    // ─────────────────────── Setup ───────────────────────

    void BuildStepsArray()
    {
        if (stepsRoot == null)
            stepsRoot = GameObject.Find("Car_Assembly Steps");

        if (stepsRoot == null)
        {
            Debug.LogError("[AssemblyStepController] stepsRoot not assigned and 'Car Assembly Steps' not found in scene.");
            return;
        }

        _steps = new GameObject[stepsRoot.transform.childCount];
        for (int i = 0; i < stepsRoot.transform.childCount; i++)
            _steps[i] = stepsRoot.transform.GetChild(i).gameObject;

        Log($"Loaded {_steps.Length} steps from '{stepsRoot.name}'");
    }

    // ─────────────────────── Highlight Pre-warm ───────────────────────

    /// <summary>
    /// Adds HighlightEffect components to every piece in every step at startup,
    /// then briefly enables highlights on step 0 for two frames so the GPU compiles
    /// HighlightPlus shaders before the user clicks Next — preventing VR black screen.
    /// </summary>
    IEnumerator PrewarmHighlightEffects()
    {
        if (_steps == null) yield break;

        // Pass 1: add components spread across frames
        foreach (var step in _steps)
        {
            if (step == null) continue;
            foreach (Transform child in step.transform)
            {
                if (child.GetComponent<HighlightEffect>() != null) continue;
                var effect = child.gameObject.AddComponent<HighlightEffect>();
                if (highlightProfile != null)
                    effect.ProfileLoad(highlightProfile);
                effect.SetHighlighted(false);
            }
            yield return null;
        }

        // Pass 2: force shader compilation — enable highlights on step[0] for two render frames.
        // Shaders are compiled on first GPU render, not on component add, so SetHighlighted(false)
        // above is insufficient; we must briefly render highlighted geometry.
        if (_steps.Length > 0 && _steps[0] != null)
        {
            bool wasActive = _steps[0].activeSelf;
            _steps[0].SetActive(true);

            var warmupEffects = new System.Collections.Generic.List<HighlightEffect>();
            foreach (Transform child in _steps[0].transform)
            {
                var effect = child.GetComponent<HighlightEffect>();
                if (effect == null) continue;
                effect.SetHighlighted(true);
                warmupEffects.Add(effect);
            }

            yield return null;
            yield return null; // two frames to guarantee the GPU has compiled

            foreach (var effect in warmupEffects)
                if (effect != null) effect.SetHighlighted(false);

            if (!wasActive)
                _steps[0].SetActive(false);
        }

        Log("HighlightEffect pre-warm complete (shaders compiled)");
    }

    // ─────────────────────── AI Command Handler ───────────────────────

    void HandleAssemblyAction(CustomBackendProvider.AssemblyAction action)
    {
        // Placement correction runs BEFORE the is_complete guard: a misplaced-piece
        // report arrives with is_complete=false, and we still want to reproduce + fix it.
        if (action.wrong_pieces != null && action.wrong_pieces.Length > 0)
        {
            LogVerifyElapsed();
            Log($"Placement: {action.wrong_pieces.Length} misplaced piece(s)");
            DebugLog.Log($"Placement RESULT — {action.wrong_pieces.Length} misplaced; " +
                         $"feedback=\"{action.feedback}\"");
            ReproduceAndCorrect(action.wrong_pieces);
            DebugLog.EndRun($"{action.wrong_pieces.Length} misplaced");
            return;
        }

        if (!action.is_complete) return;

        Log($"Action received: type='{action.message_type}' step={action.step}");

        switch (action.message_type)
        {
            case "check":
            case "next":        GoToNext();        break;
            case "prev":        GoToPrev();        break;
            case "zoom in":     ZoomIn();          break;
            case "zoom out":    ZoomOut();         break;
            case "rotate left": RotateLeft();      break;
            case "rotate right":RotateRight();     break;
            case "placement":   // all pieces correct — advance to the next step
                LogVerifyElapsed();
                DebugLog.Log($"Placement RESULT — all correct; feedback=\"{action.feedback}\"");
                DebugLog.EndRun("all correct → next");
                GoToNext();
                break;
            case "current step":
            default:            TriggerHighlight();break;
        }
    }

    // ─────────────────────── Navigation ───────────────────────

    public void GoToNext()
    {
        if (_steps == null || _currentIndex >= _steps.Length - 1) return;
        _userHasMoved = true;
        SetStep(_currentIndex + 1, _serverStep + 1);
        StartCoroutine(ServerRequest("/increment_step"));
    }

    public void GoToPrev()
    {
        if (_steps == null || _currentIndex <= 0) return;
        _userHasMoved = true;
        SetStep(_currentIndex - 1, _serverStep - 1);
        StartCoroutine(ServerRequest("/decrement_step"));
    }

    void SetStep(int newIndex, int newServerStep)
    {
        if (_steps == null) return;
        SettleHovering();   // never navigate away from an exploded/hovering build
        bool advancing = newIndex > _currentIndex;
        if (newIndex < _currentIndex)
            _steps[_currentIndex].SetActive(false);
        _currentIndex = newIndex;
        _serverStep   = newServerStep;
        CustomBackendProvider.ClientStep = _serverStep;  // client owns the true step
        _steps[_currentIndex].SetActive(true);
        UpdateStepUI();

        var newPieces = GetNewPieces();
        if (advancing && enableFlyInAnimation)
        {
            AnimateFlyIn(newPieces);
            // Remember this fly-in so the replay button can re-play it.
            _lastAnimKind      = LastAnimKind.FlyIn;
            _lastFlyInPieces   = newPieces;
            _lastAnimStepIndex = _currentIndex;
        }

        TriggerHighlight();
        ShowPieceIdsOnLatestStep();
        OnStepChanged?.Invoke(_currentIndex, newPieces.Select(g => g.name).ToList());
        Log($"Step → index {_currentIndex} (server step {_serverStep})");
    }

    // ─────────────────────── View Controls ───────────────────────

    public void ZoomIn()
    {
        var t = StepTransform(); if (t) t.localScale *= 1.3f;
    }
    public void ZoomOut()
    {
        var t = StepTransform(); if (t) t.localScale *= 0.7f;
    }
    public void RotateLeft()  { var t = StepTransform(); if (t) t.Rotate(0, -30, 0); }
    public void RotateRight() { var t = StepTransform(); if (t) t.Rotate(0,  30, 0); }

    private Transform StepTransform()
    {
        if (_steps == null || _currentIndex < 0 || _currentIndex >= _steps.Length) return null;
        return _steps[_currentIndex].transform;
    }

    // ─────────────────────── Highlight ───────────────────────

    public void TriggerHighlight()
    {
        if (_highlightCoroutine != null)
        {
            StopCoroutine(_highlightCoroutine);
            StopHighlights();
            _highlightCoroutine = null;
        }
        var newPieces = GetNewPieces();
        if (newPieces.Count > 0)
            _highlightCoroutine = StartCoroutine(HighlightTemporarily(newPieces, highlightDuration));
    }

    void StopHighlights()
    {
        foreach (var effect in _highlightedEffects)
            if (effect != null) effect.SetHighlighted(false);
        _highlightedEffects.Clear();
    }

    List<GameObject> GetNewPieces() => GetNewPiecesAt(_currentIndex);

    /// <summary>New pieces introduced at step <paramref name="index"/> (children not
    /// present in the previous step). Works for any step, displayed or not.</summary>
    List<GameObject> GetNewPiecesAt(int index)
    {
        if (_steps == null || index < 0 || index >= _steps.Length)
            return new List<GameObject>();

        var current = _steps[index].transform.Cast<Transform>().Select(t => t.gameObject);

        if (index == 0)
            return current.ToList();

        var prevNames = _steps[index - 1].transform.Cast<Transform>()
                            .Select(t => t.name).ToHashSet();
        return current.Where(g => !prevNames.Contains(g.name)).ToList();
    }

    IEnumerator HighlightTemporarily(List<GameObject> pieces, float duration)
    {
        _highlightedEffects.Clear();

        foreach (var piece in pieces)
        {
            var effect = piece.GetComponent<HighlightEffect>();
            if (effect == null)
            {
                effect = piece.AddComponent<HighlightEffect>();
                if (highlightProfile != null)
                    effect.ProfileLoad(highlightProfile);
            }
            effect.SetHighlighted(true);
            _highlightedEffects.Add(effect);
        }

        yield return new WaitForSeconds(duration);

        StopHighlights();
        _highlightCoroutine = null;
    }

    // ─────────────────────── Piece Id Labels ───────────────────────

    /// <summary>
    /// Refreshes the floating piece-id labels on the current step's new pieces. Ids are the
    /// enumeration order of <see cref="GetNewPieces"/>, identical to how
    /// <see cref="BuildCoordinatesForStep"/> assigns them — so the on-screen numbers match the
    /// server's coordinates.json.
    /// </summary>
    void ShowPieceIdsOnLatestStep()
    {
        if (pieceIdViz == null) return;
        if (!showPieceIds) { pieceIdViz.Clear(); return; }
        pieceIdViz.Show(GetNewPieces());   // Show() clears any prior labels first
    }

    // ─────────────────────── Fly-In Animation ───────────────────────

    /// <summary>
    /// Slides the given pieces into place, each starting from its OWN direction/distance —
    /// resolved per piece by <see cref="ResolveFlyInOffset"/> (a Fly In Overrides entry keyed by
    /// piece name, else the global <see cref="flyInDirection"/>/<see cref="flyInDistance"/>) — easing
    /// into the authored localPosition over <see cref="flyInDuration"/> seconds. Pieces start
    /// <see cref="flyInStagger"/> seconds apart so they arrive one after another.
    /// </summary>
    void AnimateFlyIn(List<GameObject> pieces)
    {
        StopFlyIn();
        if (pieces == null || pieces.Count == 0) return;
        _flyInCoroutine = StartCoroutine(FlyInRoutine(pieces));
    }

    /// <summary>Cancels an in-flight fly-in and snaps any moving pieces to their final spot.</summary>
    void StopFlyIn()
    {
        if (_flyInCoroutine != null)
        {
            StopCoroutine(_flyInCoroutine);
            _flyInCoroutine = null;
        }
        foreach (var hp in _flyInPieces)
            if (hp.t != null) { hp.t.localPosition = hp.pos; hp.t.localRotation = hp.rot; }
        _flyInPieces.Clear();
    }

    IEnumerator FlyInRoutine(List<GameObject> pieces)
    {
        // Capture each piece's authored position, then shove it out to its OWN start offset
        // (direction + distance resolved per piece — different pieces attach from different sides).
        var starts  = new List<Vector3>(pieces.Count);
        var targets = new List<Vector3>(pieces.Count);
        var moving  = new List<Transform>(pieces.Count);
        for (int i = 0; i < pieces.Count; i++)
        {
            if (pieces[i] == null) continue;
            var t = pieces[i].transform;
            Vector3 target = t.localPosition;
            Vector3 start  = target + ResolveFlyInOffset(pieces[i].name);
            t.localPosition = start;
            moving.Add(t);
            starts.Add(start);
            targets.Add(target);
            _flyInPieces.Add(new HomePose(t, target, t.localRotation));
        }
        if (moving.Count == 0) { _flyInCoroutine = null; yield break; }

        yield return MoveSet(moving, starts, targets, reverseStagger: false);

        _flyInPieces.Clear();
        _flyInCoroutine = null;
    }

    /// <summary>
    /// Eases a set of pieces from <paramref name="starts"/> to <paramref name="targets"/> with the
    /// shared fly-in timing (per-piece <see cref="flyInStagger"/> delay, <see cref="flyInDuration"/>
    /// ease-out), snapping each exactly onto its target at the end. With <paramref name="reverseStagger"/>
    /// the LAST piece moves first — a true time-reversal, used by the reverse playback. The caller
    /// owns all surrounding state (shove-out, snap-home registration, hovering bookkeeping).
    /// </summary>
    IEnumerator MoveSet(List<Transform> moving, List<Vector3> starts, List<Vector3> targets, bool reverseStagger)
    {
        int   n       = moving.Count;
        float stagger = Mathf.Max(0f, flyInStagger);
        float total   = (n - 1) * stagger + Mathf.Max(0.0001f, flyInDuration);
        float elapsed = 0f;
        while (elapsed < total)
        {
            elapsed += Time.deltaTime;
            for (int i = 0; i < n; i++)
            {
                if (moving[i] == null) continue;
                int   order = reverseStagger ? (n - 1 - i) : i;
                float local = elapsed - order * stagger;
                if (local <= 0f) continue;
                float p = Mathf.Clamp01(local / Mathf.Max(0.0001f, flyInDuration));
                p = 1f - (1f - p) * (1f - p);   // ease-out quad
                moving[i].localPosition = Vector3.LerpUnclamped(starts[i], targets[i], p);
            }
            yield return null;
        }
        for (int i = 0; i < n; i++)
            if (moving[i] != null) moving[i].localPosition = targets[i];
    }

    // ─────────────────────── Reverse Playback (reverse) ───────────────────────

    /// <summary>True while the build is exploded — pieces flown out and hovering in the air.</summary>
    public bool PiecesHovering => _hoveringPieces.Count > 0;

    /// <summary>
    /// Reverse of the current step's fly-in: the step's new pieces animate back OUT along the
    /// same per-piece directions they flew in from and are LEFT hovering in the air — a
    /// disassembly / "explode" view. Wired to Swipe-Backward (and the reverse button as backup).
    /// The forward action (<see cref="ReplayLastAnimation"/> / Swipe-Forward) assembles them again.
    /// No-op when the current step has no new pieces, or the build is already hovering.
    /// </summary>
    public void PlayReverse()
    {
        if (_steps == null) return;
        if (PiecesHovering) { Log("Reverse: already hovering"); return; }

        var pieces = GetNewPieces().Where(p => p != null).ToList();
        if (pieces.Count == 0) { Log("Reverse: current step has no new pieces to rewind"); return; }

        StopFlyIn();    // cancel any forward fly-in (snaps its pieces home) before flying out
        StopFlyOut();
        _flyOutCoroutine = StartCoroutine(FlyOutRoutine(pieces));
    }

    void StopFlyOut()
    {
        if (_flyOutCoroutine != null) { StopCoroutine(_flyOutCoroutine); _flyOutCoroutine = null; }
    }

    IEnumerator FlyOutRoutine(List<GameObject> pieces)
    {
        // At rest each piece sits at its authored home; push the TARGET out to home + the fly-in
        // offset (the same direction it arrived from). Record the home so the forward action can
        // assemble it back. Stagger is reversed so the piece that flew in LAST leaves FIRST.
        var starts  = new List<Vector3>(pieces.Count);
        var targets = new List<Vector3>(pieces.Count);
        var moving  = new List<Transform>(pieces.Count);
        _hoveringPieces.Clear();
        foreach (var piece in pieces)
        {
            if (piece == null) continue;
            var t = piece.transform;
            Vector3 home  = t.localPosition;
            Vector3 hover = home + ResolveFlyInOffset(piece.name);
            moving.Add(t);
            starts.Add(home);
            targets.Add(hover);
            _hoveringPieces.Add(new HomePose(t, home, t.localRotation));
        }
        if (moving.Count == 0) { _flyOutCoroutine = null; _hoveringPieces.Clear(); yield break; }

        yield return MoveSet(moving, starts, targets, reverseStagger: true);

        _flyOutCoroutine = null;   // pieces are LEFT at their hover spots; _hoveringPieces is kept
        Log($"Reverse: {moving.Count} piece(s) now hovering");
    }

    /// <summary>
    /// Animates currently-hovering pieces from where they hover back to their authored home —
    /// the "assemble" half of forward playback. Returns false (no-op) when nothing is hovering,
    /// so <see cref="ReplayLastAnimation"/> can fall through to a normal fly-in replay.
    /// </summary>
    bool AssembleHovering()
    {
        if (!PiecesHovering) return false;

        StopFlyOut();
        StopFlyIn();   // also clears _flyInPieces left over from any prior fly-in

        var starts  = new List<Vector3>(_hoveringPieces.Count);
        var targets = new List<Vector3>(_hoveringPieces.Count);
        var moving  = new List<Transform>(_hoveringPieces.Count);
        foreach (var hp in _hoveringPieces)
        {
            if (hp.t == null) continue;
            moving.Add(hp.t);
            starts.Add(hp.t.localPosition);   // wherever it currently hovers (mid-flight is fine)
            targets.Add(hp.pos);              // authored home
            _flyInPieces.Add(hp);             // snap-home safety if this assemble is interrupted
        }
        _hoveringPieces.Clear();
        if (moving.Count == 0) return false;

        _flyInCoroutine = StartCoroutine(AssembleRoutine(moving, starts, targets));
        return true;
    }

    IEnumerator AssembleRoutine(List<Transform> moving, List<Vector3> starts, List<Vector3> targets)
    {
        yield return MoveSet(moving, starts, targets, reverseStagger: false);
        _flyInPieces.Clear();
        _flyInCoroutine = null;
    }

    /// <summary>Instantly returns any hovering (flown-out) pieces to their authored home and
    /// clears the hovering state — so navigating or starting a new fly-in never leaves the model
    /// exploded.</summary>
    void SettleHovering()
    {
        StopFlyOut();
        foreach (var hp in _hoveringPieces)
            if (hp.t != null) { hp.t.localPosition = hp.pos; hp.t.localRotation = hp.rot; }
        _hoveringPieces.Clear();
    }

#if UNITY_EDITOR
    [ContextMenu("Play Reverse (rewind — fly out & hover)")]
    void PlayReverseMenu()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[AssemblyStepController] Play Reverse needs PLAY MODE — it runs as a coroutine. " +
                             "Enter Play mode, advance to a step with new pieces, then run it again.");
            return;
        }
        PlayReverse();
    }
#endif

    /// <summary>(Re)builds the pieceName -> override lookup from the serialized list.</summary>
    void BuildFlyInOverrideMap()
    {
        _flyInOverrideMap = new Dictionary<string, FlyInPieceOverride>();
        if (flyInOverrides == null) return;
        foreach (var ov in flyInOverrides)
        {
            if (ov == null || string.IsNullOrEmpty(ov.pieceName)) continue;
            _flyInOverrideMap[ov.pieceName] = ov;   // last entry wins on a duplicate name
        }
    }

    /// <summary>
    /// The step-local start offset (direction * distance) for one piece: its Fly In Overrides
    /// entry when it has one, otherwise the global <see cref="flyInDirection"/>/<see cref="flyInDistance"/>.
    /// </summary>
    Vector3 ResolveFlyInOffset(string pieceName)
    {
        if (_flyInOverrideMap == null) BuildFlyInOverrideMap();

        FlyInDirection dir    = flyInDirection;
        Vector3        custom = Vector3.up;
        float          dist   = flyInDistance;

        if (!string.IsNullOrEmpty(pieceName) &&
            _flyInOverrideMap.TryGetValue(pieceName, out var ov) && ov != null)
        {
            dir    = ov.direction;
            custom = ov.customDirection;
            if (ov.distance > 0f) dist = ov.distance;
        }
        return DirectionToVector(dir, custom) * dist;
    }

    /// <summary>Maps a <see cref="FlyInDirection"/> (step-local) to a unit offset vector.</summary>
    static Vector3 DirectionToVector(FlyInDirection dir, Vector3 custom)
    {
        switch (dir)
        {
            case FlyInDirection.Bottom: return Vector3.down;
            case FlyInDirection.Left:   return Vector3.left;
            case FlyInDirection.Right:  return Vector3.right;
            case FlyInDirection.Front:  return Vector3.forward;
            case FlyInDirection.Back:   return Vector3.back;
            case FlyInDirection.Custom: return custom.sqrMagnitude > 1e-6f ? custom.normalized : Vector3.up;
            case FlyInDirection.Top:
            default:                    return Vector3.up;
        }
    }

#if UNITY_EDITOR
    // ─────────────────────── Fly-In Auto-Detect (Editor) ───────────────────────
    //
    // Batch-guesses each piece's fly-in direction by GEOMETRY (no play mode, no server):
    // for every new piece, sweep its step-local AABB along the 6 cardinal directions against
    // the pieces already placed in the PREVIOUS step. A direction is a candidate when its
    // flight corridor is clear; among clear ones the piece flies in along the axis whose BACK
    // face is supported by the existing build (textbook Lego insertion onto its support). The
    // result is written into flyInOverrides for hand-correction — it's a first pass, not gospel.

    [Header("Fly-In Auto-Detect (Editor only)")]
    [Tooltip("Two faces count as touching (support) when their step-local gap is within this many " +
             "units. ~20 units ≈ one stud; a plate is ~8 tall. Raise if authored parts leave gaps.")]
    [SerializeField] private float autoDetectContactEps = 3f;
    [Tooltip("Minimum cross-section overlap (step-local units) for an obstacle to count as in the way " +
             "or supporting. Filters out parts that merely share an edge.")]
    [SerializeField] private float autoDetectCrossEps = 1f;
    [Tooltip("Step-local vertical (stud) axis — last-resort tie-break only, when a piece's geometry is " +
             "ambiguous. Default (0,0,1) matches this GLB's baked vertical (see Reproduce Spin Axis Local).")]
    [SerializeField] private Vector3 autoDetectVerticalAxisLocal = Vector3.forward;

    private static readonly (FlyInDirection dir, int axis, int sign)[] kCardinalDirs =
    {
        (FlyInDirection.Right, 0, +1), (FlyInDirection.Left,   0, -1),
        (FlyInDirection.Top,   1, +1), (FlyInDirection.Bottom, 1, -1),
        (FlyInDirection.Front, 2, +1), (FlyInDirection.Back,   2, -1),
    };

    [ContextMenu("Auto-Detect Fly-In Directions (fill empty)")]
    void AutoDetectFlyInDirectionsFillEmpty() => AutoDetectFlyInDirections(false);

    [ContextMenu("Auto-Detect Fly-In Directions (OVERWRITE all)")]
    void AutoDetectFlyInDirectionsOverwrite() => AutoDetectFlyInDirections(true);

    /// <summary>
    /// Geometry-based first pass for every new piece in every step → writes recommended directions
    /// into <see cref="flyInOverrides"/> and logs a per-piece report. With <paramref name="overwriteExisting"/>
    /// false, pieces already listed are kept (so re-running preserves hand corrections); true regenerates all.
    /// </summary>
    void AutoDetectFlyInDirections(bool overwriteExisting)
    {
        if (_steps == null || _steps.Length == 0) BuildStepsArray();
        if (_steps == null || _steps.Length == 0) { Debug.LogWarning("[FlyInAuto] No steps found."); return; }

        BuildFlyInOverrideMap();   // know what already exists
        UnityEditor.Undo.RecordObject(this, "Auto-Detect Fly-In Directions");

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"[FlyInAuto] mode={(overwriteExisting ? "OVERWRITE all" : "fill empty")} — " +
                      "step / piece → direction [why]:");

        int written = 0, kept = 0;
        for (int i = 0; i < _steps.Length; i++)
        {
            Transform stepTr   = _steps[i].transform;
            var       newPieces = GetNewPiecesAt(i);
            if (newPieces.Count == 0) continue;

            // Obstacles = the existing build = every piece present in the PREVIOUS step. Bounds are
            // taken in THIS step's local frame (via world), so P and obstacles share one frame and the
            // six tested directions are exactly the step-local directions FlyInRoutine uses.
            var obstacles = new List<Bounds>();
            if (i > 0)
                foreach (Transform child in _steps[i - 1].transform)
                    if (TryLocalBounds(child.gameObject, stepTr, out var ob)) obstacles.Add(ob);

            foreach (var piece in newPieces)
            {
                if (piece == null) continue;
                if (!TryLocalBounds(piece, stepTr, out var P))
                {
                    sb.AppendLine($"  {i + StepOffset} / {piece.name} → (no mesh — skipped)");
                    continue;
                }

                FlyInDirection best = ChooseFlyInDirection(P, obstacles, out string why);

                bool exists = _flyInOverrideMap.TryGetValue(piece.name, out var entry) && entry != null;
                if (exists && !overwriteExisting)
                {
                    sb.AppendLine($"  {i + StepOffset} / {piece.name} → {best} [{why}] (kept {entry.direction})");
                    kept++;
                    continue;
                }
                if (exists) entry.direction = best;
                else        flyInOverrides.Add(new FlyInPieceOverride { pieceName = piece.name, direction = best });
                written++;
                sb.AppendLine($"  {i + StepOffset} / {piece.name} → {best} [{why}]");
            }
        }

        UnityEditor.EditorUtility.SetDirty(this);
        if (!Application.isPlaying)
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
        BuildFlyInOverrideMap();

        sb.AppendLine($"[FlyInAuto] Done — wrote {written}, kept {kept}. " +
                      "Review the Fly In Overrides list and hand-correct any wrong guesses.");
        Debug.Log(sb.ToString());
    }

    /// <summary>Picks the best of the 6 cardinal directions for a piece given the obstacles.</summary>
    FlyInDirection ChooseFlyInDirection(Bounds P, List<Bounds> obstacles, out string why)
    {
        int n = kCardinalDirs.Length;
        var blocked = new bool[n];
        var blkArea = new float[n];
        var supArea = new float[n];
        for (int k = 0; k < n; k++)
            EvaluateDirection(P, obstacles, kCardinalDirs[k].axis, kCardinalDirs[k].sign,
                              out blocked[k], out blkArea[k], out supArea[k]);

        // 1) Clear corridor AND supported on the back face → strongest signal (insert onto its support).
        int bestK = -1; float bestSup = 0f;
        for (int k = 0; k < n; k++)
            if (!blocked[k] && supArea[k] > bestSup) { bestSup = supArea[k]; bestK = k; }
        if (bestK >= 0) { why = $"clear+support {bestSup:F0}"; return kCardinalDirs[bestK].dir; }

        // 2) Clear but nothing to rest against → fall back to the configured vertical axis.
        Vector3 vax = autoDetectVerticalAxisLocal.sqrMagnitude > 1e-6f
                      ? autoDetectVerticalAxisLocal.normalized : Vector3.forward;
        int vK = -1; float vDot = -2f;
        for (int k = 0; k < n; k++)
        {
            if (blocked[k]) continue;
            float d = Vector3.Dot(DirectionToVector(kCardinalDirs[k].dir, Vector3.zero), vax);
            if (d > vDot) { vDot = d; vK = k; }
        }
        if (vK >= 0) { why = "clear, no support → vertical"; return kCardinalDirs[vK].dir; }

        // 3) Surrounded on all sides → least-blocked direction (low confidence).
        int lbK = 0; float lbArea = float.MaxValue;
        for (int k = 0; k < n; k++)
            if (blkArea[k] < lbArea) { lbArea = blkArea[k]; lbK = k; }
        why = "surrounded → least-blocked";
        return kCardinalDirs[lbK].dir;
    }

    /// <summary>
    /// For one cardinal direction (axis 0/1/2, sign ±1): is the flight corridor blocked, by how much
    /// (cross-section area), and how much support touches the trailing/back face. All in step-local units.
    /// </summary>
    void EvaluateDirection(Bounds P, List<Bounds> obstacles, int axis, int sign,
                           out bool blocked, out float blockedArea, out float supportArea)
    {
        blocked = false; blockedArea = 0f; supportArea = 0f;
        int a1 = (axis + 1) % 3, a2 = (axis + 2) % 3;
        float leadFace  = sign > 0 ? P.max[axis] : P.min[axis];   // faces the incoming piece
        float trailFace = sign > 0 ? P.min[axis] : P.max[axis];   // back/support face

        foreach (var O in obstacles)
        {
            float o1 = Mathf.Min(P.max[a1], O.max[a1]) - Mathf.Max(P.min[a1], O.min[a1]);
            float o2 = Mathf.Min(P.max[a2], O.max[a2]) - Mathf.Max(P.min[a2], O.min[a2]);
            if (o1 <= autoDetectCrossEps || o2 <= autoDetectCrossEps) continue;   // no real overlap
            float crossArea = o1 * o2;

            bool ahead = sign > 0 ? (O.max[axis] > leadFace  + autoDetectContactEps)
                                  : (O.min[axis] < leadFace  - autoDetectContactEps);
            if (ahead) { blocked = true; blockedArea += crossArea; continue; }

            bool support = sign > 0 ? (Mathf.Abs(O.max[axis] - trailFace) <= autoDetectContactEps)
                                    : (Mathf.Abs(O.min[axis] - trailFace) <= autoDetectContactEps);
            if (support) supportArea += crossArea;
        }
    }

    /// <summary>
    /// Axis-aligned bounds of <paramref name="piece"/> (all its mesh filters) expressed in
    /// <paramref name="frame"/>'s local space. Goes mesh-local → world → frame-local on the 8
    /// corners, so it works on inactive objects and non-readable meshes (bounds are metadata).
    /// </summary>
    bool TryLocalBounds(GameObject piece, Transform frame, out Bounds b)
    {
        b = default; bool has = false;
        foreach (var mf in piece.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf == null || mf.sharedMesh == null) continue;
            Vector3 c = mf.sharedMesh.bounds.center, e = mf.sharedMesh.bounds.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 world = mf.transform.TransformPoint(c + new Vector3(sx * e.x, sy * e.y, sz * e.z));
                Vector3 local = frame.InverseTransformPoint(world);
                if (!has) { b = new Bounds(local, Vector3.zero); has = true; }
                else      b.Encapsulate(local);
            }
        }
        return has;
    }
#endif

    // ─────────────────────── Placement Verification ───────────────────────

    /// <summary>
    /// Debug-panel entry point: fire a placement check through the normal capture →
    /// VLM pipeline. Per-piece coordinates are no longer uploaded here — the server
    /// reads them from coordinates.json (a fixed property of the model, exported once
    /// via <see cref="ExportAllStepCoordinates"/>). The "verify placement" text routes
    /// the server to its coordinate-aware handler, which replies with wrong_pieces that
    /// <see cref="ReproduceAndCorrect"/> animates.
    /// </summary>
    public void VerifyPlacement()
    {
        _verifyStartTime = Time.realtimeSinceStartup;
        string src = imageUploader != null ? imageUploader.Source.ToString() : "LlmAgent";

        // Open a fresh per-run log file; everything emitted until the reply lands here.
        DebugLog.BeginRun($"verify_step{_serverStep}");
        DebugLog.Log($"Verify placement START — step={_serverStep} index={_currentIndex} source={src}");

        if (imageUploader != null)
            imageUploader.Submit("verify placement");
        else if (llmAgent != null)
            // null 2-arg overload: the single-arg SendPromptAsync auto-captures a
            // passthrough frame and uploads it, overwriting the metacam screenshot.
            // Pass null so the VLM verifies against the server-side metacam image.
            _ = llmAgent.SendPromptAsync("verify placement", (Texture2D)null);
        else
        {
            DebugLog.Log("VerifyPlacement: no ImageUploader/LlmAgent assigned to send");
            _verifyStartTime = -1f;   // nothing was sent — don't log a bogus elapsed
            DebugLog.EndRun("aborted — no sender wired");
        }
    }

    /// <summary>Logs the wall-clock time from VerifyPlacement() to the reply, then resets.</summary>
    private void LogVerifyElapsed()
    {
        if (_verifyStartTime < 0f) return;
        float elapsed = Time.realtimeSinceStartup - _verifyStartTime;
        DebugLog.Log($"Verify placement: total {elapsed:F1}s");
        _verifyStartTime = -1f;
    }

    [Header("Debug — fixed-image verify (no headset capture)")]
    [Tooltip("Server-side FULL (uncropped) screenshot filename for TestVerifyFixedImage, resolved under " +
             "the server's debug_images/ or uploads/. Must be a full frame — it is cropped server-side " +
             "before the VLM. Empty = server default (test_metacam.jpg, then _last_crop.jpg).")]
    [SerializeField] private string debugVerifyImage = "test_metacam.jpg";

    /// <summary>
    /// DEBUG: verify the CURRENT step against a FIXED server-side screenshot (no live
    /// headset capture) via POST /debug/verify-placement, then run the SAME
    /// <see cref="ReproduceAndCorrect"/> animation the live path uses — so you can
    /// exercise the full detect → reproduce loop (incl. the discrete rotation) in the
    /// editor without a headset. Navigate Unity to the step that matches the fixed
    /// image first (the check compares the on-screen virtual model against the photo).
    /// </summary>
    public void TestVerifyFixedImage()
    {
        if (serverConfig == null) { DebugLog.Log("TestVerifyFixedImage: ServerConfig not assigned"); return; }
        StartCoroutine(DebugVerifyRoutine(_serverStep, debugVerifyImage));
    }

    // DTOs for the /debug/verify-placement reply (Newtonsoft maps public fields by name).
    private class DebugVerifyReq    { public int step; public string image; }
    private class DebugVerifyResp   { public DebugVerifyResult result; }
    private class DebugVerifyResult
    {
        public string feedback;
        public int    confidence;
        public CustomBackendProvider.WrongPiece[] wrong_pieces;
    }

    IEnumerator DebugVerifyRoutine(int step, string image)
    {
        _verifyStartTime = Time.realtimeSinceStartup;
        DebugLog.BeginRun($"debug_verify_step{step}");
        DebugLog.Log($"Debug verify START — step={step} " +
                     $"image='{(string.IsNullOrEmpty(image) ? "(server default)" : image)}'");

        string json = JsonConvert.SerializeObject(new DebugVerifyReq { step = step, image = image ?? "" });
        using var req = new UnityWebRequest($"{serverConfig.HttpUrl}/debug/verify-placement", "POST")
        {
            uploadHandler   = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json)),
            downloadHandler = new DownloadHandlerBuffer(),
            timeout         = 180   // the VLM call can take ~60s+
        };
        req.SetRequestHeader("Content-Type", "application/json");

        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            Log($"Debug verify FAILED: {req.error}");
            DebugLog.Log($"Debug verify FAILED — {req.error} (HTTP {req.responseCode})");
            _verifyStartTime = -1f;
            DebugLog.EndRun("http error");
            yield break;
        }

        DebugVerifyResp resp = null;
        try { resp = JsonConvert.DeserializeObject<DebugVerifyResp>(req.downloadHandler.text); }
        catch (System.Exception e) { DebugLog.Log($"Debug verify parse failed: {e.Message}"); }

        LogVerifyElapsed();

        var wrong = resp?.result?.wrong_pieces;
        if (wrong != null && wrong.Length > 0)
        {
            Log($"Debug verify: {wrong.Length} misplaced — {resp.result.feedback}");
            DebugLog.Log($"Debug verify RESULT — {wrong.Length} misplaced; conf={resp.result.confidence}; " +
                         $"feedback=\"{resp.result.feedback}\"");
            ReproduceAndCorrect(wrong);
            DebugLog.EndRun($"{wrong.Length} misplaced");
        }
        else
        {
            Log($"Debug verify: no misplaced pieces — {resp?.result?.feedback}");
            DebugLog.Log($"Debug verify RESULT — none; feedback=\"{resp?.result?.feedback}\"");
            DebugLog.EndRun("none");
        }
    }

#if UNITY_EDITOR
    [ContextMenu("Test Verify (fixed server image)")]
    void TestVerifyFixedImageMenu() => TestVerifyFixedImage();
#endif

    /// <summary>
    /// One-time export: compute every step's representative coordinates and POST them
    /// to /coordinates/store so the server persists coordinates.json. Run this once
    /// (and re-run after the model geometry changes). Coordinates are step-local and
    /// fixed, so they don't depend on the live camera/zoom — but run it with pieces AT
    /// REST (not mid fly-in animation).
    /// </summary>
    public void ExportAllStepCoordinates()
    {
        if (serverConfig == null)
        {
            DebugLog.Log("ExportAllStepCoordinates: ServerConfig not assigned");
            return;
        }
        if (_steps == null || _steps.Length == 0) BuildStepsArray();
        StartCoroutine(ExportCoordinatesRoutine());
    }

    IEnumerator ExportCoordinatesRoutine()
    {
        var payload = new StoreCoordPayload { steps = new List<CoordPayload>() };
        int totalPieces = 0;
        for (int i = 0; i < _steps.Length; i++)
        {
            var pieces = BuildCoordinatesForStep(i);
            payload.steps.Add(new CoordPayload { step = i + StepOffset, pieces = pieces });
            totalPieces += pieces.Count;
        }

        string json = JsonConvert.SerializeObject(payload);
        using var req = new UnityWebRequest($"{serverConfig.HttpUrl}/coordinates/store", "POST")
        {
            uploadHandler   = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json)),
            downloadHandler = new DownloadHandlerBuffer(),
            timeout         = 30
        };
        req.SetRequestHeader("Content-Type", "application/json");

        DebugLog.Log($"Exporting {payload.steps.Count} steps ({totalPieces} pieces) → /coordinates/store");
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
            DebugLog.Log($"Coords export FAILED: {req.error}");
        else
            DebugLog.Log($"Coords export OK: {req.downloadHandler.text}");
    }

#if UNITY_EDITOR
    [ContextMenu("Export All Step Coordinates → Server")]
    void ExportAllStepCoordinatesMenu() => ExportAllStepCoordinates();
#endif

    /// <summary>One representative coordinate (step-local) per new piece in the current step.</summary>
    List<CoordItem> BuildCurrentStepCoordinates() => BuildCoordinatesForStep(_currentIndex);

    /// <summary>One representative coordinate (step-local) per new piece in step
    /// <paramref name="index"/>. Used both for the live check and the full export.</summary>
    List<CoordItem> BuildCoordinatesForStep(int index)
    {
        var list = new List<CoordItem>();
        if (_steps == null || index < 0 || index >= _steps.Length) return list;
        var stepTr = _steps[index].transform;

        int id = 0;
        foreach (var piece in GetNewPiecesAt(index))
        {
            if (piece == null) continue;
            Vector3 c = RepresentativeCoord(piece, stepTr);
            list.Add(new CoordItem { id = id++, name = piece.name, coord = new[] { c.x, c.y, c.z } });
        }
        return list;
    }

    /// <summary>
    /// A single representative marker for a piece — its CENTER (centroid) — in
    /// <paramref name="stepTr"/> local space. Uses the mesh's LOCAL bounds center, which is
    /// a fixed material point of the piece and therefore ROTATION-INVARIANT: it does not
    /// move when the piece is turned, unlike a world-axis-aligned bounds center or the
    /// top-most vertex. This decouples the position estimate from any rotation error so the
    /// two can be reproduced independently (see <see cref="ReproduceRoutine"/>).
    /// </summary>
    Vector3 RepresentativeCoord(GameObject piece, Transform stepTr)
    {
        // includeInactive: true so a full export can read pieces in steps that
        // aren't currently displayed (later steps start deactivated). mesh.bounds is
        // metadata (no isReadable requirement), so this works on non-readable meshes too.
        var mf = piece.GetComponentInChildren<MeshFilter>(true);
        if (mf != null && mf.sharedMesh != null)
        {
            Vector3 worldCenter = mf.transform.TransformPoint(mf.sharedMesh.bounds.center);
            return stepTr.InverseTransformPoint(worldCenter);
        }

        var r = piece.GetComponentInChildren<Renderer>(true);
        if (r != null) return stepTr.InverseTransformPoint(r.bounds.center);
        return stepTr.InverseTransformPoint(piece.transform.position);
    }

    /// <summary>
    /// Reproduces each reported misplacement by moving the real piece into the wrong pose —
    /// its CENTER displaced to wrong_coord and, when rotation_error_deg != 0, turned that
    /// many degrees about the vertical (stud) axis around its center — then animates it back
    /// to its authored (correct) pose. Position and rotation are independent (the center is
    /// rotation-invariant), so a piece can be wrong in either or both.
    /// </summary>
    void ReproduceAndCorrect(CustomBackendProvider.WrongPiece[] pieces)
        => ReproduceAndCorrect(pieces, _currentIndex);

    /// <summary>
    /// Implementation that targets an explicit <paramref name="stepIndex"/> rather than the
    /// current step, so the replay button can re-run a correction on the step it originally
    /// played on even if the user has since advanced past it.
    /// </summary>
    void ReproduceAndCorrect(CustomBackendProvider.WrongPiece[] pieces, int stepIndex)
    {
        if (_steps == null || stepIndex < 0 || stepIndex >= _steps.Length) return;
        var stepTr = _steps[stepIndex].transform;

        // Remember this as the most recent animation so the replay button can re-run it.
        _lastAnimKind      = LastAnimKind.Reproduce;
        _lastWrongPieces   = pieces;
        _lastAnimStepIndex = stepIndex;

        var newPieces = GetNewPiecesAt(stepIndex);   // for piece_id fallback lookup

        foreach (var wp in pieces)
        {
            if (wp == null || wp.correct_coord == null || wp.wrong_coord == null ||
                wp.correct_coord.Length < 3 || wp.wrong_coord.Length < 3)
            {
                DebugLog.Log($"Reproduce SKIP — malformed wrong_piece (id {wp?.piece_id}, name '{wp?.piece_name}')");
                continue;
            }

            // Resolve the target piece by piece_id FIRST. The id is the floating number the
            // VLM read off the virtual model and is the DIRECT link to the coordinate list
            // (and to wp.correct_coord), so it is authoritative — move THAT id's object or the
            // reported correct_coord won't match the piece's home. piece_name is only a
            // secondary check/fallback: trusting the name first let a VLM id/name mismatch
            // move the WRONG piece (model said id1 but its name resolved to id0's object).
            GameObject piece;
            string     lookup;
            if (wp.piece_id >= 0 && wp.piece_id < newPieces.Count)
            {
                piece  = newPieces[wp.piece_id];
                lookup = "by-id";
                if (!string.IsNullOrEmpty(wp.piece_name) && piece.name != wp.piece_name)
                    DebugLog.Log($"Reproduce id/name MISMATCH — id={wp.piece_id} → '{piece.name}' " +
                                 $"but VLM name='{wp.piece_name}'; trusting the id.");
            }
            else
            {
                piece  = FindPieceByName(stepTr, wp.piece_name);   // id out of range → name fallback
                lookup = piece != null ? "by-name-fallback" : "—";
            }
            if (piece == null)
            {
                Log($"Reproduce: piece '{wp.piece_name}' (id {wp.piece_id}) not found in current step");
                DebugLog.Log($"Reproduce NOT-FOUND — id={wp.piece_id} name='{wp.piece_name}' " +
                             $"(id out of range 0..{newPieces.Count - 1}, no name match)");
                continue;
            }

            Vector3 correct = new(wp.correct_coord[0], wp.correct_coord[1], wp.correct_coord[2]);
            Vector3 wrong   = new(wp.wrong_coord[0],   wp.wrong_coord[1],   wp.wrong_coord[2]);
            Vector3 offset  = wrong - correct;

            // Discrete rotation error about the vertical (stud) axis, snapped to a quarter turn.
            int rotDeg = (((Mathf.RoundToInt(wp.rotation_error_deg / 90f) * 90) % 360) + 360) % 360;

            DebugLog.Log(
                $"Reproduce piece id={wp.piece_id} name='{piece.name}' lookup={lookup}\n" +
                $"  correct=({correct.x:F4},{correct.y:F4},{correct.z:F4})  " +
                $"wrong=({wrong.x:F4},{wrong.y:F4},{wrong.z:F4})  " +
                $"offset=({offset.x:F4},{offset.y:F4},{offset.z:F4}) |{offset.magnitude:F4}|  " +
                $"rotDeg={rotDeg}");

            StartCoroutine(ReproduceRoutine(piece.transform, correct, wrong, rotDeg));
        }
    }

    GameObject FindPieceByName(Transform stepTr, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (Transform child in stepTr)
            if (child.name == name) return child.gameObject;
        return null;
    }

    IEnumerator ReproduceRoutine(Transform t, Vector3 correctLocal, Vector3 wrongLocal, int rotDeg)
    {
        Vector3    homePos = t.localPosition;     // authored correct origin
        Quaternion homeRot = t.localRotation;     // authored correct orientation

        // The wrong pose: rotate by the discrete error about the vertical (stud) axis,
        // PIVOTING about the piece's center (correctLocal) so the center stays put, then
        // shift the center from its correct spot to wrong_coord. In step-local space:
        //   x_displaced = R·(x_home − center) + wrongCenter
        // With rotDeg == 0 this reduces to the old pure translation (homePos + offset).
        //
        // The spin axis is MODEL-RELATIVE (step-local), NOT world. Because this whole
        // displaced-pose math lives in the piece's parent (step) frame, a FIXED LOCAL axis
        // automatically rides every parent transform above it — including a GRAB that moves
        // or tilts the model in AR — so the piece always yaws about the build's OWN current
        // vertical. (The earlier world-axis version pinned the spin to world-up, so it broke
        // the moment the grabbed model was tilted.) For this GLB the build vertical is local
        // Z; the import bake makes local Y a horizontal.
        Vector3    localAxis    = reproduceSpinAxisLocal.sqrMagnitude > 1e-6f
                                  ? reproduceSpinAxisLocal.normalized : Vector3.forward;
        Quaternion R            = Quaternion.AngleAxis(rotDeg, localAxis);
        Vector3    displacedPos = R * (homePos - correctLocal) + wrongLocal;
        Quaternion displacedRot = R * homeRot;

        // Register so an interrupted reproduce snaps the piece home (reuses fly-in safety).
        _flyInPieces.Add(new HomePose(t, homePos, homeRot));

        HighlightEffect effect = null;
        if (highlightDuringReproduce)
        {
            effect = t.GetComponent<HighlightEffect>() ?? t.gameObject.AddComponent<HighlightEffect>();
            if (highlightProfile != null) effect.ProfileLoad(highlightProfile);
            effect.SetHighlighted(true);
        }

        t.localPosition = displacedPos;
        t.localRotation = displacedRot;
        if (reproduceHoldSeconds > 0f)
            yield return new WaitForSeconds(reproduceHoldSeconds);

        float dur     = Mathf.Max(0.0001f, reproduceMoveDuration);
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
    }

    // ─────────────────────── Replay Last Animation ───────────────────────

    /// <summary>
    /// Replays the most recently shown animation — the latest step's fly-in, or the latest
    /// placement correction (wrong→right move), whichever happened last. Wired to the replay
    /// button. No-ops if nothing has animated yet, or if the step it played on is no longer
    /// visible (the user navigated back past it).
    /// </summary>
    public void ReplayLastAnimation()
    {
        // Forward playback: if the build is currently exploded (flown out via PlayReverse), the
        // forward action assembles it back rather than replaying a fly-in.
        if (AssembleHovering())
        {
            Log("Replay: assembling hovering pieces");
            return;
        }

        if (_lastAnimKind == LastAnimKind.None)
        {
            Log("Replay: nothing has animated yet");
            return;
        }

        // The remembered animation belongs to one step; if that step is no longer visible
        // (user stepped back past it) there is nothing on screen to re-animate.
        bool stepVisible = _steps != null && _lastAnimStepIndex >= 0 &&
                           _lastAnimStepIndex < _steps.Length &&
                           _steps[_lastAnimStepIndex] != null &&
                           _steps[_lastAnimStepIndex].activeInHierarchy;
        if (!stepVisible)
        {
            Log($"Replay: step {_lastAnimStepIndex + StepOffset} is hidden — nothing to replay");
            return;
        }

        switch (_lastAnimKind)
        {
            case LastAnimKind.FlyIn:
            {
                var pieces = _lastFlyInPieces?.Where(p => p != null).ToList();
                if (pieces == null || pieces.Count == 0) { Log("Replay: fly-in pieces gone"); return; }
                Log($"Replay: fly-in of {pieces.Count} piece(s) on step {_lastAnimStepIndex + StepOffset}");
                AnimateFlyIn(pieces);
                break;
            }
            case LastAnimKind.Reproduce:
            {
                if (_lastWrongPieces == null || _lastWrongPieces.Length == 0) { Log("Replay: correction data gone"); return; }
                Log($"Replay: placement correction of {_lastWrongPieces.Length} piece(s) on step {_lastAnimStepIndex + StepOffset}");
                ReproduceAndCorrect(_lastWrongPieces, _lastAnimStepIndex);
                break;
            }
        }
    }

#if UNITY_EDITOR
    [ContextMenu("Replay Last Animation")]
    void ReplayLastAnimationMenu() => ReplayLastAnimation();

    /// <summary>
    /// Editor-only smoke test: spins the current step's first new piece 90° IN PLACE (no
    /// translation, so the spin axis is unambiguous), then animates it home — exercising the
    /// reproduce flow without the server/VLM. Run in PLAY MODE at a step that has new pieces.
    /// </summary>
    [ContextMenu("Test Reproduce (fake 90° rotation)")]
    void TestReproduce()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[AssemblyStepController] Test Reproduce needs PLAY MODE — the reproduce runs as a " +
                             "coroutine. Enter Play mode, advance to a step with new pieces, then run it again.");
            return;
        }

        if (_steps == null || _steps.Length == 0) BuildStepsArray();

        var newPieces = GetNewPieces();
        if (newPieces.Count == 0)
        {
            Debug.LogWarning($"[AssemblyStepController] Current step (index {_currentIndex}) has no new pieces to " +
                             "test — advance to a step that introduces a piece, then run again.");
            return;
        }

        // Pure in-place rotation (wrong_coord == correct_coord) isolates the spin so the
        // axis is obvious: a correct vertical yaw turns the piece flat like a turntable; a
        // wrong axis rolls it onto its side.
        var correct = BuildCurrentStepCoordinates()[0].coord;

        ReproduceAndCorrect(new[]
        {
            new CustomBackendProvider.WrongPiece
            {
                piece_id           = 0,
                piece_name         = newPieces[0].name,
                correct_coord      = correct,
                wrong_coord        = correct,
                rotation_error_deg = 90,
            }
        });
    }
#endif

    // ─────────────────────── Server Sync ───────────────────────

    IEnumerator SyncStepFromServer()
    {
        if (serverConfig == null) { Debug.LogWarning("[AssemblyStepController] ServerConfig not assigned."); yield break; }
        using var req = UnityWebRequest.Get($"{serverConfig.HttpUrl}/current_step");
        req.timeout = 10;
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            Debug.LogWarning($"[AssemblyStepController] Could not fetch server step: {req.error}");
            yield break;
        }

        try
        {
            var data = JsonConvert.DeserializeObject<StepResponse>(req.downloadHandler.text);
            if (data != null) JumpToServerStep(data.current_step);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[AssemblyStepController] Step parse failed: {e.Message}");
        }
    }

    IEnumerator ServerRequest(string endpoint)
    {
        if (serverConfig == null) { Debug.LogWarning("[AssemblyStepController] ServerConfig not assigned."); yield break; }
        if (_isSyncing) yield break;
        _isSyncing = true;
        using var req = UnityWebRequest.Get($"{serverConfig.HttpUrl}{endpoint}");
        req.timeout = 10;
        yield return req.SendWebRequest();
        if (req.result != UnityWebRequest.Result.Success)
            Debug.LogWarning($"[AssemblyStepController] {endpoint} failed: {req.error}");
        _isSyncing = false;
    }

    void JumpToServerStep(int serverStep)
    {
        // If the user has already navigated manually, ignore the initial sync
        // to avoid resetting their position mid-session.
        if (_userHasMoved) return;

        int idx = serverStep - StepOffset;
        if (_steps == null || idx < 0 || idx >= _steps.Length)
        {
            Debug.LogWarning($"[AssemblyStepController] Server step {serverStep} out of range.");
            return;
        }
        _currentIndex = idx;
        _serverStep   = serverStep;
        CustomBackendProvider.ClientStep = _serverStep;  // client owns the true step
        for (int i = 0; i <= _currentIndex; i++)
            _steps[i].SetActive(true);
        UpdateStepUI();
        ShowPieceIdsOnLatestStep();
        Log($"Synced to server step {serverStep}");
    }

    // ─────────────────────── Control Panel ───────────────────────

    void SetupControlPanel()
    {
        Bind(nextStepButton,    GoToNext);
        Bind(prevStepButton,    GoToPrev);
        Bind(zoomInButton,      ZoomIn);
        Bind(zoomOutButton,     ZoomOut);
        Bind(rotateLeftButton,  RotateLeft);
        Bind(rotateRightButton, RotateRight);
        Bind(repeatButton,      TriggerHighlight);
        Bind(replayLastAnimationButton, ReplayLastAnimation);
        Bind(checkButton,       () => Log("Check requested — send via LlmAgent"));
    }

    void Bind(Button button, System.Action action)
    {
        if (button == null) return;
        button.onClick.AddListener(() => action());
    }

    // ─────────────────────── UI ───────────────────────

    void UpdateStepUI()
    {
        if (currentStepText != null)
            currentStepText.text = _serverStep.ToString();
    }

    // ─────────────────────── Public API ───────────────────────

    public int CurrentStep  => _serverStep;
    public int CurrentIndex => _currentIndex;

    // ─────────────────────── Chat UI ───────────────────────

    private void SetupChatUI()
    {
        if (sendChatButton != null)
            sendChatButton.onClick.AddListener(SendChatMessage);

        if (llmAgent != null)
        {
            llmAgent.onStreamingDelta.AddListener(text => { if (chatOutputText) chatOutputText.text = text; });
            llmAgent.onResponseReceived.AddListener(OnResponseReceived);
            llmAgent.onPromptSent.AddListener(_ => { if (sendChatButton) sendChatButton.interactable = false; });
        }
    }

    public void SendChatMessage()
    {
        if (llmAgent == null || chatInputField == null) return;
        string text = chatInputField.text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        chatInputField.text = string.Empty;
        if (chatOutputText) chatOutputText.text = "AI thinking…";
        // null 2-arg overload: avoid the single-arg auto-ca of a passthrough
        // frame (which would upload + overwrite the metacam screenshot). Text-only
        // chat → VLM uses the server-side metacam image.
        _ = llmAgent.SendPromptAsync(text, (Texture2D)null);
    }

    private void OnResponseReceived(string response)
    {
        if (chatOutputText) chatOutputText.text = response;
        if (sendChatButton) sendChatButton.interactable = true;
    }

    // ─────────────────────── Logging ───────────────────────

    void Log(string msg)
    {
        if (enableDebugLogs) Debug.Log($"[AssemblyStepController] {msg}");
    }

    // ─────────────────────── Data Classes ───────────────────────

    [System.Serializable]
    class StepResponse { public int current_step; }

    // Export payload for POST /coordinates/store — field names match the server's
    // StoreCoordPayload / CoordPayload / CoordItem.
    [System.Serializable]
    class CoordItem        { public int id; public string name; public float[] coord; }
    [System.Serializable]
    class CoordPayload     { public int step; public List<CoordItem> pieces; }
    [System.Serializable]
    class StoreCoordPayload { public List<CoordPayload> steps; }
}
