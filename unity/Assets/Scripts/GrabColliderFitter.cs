using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Messaging;
using Lego.Composition;

/// <summary>
/// Resizes the model's grab BoxCollider(s) to match the pieces that are CURRENTLY assembled, refreshed on every
/// step change. The authored colliders are sized to the FINISHED model, so in the first few steps the user grabs
/// a big empty volume around the handful of visible bricks — it "feels like grabbing air". This fits the grab
/// volume to the live build instead, so the collider tracks what's actually on the board.
///
/// Zero wiring required: it resolves the active model's steps-root + grab-collider object from
/// <see cref="CompositionRoot"/> at runtime and re-resolves on model switch, so it works for every model. Drop it
/// on any persistent scene object. The grab pipeline (Grabbable + HandGrab / Ray ColliderSurface) keeps pointing
/// at the SAME colliders — only their center/size change — so no interaction rewiring is needed. All colliders on
/// the collider object are fitted to the same box, preserving whatever the ColliderSurface references.
/// </summary>
public class GrabColliderFitter : MonoBehaviour
{
    [Header("Targets (auto-resolved from CompositionRoot when left empty)")]
    [Tooltip("Object that holds the grab BoxCollider(s). Empty → the child named below under the active model root.")]
    [SerializeField] private GameObject colliderRoot;
    [Tooltip("Pieces root — active descendants count as assembled. Empty → CompositionRoot.Active.ActiveStepsRoot.")]
    [SerializeField] private Transform stepsRoot;
    [Tooltip("Name of the grab-collider child to auto-find under the model root (sibling of the steps root).")]
    [SerializeField] private string colliderChildName = "Collider";

    [Header("Fit")]
    [Tooltip("Multiplies the fitted size. 1.0 = hug the assembled bricks' bounds tightly; >1 = roomier grab " +
             "volume (was 1.2 = 20% bigger than the model, which felt oversized).")]
    [SerializeField] private float padding = 1.0f;
    [Tooltip("Minimum grab-box side (world metres) so a single tiny first piece is still grabbable. Keep small " +
             "so the box doesn't dwarf the model in early steps (was 0.06 = 6cm, taller than the ~4cm car).")]
    [SerializeField] private float minWorldSize = 0.03f;
    [Tooltip("Seconds to keep refitting after a step change, so the box tracks the fly-in and lands tight.")]
    [SerializeField] private float settleDuration = 0.9f;

    IDisposable _stepSub, _modelSub, _explodedSub;
    readonly List<MeshRenderer> _rends = new List<MeshRenderer>();
    readonly List<BoxCollider> _boxes = new List<BoxCollider>();
    Transform _stepsRoot, _colliderRoot;
    bool _resolved;

    // Settle sampling: the box only needs to be re-fitted a FEW times as the fly-in lands, not 60×/sec for the
    // whole window (Refit walks every renderer + 8 corner transforms — a per-step hitch). Refit at these
    // fractions of settleDuration (so it still settles AFTER the fly-in finishes), then stop.
    static readonly float[] kSampleFractions = { 0.167f, 0.5f, 1f };
    bool _settling;
    float _settleElapsed;
    int _nextSample;

    void Start()
    {
        _stepSub  = CompositionRoot.Active?.Subscribe<StepChanged>(_ => OnStep());
        _modelSub = CompositionRoot.Active?.Subscribe<ModelSwitched>(_ => { _resolved = false; OnStep(); });
        // Exploded view moves every assembled piece outward/back — re-arm the settle window on each state
        // flip so the grab box grows over the exploded cloud and shrinks back after the collapse (the
        // 0.9s window's last sample lands after the 0.6s flight).
        _explodedSub = CompositionRoot.Active?.Subscribe<ExplodedViewChanged>(_ => OnStep());
        OnStep();   // fit at startup even if the first (initial-sync) StepChanged fired before we subscribed
    }

    void OnDestroy()
    {
        _stepSub?.Dispose();     _stepSub = null;
        _modelSub?.Dispose();    _modelSub = null;
        _explodedSub?.Dispose(); _explodedSub = null;
    }

    // Arm (or re-arm) the settle window: restart the sampling from the beginning so the new step's fly-in is
    // tracked through all sample points.
    void OnStep() { Resolve(); _settling = true; _settleElapsed = 0f; _nextSample = 0; }

    void LateUpdate()
    {
        if (!_resolved) Resolve();          // keep binding until the active model exists / after a model switch

        // Keep the grab box oriented to the model's body frame every frame (cheap) so it turns WITH the car —
        // including live ArUco pose updates and the ¾-reveal tilt — not only on the periodic refits below.
        AlignToBodyFrame();

        if (!_settling) return;

        _settleElapsed += Time.deltaTime;
        float dur = Mathf.Max(0.0001f, settleDuration);

        // Fire each pending sample whose time has arrived (a slow frame may cross several at once). Refit only on
        // those frames — not every frame for the whole window.
        while (_nextSample < kSampleFractions.Length && _settleElapsed >= kSampleFractions[_nextSample] * dur)
        {
            Refit();
            _nextSample++;
        }

        if (_nextSample >= kSampleFractions.Length) _settling = false;   // window done — stop ticking
    }

