using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using HighlightPlus;
using Lego.Core.Domain;
using Lego.Core.Messaging;

namespace Lego.Presentation
{
    /// <summary>
    /// FEATURE 4: temporarily highlights the current step's new pieces (on step change and on a repeat
    /// request) and runs the one-time startup GPU shader PRE-WARM that prevents the VR black-screen on the
    /// first highlight. Mirrors the monolith's TriggerHighlight/HighlightTemporarily/PrewarmHighlightEffects.
    /// </summary>
    public sealed class HighlightView : MonoBehaviour
    {
        [SerializeField] private HighlightConfig highlightConfig;
        [SerializeField] private StepView stepView;

        [Header("Baseline error flash (used only in baseline study mode)")]
        [Tooltip("On a FAILED verify in baseline mode, the pieces the verify reported WRONG flash this colour " +
                 "instead of running the placement-correction animation.")]
        [SerializeField] private Color errorFlashColor = Color.red;
        [Tooltip("How many on/off flashes.")]
        [SerializeField] private int errorFlashCount = 6;
        [SerializeField] private float errorFlashOnDuration = 0.35f;
        [SerializeField] private float errorFlashOffDuration = 0.2f;
        [Range(0f, 1f)]
        [SerializeField] private float errorFlashOverlayIntensity = 0.7f;

        readonly List<IDisposable> _subs = new List<IDisposable>();
        Coroutine _highlightCo;
        Coroutine _prewarmCo;
        Coroutine _flashCo;
        bool _inited;
        // Baseline study mode — cached from BaselineModeChanged; gates the failed-verify red flash below.
        bool _baseline;
        // PRACTICE dialect (per-model, pushed by CompositionRoot from LegoModelProfile.practiceNeutralGuidance):
        // AnimationView owns BOTH the Replay press and the failed-verify feedback (neutral re-appear) there,
        // so this view stands down — no highlight re-trigger, no red flash.
        bool _practiceNeutral;
        readonly List<HighlightEffect> _highlighted = new List<HighlightEffect>();
        // Steps-roots whose model has already had its one-time prewarm — a switch back to one is a no-op.
        readonly HashSet<Transform> _prewarmed = new HashSet<Transform>();

        // Pieces mid red-flash paired with their pre-flash HighlightEffect state, so an interrupt (next step,
        // a re-flash, or a model switch — all of which StopCoroutine past the coroutine's own restore) puts
        // them back. Mirrors LastPieceRedFlash's save/restore, extended to a set of pieces.
        readonly struct FlashSave
        {
            public readonly HighlightEffect fx;
            public readonly Color overlayColor;
            public readonly float overlay;
            public readonly float glow;
            public readonly Color glowHQColor;
            public FlashSave(HighlightEffect fx)
            {
                this.fx = fx;
                overlayColor = fx.overlayColor;
                overlay = fx.overlay;
                glow = fx.glow;
                glowHQColor = fx.glowHQColor;
            }
        }
        readonly List<FlashSave> _flashing = new List<FlashSave>();

        public void Init(MessageBus bus, StepView sv)
        {
            if (_inited) return;   // subscriptions are not idempotent — Init runs exactly once
            _inited = true;
            if (sv != null) stepView = sv;
            // Highlight on user navigation (next AND prev) + the repeat button, but NOT the initial server
            // sync — the monolith's JumpToServerStep deliberately does not highlight (only SetStep does).
            // NOTE: this is the STATIC step highlight (outline) on ALL the current sub-step's pieces.
            _subs.Add(bus.Subscribe<StepChanged>(e => { if (!e.IsInitialSync) TriggerHighlight(); }));
            _subs.Add(bus.Subscribe<RepeatHighlightCommand>(_ => TriggerHighlight()));
            // UNIFIED Replay button (one control, both conditions): in Set B on a measured model the press
            // re-triggers the static step highlight — baseline's "show again" form. Set A's form (the two-beat
            // fly-out/fly-in) and the practice model's form (neutral re-appear) live in AnimationView; exactly
            // one of the three handlers acts per press, keyed on the same flags.
            _subs.Add(bus.Subscribe<ReplayLastCommand>(_ => { if (_baseline && !_practiceNeutral) TriggerHighlight(); }));
            // Baseline study mode: on a FAILED verify, red-flash the step's pieces (instead of AnimationView's
            // reproduce, which baseline suppresses). The flag gates this; the normal step highlight is unaffected.
            _subs.Add(bus.Subscribe<BaselineModeChanged>(e => _baseline = e.On));
            _subs.Add(bus.Subscribe<PlacementResult>(OnPlacementResult));
            // Prewarm is per-model (driven by CompositionRoot.LoadModel via PrewarmModel) so the SECOND
            // model also gets its shader/HighlightEffect prewarm — otherwise its first highlight risks the
            // VR black-screen the prewarm exists to prevent.
        }

