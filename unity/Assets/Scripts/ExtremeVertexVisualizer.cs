using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using TMPro;

#if UNITY_EDITOR
using UnityEditor;
#endif

[ExecuteAlways]
[RequireComponent(typeof(MeshFilter))]
public class ExtremeVertexVisualizer : MonoBehaviour
{
    [Header("Reference")]
    [Tooltip("Coordinate system for filtering and display. Defaults to direct parent.")]
    public Transform referenceTransform;

    [Header("Axis Enables")]
    public bool showPlusX  = true;
    public bool showMinusX = true;
    public bool showPlusY  = true;
    public bool showMinusY = true;
    public bool showPlusZ  = true;
    public bool showMinusZ = true;

    [Header("Filter")]
    [Tooltip("Vertices within (axisMax - tolerance) are included for that direction.")]
    [Min(0f)] public float tolerance = 0.01f;
    [Tooltip("Pre-filter to vertices extreme in at least one axis (simplified convex surface).")]
    public bool useOutermost = false;
    [Tooltip("Remove duplicate positions (4 decimal place precision).")]
    public bool uniqueOnly = true;
    [Tooltip("False = one vertex per axis; True = all vertices within tolerance band.")]
    public bool multiplePerAxis = false;

    [Header("Label")]
    [Tooltip("Font size in world units.")]
    [Min(0.001f)] public float labelFontSize = 0.1f;
    public Color labelColor = Color.white;
    [Tooltip("Outline thickness around glyphs (TMP distance-field units, 0 = no outline).")]
    [Range(0f, 1f)] public float labelOutlineWidth = 0.2f;
    public Color labelOutlineColor = Color.black;

    // ─────────────────────────────────────────────────────────────────────────

    struct ExtremePoint
    {
        public int     id;
        public string  axisLabel;
        public Vector3 refLocalPos;
        public Vector3 worldPos;
    }

    static readonly string[] AxisLabels = { "+X", "-X", "+Y", "-Y", "+Z", "-Z" };

    List<ExtremePoint> _points  = new();
    List<GameObject>   _markers = new();
    bool               _dirty   = true;

    // ─── Unity callbacks ──────────────────────────────────────────────────────

    void OnEnable()
    {
        Recompute();
        RequestRepaint();
    }

    void OnDisable() => ClearMarkers();

    void OnValidate()
    {
#if UNITY_EDITOR
        EditorApplication.delayCall += DelayedRecompute;
#else
        _dirty = true;
#endif
    }

#if UNITY_EDITOR
    void DelayedRecompute()
    {
        EditorApplication.delayCall -= DelayedRecompute;
        if (this == null) return;
        Recompute();
        RequestRepaint();
    }
#endif

    void LateUpdate()
    {
        if (_dirty)
        {
            Recompute();
            _dirty = false;
        }
        UpdateBillboards();
    }

    // ─── Public API ───────────────────────────────────────────────────────────

    public void LogToConsole()
    {
        if (_points.Count == 0)
        {
            Debug.Log("[ExtremeVertexVisualizer] No extreme points found.");
            return;
        }
        foreach (var pt in _points)
        {
            var p = pt.refLocalPos;
            Debug.Log($"[{pt.id,2}] ({pt.axisLabel})  ({p.x:F4}, {p.y:F4}, {p.z:F4})");
        }
    }

    // ─── Core ─────────────────────────────────────────────────────────────────

    void Recompute()
    {
        ClearMarkers();
        _points = ComputeExtremePoints();
        SpawnMarkers();
    }

    Transform GetRefTransform() =>
        referenceTransform != null ? referenceTransform :
        transform.parent   != null ? transform.parent   : transform;

    bool[] AxisEnables() => new[]
        { showPlusX, showMinusX, showPlusY, showMinusY, showPlusZ, showMinusZ };

    List<ExtremePoint> ComputeExtremePoints()
    {
        var mf = GetComponent<MeshFilter>();
        if (mf == null)
        {
            Debug.LogWarning("[ExtremeVertexVisualizer] No MeshFilter found.", this);
            return new();
        }
        if (mf.sharedMesh == null)
        {
            Debug.LogWarning("[ExtremeVertexVisualizer] MeshFilter.sharedMesh is null.", this);
            return new();
        }
        // Skip non-readable meshes — otherwise reading .vertices logs an error every
        // LateUpdate, which combined with Console "Error Pause" stalls Play mode.
        if (!mf.sharedMesh.isReadable)
        {
            Debug.LogWarning($"[ExtremeVertexVisualizer] Mesh '{mf.sharedMesh.name}' is not readable; enable Read/Write in the mesh import settings to visualize.", this);
            return new();
        }

        var refTr   = GetRefTransform();
        var enables = AxisEnables();

        var verts = mf.sharedMesh.vertices
            .Select(v => refTr.InverseTransformPoint(transform.TransformPoint(v)))
            .ToList();

        if (uniqueOnly)
            verts = verts
                .GroupBy(v => (
                    (int)Mathf.Round(v.x * 10000f),
                    (int)Mathf.Round(v.y * 10000f),
                    (int)Mathf.Round(v.z * 10000f)))
                .Select(g => g.First())
                .ToList();

        if (useOutermost)
            verts = FilterPareto(verts);

        var result = new List<ExtremePoint>();
        int id = 0;

        for (int axis = 0; axis < 6; axis++)
        {
            if (!enables[axis] || verts.Count == 0) continue;

            float maxVal = verts.Max(v => AxisVal(v, axis));

            var candidates = verts
                .Where(v => AxisVal(v, axis) >= maxVal - tolerance)
                .OrderByDescending(v => AxisVal(v, axis));

            foreach (var refPos in candidates)
            {
                result.Add(new ExtremePoint
                {
                    id          = id++,
                    axisLabel   = AxisLabels[axis],
                    refLocalPos = refPos,
                    worldPos    = refTr.TransformPoint(refPos)
                });
                if (!multiplePerAxis) break;
            }
        }

        return result;
    }

