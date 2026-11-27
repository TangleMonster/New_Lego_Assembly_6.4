using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using TMPro;
using Lego.Core.Messaging;
using Lego.Core.Ports;
using Lego.Composition;

/// <summary>
/// META-UISET re-skin of <see cref="StepSummaryPanel"/> — a parallel, fully independent copy so the original
/// (and its scene wiring) stays untouched while this one is built from Meta's UISet form. Identical behaviour:
/// a step-label + per-step instruction text card fetched from GET /instructions/{step}. Self-bootstraps off
/// <see cref="CompositionRoot.Active"/> — no CompositionRoot change needed; just drop it on the Meta panel.
///
/// It used to also list this step's pieces ([3D thumbnail] ×N PieceName), but that duplicated the piece list
/// panel (which already highlights/scrolls-to/pops-up the step's pieces), so the per-step list was removed.
/// </summary>
public class StepSummaryMetaPanel : MonoBehaviour
{
    // ── Inspector ────────────────────────────────────────────────

    [Header("Panel")]
    [SerializeField] private CanvasGroup canvasGroup;   // for fade in/out
    [SerializeField] private TMP_Text    stepLabel;     // "Step 3 / 21"

    [Header("Instructions")]
    [Tooltip("Per-step instruction text fetched from the server (GET /instructions/{step}).")]
    [SerializeField] private TMP_Text    instructionText;

    [Header("Mode")]
    [Tooltip("Persistent panel (stays open, minimized via PanelChrome) instead of the legacy transient " +
             "fade-in/auto-hide card. The editor builder sets this true.")]
    [SerializeField] private bool persistent = false;

    [Header("Auto-hide (transient mode only)")]
    [Tooltip("Seconds before the panel fades out after appearing (0 = stays open)")]
    [SerializeField] private float displayDuration = 5f;

    // ── State ────────────────────────────────────────────────────

    private Coroutine _hideRoutine;
    private IDisposable _stepSub;

    // ── Lifecycle ────────────────────────────────────────────────

    void Awake()
    {
        // Subscribe here (NOT in Start): canvasGroup is on this same GameObject,
        // so the SetActive(false) below deactivates this object and Start() would
        // never run — leaving us permanently unsubscribed. CompositionRoot ([-100]
        // execution order) has already set Active by the time this Awake runs.
        _stepSub = CompositionRoot.Active?.Subscribe<StepChanged>(e =>
        {
            // Persistent panel updates even on the initial sync (so it shows step 1's text at startup);
            // the transient card stays faithful to the monolith and ignores the sync.
            if (e.IsInitialSync && !persistent) return;
            // Label mirrors the control-panel counter (official manual number when the model ships a map,
            // else the app step); instructions/coords remain per top-level step.
            HandleStepChanged(e);
            FetchInstruction(e.ServerStep, e.SubNode);
        });

        if (canvasGroup)
        {
            if (persistent)
            {
                canvasGroup.alpha = 1f;
                canvasGroup.blocksRaycasts = true;   // stays visible; PanelChrome handles minimize
            }
            else
            {
                canvasGroup.alpha = 0f;
                canvasGroup.blocksRaycasts = false;
                canvasGroup.gameObject.SetActive(false);
            }
        }

        // A StepChanged may already have been published before this panel woke (object enabled late) —
        // pull the cached one so the card shows the current step instead of the placeholder text.
        if (persistent && CompositionRoot.Active != null && CompositionRoot.Active.TryGetLastStep(out var last))
        {
            HandleStepChanged(last);
            FetchInstruction(last.ServerStep, last.SubNode);
        }
    }

    void OnDestroy()
    {
        _stepSub?.Dispose();
        _stepSub = null;
    }

    // ── Public API ───────────────────────────────────────────────

    /// <summary>
    /// Retained for call-site compatibility — PieceListMetaPanel calls this after thumbnails load.
    /// The per-step pieces list was removed, so this no longer needs the data.
    /// </summary>
    public void RegisterPieces(List<PieceInfo> pieces) { }

    // ── Step Change ───────────────────────────────────────────────

    void HandleStepChanged(StepChanged e)
    {
        if (stepLabel)
            stepLabel.text = "Step " + ResolveStepLabel(e);

        // Pieces are shown by the piece list panel, not here — this card is step label + instruction only.
        if (persistent) EnsureVisible();   // stays open; the instruction text reflects the step
        else            Show();
    }

