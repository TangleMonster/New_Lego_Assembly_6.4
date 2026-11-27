using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Controls one row in the piece scroll list.
///   • Shows thumbnail (RawImage), piece ID, colour swatch — static per-piece info only
///   • Highlights when this piece is needed for the current step
///   • Plays a bounce animation when the step advances and this piece is new
///   • Fires OnRowClicked when tapped
///
/// NOTE: Per-step quantity (×N) is intentionally NOT shown here because the same
/// piece type may be needed in different quantities across different steps.
/// Quantity is shown in StepSummaryPanel (step-specific) and in the 3D guide arrows.
/// </summary>
[RequireComponent(typeof(Button))]
public class PieceRowItem : MonoBehaviour
{
    // ── Inspector ────────────────────────────────────────────────

    [Header("Row Elements")]
    [SerializeField] public RawImage thumbnailImage;
    [SerializeField] public TMP_Text idText;
    [SerializeField] public Image    colorSwatch;
    [SerializeField] public TMP_Text colorNameText;
    [Tooltip("Total instances of this piece in the whole build.")]
    [SerializeField] public TMP_Text totalText;
    [Tooltip("Instances not yet placed. Recomputed each step.")]
    [SerializeField] public TMP_Text remainingText;

    [Header("Highlight")]
    [SerializeField] private Image rowBackground;
    [SerializeField] private Color normalBg = new Color(0.10f, 0.10f, 0.13f, 0.90f);
    [SerializeField] private Color activeBg = new Color(0.12f, 0.32f, 0.55f, 0.95f);

    // ── Public API ───────────────────────────────────────────────

    public PieceInfo Info { get; private set; }

    /// Fires when the user taps this row.
    public System.Action<PieceRowItem> OnRowClicked;

    public void Setup(PieceInfo info)
    {
        Info = info;

        if (thumbnailImage != null && info.thumbnail != null)
        {
            thumbnailImage.texture = info.thumbnail;
            // The builders leave a dark placeholder tint on the RawImage; RawImage.color MULTIPLIES the
            // texture, so it must be reset to white once the real thumbnail is in.
            thumbnailImage.color   = Color.white;
        }

        if (idText)        idText.text        = info.id;
        if (colorSwatch)   colorSwatch.color  = info.color;
        if (colorNameText) colorNameText.text  = info.colorName;
        SetCounts(info.totalCount, info.remainingCount);

        SetHighlighted(false);

        GetComponent<Button>().onClick.AddListener(() => OnRowClicked?.Invoke(this));
    }

    /// <summary>Refresh the total / remaining count cells (remaining changes as the build advances).</summary>
    public void SetCounts(int total, int remaining)
    {
        if (totalText)     totalText.text     = $"×{total}";
        if (remainingText) remainingText.text = $"left {Mathf.Max(0, remaining)}";
    }

    public void SetHighlighted(bool on)
    {
        if (rowBackground) rowBackground.color = on ? activeBg : normalBg;
    }

    /// <summary>Scale-bounce animation played when this piece becomes active this step.</summary>
    public void PlayBounce()
    {
        StopAllCoroutines();
        StartCoroutine(BounceRoutine());
    }

    // ── Internal ─────────────────────────────────────────────────

    IEnumerator BounceRoutine()
    {
        const float duration = 0.35f;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            float t = elapsed / duration;
            float s = t < 0.4f
                ? Mathf.Lerp(1.0f, 1.14f, t / 0.4f)
                : Mathf.Lerp(1.14f, 1.0f, (t - 0.4f) / 0.6f);
            transform.localScale = Vector3.one * s;
            elapsed += Time.deltaTime;
            yield return null;
        }
        transform.localScale = Vector3.one;
    }
}
