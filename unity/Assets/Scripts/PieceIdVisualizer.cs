using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using TMPro;

#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Floats a piece's <b>id</b> number over each piece, so the on-screen labels match the
/// per-step <c>id: 0/1/2…</c> enumeration in <c>coordinates.json</c> (see
/// <see cref="AssemblyStepController.BuildCoordinatesForStep"/>).
///
/// This is a sibling of <see cref="ExtremeVertexVisualizer"/>: it deliberately REUSES that
/// component's label-rendering technique — a TMP "Overlay" material with <c>ZTest Always</c>
/// so the digits are never occluded by the LEGO mesh, plus a screen-aligned billboard and the
/// same size / colour / outline knobs — but it labels whole PIECES (one id per piece) instead
/// of a mesh's extreme vertices.
///
/// Driven, not self-discovering: call <see cref="Show"/> with the ordered piece list (id =
/// list index) and <see cref="Clear"/> to remove. A label is parented to its piece, so it
/// rides along with the fly-in / reproduce animations. <see cref="ShowDirectChildren"/> is a
/// convenience for quick scene testing.
///
/// Two exclusive labelling modes per instance:
/// (1) DYNAMIC — <see cref="Show"/>/<see cref="ShowWithIds"/> destroy + recreate labels each call;
/// (2) CATALOG — <see cref="BuildCatalog"/> prebuilds one label per piece for EVERY sub-step's leaf
///     set once per model, then <see cref="ShowCatalogSet"/> flips a step change into two SetActive
///     passes instead of a per-step create/destroy hitch (GameObject + TMP + full vertex scan per piece).
/// </summary>
[ExecuteAlways]
public class PieceIdVisualizer : MonoBehaviour
{
    // ─────────────────────── Inspector ───────────────────────

    public enum Anchor
    {
        /// <summary>Top-most (+Y) readable mesh vertex — matches the coordinate the id refers to.</summary>
        TopVertex = 0,
        /// <summary>Centre of the piece's renderer bounds.</summary>
        BoundsCenter = 1,
    }

    [Header("Placement")]
    [Tooltip("Where on each piece the id label sits. TopVertex matches coordinates.json's sampling point.")]
    public Anchor anchor = Anchor.TopVertex;
    [Tooltip("Extra world-space offset added to the anchor (e.g. lift the label above the piece).")]
    public Vector3 labelWorldOffset = Vector3.zero;

    [Header("Label")]
    [Tooltip("Font size in world units.")]
    [Min(0.001f)] public float labelFontSize = 0.15f;
    public Color labelColor = Color.yellow;
    [Tooltip("Outline thickness around glyphs (TMP distance-field units, 0 = no outline).")]
    [Range(0f, 1f)] public float labelOutlineWidth = 0.25f;
    public Color labelOutlineColor = Color.black;

    [Header("Behaviour")]
    [Tooltip("Bypass depth so the id is drawn on top of (never hidden behind) the pieces.")]
    public bool bypassOcclusion = true;
    [Tooltip("Rotate each label to face the viewing camera every frame.")]
    public bool billboard = true;

    // ─────────────────────── State ───────────────────────

    // One label per shown piece. Each is parented to its piece so it follows animation.
    readonly List<GameObject> _labels = new();
    // Parallel to _labels: the TMP components, kept for the per-frame material re-assert (no GetComponent per frame).
    readonly List<TextMeshPro> _labelTexts = new();

    // ── Prebuilt catalog (per-model; see BuildCatalog) ──
    /// <summary>One prebuilt label set per sub-step. Arrays are index-parallel to the source leaf list.</summary>
    sealed class CatalogSet
    {
        public GameObject[]  Gos;
        public TextMeshPro[] Texts;
    }
    CatalogSet[] _catalog = Array.Empty<CatalogSet>();
    int _activeSet = -1;               // catalog set currently shown (-1 = none)

    /// <summary>Identity of the model the catalog was built from (the caller's choice of key — the steps
    /// root transform). Callers compare it to skip redundant rebuilds; null when no catalog exists.</summary>
    public object CatalogKey { get; private set; }

    // The label font material (overlay shader + ZTest-always + outline) is identical for EVERY label, yet the old
    // code did `new Material` + `Shader.Find` per label per Show() — a per-step hitch. Build it ONCE and share the
    // same instance across all labels (Shader.Find runs once). Rebuilt only if its source/look inputs change.
    Material _sharedLabelMat;
    Material _sharedMatSource;   // the tmp.fontSharedMaterial the cache was derived from (rebuild if it changes)
    bool _sharedMatBypass; float _sharedMatOutline; Color _sharedMatOutlineColor;

    // ─────────────────────── Unity callbacks ───────────────────────