    void Resolve()
    {
        Transform sr = stepsRoot != null
            ? stepsRoot
            : (CompositionRoot.Active != null && CompositionRoot.Active.ActiveStepsRoot != null
                ? CompositionRoot.Active.ActiveStepsRoot.transform
                : null);
        if (sr == null) { _resolved = false; return; }
        _stepsRoot = sr;

        _colliderRoot = colliderRoot != null ? colliderRoot.transform : FindColliderRoot(sr);

        _boxes.Clear();
        if (_colliderRoot != null) _colliderRoot.GetComponents(_boxes);
        _resolved = _stepsRoot != null && _colliderRoot != null && _boxes.Count > 0;
    }

    // The grab-collider object sits beside the steps-root under the model root (a child named colliderChildName,
    // e.g. "Collider"). Walk UP the ancestry so it resolves whatever the depth between the steps-root and the
    // model root — works for every model (car_easy: Lego_Car_60399/Collider; car_hard: Lego_Car_77234/Collider)
    // and re-runs on every ModelSwitched, so the ACTIVE model's colliders are always the ones fitted.
    Transform FindColliderRoot(Transform stepsRootT)
    {
        for (Transform t = stepsRootT.parent; t != null; t = t.parent)
        {
            Transform c = t.Find(colliderChildName);
            if (c != null && c.GetComponent<BoxCollider>() != null) return c;
        }
        // Fallback: a BoxCollider-carrying object under the model root that isn't an ISDK interaction node.
        Transform model = stepsRootT.parent;
        if (model != null)
            foreach (var bc in model.GetComponentsInChildren<BoxCollider>(true))
                if (!bc.name.StartsWith("ISDK")) return bc.transform;
        return null;
    }

    /// <summary>Recompute the assembled-pieces bounds (in the collider's local frame) and write it to every box.</summary>
    public void Refit()
    {
        if (!_resolved || _colliderRoot == null || _stepsRoot == null) return;

        AlignToBodyFrame();   // measure the bounds in the model's body frame → a TIGHT, correctly-oriented box

        _stepsRoot.GetComponentsInChildren(true, _rends);
        bool any = false;
        Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;

        foreach (var mr in _rends)
        {
            if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
            var mf = mr.GetComponent<MeshFilter>();
            Mesh mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null) continue;

            Bounds lb = mesh.bounds;
            Vector3 c = lb.center, e = lb.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 world = mr.transform.TransformPoint(c + new Vector3(sx * e.x, sy * e.y, sz * e.z));
                Vector3 local = _colliderRoot.InverseTransformPoint(world);
                min = Vector3.Min(min, local);
                max = Vector3.Max(max, local);
                any = true;
            }
        }
        if (!any) return;   // nothing visible (e.g. recognition-mode hide) — leave the box untouched

        Vector3 center = (min + max) * 0.5f;
        Vector3 size   = (max - min) * Mathf.Max(0.01f, padding);

        // Floor each axis to a comfortable minimum (specified in world metres → the collider's local units).
        Vector3 ls = _colliderRoot.lossyScale;
        size.x = Mathf.Max(size.x, minWorldSize / Mathf.Max(1e-5f, Mathf.Abs(ls.x)));
        size.y = Mathf.Max(size.y, minWorldSize / Mathf.Max(1e-5f, Mathf.Abs(ls.y)));
        size.z = Mathf.Max(size.z, minWorldSize / Mathf.Max(1e-5f, Mathf.Abs(ls.z)));

        foreach (var bc in _boxes)
        {
            if (bc == null) continue;
            bc.center = center;
            bc.size   = size;
        }
    }

    // Orient the grab-collider object so its local axes match the steps-root — the frame the pieces are
    // modelled in. The authored Collider transform is ~90° off the mesh, so a plain AABB there is a loose,
    // world-ish box (~3× the model's true oriented bounds) that also doesn't turn with the car. Driving the
    // collider's rotation from the steps-root makes the fitted BoxCollider a TIGHT box that tracks the
    // model's orientation, for every model (no per-model authoring). Only the rotation is written here;
    // center + size still come from Refit (computed in this now-aligned frame).
    void AlignToBodyFrame()
    {
        if (!_resolved || _stepsRoot == null || _colliderRoot == null) return;
        if (_colliderRoot.rotation != _stepsRoot.rotation)   // Quaternion == is tolerance-based → no churn
            _colliderRoot.rotation = _stepsRoot.rotation;
    }

    [ContextMenu("Refit Now")]
    void RefitNow() { Resolve(); Refit(); }
}
