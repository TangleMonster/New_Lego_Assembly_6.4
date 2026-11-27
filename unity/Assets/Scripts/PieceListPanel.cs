using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Presentation;
using Lego.Study;

/// <summary>
/// Main controller for the 2D piece list panel.
///
/// Startup:
///   1. Scans stepsRoot to build a list of all unique PieceInfo objects (id, colour, total count, size).
///   2. Generates 3D thumbnails via PieceThumbnailRenderer.
///   3. Populates the ScrollRect with PieceRowItem rows (thumbnail · id · colour · total · remaining).
///
/// Each step advance (StepChanged from the MessageBus):
///   • Recomputes per-piece remaining counts + refreshes row cells.
///   • Resets all highlights, then highlights + bounces rows for new pieces, auto-scrolls to the first.
///   • Re-applies filters (used / unused / current-step depend on the step) and optionally opens the 3D popup.
///
/// Filtering: colour / size / current-step / used / unused. Search: text + voice (shared VoiceController).
/// Row tap: opens the independent 3D <see cref="PiecePreviewPopup"/> (live rotating piece) — falling back to
/// the legacy flat detail popup if no PiecePreviewPopup is wired.
/// </summary>
[RequireComponent(typeof(PieceThumbnailRenderer))]
public class PieceListPanel : MonoBehaviour
{
    // ── Inspector ────────────────────────────────────────────────

    [Header("Data Source")]
    [Tooltip("Must match the active model's steps-root (auto-resolved from CompositionRoot at runtime).")]
    [SerializeField] private GameObject stepsRoot;

    [Header("List UI")]
    [SerializeField] private ScrollRect scrollRect;
    [SerializeField] private Transform  listContent;   // has VerticalLayoutGroup
    [Tooltip("PieceRowItem prefab. If empty, rowTemplate (a disabled scene child) is cloned instead.")]
    [SerializeField] private GameObject rowPrefab;
    [Tooltip("Fallback row source cloned when rowPrefab is empty (built by the editor builder).")]
    [SerializeField] private GameObject rowTemplate;

    [Header("3D Preview Popup")]
    [Tooltip("The independent live-3D piece window. Preferred over the legacy flat detail popup below.")]
    [SerializeField] private PiecePreviewPopup previewPopup;
    [Tooltip("Optional tray that pops up ALL of the step's new pieces at once. Takes precedence over the " +
             "single popup on step advance when assigned.")]
    [SerializeField] private PiecePreviewTray previewTray;
    [Tooltip("On step advance, auto-show the step's pieces (tray if assigned, else the single popup).")]
    [SerializeField] private bool autoOpenPreviewOnStep = true;

    [Header("Filters")]
    [SerializeField] private Button stepFilterButton;
    [SerializeField] private Button usedFilterButton;
    [SerializeField] private Button unusedFilterButton;
    [SerializeField] private Button colorFilterButton;
    [SerializeField] private TMP_Text colorFilterLabel;
    [SerializeField] private Button sizeFilterButton;
    [SerializeField] private TMP_Text sizeFilterLabel;
    [SerializeField] private Color filterActiveColor   = new Color(0.12f, 0.32f, 0.55f, 0.95f);
    [SerializeField] private Color filterInactiveColor = new Color(1f, 1f, 1f, 0.10f);

    [Header("Search")]
    [SerializeField] private TMP_InputField searchField;
    [SerializeField] private Button searchVoiceButton;
    [Tooltip("Scene VoiceController for voice search. Auto-found if empty.")]
    [SerializeField] private VoiceController voiceController;

    [Header("Body IDs")]
    [Tooltip("Show/hide the floating piece-id labels on the MAIN assembled model (publishes ToggleBodyIdsCommand " +
             "→ PieceIdLabelView). The popup/tray no longer carry their own id toggle — this is the one control.")]
    [SerializeField] private Button idsButton;