    void OnDisable() { Clear(); ClearCatalog(); }

    // Free the shared label material on teardown (it outlives individual labels now). Not on OnDisable — that
    // would force a rebuild + Shader.Find on every re-enable, the cost the cache exists to avoid.
    void OnDestroy()
    {
        if (_sharedLabelMat == null) return;
        if (Application.isPlaying) Destroy(_sharedLabelMat);
        else                       DestroyImmediate(_sharedLabelMat);
        _sharedLabelMat = null;
    }

    void LateUpdate()
    {
        ReassertLabelMaterials();
        if (billboard) UpdateBillboards();
    }

    /// <summary>
    /// TMP's Awake → LoadFontAsset (no-font branch) unconditionally resets the shared material back to the font
    /// asset's stock, depth-tested material. A label spawned while its piece is still INACTIVE (reveal spin /
    /// fly-in staging) configures its TMP before Awake has run — so the moment the piece activates, the overlay
    /// (ZTest Always) material is clobbered and the id gets occluded by the LEGO mesh. Heal it here: the frame a
    /// label's TMP is alive with the wrong material, re-assert the shared overlay material. LateUpdate runs
    /// before rendering, so there is no visible wrong-material frame. Also rebinds labels left pointing at a
    /// destroyed cache after a look-knob rebuild.
    /// </summary>
    void ReassertLabelMaterials()
    {
        if (_sharedLabelMat == null) return;
        foreach (var tmp in _labelTexts) ReassertMaterial(tmp);
        if (_activeSet >= 0 && _activeSet < _catalog.Length)
            foreach (var tmp in _catalog[_activeSet].Texts) ReassertMaterial(tmp);
    }

    void ReassertMaterial(TextMeshPro tmp)
    {
        if (tmp == null || !tmp.isActiveAndEnabled) return;   // pre-Awake TMPs get clobbered AT Awake — heal then
        if (tmp.fontSharedMaterial == _sharedLabelMat) return;
        tmp.fontSharedMaterial = _sharedLabelMat;
        if (labelOutlineWidth > 0f)
        {
            tmp.UpdateMeshPadding();
            tmp.ForceMeshUpdate();
        }
    }

    // ─────────────────────── Public API ───────────────────────

    /// <summary>
    /// Label each piece with its index in <paramref name="pieces"/> (id 0,1,2,…), matching the
    /// <see cref="AssemblyStepController"/> / coordinates.json enumeration. Clears any prior labels.
    /// </summary>
    public void Show(IReadOnlyList<GameObject> pieces)
    {
        Clear();
        if (pieces == null) return;
        for (int i = 0; i < pieces.Count; i++)
            if (pieces[i] != null)
                SpawnLabel(pieces[i], i);
    }

    /// <summary>Label pieces with explicit ids (when the order isn't the id source).</summary>
    public void ShowWithIds(IEnumerable<KeyValuePair<GameObject, int>> pieceIds)
    {
        Clear();
        if (pieceIds == null) return;
        foreach (var kv in pieceIds)
            if (kv.Key != null)
                SpawnLabel(kv.Key, kv.Value);
    }

    /// <summary>Remove all spawned id labels.</summary>
    public void Clear()
    {
        foreach (var go in _labels)
        {
            if (go == null) continue;
            if (Application.isPlaying) Destroy(go);
            else                       DestroyImmediate(go);
        }
        _labels.Clear();
        _labelTexts.Clear();
    }

    // ─────────────────────── Prebuilt catalog ───────────────────────

    /// <summary>
    /// Prebuild one label per piece for EVERY sub-step's leaf set (id = index within its set — the same
    /// enumeration <see cref="Show"/> uses per step, matching coordinates.json). Labels are created INACTIVE
    /// and — crucially — BEFORE their TMP is added, so building costs no TMP Awake and no text-mesh
    /// generation; each set pays that (tiny, 1-3 glyphs per label) cost on its first activation, where the
    /// LateUpdate material heal also covers TMP Awake's shared-material clobber. A step change is then two
    /// SetActive passes (<see cref="ShowCatalogSet"/>) instead of a destroy+recreate hitch.
    /// <paramref name="key"/> identifies the source model (e.g. its steps-root transform) — readable back via
    /// <see cref="CatalogKey"/> so the caller can skip redundant rebuilds across model switches.
    /// </summary>
    public void BuildCatalog(IReadOnlyList<IReadOnlyList<GameObject>> leafSets, object key)
    {
        ClearCatalog();
        Clear();   // the two labelling modes are exclusive — drop any dynamic labels
        CatalogKey = key;
        if (leafSets == null) return;
        _catalog = new CatalogSet[leafSets.Count];
        for (int k = 0; k < leafSets.Count; k++)
        {
            IReadOnlyList<GameObject> leaves = leafSets[k];
            int n = leaves?.Count ?? 0;
            var set = new CatalogSet { Gos = new GameObject[n], Texts = new TextMeshPro[n] };
            for (int i = 0; i < n; i++)
            {
                if (leaves[i] == null) continue;
                var (go, tmp) = CreateLabel(leaves[i], i, startInactive: true);
                set.Gos[i]   = go;
                set.Texts[i] = tmp;
            }
            _catalog[k] = set;
        }
    }