        /// <summary>(Re)run the one-time GPU shader prewarm for the CURRENTLY-pointed model. Idempotent —
        /// HighlightEffect components are only added where missing. Called by the composition root for every
        /// model (incl. the default) after its steps-root is set.</summary>
        public void PrewarmModel()
        {
            if (stepView == null) return;
            // Per-model guard: each model's shader/HighlightEffect prewarm need only run ONCE. On a switch BACK to
            // an already-prewarmed model, skip the AddComponent pass + the step-0 highlighted re-render entirely
            // (the components persist — StopAndClear never removes them). HashSet.Add returns false if present.
            Transform root = stepView.StepsRootTransform();
            if (root != null && !_prewarmed.Add(root)) return;
            if (_prewarmCo != null) StopCoroutine(_prewarmCo);
            _prewarmCo = StartCoroutine(Prewarm());
        }

        /// <summary>Per-model practice dialect (LegoModelProfile.practiceNeutralGuidance), pushed by
        /// CompositionRoot on every model switch. See <see cref="_practiceNeutral"/>.</summary>
        public void SetPracticeNeutral(bool on) => _practiceNeutral = on;

        /// <summary>Stop any in-flight highlight + prewarm and clear highlighted pieces. Call before
        /// deactivating the old model root on a switch so its pieces aren't left highlighted / a coroutine
        /// isn't left writing to soon-inactive transforms.</summary>
        public void StopAndClear()
        {
            if (_highlightCo != null) { StopCoroutine(_highlightCo); _highlightCo = null; }
            if (_prewarmCo != null)   { StopCoroutine(_prewarmCo);   _prewarmCo = null; }
            StopFlash();
            StopHighlights();
        }

        float Duration => highlightConfig != null ? highlightConfig.duration : 2f;
        HighlightProfile Profile => highlightConfig != null ? highlightConfig.profile : null;

        public void TriggerHighlight()
        {
            if (stepView == null) return;
            StopFlash();   // a step change / repeat cancels any in-progress baseline error flash
            if (_highlightCo != null) { StopCoroutine(_highlightCo); StopHighlights(); _highlightCo = null; }
            // The CURRENT SUB-STEP's pieces — exactly what the user must place now (per-sub-step, not the whole
            // submodel), so a submodel step highlights one sub-assembly at a time.
            IReadOnlyList<GameObject> pieces = stepView.SubStepLeaves(stepView.CurrentIndex);
            if (pieces.Count > 0) _highlightCo = StartCoroutine(HighlightTemporarily(pieces, Duration));
        }

        void StopHighlights()
        {
            foreach (HighlightEffect e in _highlighted) if (e != null) e.SetHighlighted(false);
            _highlighted.Clear();
        }

        IEnumerator HighlightTemporarily(IReadOnlyList<GameObject> pieces, float duration)
        {
            _highlighted.Clear();
            foreach (GameObject piece in pieces)
            {
                if (piece == null) continue;
                var effect = piece.GetComponent<HighlightEffect>();
                if (effect == null)
                {
                    effect = piece.AddComponent<HighlightEffect>();
                    if (Profile != null) effect.ProfileLoad(Profile);
                }
                effect.SetHighlighted(true);
                _highlighted.Add(effect);
            }

            yield return new WaitForSeconds(duration);

            StopHighlights();
            _highlightCo = null;
        }

        // ─────────────────────── baseline error flash ───────────────────────

        /// <summary>BASELINE-only verify reaction: when a verify comes back with wrong pieces, flash ONLY the
        /// pieces it reported wrong red (binary error signal — no corrective motion). In normal mode
        /// AnimationView reproduces the misplacement instead, so this no-ops.
        /// All-correct results carry no wrong pieces (the step just advances), so there is nothing to flash.</summary>
        void OnPlacementResult(PlacementResult r)
        {
            if (_practiceNeutral) return;   // practice model: AnimationView re-appears the wrong pieces instead
            if (!_baseline) return;
            if (r.WrongPieces == null || r.WrongPieces.Length == 0) return;
            if (stepView == null || r.StepIndex < 0 || r.StepIndex >= stepView.StepCount) return;
            // Resolve each reported piece the same way AnimationView.ReproduceAndCorrect does: piece_id is the
            // step-local index into NewPieces (StepIndex is TOP-LEVEL, matching the verify enumeration),
            // name as fallback.
            List<GameObject> stepPieces = stepView.NewPieces(r.StepIndex);
            var pieces = new List<GameObject>();
            foreach (WrongPieceData wp in r.WrongPieces)
            {
                if (wp == null) continue;
                GameObject p = wp.PieceId >= 0 && wp.PieceId < stepPieces.Count
                    ? stepPieces[wp.PieceId]
                    : stepView.FindPieceByName(r.StepIndex, wp.PieceName);
                if (p != null && !pieces.Contains(p)) pieces.Add(p);
            }
            // Nothing resolved (VLM gave unusable ids/names) → fall back to the whole step so the participant
            // still gets an error signal rather than silence.
            if (pieces.Count == 0) pieces = stepPieces;
            if (pieces.Count == 0) return;
            StopFlash();   // restore a previous flash before starting a new one
            if (_highlightCo != null) { StopCoroutine(_highlightCo); StopHighlights(); _highlightCo = null; }
            _flashCo = StartCoroutine(FlashStepRed(pieces));
        }