    [Header("Legacy flat detail popup (fallback when no PiecePreviewPopup)")]
    [SerializeField] private CanvasGroup detailGroup;
    [SerializeField] private RawImage    detailThumbnail;
    [SerializeField] private TMP_Text    detailIDText;
    [SerializeField] private Image       detailColorSwatch;
    [SerializeField] private TMP_Text    detailColorNameText;
    [SerializeField] private Button      detailCloseButton;

    [Header("Step Summary")]
    [SerializeField] private StepSummaryPanel stepSummaryPanel;

    [Header("Auto-popup (legacy flat popup only)")]
    [SerializeField] private float autoPopupDuration = 3f;

    // ── State ────────────────────────────────────────────────────

    private List<PieceInfo>    _allPieces = new();
    private List<PieceRowItem> _rows      = new();
    private Dictionary<string, PieceInfo> _byName = new();   // piece name → info (for ordered tray builds)
    private Dictionary<string, int> _stepIds = new();        // piece name → step-local id (matches body labels)
    private PieceThumbnailRenderer _thumbRenderer;
    private StepView _stepView;   // step-geometry authority — supplies the CURRENT sub-step's leaf pieces (tray highlight)
    private Coroutine _autoCloseRoutine;
    private IDisposable _stepSub;
    private IDisposable _modelSub;
    private bool _filtersWired;

    // Deferred model-switch rebuild — keeps ExtractPieces + the first ReadPixels OFF the switch frame.
    private Coroutine  _deferredRebuildCo;
    private GameObject _pendingRebuildTarget;

    // Last-known step data — re-applied after BuildUI so the marking survives races where the StepChanged
    // lands before the rows exist (startup: initial sync vs thumbnail capture; switch: republish vs rebuild).
    private int _pendingSubStep = -1;
    private List<string> _pendingNames;

    // Filter state.
    private int _currentStep;
    private string _search = "";
    private bool _onlyCurrentStep, _onlyUsed, _onlyUnused;
    private List<string> _colorOptions = new() { "All" };
    private int _colorIndex;                                    // index into _colorOptions; 0 = All
    private static readonly string[] _sizeOptions = { "All", "Small", "Medium", "Large" };
    private int _sizeIndex;                                     // index into _sizeOptions; 0 = All

    [Header("Experiment")]
    [Tooltip("STUDY MODE: keep the piece DATA + tray/popup driving alive but never build or refresh the " +
             "list UI, and hide the whole panel (visual children AND the ISDK ray/poke nodes are " +
             "deactivated at Start, so rays pass through instead of hitting an invisible panel). " +
             "Kills the per-step CanvasUpdate.Layout storm (48–111 ms) without losing the piece tray. " +
             "Untick to restore the full list panel.")]
    [SerializeField] private bool disableListUi = false;

    // ── Lifecycle ────────────────────────────────────────────────

    void Awake()
    {
        _thumbRenderer = GetComponent<PieceThumbnailRenderer>();

        if (detailGroup)
        {
            detailGroup.alpha = 0f;
            detailGroup.blocksRaycasts = false;
            detailGroup.gameObject.SetActive(false);
        }
        if (detailCloseButton)
            detailCloseButton.onClick.AddListener(CloseDetail);
    }