    /// <summary>Show prebuilt set <paramref name="k"/>: deactivate the previous set's labels, activate set
    /// k's (out of range / -1 = hide all). No-op when k is already the active set.</summary>
    public void ShowCatalogSet(int k)
    {
        if (_labels.Count > 0) Clear();   // exclusive modes — a stray dynamic Show() must not double-label
        if (k < 0 || k >= _catalog.Length) k = -1;
        if (k == _activeSet) return;
        SetCatalogSetActive(_activeSet, false);
        _activeSet = k;
        SetCatalogSetActive(_activeSet, true);
    }

    /// <summary>Hide all catalog labels (they stay prebuilt — re-showing is a SetActive pass).</summary>
    public void HideCatalog() => ShowCatalogSet(-1);

    /// <summary>Destroy every prebuilt catalog label (model switch / teardown).</summary>
    public void ClearCatalog()
    {
        foreach (CatalogSet set in _catalog)
        {
            if (set == null) continue;
            foreach (GameObject go in set.Gos)
            {
                if (go == null) continue;
                if (Application.isPlaying) Destroy(go);
                else                       DestroyImmediate(go);
            }
        }
        _catalog = Array.Empty<CatalogSet>();
        CatalogKey = null;
        _activeSet = -1;
    }

    void SetCatalogSetActive(int k, bool active)
    {
        if (k < 0 || k >= _catalog.Length || _catalog[k] == null) return;
        foreach (GameObject go in _catalog[k].Gos)
            if (go != null) go.SetActive(active);
    }

    // ─────────────────────── Label creation ───────────────────────

    void SpawnLabel(GameObject piece, int id)
    {
        var (go, tmp) = CreateLabel(piece, id, startInactive: false);
        _labels.Add(go);
        _labelTexts.Add(tmp);
    }

    /// <summary>Create one id label under <paramref name="piece"/> (shared by the dynamic and catalog paths).
    /// The "_PieceId" name prefix is load-bearing — PiecePreview3D.StripBodyIdLabels keys on it.</summary>
    (GameObject go, TextMeshPro tmp) CreateLabel(GameObject piece, int id, bool startInactive)
    {
        var go = new GameObject($"_PieceId{id}_{piece.name}");
        go.hideFlags = HideFlags.DontSave;
        // Parent to the piece so the label rides along with fly-in / reproduce animations.
        go.transform.SetParent(piece.transform, worldPositionStays: true);
        go.transform.position = AnchorWorldPos(piece) + labelWorldOffset;
        // Catalog labels deactivate BEFORE the TMP is added: no Awake, no text-mesh build at catalog-build
        // time — the whole cost of a set is deferred to its first activation.
        if (startInactive) go.SetActive(false);

        // ── ID label ──────────────────────────────────────────────────────────
        var tmp                = go.AddComponent<TextMeshPro>();
        tmp.text               = id.ToString();
        tmp.alignment          = TextAlignmentOptions.Center;
        tmp.color              = labelColor;
        tmp.fontSize           = labelFontSize;
        tmp.fontStyle          = FontStyles.Bold;
        tmp.textWrappingMode   = TextWrappingModes.NoWrap;

        // Every label shares the SAME font material (built once via Shader.Find) — assign it as the SHARED
        // material so no per-renderer copy is made. Identical look to the old per-label `new Material`, but built
        // once instead of once-per-piece-per-Show(). Null (no usable source material) leaves the stock look.
        Material shared = GetSharedLabelMaterial(tmp);
        if (shared != null) tmp.fontSharedMaterial = shared;

        if (labelOutlineWidth > 0f)
        {
            tmp.UpdateMeshPadding();
            tmp.ForceMeshUpdate();
        }

        return (go, tmp);
    }

