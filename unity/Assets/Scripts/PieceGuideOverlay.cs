using UnityEngine;

/// <summary>
/// Attach to world-space guide overlays (arrows / badges).
/// Keeps the object facing the camera (billboard) and optionally bobs up and down.
/// Set public fields before the component's Start() is called (i.e. immediately
/// after AddComponent) so they take effect from the first frame.
/// </summary>
[AddComponentMenu("")] // hide from Add Component menu — only used procedurally
public class PieceGuideOverlay : MonoBehaviour
{
    [HideInInspector] public bool  bob          = true;
    [HideInInspector] public float bobAmplitude = 0.015f; // metres
    [HideInInspector] public float bobSpeed     = 2.5f;   // radians/sec

    private Vector3 _baseWorldPos;
    private float   _phase;          // random offset so multiple arrows don't sync

    void Start()
    {
        _baseWorldPos = transform.position;
        _phase = Random.Range(0f, Mathf.PI * 2f);
    }

    void LateUpdate()
    {
        // ── Billboard: text always faces camera ──────────────────────────────
        Camera cam = Camera.main;
        if (cam != null)
        {
            Vector3 toCamera = cam.transform.position - transform.position;
            if (toCamera.sqrMagnitude > 0.0001f)
                transform.rotation = Quaternion.LookRotation(toCamera);
        }

        // ── Bob: smooth sine wave on world Y ────────────────────────────────
        if (bob)
        {
            float yOffset = Mathf.Sin(Time.time * bobSpeed + _phase) * bobAmplitude;
            transform.position = new Vector3(_baseWorldPos.x,
                                             _baseWorldPos.y + yOffset,
                                             _baseWorldPos.z);
        }
    }
}