    void Start()
    {
        GameObject live = CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepsRoot : null;
        if (live != null) stepsRoot = live;
        _stepView = CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepView : null;

        if (stepsRoot == null)
        {
            Debug.LogError("[PieceListPanel] stepsRoot not found. Assign it in the Inspector.");
            return;
        }

        if (voiceController == null) voiceController = FindAnyObjectByType<VoiceController>();
        WireFilters();

        // Popup RETIRED: the tray pieces are now grab-rotatable IN PLACE (PiecePreview3D grab rig), taking over
        // the inspect/rotate role the detail popup used to serve. A tray tap therefore no longer opens the popup —
        // leave ItemClicked unassigned so OnItemClicked still study-logs the tap but opens nothing (grabbing to
        // rotate is handled entirely inside PiecePreview3D, independent of the Clicked event). With no popup ever
        // covering the tray, its overlay markers (current-leaf outline + floating ids) stay visible, so the old
        // VisibilityChanged→SetOverlaySuppressed suppression is dropped too. Kept hidden as a belt-and-suspenders.
        if (previewPopup != null) previewPopup.Hide();

        ExtractPieces();
        if (disableListUi) EnterListlessMode();
        else               StartCoroutine(BuildUI());

        _stepSub = CompositionRoot.Active?.Subscribe<StepChanged>(e =>
        {
            // TOP-LEVEL step — the piece list is per top-level step (it indexes the raw stepsRoot children).
            // The initial sync (startup reconcile / model-switch republish) marks too: the CURRENT step's
            // pieces should be highlighted + trayed from the first frame, not only after the user navigates.
            HandleStepChanged(e.TopLevelIndex, e.Index,
                              e.NewPieceNames != null ? e.NewPieceNames.ToList() : new List<string>());
        });

        // Defer the rebuild a couple of frames off the bus dispatch so the heavy ExtractPieces + first
        // thumbnail capture don't land on the switch frame (the source of the switch hitch). A newer switch
        // supersedes an in-flight deferral. Subscribed BEFORE the direct catch-up call below: that call runs
        // outside the bus (no per-handler isolation), so a throw in it — e.g. the preview-tray building an id
        // label — would abort Start and leave this subscription unregistered, deafening the panel to model
        // switches so the list never rebuilds (the easy→hard "list didn't update" bug).
        _modelSub = CompositionRoot.Active?.Subscribe<ModelSwitched>(_ =>
            ScheduleDeferredRebuild(CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepsRoot : null));

        // A StepChanged may already have been published before this panel came alive (enabled late) —
        // pull the cached one so the list is marked immediately instead of waiting for the next navigation.
        if (CompositionRoot.Active != null && CompositionRoot.Active.TryGetLastStep(out var lastStep))
            HandleStepChanged(lastStep.TopLevelIndex, lastStep.Index,
                              lastStep.NewPieceNames != null ? lastStep.NewPieceNames.ToList() : new List<string>());
    }

    void OnDestroy()
    {
        _stepSub?.Dispose();  _stepSub = null;
        _modelSub?.Dispose(); _modelSub = null;
        if (_deferredRebuildCo != null) { StopCoroutine(_deferredRebuildCo); _deferredRebuildCo = null; }
    }

    // ── Deferred Model-Switch Rebuild ─────────────────────────────

    // TODO(switch-hitch): If BOTH the base and Meta UISets are enabled at once, each PieceList*Panel rebuilds on
    // every switch (doubling the thumbnail-capture cost). No runtime gating flag exists in Scripts; only the
    // ACTIVE UISet's panel GameObject should be enabled (scene-side). Disabling on a deactivated panel keeps it
    // off the bus, so this is harmless when only one set is active.
    void ScheduleDeferredRebuild(GameObject target)
    {
        _pendingRebuildTarget = target;
        if (_deferredRebuildCo != null) StopCoroutine(_deferredRebuildCo);
        _deferredRebuildCo = StartCoroutine(DeferredRebuild(target));
    }

    IEnumerator DeferredRebuild(GameObject target)
    {
        yield return null;
        yield return null;   // 2 frames — let the rest of the switch work settle first

        _deferredRebuildCo = null;

        // Only rebuild if this deferral is still the latest switch and its target is still the active model.
        GameObject live = CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepsRoot : null;
        if (target != _pendingRebuildTarget || target != live) yield break;   // superseded → a newer switch owns it

        Rebuild(target);
    }

    // ── Filter / search wiring (once) ─────────────────────────────

