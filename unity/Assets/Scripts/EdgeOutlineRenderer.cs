using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Presentation;

#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Draws a model's edge contour ("line-drawing" look, like a Lego instruction
/// manual) on top of its surfaces. For every MeshFilter under <see cref="targetRoot"/>
/// it extracts feature edges — open boundary edges plus crease edges where the
/// angle between the two adjacent faces exceeds <see cref="creaseAngle"/> — and
/// builds a line mesh from them. The solid surfaces are kept; their opacity is
/// controlled by <see cref="surfaceAlpha"/> (1 = untouched/opaque, &lt;1 = the
/// material is switched to URP transparent mode and faded, 0 = invisible).
///
/// Meshes must be Read/Write enabled in their import settings, otherwise their
/// vertices cannot be read and the piece is skipped.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class EdgeOutlineRenderer : MonoBehaviour
{
    [Header("Target")]
    [Tooltip("Root whose child MeshFilters are converted to edge outlines. Defaults to this GameObject.")]
    public Transform targetRoot;

    [Header("Edge Detection")]
    [Tooltip("Show an edge when the angle between its two adjacent faces exceeds this value (degrees). " +
             "Lower = more edges, higher = only sharp creases.")]
    [Range(0f, 180f)] public float creaseAngle = 30f;
    [Tooltip("Include edges used by a single triangle (open borders / outline of flat surfaces).")]
    public bool includeBoundaryEdges = true;

    [Header("Prebaked")]
    [Tooltip("Use outline children baked at edit time (Tools/Lego/Bake Edge Outlines) instead of extracting " +
             "edges at runtime. The baked '_EdgeOutlineBaked' children live under each piece and activate " +
             "with it, so runtime behavior matches the All-Under-Root scope with ZERO startup cost. " +
             "Changing Crease Angle / Include Boundary Edges / geometry requires re-running the bake.")]
    public bool usePrebaked = false;

    /// <summary>Name of the children created by the edit-time baker (EdgeOutlineBaker).</summary>
    public const string BakedChildName = "_EdgeOutlineBaked";

    [Header("Appearance")]
    public Color lineColor = Color.black;
    [Tooltip("Opacity of the solid surfaces. 1 = leave the material untouched (opaque); " +
             "below 1 switches the material to transparent and fades it; 0 = invisible.")]
    [Range(0f, 1f)] public float surfaceAlpha = 0.3f;

    public enum OutlineScope
    {
        AllUnderRoot,               // every mesh under Target Root
        NewPiecesOfCurrentStep,     // only the pieces newly added in the current assembly step
        OldPiecesBeforeCurrentStep, // pieces already assembled before the current step
                                    // (current step's cumulative set MINUS this step's new pieces)
    }

    [Header("Scope")]
    [Tooltip("All Under Root = outline every mesh under Target Root.\n" +
             "New Pieces Of Current Step = outline only the pieces that are NEW in the current " +
             "assembly step.\n" +
             "Old Pieces Before Current Step = outline only the pieces already assembled BEFORE the " +
             "current step (everything except this step's new pieces).\n" +
             "The two step-based modes follow the bus StepChanged fact automatically at runtime.")]
    public OutlineScope scope = OutlineScope.AllUnderRoot;

    [Tooltip("Used by the step-based scopes. Parent whose children are the per-step GameObjects " +
             "(i.e. Car_Assembly_Steps). If left empty it is auto-detected by searching for a " +
             "descendant named 'Car_Assembly_Steps'; assign it explicitly to be safe.")]
    public Transform stepsRoot;

    [Tooltip("Current step index used by 'New Pieces Of Current Step'. Set automatically at runtime " +
             "by AssemblyStepController; editable here to preview a step in the editor.")]
    public int stepIndex = 0;

    // Position quantisation for welding duplicate vertices (imported meshes split
    // vertices per face, so index-based edges would never be shared).
    const float WeldScale = 10000f;

    [System.Serializable]
    struct SurfaceState
    {
        public Renderer   renderer;
        public Material[] original;
    }

    // Serialized so the original materials survive a domain reload (script recompile /
    // entering play mode). The temporary instance materials below are HideAndDontSave
    // and get destroyed on reload; without a serialized backup the renderers would be
    // left pointing at missing materials (magenta) with no way to restore them.
    [SerializeField, HideInInspector] List<SurfaceState> _surfaces = new();

    readonly List<GameObject> _lineObjects      = new();
    readonly List<Material>   _surfaceInstances = new();
    Material _lineMaterial;
    [System.NonSerialized] bool _built;

#if UNITY_EDITOR
    // Live set of enabled components, used by EdgeOutlineSaveGuard to tear the effect
    // down around scene/prefab saves and play-mode transitions (see that class).
    internal static readonly HashSet<EdgeOutlineRenderer> ActiveInstances = new();
#endif

    // Bus subscription the outline follows in NewPiecesOfCurrentStep scope (null in edit mode).
    IDisposable _stepSub;

    // With [ExecuteAlways] these also fire around domain reloads in edit mode, so we
    // tear down (restoring the original materials) before the temp state is lost and
    // rebuild afterwards — leaving the scene clean instead of magenta.
    void OnEnable()
    {
        // Subscribe regardless of scope so switching to NewPiecesOfCurrentStep at runtime
        // (followed by a Rebuild) starts following step changes without re-enabling. Active is
        // null in edit mode (no running CompositionRoot), so this no-ops there — the monolith
        // didn't run in edit mode either.
        _stepSub = CompositionRoot.Active?.Subscribe<StepChanged>(e =>
        {
            if (e.IsInitialSync) return;
            // TOP-LEVEL step (this outline indexes the raw stepsRoot by direct child; sub-step pausing within
            // a submodel keeps the same top-level outline).
            HandleStepChanged(e.TopLevelIndex, e.NewPieceNames as List<string>);
        });
#if UNITY_EDITOR
        ActiveInstances.Add(this);
        if (!Application.isPlaying)
        {
            // During a domain reload (script recompile / play-mode toggle) OnEnable can run
            // before the hierarchy and meshes are fully restored, which would build an empty
            // outline. Defer the first build to the next editor tick when everything is ready.
            EditorApplication.delayCall -= DeferredRebuild;
            EditorApplication.delayCall += DeferredRebuild;
            return;
        }
#endif
        Rebuild();
    }

    void OnDisable()
    {
        _stepSub?.Dispose();
        _stepSub = null;
#if UNITY_EDITOR
        ActiveInstances.Remove(this);
        EditorApplication.delayCall -= DeferredRebuild;
#endif
        Clear();
    }

#if UNITY_EDITOR
    void DeferredRebuild()
    {
        EditorApplication.delayCall -= DeferredRebuild;
        if (this == null || !isActiveAndEnabled) return; // destroyed/disabled in the meantime
        Rebuild();
    }
#endif

#if UNITY_EDITOR
    // The temporary transparent materials are HideAndDontSave, so if a renderer's slot
    // still points at one when the scene/prefab is written to disk it serializes as a
    // missing reference → magenta on next load (and on prefab instances it bakes a broken
    // override). EdgeOutlineSaveGuard calls these to guarantee the effect is torn down
    // before any serialization point and reapplied afterwards.
    internal void EditorTearDown() => Clear();
    internal void EditorReapply()  => Rebuild();
#endif

    void HandleStepChanged(int newStepIndex, List<string> newPieceNames)
    {
        if (scope == OutlineScope.AllUnderRoot) return; // step-independent; nothing to follow
        stepIndex = newStepIndex;
        Rebuild();
    }

    /// <summary>Tear down and regenerate the outline (call after changing settings at runtime).</summary>
    public void Rebuild()
    {
        Clear();
        Build();
    }

    // ─────────────────────────────────────────────────────────────────────────

    void Build()
    {
        if (_built) return;
        // Prebaked mode: the outline children are plain serialized objects that ship with the
        // scene/prefab — nothing to extract or instantiate at runtime.
        if (usePrebaked) { _built = true; return; }
        _lineMaterial = CreateLineMaterial();

        foreach (var mf in EnumerateTargetMeshFilters())
            ProcessMeshFilter(mf);

        _built = true;
    }

    /// <summary>
    /// Yields the MeshFilters to outline, honouring <see cref="scope"/>:
    ///   • AllUnderRoot           → every MeshFilter under Target Root.
    ///   • NewPiecesOfCurrentStep → only MeshFilters under the pieces that are new in
    ///                              step <see cref="stepIndex"/> (vs. the previous step).
    /// </summary>
    IEnumerable<MeshFilter> EnumerateTargetMeshFilters()
    {
        if (scope == OutlineScope.NewPiecesOfCurrentStep ||
            scope == OutlineScope.OldPiecesBeforeCurrentStep)
        {
            var sr = ResolveStepsRoot();
            // LEAF parts (recursing through nested "step_"-named submodel group nodes), so the hard model's
            // submodel steps outline their actual parts instead of being skipped as group nodes.
            var pieces = scope == OutlineScope.NewPiecesOfCurrentStep
                ? StepHierarchy.NewLeafPieces(sr, stepIndex)
                : StepHierarchy.OldLeafPieces(sr, stepIndex);
            foreach (var piece in pieces)
                foreach (var mf in piece.GetComponentsInChildren<MeshFilter>(includeInactive: true))
                    yield return mf;
        }
        else
        {
            var root = targetRoot != null ? targetRoot : transform;
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(includeInactive: true))
                yield return mf;
        }
    }

    // Conventional name of the assembly-steps container (each child is one cumulative step),
    // matching AssemblyStepController's setup. Used to auto-locate the steps root when the
    // 'stepsRoot' field is left empty.
    const string DefaultStepsRootName = "Car_Assembly_Steps";

    /// <summary>
    /// Resolves the parent whose children are the per-step containers, for the step-based
    /// scopes. Priority: explicit <see cref="stepsRoot"/> → a descendant named
    /// "Car_Assembly_Steps" (the project convention) → falls back to Target Root / this
    /// GameObject. The fallback is rarely correct when the component sits above the steps
    /// container (e.g. on the prefab root), which is why auto-detection by name comes first.
    /// </summary>
    Transform ResolveStepsRoot()
    {
        if (stepsRoot != null) return stepsRoot;

        var root = targetRoot != null ? targetRoot : transform;
        foreach (var t in root.GetComponentsInChildren<Transform>(includeInactive: true))
            if (t.name == DefaultStepsRootName) return t;

        return root;
    }

    void ProcessMeshFilter(MeshFilter mf)
    {
        if (mf == null) return;
        // Skip our own generated outline objects (runtime-built and edit-time-baked).
        if (mf.gameObject.name == "_EdgeOutline" || mf.gameObject.name == BakedChildName) return;

        var mesh = mf.sharedMesh;
        if (mesh == null) return;
        // Skip the inner inverted-hull shells — they are redundant duplicates of the
        // visible piece and are imported non-readable, so they cannot be outlined anyway.
        if (mesh.name.Contains("FlippedNormals")) return;
        if (!mesh.isReadable)
        {
            Debug.LogWarning($"[EdgeOutlineRenderer] Mesh '{mesh.name}' is not readable; " +
                             "enable Read/Write in its import settings to outline it.", mf);
            return;
        }

        var lineMesh = BuildEdgeMesh(mesh);
        if (lineMesh == null) return;

        var go = new GameObject("_EdgeOutline") { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(mf.transform, worldPositionStays: false);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale    = Vector3.one;

        go.AddComponent<MeshFilter>().sharedMesh = lineMesh;
        var lr = go.AddComponent<MeshRenderer>();
        lr.sharedMaterial      = _lineMaterial;
        lr.shadowCastingMode   = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows      = false;
        lr.lightProbeUsage     = UnityEngine.Rendering.LightProbeUsage.Off;
        _lineObjects.Add(go);

        if (surfaceAlpha < 1f && mf.TryGetComponent<Renderer>(out var solid))
            ApplyTransparency(solid);
    }

    void ApplyTransparency(Renderer solid)
    {
        var originals = solid.sharedMaterials;
        var instances = new Material[originals.Length];
        for (int i = 0; i < originals.Length; i++)
        {
            if (originals[i] == null) continue;
            var inst = new Material(originals[i]) { hideFlags = HideFlags.HideAndDontSave };
            MakeTransparent(inst, surfaceAlpha);
            instances[i] = inst;
            _surfaceInstances.Add(inst);
        }
        _surfaces.Add(new SurfaceState { renderer = solid, original = originals });
        solid.sharedMaterials = instances;
    }

    static void MakeTransparent(Material m, float alpha)
    {
        // Switch a URP Lit/Simple-Lit material from Opaque to Transparent surface mode.
        if (m.HasProperty("_Surface"))  m.SetFloat("_Surface", 1f);
        if (m.HasProperty("_Blend"))    m.SetFloat("_Blend", 0f); // alpha blend
        if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        // ZWrite ON: keep depth so only the FRONTMOST transparent layer shows at each pixel.
        // Without it, many overlapping semi-transparent pieces accumulate alpha and read as a
        // solid block from viewing angles that look through the whole assembly.
        if (m.HasProperty("_ZWrite"))   m.SetFloat("_ZWrite", 1f);
        m.DisableKeyword("_ALPHATEST_ON");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetOverrideTag("RenderType", "Transparent");
        // Render in the opaque-sort range (<2500) so the GPU draws these front-to-back. Combined
        // with ZWrite ON above, the nearest layer writes depth first and farther overlapping
        // layers fail the depth test and are discarded — so only ONE semi-transparent layer shows
        // instead of many accumulating into a solid block. (The Transparent queue, 3000, sorts
        // back-to-front, where every nearer layer keeps blending and the fix has no effect.)
        m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest; // 2450 (opaque, front-to-back)

        // Apply the alpha to whichever colour property the shader actually exposes:
        //   • URP Lit / Simple-Lit         → _BaseColor (and legacy _Color)
        //   • glTFast pbrMetallicRoughness → baseColorFactor
        SetColorAlpha(m, "_BaseColor", alpha);
        SetColorAlpha(m, "_Color", alpha);
        SetColorAlpha(m, "baseColorFactor", alpha);
    }

    static void SetColorAlpha(Material m, string prop, float alpha)
    {
        if (!m.HasProperty(prop)) return;
        var c = m.GetColor(prop);
        c.a = alpha;
        m.SetColor(prop, c);
    }

    void Clear()
    {
        foreach (var go in _lineObjects)
            DestroyLineObject(go);
        _lineObjects.Clear();

        // The "_EdgeOutline" GameObjects survive a domain reload even though our
        // tracking list is wiped, so also sweep the hierarchy for orphaned ones.
        DestroyStrayLineObjects();

        RestoreSurfaces();

        foreach (var m in _surfaceInstances)
            DestroySafe(m);
        _surfaceInstances.Clear();

        if (_lineMaterial != null) DestroySafe(_lineMaterial);
        _lineMaterial = null;
        _built = false;
    }

    void RestoreSurfaces()
    {
        foreach (var s in _surfaces)
            if (s.renderer != null && s.original != null)
                s.renderer.sharedMaterials = s.original;
        _surfaces.Clear();
    }

    void DestroyStrayLineObjects()
    {
        var root = targetRoot != null ? targetRoot : transform;
        if (root == null) return;

        List<GameObject> stray = null;
        foreach (var t in root.GetComponentsInChildren<Transform>(includeInactive: true))
        {
            if (t == null || t.name != "_EdgeOutline") continue;
            (stray ??= new List<GameObject>()).Add(t.gameObject);
        }
        if (stray == null) return;
        foreach (var go in stray)
            DestroyLineObject(go);
    }

    static void DestroyLineObject(GameObject go)
    {
        if (go == null) return;
        if (go.TryGetComponent<MeshFilter>(out var lmf) && lmf.sharedMesh != null)
            DestroySafe(lmf.sharedMesh);
        DestroySafe(go);
    }

    // ─── Edge extraction ──────────────────────────────────────────────────────

    struct EdgeData
    {
        public Vector3 firstNormal;
        public int     count;
        public bool    include;
    }

    Mesh BuildEdgeMesh(Mesh mesh) => BuildEdgeMesh(mesh, creaseAngle, includeBoundaryEdges);

    /// <summary>
    /// Extracts the feature-edge line mesh of <paramref name="mesh"/> (crease edges above
    /// <paramref name="creaseAngle"/> degrees, plus open boundary edges when requested).
    /// Static so the edit-time baker (EdgeOutlineBaker) produces byte-identical outlines.
    /// </summary>
    public static Mesh BuildEdgeMesh(Mesh mesh, float creaseAngle, bool includeBoundaryEdges)
    {
        var srcVerts = mesh.vertices;
        if (srcVerts.Length == 0) return null;

        // Gather indices only from triangle submeshes — reading mesh.triangles throws
        // when any submesh is a line/point topology (e.g. our own generated outlines).
        var tris = new List<int>(mesh.vertexCount * 3);
        for (int sm = 0; sm < mesh.subMeshCount; sm++)
            if (mesh.GetTopology(sm) == MeshTopology.Triangles)
                tris.AddRange(mesh.GetIndices(sm));
        if (tris.Count == 0) return null;

        // Weld vertices by quantised position.
        var weldOf    = new int[srcVerts.Length];
        var weldIndex = new Dictionary<Vector3Int, int>(srcVerts.Length);
        var weldPos   = new List<Vector3>(srcVerts.Length);
        for (int i = 0; i < srcVerts.Length; i++)
        {
            var v = srcVerts[i];
            var key = new Vector3Int(
                Mathf.RoundToInt(v.x * WeldScale),
                Mathf.RoundToInt(v.y * WeldScale),
                Mathf.RoundToInt(v.z * WeldScale));
            if (!weldIndex.TryGetValue(key, out int wi))
            {
                wi = weldPos.Count;
                weldIndex.Add(key, wi);
                weldPos.Add(v);
            }
            weldOf[i] = wi;
        }

        var edges = new Dictionary<(int, int), EdgeData>(tris.Count);
        var cosThreshold = Mathf.Cos(creaseAngle * Mathf.Deg2Rad);

        for (int t = 0; t < tris.Count; t += 3)
        {
            int a = weldOf[tris[t]], b = weldOf[tris[t + 1]], c = weldOf[tris[t + 2]];
            if (a == b || b == c || c == a) continue; // degenerate after welding

            Vector3 n = Vector3.Cross(weldPos[b] - weldPos[a], weldPos[c] - weldPos[a]);
            float mag = n.magnitude;
            if (mag < 1e-12f) continue;
            n /= mag;

            AccumulateEdge(edges, a, b, n, cosThreshold);
            AccumulateEdge(edges, b, c, n, cosThreshold);
            AccumulateEdge(edges, c, a, n, cosThreshold);
        }

        var lineIndices  = new List<int>(edges.Count * 2);
        var lineVerts    = new List<Vector3>(edges.Count);
        var usedWeldToNew = new Dictionary<int, int>(edges.Count);

        foreach (var kvp in edges)
        {
            var e = kvp.Value;
            bool keep = e.count == 1 ? includeBoundaryEdges : e.include;
            if (!keep) continue;
            lineIndices.Add(NewIndex(kvp.Key.Item1, weldPos, lineVerts, usedWeldToNew));
            lineIndices.Add(NewIndex(kvp.Key.Item2, weldPos, lineVerts, usedWeldToNew));
        }

        if (lineIndices.Count == 0) return null;

        var lineMesh = new Mesh { name = $"{mesh.name}_Edges" };
        lineMesh.indexFormat = lineVerts.Count > 65535
            ? UnityEngine.Rendering.IndexFormat.UInt32
            : UnityEngine.Rendering.IndexFormat.UInt16;
        lineMesh.SetVertices(lineVerts);
        lineMesh.SetIndices(lineIndices, MeshTopology.Lines, 0);
        lineMesh.RecalculateBounds();
        return lineMesh;
    }

    static void AccumulateEdge(Dictionary<(int, int), EdgeData> edges,
                               int i0, int i1, Vector3 normal, float cosThreshold)
    {
        var key = i0 < i1 ? (i0, i1) : (i1, i0);
        if (!edges.TryGetValue(key, out var e))
        {
            edges[key] = new EdgeData { firstNormal = normal, count = 1, include = false };
            return;
        }

        e.count++;
        if (e.count == 2)
            e.include = Vector3.Dot(e.firstNormal, normal) < cosThreshold; // angle > threshold
        else
            e.include = true; // non-manifold edge — always a feature
        edges[key] = e;
    }

    static int NewIndex(int weldIdx, List<Vector3> weldPos,
                        List<Vector3> lineVerts, Dictionary<int, int> map)
    {
        if (map.TryGetValue(weldIdx, out int idx)) return idx;
        idx = lineVerts.Count;
        lineVerts.Add(weldPos[weldIdx]);
        map.Add(weldIdx, idx);
        return idx;
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    Material CreateLineMaterial()
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit")
                  ?? Shader.Find("Unlit/Color")
                  ?? Shader.Find("Sprites/Default");
        var m = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", lineColor);
        if (m.HasProperty("_Color"))     m.SetColor("_Color", lineColor);
        return m;
    }

    static void DestroySafe(UnityEngine.Object obj)
    {
        if (obj == null) return;
        if (Application.isPlaying) Destroy(obj);
        else                       DestroyImmediate(obj);
    }
}

