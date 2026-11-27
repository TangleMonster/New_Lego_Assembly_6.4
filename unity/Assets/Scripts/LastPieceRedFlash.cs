using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using HighlightPlus;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Presentation;

/// <summary>
/// Add to any scene GameObject. Assign stepsRoot and flashButton in the Inspector.
/// Clicking the button makes the last child of the last step flash red repeatedly.
/// </summary>
public class LastPieceRedFlash : MonoBehaviour
{
    [Header("References")]
    [Tooltip("Parent whose children are the per-step assembly GameObjects (leave blank to auto-find 'Car_Assembly_Steps')")]
    [SerializeField] private GameObject stepsRoot;
    [SerializeField] private Button     flashButton;

    [Header("Flash Settings")]
    [SerializeField] private Color flashColor       = Color.red;
    [SerializeField] private int   flashCount       = 6;
    [SerializeField] private float flashOnDuration  = 0.35f;
    [SerializeField] private float flashOffDuration = 0.2f;
    [SerializeField] [Range(0f, 1f)] private float overlayIntensity = 0.7f;

    private Coroutine _flashCoroutine;
    private IDisposable _modelSub;

    // The piece currently mid-flash + its pre-flash HighlightEffect state, so an interrupting re-trigger or
    // model switch (which StopCoroutine's past the coroutine's own restore block) can put it back.
    private HighlightEffect _activeFx;
    private Color _savedOverlayColor;
    private float _savedOverlay;
    private float _savedGlow;
    private Color _savedGlowHQColor;

    void Start()
    {
        // Prefer the LIVE active model's steps-root (like PieceListPanel); fall back to the serialized field.
        // No GameObject.Find — under multi-model that could grab the wrong model's root.
        GameObject live = CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepsRoot : null;
        if (live != null) stepsRoot = live;

        if (flashButton != null)
            flashButton.onClick.AddListener(TriggerFlash);

        // Re-point at the switched-in model's steps-root so the flash targets that model's last piece, and
        // abandon any in-flight flash (its piece belongs to the model being switched away).
        _modelSub = CompositionRoot.Active?.Subscribe<ModelSwitched>(_ =>
        {
            GameObject root = CompositionRoot.Active != null ? CompositionRoot.Active.ActiveStepsRoot : null;
            if (root != null) stepsRoot = root;
            if (_flashCoroutine != null) { StopCoroutine(_flashCoroutine); _flashCoroutine = null; }
            RestoreActiveFlash();
        });
    }

    void OnDestroy() => _modelSub?.Dispose();

    public void TriggerFlash()
    {
        if (_flashCoroutine != null)
        {
            StopCoroutine(_flashCoroutine);
            _flashCoroutine = null;
            RestoreActiveFlash();
        }
        _flashCoroutine = StartCoroutine(FlashLastPiece());
    }

    /// <summary>Restore the flashed piece's HighlightEffect to its pre-flash state and stop highlighting it.
    /// No-op when nothing is flashing. Called at normal end AND on interrupt (re-trigger / model switch),
    /// since StopCoroutine skips the coroutine's own restore block.</summary>
    void RestoreActiveFlash()
    {
        if (_activeFx == null) return;   // Unity's == catches a destroyed effect too
        _activeFx.overlayColor = _savedOverlayColor;
        _activeFx.overlay      = _savedOverlay;
        _activeFx.glow         = _savedGlow;
        _activeFx.SetGlowColor(_savedGlowHQColor);
        _activeFx.SetHighlighted(false);
        _activeFx = null;
    }

    IEnumerator FlashLastPiece()
    {
        if (stepsRoot == null)
        {
            Debug.LogWarning("[LastPieceRedFlash] stepsRoot not found.");
            yield break;
        }

        int stepCount = stepsRoot.transform.childCount;
        if (stepCount == 0) yield break;

        Transform lastStep = stepsRoot.transform.GetChild(stepCount - 1);

        // Last LEAF part (recursing through nested "step_"-named submodel group nodes), so on the hard model
        // we flash an actual part instead of a submodel group node.
        GameObject lastPiece = StepHierarchy.LastLeaf(lastStep);
        if (lastPiece == null) yield break;

        // Temporarily show the last step if it is hidden
        bool stepWasActive = lastStep.gameObject.activeSelf;
        lastStep.gameObject.SetActive(true);

        // Grab or create a HighlightEffect on the piece
        var fx = lastPiece.GetComponent<HighlightEffect>()
              ?? lastPiece.AddComponent<HighlightEffect>();

        // Snapshot original values we will override (in fields so an interrupt can restore them).
        _activeFx          = fx;
        _savedOverlayColor = fx.overlayColor;
        _savedOverlay      = fx.overlay;
        _savedGlow         = fx.glow;
        _savedGlowHQColor  = fx.glowHQColor;

        // Apply red flash settings
        fx.overlay      = overlayIntensity;
        fx.overlayColor = flashColor;
        fx.glow         = 1f;
        fx.SetGlowColor(flashColor);

        for (int i = 0; i < flashCount; i++)
        {
            fx.SetHighlighted(true);
            yield return new WaitForSeconds(flashOnDuration);
            fx.SetHighlighted(false);
            yield return new WaitForSeconds(flashOffDuration);
        }

        // Restore original settings
        RestoreActiveFlash();

        if (!stepWasActive)
            lastStep.gameObject.SetActive(false);

        _flashCoroutine = null;
    }
}