    void WireFilters()
    {
        if (_filtersWired) return;
        _filtersWired = true;

        if (stepFilterButton)   stepFilterButton.onClick.AddListener(() => { StudyLog.Event("ui/piecelist_filter", data: StudyLog.Kv("name", "step")); _onlyCurrentStep = !_onlyCurrentStep; UpdateFilterVisuals(); ApplyFilters(); });
        if (usedFilterButton)   usedFilterButton.onClick.AddListener(() => { StudyLog.Event("ui/piecelist_filter", data: StudyLog.Kv("name", "used")); _onlyUsed = !_onlyUsed; if (_onlyUsed) _onlyUnused = false; UpdateFilterVisuals(); ApplyFilters(); });
        if (unusedFilterButton) unusedFilterButton.onClick.AddListener(() => { StudyLog.Event("ui/piecelist_filter", data: StudyLog.Kv("name", "unused")); _onlyUnused = !_onlyUnused; if (_onlyUnused) _onlyUsed = false; UpdateFilterVisuals(); ApplyFilters(); });
        if (colorFilterButton)  colorFilterButton.onClick.AddListener(() => { StudyLog.Event("ui/piecelist_filter", data: StudyLog.Kv("name", "color")); CycleColorFilter(); });
        if (sizeFilterButton)   sizeFilterButton.onClick.AddListener(() => { StudyLog.Event("ui/piecelist_filter", data: StudyLog.Kv("name", "size")); CycleSizeFilter(); });

        if (searchField) searchField.onValueChanged.AddListener(s => { _search = (s ?? "").Trim().ToLowerInvariant(); ApplyFilters(); });
        if (searchField) searchField.onEndEdit.AddListener(s => StudyLog.Event("ui/piecelist_search", data: StudyLog.Kv("text", (s ?? "").Trim())));
        if (searchVoiceButton) searchVoiceButton.onClick.AddListener(() => { StudyLog.Event("ui/piecelist_search_voice"); ToggleSearchVoice(); });
        // Recording feedback on the Mic button (red + pulse). Short "●" label — the button is only 56px wide.
        VoiceButtonRecordingFx.Attach(searchVoiceButton, voiceController, recordingText: "●");

        // Body-id toggle → hide/show the floating ids on the MAIN assembled model (moved here from the popup).
        if (idsButton) idsButton.onClick.AddListener(() => { using (StudyInput.With(StudySource.Button)) CompositionRoot.Active?.Send(new ToggleBodyIdsCommand()); });

        UpdateFilterVisuals();
        if (sizeFilterLabel)  sizeFilterLabel.text  = "Size: All";
        if (colorFilterLabel) colorFilterLabel.text = "Color: All";
    }

    void ToggleSearchVoice()
    {
        if (voiceController == null) return;
        voiceController.ToggleDictation(t => { if (searchField != null) searchField.text = t; });
    }

    // ── Model Switch Rebuild ──────────────────────────────────────

    public void Rebuild(GameObject newStepsRoot)
    {
        if (newStepsRoot != null) stepsRoot = newStepsRoot;
        if (stepsRoot == null) return;

        foreach (var row in _rows) if (row != null) Destroy(row.gameObject);
        _rows.Clear();
        _allPieces.Clear();
        _colorOptions = new List<string> { "All" };
        _colorIndex = 0; _sizeIndex = 0;
        _onlyCurrentStep = _onlyUsed = _onlyUnused = false;
        _search = "";

        if (_autoCloseRoutine != null) { StopCoroutine(_autoCloseRoutine); _autoCloseRoutine = null; }
        if (previewPopup) previewPopup.Hide();
        if (previewTray) previewTray.Hide();
        if (detailGroup)
        {
            detailGroup.alpha = 0f;
            detailGroup.blocksRaycasts = false;
            detailGroup.gameObject.SetActive(false);
        }

        ExtractPieces();
        UpdateFilterVisuals();
        if (disableListUi)
        {
            // Listless mode: fresh data is in, but there are no rows to build. BuildUI's tail normally
            // re-applies the pending step (marking + TRAY) after a model switch — do that part here,
            // otherwise the tray stays hidden until the next manual navigation.
            if (stepSummaryPanel != null) stepSummaryPanel.RegisterPieces(_allPieces);
            if (_pendingNames != null) HandleStepChanged(_currentStep, _pendingSubStep, _pendingNames);
            return;
        }
        StartCoroutine(BuildUI());
    }