#if UNITY_EDITOR
[CustomEditor(typeof(EdgeOutlineRenderer))]
class EdgeOutlineRendererEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        EditorGUILayout.Space(8);
        if (GUILayout.Button("Rebuild Outline"))
            ((EdgeOutlineRenderer)target).Rebuild();
    }
}

/// <summary>
/// Keeps the temporary transparent materials out of serialized data. The effect swaps
/// renderer materials for HideAndDontSave instances; if one of those is still assigned
/// when Unity writes the scene/prefab to disk it serializes as a missing reference
/// (magenta), and on a prefab instance it bakes a broken override. This guard tears the
/// effect down right before every serialization point — scene save, prefab save and the
/// play-mode snapshot — and reapplies it immediately after, so what lands on disk only
/// ever contains the original materials.
/// </summary>
[InitializeOnLoad]
static class EdgeOutlineSaveGuard
{
    static EdgeOutlineSaveGuard()
    {
        UnityEditor.SceneManagement.EditorSceneManager.sceneSaving += (scene, path) => TearDownAll();
        UnityEditor.SceneManagement.PrefabStage.prefabSaving       += go            => TearDownAll();
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    static void OnPlayModeChanged(PlayModeStateChange state)
    {
        switch (state)
        {
            // Tear down before the scene snapshot is taken / restored so neither contains
            // the temp materials; reapply once we are fully in the new mode.
            case PlayModeStateChange.ExitingEditMode:
            case PlayModeStateChange.ExitingPlayMode:
                TearDownAll();
                break;
            case PlayModeStateChange.EnteredPlayMode:
            case PlayModeStateChange.EnteredEditMode:
                ReapplyAll();
                break;
        }
    }

    static void TearDownAll()
    {
        // Snapshot to an array — EditorTearDown does not change membership, but be safe.
        foreach (var c in System.Linq.Enumerable.ToArray(EdgeOutlineRenderer.ActiveInstances))
            if (c != null) c.EditorTearDown();
        // Reapply after the current save/serialization finishes.
        EditorApplication.delayCall -= ReapplyAll;
        EditorApplication.delayCall += ReapplyAll;
    }

    static void ReapplyAll()
    {
        EditorApplication.delayCall -= ReapplyAll;
        foreach (var c in System.Linq.Enumerable.ToArray(EdgeOutlineRenderer.ActiveInstances))
            if (c != null) c.EditorReapply();
    }
}
#endif