        IEnumerator FlashStepRed(IReadOnlyList<GameObject> pieces)
        {
            _flashing.Clear();
            foreach (GameObject piece in pieces)
            {
                if (piece == null) continue;
                var fx = piece.GetComponent<HighlightEffect>();
                if (fx == null)
                {
                    fx = piece.AddComponent<HighlightEffect>();
                    if (Profile != null) fx.ProfileLoad(Profile);
                }
                _flashing.Add(new FlashSave(fx));   // snapshot BEFORE overriding, for restore
                fx.overlay      = errorFlashOverlayIntensity;
                fx.overlayColor = errorFlashColor;
                fx.glow         = 1f;
                fx.SetGlowColor(errorFlashColor);
            }
            if (_flashing.Count == 0) { _flashCo = null; yield break; }

            for (int i = 0; i < errorFlashCount; i++)
            {
                foreach (FlashSave s in _flashing) if (s.fx != null) s.fx.SetHighlighted(true);
                yield return new WaitForSeconds(errorFlashOnDuration);
                foreach (FlashSave s in _flashing) if (s.fx != null) s.fx.SetHighlighted(false);
                yield return new WaitForSeconds(errorFlashOffDuration);
            }

            RestoreFlash();
            _flashCo = null;
        }

        /// <summary>Stop an in-flight error flash and restore the flashed pieces' HighlightEffect state. Safe to
        /// call when nothing is flashing.</summary>
        void StopFlash()
        {
            if (_flashCo != null) { StopCoroutine(_flashCo); _flashCo = null; }
            RestoreFlash();
        }

        /// <summary>Restore each flashed piece's pre-flash overlay/glow and turn its highlight off. Called at the
        /// flash's normal end AND on interrupt (StopCoroutine skips the coroutine's own restore).</summary>
        void RestoreFlash()
        {
            foreach (FlashSave s in _flashing)
            {
                if (s.fx == null) continue;   // Unity's == catches a destroyed effect too
                s.fx.overlayColor = s.overlayColor;
                s.fx.overlay      = s.overlay;
                s.fx.glow         = s.glow;
                s.fx.SetGlowColor(s.glowHQColor);
                s.fx.SetHighlighted(false);
            }
            _flashing.Clear();
        }

        /// <summary>Adds HighlightEffect to every piece, then briefly renders step 0 highlighted for two
        /// frames so the GPU compiles the HighlightPlus shaders before the user's first highlight.</summary>
        IEnumerator Prewarm()
        {
            if (stepView == null) yield break;
            int n = stepView.StepCount;

            // Pass 1: add components, spread across frames. Enumerate LEAF parts (recursing through nested
            // "step_"-named submodel group nodes) so on the hard model the warmup attaches to the real meshes
            // — same leaf set TriggerHighlight uses via stepView.NewPieces — not meshless group containers.
            var leaves = new List<GameObject>();
            for (int i = 0; i < n; i++)
            {
                GameObject step = stepView.StepObject(i);
                if (step == null) continue;
                leaves.Clear();
                StepHierarchy.CollectLeaves(step.transform, leaves);
                foreach (GameObject leaf in leaves)
                {
                    if (leaf.GetComponent<HighlightEffect>() != null) continue;
                    var effect = leaf.AddComponent<HighlightEffect>();
                    if (Profile != null) effect.ProfileLoad(Profile);
                    effect.SetHighlighted(false);
                }
                yield return null;
            }

            // Pass 2: force shader compilation — render step 0 highlighted for two frames.
            GameObject step0 = n > 0 ? stepView.StepObject(0) : null;
            if (step0 != null)
            {
                bool wasActive = step0.activeSelf;
                step0.SetActive(true);

                var warm = new List<HighlightEffect>();
                var step0Leaves = new List<GameObject>();
                StepHierarchy.CollectLeaves(step0.transform, step0Leaves);
                foreach (GameObject leaf in step0Leaves)
                {
                    var effect = leaf.GetComponent<HighlightEffect>();
                    if (effect == null) continue;
                    effect.SetHighlighted(true);
                    warm.Add(effect);
                }

                yield return null;
                yield return null;

                foreach (HighlightEffect e in warm) if (e != null) e.SetHighlighted(false);
                if (!wasActive) step0.SetActive(false);
            }
        }

        void OnDestroy() { foreach (IDisposable s in _subs) s.Dispose(); }
    }
}