    /// <summary>
    /// STUDY MODE (<see cref="disableListUi"/>): the panel component keeps living on its root —
    /// ExtractPieces data, the StepChanged/ModelSwitched subscriptions and the tray/popup driving all
    /// stay — but the list UI is never built (_rows stays empty, so every per-step row-marking /
    /// filter / scroll pass is a natural no-op → no CanvasUpdate.Layout storm) and the panel is fully
    /// hidden: every child (UI tree AND the ISDK ray/poke interaction nodes) is deactivated, so rays
    /// pass through instead of landing on an invisible panel (the hidden-panel-eats-ray trap).
    /// </summary>
    void EnterListlessMode()
    {
        if (stepSummaryPanel != null) stepSummaryPanel.RegisterPieces(_allPieces);
        for (int i = 0; i < transform.childCount; i++)
            transform.GetChild(i).gameObject.SetActive(false);
        if (TryGetComponent<Canvas>(out var canvas)) canvas.enabled = false;
        Debug.Log("[PieceListPanel] disableListUi: list UI hidden, tray/popup driving stays active.");
    }

    // ── Data Extraction ──────────────────────────────────────────

    void ExtractPieces()
    {
        var seen = new Dictionary<string, PieceInfo>();
        _byName = seen;   // shared instance — filled below, used to build ordered tray lists by name
        int stepCount = stepsRoot.transform.childCount;
        var leaves = new List<GameObject>();

        for (int s = 0; s < stepCount; s++)
        {
            var step = stepsRoot.transform.GetChild(s);
            leaves.Clear();
            StepHierarchy.CollectLeaves(step, leaves);   // recurse through "step_"-named submodel group nodes
            foreach (var go in leaves)
            {
                if (!seen.TryGetValue(go.name, out var info))
                {
                    info = new PieceInfo
                    {
                        id          = go.name,
                        colorName   = ParseColorName(go.name),
                        color       = SampleMaterialColor(go),
                        sourceGO    = go,
                        stepIndices = new List<int>(),
                        sizeMetric  = LargestDim(go),
                    };
                    seen[go.name] = info;
                    _allPieces.Add(info);
                }
                if (!info.stepIndices.Contains(s)) info.stepIndices.Add(s);
                info.occurrenceSteps.Add(s);   // one per physical instance → total quantity
            }
        }

        // Totals + per-model size terciles + the colour filter option list.
        var metrics = _allPieces.Select(p => p.sizeMetric).OrderBy(x => x).ToList();
        float t1 = Percentile(metrics, 0.34f), t2 = Percentile(metrics, 0.67f);
        var colors = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _allPieces)
        {
            p.totalCount = p.occurrenceSteps.Count;
            p.size = p.sizeMetric <= t1 ? PieceSize.Small : (p.sizeMetric <= t2 ? PieceSize.Medium : PieceSize.Large);
            if (!string.IsNullOrEmpty(p.colorName) && p.colorName != "—") colors.Add(p.colorName);
        }
        _colorOptions = new List<string> { "All" };
        _colorOptions.AddRange(colors);