    // axis: 0=+X  1=-X  2=+Y  3=-Y  4=+Z  5=-Z
    static float AxisVal(Vector3 v, int axis) => axis switch
    {
        0 =>  v.x, 1 => -v.x,
        2 =>  v.y, 3 => -v.y,
        4 =>  v.z, 5 => -v.z,
        _ => 0f
    };

    List<Vector3> FilterPareto(List<Vector3> verts)
    {
        var maxes = Enumerable.Range(0, 6)
            .Select(i => verts.Max(v => AxisVal(v, i)))
            .ToArray();
        return verts
            .Where(v => Enumerable.Range(0, 6).Any(i => AxisVal(v, i) >= maxes[i] - tolerance))
            .ToList();
    }

    // ─── Markers ──────────────────────────────────────────────────────────────

    void SpawnMarkers()
    {
        if (_points.Count == 0) return;

        foreach (var pt in _points)
        {
            var go = new GameObject($"_EV{pt.id}_{pt.axisLabel}");
            go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(transform, worldPositionStays: true);
            go.transform.position = pt.worldPos;

            // ── ID label ──────────────────────────────────────────────────────
            var tmp                = go.AddComponent<TextMeshPro>();
            tmp.text               = pt.id.ToString();
            tmp.alignment          = TextAlignmentOptions.Center;
            tmp.color              = labelColor;
            tmp.fontSize           = labelFontSize;
            tmp.fontStyle          = FontStyles.Bold;
            tmp.textWrappingMode   = TextWrappingModes.NoWrap;

            // Prefer the TMP "Overlay" shader — it has `ZTest Always` and `ZWrite Off`
            // baked into the pass, so depth-based occlusion is bypassed regardless of
            // material property handling. Fall back to flipping _ZTestMode on the
            // shared SDF shader if no Overlay variant is present.
            var fontMat = new Material(tmp.fontSharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
            var overlay = Shader.Find("TextMeshPro/Mobile/Distance Field Overlay")
                       ?? Shader.Find("TextMeshPro/Distance Field Overlay");
            if (overlay != null) fontMat.shader = overlay;
            fontMat.SetFloat("_ZTestMode", 8f); // CompareFunction.Always (used by non-Overlay variants)
            fontMat.renderQueue = 5000;

            // Write outline properties directly to fontMat. Using tmp.outlineColor/
            // outlineWidth setters instead would route through TMP's internal
            // Renderer.material getter, which Unity flags in edit mode for
            // instantiating a per-renderer material copy.
            if (labelOutlineWidth > 0f)
            {
                fontMat.EnableKeyword("OUTLINE_ON");
                fontMat.SetColor("_OutlineColor", labelOutlineColor);
                fontMat.SetFloat("_OutlineWidth", labelOutlineWidth);
            }

            tmp.fontMaterial = fontMat;

            if (labelOutlineWidth > 0f)
            {
                tmp.UpdateMeshPadding();
                tmp.ForceMeshUpdate();
            }

            _markers.Add(go);
        }
    }

    void ClearMarkers()
    {
        foreach (var go in _markers)
        {
            if (go == null) continue;
            if (Application.isPlaying) Destroy(go);
            else                       DestroyImmediate(go);
        }
        _markers.Clear();
    }

    void UpdateBillboards()
    {
        var cam = GetViewCamera();
        if (cam == null) return;

        // Screen-aligned billboard: forward = +cam.forward (not -cam.forward) so that
        // local +X aligns with cam.right — otherwise TMP's reading direction is flipped
        // and digits render mirrored.
        var rot = Quaternion.LookRotation(cam.transform.forward, cam.transform.up);

        foreach (var go in _markers)
        {
            if (go == null) continue;
            go.transform.rotation = rot;
        }
    }

    Camera GetViewCamera()
    {
#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            var sv = SceneView.lastActiveSceneView;
            return sv != null ? sv.camera : null;
        }
#endif
        return Camera.main;
    }

    void RequestRepaint()
    {
#if UNITY_EDITOR
        EditorApplication.QueuePlayerLoopUpdate();
        SceneView.RepaintAll();
#endif
    }
}

#if UNITY_EDITOR
[CustomEditor(typeof(ExtremeVertexVisualizer))]
class ExtremeVertexVisualizerEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        EditorGUILayout.Space(8);
        if (GUILayout.Button("Log to Console"))
            ((ExtremeVertexVisualizer)target).LogToConsole();
    }
}
#endif
