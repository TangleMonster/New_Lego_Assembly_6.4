using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Messaging;

namespace Lego.Presentation
{
    /// <summary>FEATURE 15: floats each new piece's id (== coordinates.json enumeration order) over the model
    /// via the existing <c>PieceIdVisualizer</c>. Mirrors the monolith's ShowPieceIdsOnLatestStep.
    /// Device-side toggle: a button publishes <see cref="ToggleBodyIdsCommand"/> to show/hide the labels.
    ///
    /// Labels are PREBUILT: on the first step of each model, every sub-step's leaf set is baked into a label
    /// catalog (<see cref="PieceIdVisualizer.BuildCatalog"/>), so each subsequent step change is just two
    /// SetActive passes — no per-step GameObject/TMP creation or vertex-scan hitch on the (already busy)
    /// step-change frame. The catalog is keyed on the model's steps root, so a model switch rebuilds it
    /// naturally — order-independent of the ModelSwitched announcement (which arrives AFTER the switch's
    /// first StepChanged).</summary>
    public sealed class PieceIdLabelView : MonoBehaviour
    {
        [SerializeField] private PieceIdVisualizer pieceIdViz;
        [SerializeField] private StepView stepView;
        [Tooltip("Persistent user preference for the main-body id labels (the 'IDs' button toggles this). " +
                 "Default OFF — labels are hidden unless the user turns them on OR screenshot mode force-shows them.")]
        [SerializeField] private bool showPieceIds = false;

        readonly List<IDisposable> _subs = new List<IDisposable>();
        int _currentIndex = -1;
        // Screenshot mode force-shows the ids on top of the user preference, so the VLM capture always sees them.
        // Kept SEPARATE from showPieceIds: leaving screenshot mode just drops this flag, restoring the pre-entry
        // state automatically (no save/restore bookkeeping needed).
        bool _forceShow;

        public void Init(MessageBus bus, StepView sv)
        {
            if (sv != null) stepView = sv;
            _subs.Add(bus.Subscribe<StepChanged>(OnStepChanged));
            _subs.Add(bus.Subscribe<ToggleBodyIdsCommand>(_ => ToggleIds()));
            _subs.Add(bus.Subscribe<ScreenshotModeChanged>(e => SetScreenshotForce(e.Active)));
        }

        void OnStepChanged(StepChanged e)
        {
            _currentIndex = e.Index;   // sub-step index
            Apply();
        }

        /// <summary>Flip the main-body id labels on/off. Wire a Button.onClick straight to this, or publish
        /// <see cref="ToggleBodyIdsCommand"/> (the control-panel "IDs" button does the latter).</summary>
        public void ToggleIds() => SetShowIds(!showPieceIds);

        public void SetShowIds(bool show)
        {
            showPieceIds = show;
            Apply();
        }

        /// <summary>Force the labels ON while screenshot mode is active (independent of the user preference), then
        /// drop the force on exit — <see cref="Apply"/> falls back to <see cref="showPieceIds"/>, i.e. the state
        /// the user had before framing the shot. Driven by <see cref="ScreenshotModeChanged"/>.</summary>
        void SetScreenshotForce(bool on)
        {
            if (_forceShow == on) return;
            _forceShow = on;
            Apply();
        }

        void Apply()
        {
            if (pieceIdViz == null || stepView == null) return;
            bool show = showPieceIds || _forceShow;
            if (!show || _currentIndex < 0) { pieceIdViz.HideCatalog(); return; }
            EnsureCatalog();
            pieceIdViz.ShowCatalogSet(_currentIndex);   // no-op when the set is already the active one
        }

        /// <summary>(Re)build the label catalog when the active model changed. Keyed on the model's steps
        /// root — CompositionRoot.LoadModel re-points it via StepView.SetStepsRoot, so a switch differs by
        /// reference while every step change within one model matches (zero-cost early-out). Also covers
        /// the never-built case (CatalogKey starts null).</summary>
        void EnsureCatalog()
        {
            Transform key = stepView.StepsRootTransform();
            if (key != null && ReferenceEquals(pieceIdViz.CatalogKey, key)) return;
            int n = stepView.SubStepCount;
            var sets = new IReadOnlyList<GameObject>[n];
            for (int k = 0; k < n; k++) sets[k] = stepView.SubStepLeaves(k);
            pieceIdViz.BuildCatalog(sets, key);
        }

        void OnDestroy() { foreach (var s in _subs) s.Dispose(); }
    }
}