    /// <summary>The shared overlay+outline font material, built once and reused for every label. Rebuilt only if
    /// its source material or the look knobs (occlusion-bypass / outline) change since it was last built.</summary>
    Material GetSharedLabelMaterial(TextMeshPro tmp)
    {
        Material src = tmp.fontSharedMaterial;
        // A label spawned under an INACTIVE piece (e.g. hidden by the reveal spin until the model finishes
        // rotating) has a TMP that hasn't run Awake/OnEnable yet, so fontSharedMaterial is still null. Fall
        // back to the default font's material — the same one an awake TMP would report — instead of crashing
        // in new Material(null) and aborting the whole label batch.
        if (src == null && TMP_Settings.defaultFontAsset != null) src = TMP_Settings.defaultFontAsset.material;
        if (src == null) return null;   // no usable source (missing TMP essentials) — leave the label stock
        bool stale = _sharedLabelMat == null
                  || _sharedMatSource != src
                  || _sharedMatBypass != bypassOcclusion
                  || _sharedMatOutline != labelOutlineWidth
                  || _sharedMatOutlineColor != labelOutlineColor;
        if (!stale) return _sharedLabelMat;

        if (_sharedLabelMat != null)
        {
            if (Application.isPlaying) Destroy(_sharedLabelMat);
            else                       DestroyImmediate(_sharedLabelMat);
        }

        // Borrowed from ExtremeVertexVisualizer: prefer the TMP "Overlay" shader — it has
        // `ZTest Always` and `ZWrite Off` baked into the pass, so depth-based occlusion is
        // bypassed regardless of material property handling. Fall back to flipping _ZTestMode
        // on the shared SDF shader if no Overlay variant is present.
        var fontMat = new Material(src) { hideFlags = HideFlags.HideAndDontSave };
        if (bypassOcclusion)
        {
            var overlay = Shader.Find("TextMeshPro/Mobile/Distance Field Overlay")
                       ?? Shader.Find("TextMeshPro/Distance Field Overlay");
            if (overlay != null) fontMat.shader = overlay;
            fontMat.SetFloat("_ZTestMode", 8f); // CompareFunction.Always (used by non-Overlay variants)
            fontMat.renderQueue = 5000;
        }

        // Write outline properties directly to fontMat (avoids TMP instantiating a per-renderer
        // material copy in edit mode — same reasoning as ExtremeVertexVisualizer).
        if (labelOutlineWidth > 0f)
        {
            fontMat.EnableKeyword("OUTLINE_ON");
            fontMat.SetColor("_OutlineColor", labelOutlineColor);
            fontMat.SetFloat("_OutlineWidth", labelOutlineWidth);
        }

        _sharedLabelMat        = fontMat;
        _sharedMatSource       = src;
        _sharedMatBypass       = bypassOcclusion;
        _sharedMatOutline      = labelOutlineWidth;
        _sharedMatOutlineColor = labelOutlineColor;
        return _sharedLabelMat;
    }

    /// <summary>
    /// World position of the piece's anchor point. TopVertex mirrors
    /// <see cref="AssemblyStepController.RepresentativeCoord"/> (top-most +Y readable vertex),
    /// so the label sits where coordinates.json sampled the piece; falls back to renderer
    /// bounds, then the transform origin.
    /// </summary>
    Vector3 AnchorWorldPos(GameObject piece)
    {
        if (anchor == Anchor.TopVertex)
        {
            var mf = piece.GetComponentInChildren<MeshFilter>(true);
            if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
            {
                Vector3 best  = Vector3.zero;
                float   bestY = float.NegativeInfinity;
                foreach (var v in mf.sharedMesh.vertices)
                {
                    Vector3 w = mf.transform.TransformPoint(v);
                    if (w.y > bestY) { bestY = w.y; best = w; }
                }
                if (bestY > float.NegativeInfinity) return best;
            }
        }

        var r = piece.GetComponentInChildren<Renderer>(true);
        if (r != null) return r.bounds.center;
        return piece.transform.position;
    }

    // ─────────────────────── Billboard ───────────────────────

    void UpdateBillboards()
    {
        var cam = GetViewCamera();
        if (cam == null) return;

        // Screen-aligned billboard: forward = +cam.forward (not -cam.forward) so local +X
        // aligns with cam.right — otherwise TMP's reading direction flips and digits mirror.
        var rot = Quaternion.LookRotation(cam.transform.forward, cam.transform.up);
        foreach (var go in _labels)
            if (go != null) go.transform.rotation = rot;
        if (_activeSet >= 0 && _activeSet < _catalog.Length)
            foreach (var go in _catalog[_activeSet].Gos)
                if (go != null && go.activeInHierarchy) go.transform.rotation = rot;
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

    // ─────────────────────── Editor convenience ───────────────────────

#if UNITY_EDITOR
    /// <summary>Quick scene test: label this object's direct children in sibling order (id = order).</summary>
    [ContextMenu("Show Direct Children")]
    public void ShowDirectChildren()
    {
        var pieces = transform.Cast<Transform>().Select(t => t.gameObject).ToList();
        Show(pieces);
    }

    [ContextMenu("Clear Labels")]
    void ClearMenu() => Clear();
#endif
}
