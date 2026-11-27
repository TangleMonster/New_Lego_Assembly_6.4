using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// A transparent uGUI surface laid over the 3D preview that forwards drag deltas to <see cref="PiecePreview3D"/>
/// as swipes. Works for both desktop mouse drags (editor Game view) and Meta ray/poke interaction (which both
/// drive uGUI pointer events), so the swipe-to-rotate is testable without bespoke VR plumbing.
///
/// Requires a raycast-target Graphic (e.g. a near-transparent Image) on the same GameObject.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class PiecePreviewDragInput : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    [SerializeField] private PiecePreview3D target;

    public void SetTarget(PiecePreview3D t) => target = t;

    public void OnBeginDrag(PointerEventData e) { if (target != null) target.BeginSwipe(); }
    public void OnDrag(PointerEventData e)      { if (target != null) target.Swipe(e.delta); }
    public void OnEndDrag(PointerEventData e)   { if (target != null) target.EndSwipe(); }
}
