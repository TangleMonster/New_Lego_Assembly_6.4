using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Messaging;

namespace Lego.Presentation
{
    /// <summary>FEATURE 3: zoom / rotate the WHOLE model. Mirrors the monolith's zoom/rotate magnitudes
    /// (localScale *= 1.3 / 0.7, Rotate 0,∓30,0) but applies them to the assembled model root (stepsRoot),
    /// NOT the current step's pieces — these controls manipulate the entire build, not one step.</summary>
    public sealed class ViewManipulationView : MonoBehaviour
    {
        [SerializeField] private StepView stepView;

        readonly List<IDisposable> _subs = new List<IDisposable>();
        // Exploded-view mode allows ONLY rotation — zoom (a scale write) is suppressed while it is armed.
        bool _explodedMode;

        public void Init(MessageBus bus, StepView sv)
        {
            if (sv != null) stepView = sv;
            _subs.Add(bus.Subscribe<ZoomCommand>(OnZoom));
            _subs.Add(bus.Subscribe<RotateCommand>(OnRotate));
            _subs.Add(bus.Subscribe<ExplodedViewChanged>(e => _explodedMode = e.ModeOn));
        }

        void OnZoom(ZoomCommand c)
        {
            if (_explodedMode) return;   // rotation-only while exploded
            Transform t = stepView != null ? stepView.StepsRootTransform() : null;
            if (t != null) t.localScale *= c.In ? 1.3f : 0.7f;
        }

        void OnRotate(RotateCommand c)
        {
            Transform t = stepView != null ? stepView.StepsRootTransform() : null;
            if (t != null) t.Rotate(0, c.Left ? -30 : 30, 0);
        }

        void OnDestroy() { foreach (IDisposable s in _subs) s.Dispose(); }
    }
}
