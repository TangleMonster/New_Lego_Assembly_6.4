using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// A corner resize handle for the piece-preview popup. Forwards drag deltas to <see cref="PiecePreviewPopup"/>,
/// which resizes the window AND scales the 3D piece in sync. Works for desktop mouse + Meta ray drags.
/// Requires a raycast-target Graphic on the same GameObject.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class PiecePreviewResizeInput : MonoBehaviour, IDragHandler
{
    [SerializeField] private PiecePreviewPopup popup;

    public void SetPopup(PiecePreviewPopup p) => popup = p;

    public void OnDrag(PointerEventData e) { if (popup != null) popup.ResizeBy(e.delta); }
}