    /// <summary>The step number to show on the card. Mirrors <see cref="Lego.Presentation.ControlPanelView"/>:
    /// models that ship an official-manual step map (Resources/OfficialSteps/&lt;serverModelId&gt;.txt) show the
    /// OFFICIAL printed-manual number ("14", sub-steps "14.1") so this card, the control-panel counter and the
    /// paper manual all speak the same step numbers; models without a map keep the app-space step number.</summary>
    static string ResolveStepLabel(StepChanged e)
    {
        string node = string.IsNullOrEmpty(e.SubNode)
            ? "step_" + e.ServerStep.ToString("00", CultureInfo.InvariantCulture)
            : e.SubNode;
        var root = CompositionRoot.Active;
        if (root != null &&
            Lego.Presentation.OfficialStepMap.TryResolve(root.ActiveServerModelId, node, out string official, out _))
            return official;
        return (e.TopLevelIndex + 1).ToString(CultureInfo.InvariantCulture);
    }

    // ── Instruction text (server fetch) ───────────────────────────

    async void FetchInstruction(int serverStep, string sub = null)
    {
        if (instructionText == null) return;
        IServerGateway server = CompositionRoot.Active != null ? CompositionRoot.Active.Server : null;
        if (server == null) { instructionText.text = "(server offline)"; return; }

        instructionText.text = "…";
        try
        {
            StepInstruction r = await server.GetInstructionsAsync(serverStep, sub);
            if (instructionText == null) return;   // panel destroyed during the await
            if (r != null && r.Ok && !string.IsNullOrWhiteSpace(r.Instruction))
                instructionText.text = r.Instruction;
            else if (r != null && !string.IsNullOrWhiteSpace(r.Document))
                instructionText.text = r.Document;
            else
                instructionText.text = "(no instructions for this step)";
        }
        catch (Exception ex)
        {
            if (instructionText != null) instructionText.text = "(instructions unavailable)";
            Debug.LogWarning($"[StepSummaryMetaPanel] instructions fetch failed: {ex.Message}");
        }
    }

    /// <summary>Persistent mode: make sure the panel is shown without arming the auto-hide timer.</summary>
    void EnsureVisible()
    {
        if (canvasGroup == null) return;
        if (!canvasGroup.gameObject.activeSelf) canvasGroup.gameObject.SetActive(true);
        if (_hideRoutine != null) { StopCoroutine(_hideRoutine); _hideRoutine = null; }
        canvasGroup.alpha = 1f;
        canvasGroup.blocksRaycasts = true;
    }

    // ── Visibility ────────────────────────────────────────────────

    void Show()
    {
        // Re-activate first: Awake/Hide may have deactivated this object's
        // GameObject, and StartCoroutine fails on an inactive GameObject.
        if (canvasGroup && !canvasGroup.gameObject.activeSelf)
            canvasGroup.gameObject.SetActive(true);

        if (_hideRoutine != null) StopCoroutine(_hideRoutine);
        StartCoroutine(Fade(0f, 1f, 0.2f));
        if (displayDuration > 0f)
            _hideRoutine = StartCoroutine(AutoHide(displayDuration));
    }

    void Hide()
    {
        // Nothing to fade if already inactive; also avoids StartCoroutine
        // erroring on an inactive GameObject.
        if (!canvasGroup || !canvasGroup.gameObject.activeSelf) return;
        StartCoroutine(Fade(canvasGroup.alpha, 0f, 0.2f));
    }

    System.Collections.IEnumerator AutoHide(float delay)
    {
        yield return new UnityEngine.WaitForSeconds(delay);
        Hide();
        _hideRoutine = null;
    }

    System.Collections.IEnumerator Fade(float from, float to, float duration)
    {
        if (!canvasGroup) yield break;
        canvasGroup.gameObject.SetActive(true);
        canvasGroup.blocksRaycasts = (to > 0f);
        float elapsed = 0f;
        while (elapsed < duration)
        {
            canvasGroup.alpha = Mathf.Lerp(from, to, elapsed / duration);
            elapsed += Time.deltaTime;
            yield return null;
        }
        canvasGroup.alpha = to;
        if (to <= 0f) canvasGroup.gameObject.SetActive(false);
    }
}