        RecomputeRemaining(_currentStep);
        Debug.Log($"[PieceListPanel] {_allPieces.Count} unique pieces in {stepCount} steps.");
    }

    /// <summary>remaining = instances in steps AFTER the current one (placed = steps ≤ current).</summary>
    void RecomputeRemaining(int current)
    {
        foreach (var p in _allPieces)
        {
            int placed = 0;
            foreach (int s in p.occurrenceSteps) if (s <= current) placed++;
            p.remainingCount = p.totalCount - placed;
        }
    }

    // ── UI Construction ──────────────────────────────────────────

    IEnumerator BuildUI()
    {
        // Pass the active steps-root name as the model key so the thumbnail cache distinguishes models
        // (and reuses textures on switch-back).
        yield return StartCoroutine(_thumbRenderer.CaptureAll(
            _allPieces,
            stepsRoot != null ? stepsRoot.name : "",
            // Log only once at completion — a per-piece log (×244, each with a managed stack trace) is itself a
            // measurable device hitch during the build.
            (done, total) => { if (done >= total) Debug.Log($"[PieceListPanel] Thumbnails {done}/{total}"); }));

        GameObject src = rowPrefab != null ? rowPrefab : rowTemplate;
        foreach (var info in _allPieces)
        {
            if (src == null) break;
            var go  = Instantiate(src, listContent);
            go.SetActive(true);
            var row = go.GetComponent<PieceRowItem>();
            if (row == null) continue;

            row.Setup(info);
            row.OnRowClicked = OpenDetail;
            _rows.Add(row);
        }

        Debug.Log($"[PieceListPanel] {_rows.Count} rows populated.");
        ApplyFilters();

        if (stepSummaryPanel != null)
            stepSummaryPanel.RegisterPieces(_allPieces);

        // Rows exist now — re-apply the current step's marking (row highlight / tray / scroll). The step
        // event usually lands while thumbnails are still capturing (startup) or before this rebuild ran
        // (model switch republishes BEFORE ModelSwitched schedules the rebuild).
        if (_pendingNames != null)
            HandleStepChanged(_currentStep, _pendingSubStep, _pendingNames);
    }

    // ── Step Change Handler ───────────────────────────────────────

    void HandleStepChanged(int stepIndex, int subStepIndex, List<string> newPieceNames)
    {
        _currentStep    = stepIndex;
        _pendingSubStep = subStepIndex;   // remembered so BuildUI can re-apply once rows exist
        _pendingNames   = newPieceNames;
        RecomputeRemaining(stepIndex);
        foreach (var row in _rows) { row.SetHighlighted(false); if (row.Info != null) row.SetCounts(row.Info.totalCount, row.Info.remainingCount); }

        // used / unused / current-step filters depend on the step.
        ApplyFilters();

        // Step-local ids: name → FIRST index in the ordered new-piece list (matches the main-body labels,
        // which number stepView.SubStepLeaves by index).
        _stepIds.Clear();
        if (newPieceNames != null)
            for (int i = 0; i < newPieceNames.Count; i++)
                if (!_stepIds.ContainsKey(newPieceNames[i])) _stepIds[newPieceNames[i]] = i;

        if (newPieceNames == null || newPieceNames.Count == 0) { if (previewTray != null) previewTray.Hide(); return; }

        var needed = new HashSet<string>(newPieceNames);
        PieceRowItem firstRow = null;
        foreach (var row in _rows)
        {
            if (!needed.Contains(row.Info.id)) continue;
            row.SetHighlighted(true);
            row.PlayBounce();
            if (firstRow == null) firstRow = row;
        }

        if (firstRow != null)
            StartCoroutine(ScrollToRow(firstRow));

        // Pop up the step's pieces: a TRAY of ALL new pieces when assigned, else the single popup.
        if (previewTray != null && autoOpenPreviewOnStep)
        {
            // Ordered unique pieces + parallel ids (first occurrence), so each tray item's id matches the body.
            var infos = new List<PieceInfo>();
            var ids = new List<int>();
            var added = new HashSet<string>();
            for (int i = 0; i < newPieceNames.Count; i++)
            {
                string nm = newPieceNames[i];
                if (!added.Add(nm)) continue;
                if (_byName.TryGetValue(nm, out var info)) { infos.Add(info); ids.Add(i); }
            }
            using (StudyInput.With(StudySource.Auto))
            {
                StudyLog.Event("ui/tray_auto_show", data: StudyLog.Kv("step", stepIndex));
                previewTray.Show(infos, ids);
                // Within the top-level step's tray, highlight the pieces of the CURRENT sub-step (leaf) — what to place now.
                previewTray.HighlightLeafPieces(CurrentLeafNames(subStepIndex));
            }
            // NOTE: intentionally does NOT auto-open the single 3D popup on step change (2026-07-04 request) —
            // the user opens a piece's popup explicitly by clicking a tray item.
        }
        else if (firstRow != null)
        {
            if (previewPopup != null)
            {
                if (autoOpenPreviewOnStep)
                    using (StudyInput.With(StudySource.Auto))
                        previewPopup.Show(firstRow.Info, IdOf(firstRow.Info.id));   // 3D popup: no auto-close
            }
            else if (autoPopupDuration > 0f)
            {
                if (_autoCloseRoutine != null) StopCoroutine(_autoCloseRoutine);
                using (StudyInput.With(StudySource.Auto)) OpenDetail(firstRow);
                _autoCloseRoutine = StartCoroutine(AutoCloseDetail(autoPopupDuration));
            }
        }
    }

    /// <summary>The current step-local id for a piece name (matching the main-body labels), or -1.</summary>
    int IdOf(string name) => name != null && _stepIds.TryGetValue(name, out int v) ? v : -1;

    /// <summary>Piece names (== ids) of the CURRENT sub-step's leaf — the pieces to place now, a subset of the
    /// top-level step's tray. Empty on a slide/attach stop or when the StepView isn't resolved.</summary>
    List<string> CurrentLeafNames(int subStepIndex)
    {
        var names = new List<string>();
        if (_stepView == null) return names;
        var leaves = _stepView.SubStepLeaves(subStepIndex);
        for (int i = 0; i < leaves.Count; i++)
            if (leaves[i] != null) names.Add(leaves[i].name);
        return names;
    }

    // ── Filtering ─────────────────────────────────────────────────

    void CycleColorFilter()
    {
        if (_colorOptions.Count == 0) return;
        _colorIndex = (_colorIndex + 1) % _colorOptions.Count;
        if (colorFilterLabel) colorFilterLabel.text = "Color: " + _colorOptions[_colorIndex];
        ApplyFilters();
    }

    void CycleSizeFilter()
    {
        _sizeIndex = (_sizeIndex + 1) % _sizeOptions.Length;
        if (sizeFilterLabel) sizeFilterLabel.text = "Size: " + _sizeOptions[_sizeIndex];
        ApplyFilters();
    }

    void ApplyFilters()
    {
        foreach (var row in _rows)
            if (row != null) row.gameObject.SetActive(PassesFilters(row.Info));
    }

    bool PassesFilters(PieceInfo p)
    {
        if (p == null) return false;

        if (_onlyCurrentStep && !p.stepIndices.Contains(_currentStep)) return false;

        bool used = p.occurrenceSteps.Any(s => s <= _currentStep);
        if (_onlyUsed && !used)  return false;
        if (_onlyUnused && used) return false;

        if (_sizeIndex > 0 && p.size != (PieceSize)(_sizeIndex - 1)) return false;

        if (_colorIndex > 0 && !string.Equals(p.colorName, _colorOptions[_colorIndex], StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrEmpty(_search))
        {
            string hay = ((p.id ?? "") + " " + (p.colorName ?? "")).ToLowerInvariant();
            if (!hay.Contains(_search)) return false;
        }
        return true;
    }

    void UpdateFilterVisuals()
    {
        Tint(stepFilterButton,   _onlyCurrentStep);
        Tint(usedFilterButton,   _onlyUsed);
        Tint(unusedFilterButton, _onlyUnused);
    }

    void Tint(Button b, bool active)
    {
        if (b == null) return;
        var img = b.image != null ? b.image : b.GetComponent<Image>();
        if (img != null) img.color = active ? filterActiveColor : filterInactiveColor;
    }

    // ── Scroll ────────────────────────────────────────────────────

    IEnumerator ScrollToRow(PieceRowItem row)
    {
        yield return new WaitForEndOfFrame();
        if (scrollRect == null || listContent == null) yield break;

        var contentRT = listContent.GetComponent<RectTransform>();
        var rowRT     = row.GetComponent<RectTransform>();

        float contentH = contentRT.rect.height;
        float viewH    = scrollRect.viewport.rect.height;
        if (contentH <= viewH) yield break;

        float rowTopDist = -rowRT.localPosition.y;
        float targetTop  = Mathf.Clamp01((rowTopDist - viewH * 0.3f) / (contentH - viewH));
        scrollRect.verticalNormalizedPosition = 1f - targetTop;
    }

    // ── Detail Popup ─────────────────────────────────────────────

    void OpenDetail(PieceRowItem row)
    {
        if (row == null || row.Info == null) return;
        StudyLog.Event("ui/piecelist_open_detail", data: StudyLog.Kv("piece", row.Info.id, "index", _rows.IndexOf(row)));

        if (previewPopup != null) { previewPopup.Toggle(row.Info, IdOf(row.Info.id)); return; }   // 3D popup path

        var info = row.Info;
        if (detailThumbnail && info.thumbnail)   detailThumbnail.texture   = info.thumbnail;
        if (detailIDText)                        detailIDText.text         = info.id;
        if (detailColorSwatch)                   detailColorSwatch.color   = info.color;
        if (detailColorNameText)                 detailColorNameText.text  = info.colorName;

        if (_autoCloseRoutine != null) StopCoroutine(_autoCloseRoutine);
        StartCoroutine(FadeDetail(0f, 1f, 0.2f));
    }

    void CloseDetail()
    {
        if (_autoCloseRoutine != null) StopCoroutine(_autoCloseRoutine);
        StartCoroutine(FadeDetail(detailGroup ? detailGroup.alpha : 1f, 0f, 0.15f));
    }

    IEnumerator AutoCloseDetail(float delay)
    {
        yield return new WaitForSeconds(delay);
        StartCoroutine(FadeDetail(1f, 0f, 0.25f));
        _autoCloseRoutine = null;
    }

    IEnumerator FadeDetail(float from, float to, float duration)
    {
        if (detailGroup == null) yield break;

        detailGroup.gameObject.SetActive(true);
        detailGroup.blocksRaycasts = (to > 0f);

        float elapsed = 0f;
        while (elapsed < duration)
        {
            detailGroup.alpha = Mathf.Lerp(from, to, elapsed / duration);
            elapsed += Time.deltaTime;
            yield return null;
        }
        detailGroup.alpha = to;
        if (to <= 0f) detailGroup.gameObject.SetActive(false);
    }

    // ── Helpers ──────────────────────────────────────────────────

    static string ParseColorName(string goName)
    {
        string[] palette =
        {
            "Red", "Blue", "Green", "Yellow", "White", "Black", "Orange",
            "Purple", "Gray", "Grey", "Brown", "Tan", "Bright", "Dark", "Light",
            "Reddish", "Sand", "Medium", "Lime"
        };
        foreach (var c in palette)
            if (goName.IndexOf(c, StringComparison.OrdinalIgnoreCase) >= 0)
                return c;
        return "—";
    }

    static Color SampleMaterialColor(GameObject go)
    {
        var r = go.GetComponentInChildren<Renderer>();
        return r != null && r.sharedMaterial != null ? r.sharedMaterial.color : Color.white;
    }

    /// <summary>Largest world-space mesh dimension — robust for inactive (future-step) pieces (uses
    /// sharedMesh bounds × lossyScale rather than Renderer.bounds, which is invalid while disabled).</summary>
    static float LargestDim(GameObject go)
    {
        if (go == null) return 0f;
        float m = 0f;
        foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null) continue;
            Vector3 s = Vector3.Scale(mf.sharedMesh.bounds.size, mf.transform.lossyScale);
            m = Mathf.Max(m, Mathf.Max(s.x, Mathf.Max(s.y, s.z)));
        }
        return m;
    }

    static float Percentile(List<float> sorted, float q)
    {
        if (sorted == null || sorted.Count == 0) return 0f;
        int i = Mathf.Clamp(Mathf.RoundToInt(q * (sorted.Count - 1)), 0, sorted.Count - 1);
        return sorted[i];
    }
}
