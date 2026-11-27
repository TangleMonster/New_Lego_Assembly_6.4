using System;
using System.Globalization;
using System.Text;
using Oculus.Interaction.Input;   // IHand, Hand, Handedness (same access path as TwoHandFistVerifier)
using UnityEngine;

namespace Lego.Study
{
    /// <summary>
    /// Continuous study-telemetry sampler: head pose @5 Hz ("sys/head_pose"), per-hand tracking
    /// loss/recovery ("sys/hand_tracking", transitions only, 200 ms debounced), and frame-rate stats
    /// @1 Hz ("sys/perf"). Self-bootstrapping via <see cref="RuntimeInitializeOnLoadMethod"/> (like
    /// FoveatedRenderingSetup) — zero scene wiring. Every source degrades silently: a missing head
    /// camera or ISDK hands (editor play mode without a headset) is just retried lazily, never spammed.
    /// </summary>
    public sealed class StudyTelemetry : MonoBehaviour
    {
        const float HeadPeriodSeconds   = 0.2f;   // 5 Hz — highest-volume stream, keep the line compact
        const float PerfPeriodSeconds   = 1f;
        const float HandDebounceSeconds = 0.2f;   // tracking flickers; only sustained transitions count
        const float RetryPeriodSeconds  = 5f;     // lazy re-resolve of a missing camera / hands

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (FindAnyObjectByType<StudyTelemetry>() != null) return;
            var go = new GameObject("[StudyTelemetry]");
            DontDestroyOnLoad(go);
            go.AddComponent<StudyTelemetry>();
        }

        Transform _head;
        readonly HandState _left  = new HandState("left");
        readonly HandState _right = new HandState("right");
        float _headTimer;
        float _retryTimer = RetryPeriodSeconds;   // resolve on the first Update, then every period

        // Perf window: frames seen + worst frame time since the last 1 Hz emit.
        float _perfElapsed;
        int   _perfFrames;
        float _perfMaxDt;

        readonly StringBuilder _sb = new StringBuilder(32);

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            ResolveSourcesLazily(dt);
            SampleHead(dt);
            PollHand(_left);
            PollHand(_right);
            SamplePerf(dt);
        }

        void ResolveSourcesLazily(float dt)
        {
            if (_head != null && _left.Hand != null && _right.Hand != null) return;
            _retryTimer += dt;
            if (_retryTimer < RetryPeriodSeconds) return;
            _retryTimer = 0f;

            if (_head == null && Camera.main != null) _head = Camera.main.transform;
            if (_left.Hand == null || _right.Hand == null) ResolveHands();
        }

        /// <summary>Scene ISDK data hands by Handedness, preferring the root 'OVRHands' over
        /// interactor-subtree copies — same resolution as TwoHandFistVerifier.</summary>
        void ResolveHands()
        {
            foreach (var h in FindObjectsByType<Hand>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (h == null) continue;
                HandState state = h.Handedness == Handedness.Left ? _left
                                : h.Handedness == Handedness.Right ? _right : null;
                if (state == null) continue;
                if (state.Hand == null || h.name == "OVRHands") state.Hand = h;
            }
        }

        void SampleHead(float dt)
        {
            if (_head == null) return;
            _headTimer += dt;
            if (_headTimer < HeadPeriodSeconds) return;
            _headTimer = 0f;
            StudyLog.Event("sys/head_pose", "auto", StudyLog.Kv(
                "p", Compact(_head.position), "f", Compact(_head.forward)));
        }

        void PollHand(HandState h)
        {
            if (h.Hand == null) return;
            bool tracked;
            try { tracked = h.Hand.IsTrackedDataValid; } catch { return; }
            float now = Time.unscaledTime;

            if (!h.HasBaseline)
            {
                // The first observation is a baseline, not a transition — no startup event.
                h.HasBaseline = true;
                h.Raw = h.Logged = tracked;
                h.RawSince = now;
                return;
            }
            if (tracked != h.Raw) { h.Raw = tracked; h.RawSince = now; }
            if (h.Raw != h.Logged && now - h.RawSince >= HandDebounceSeconds)
            {
                h.Logged = h.Raw;
                StudyLog.Event("sys/hand_tracking", "auto", StudyLog.Kv("hand", h.Label, "tracked", h.Raw));
            }
        }

        void SamplePerf(float dt)
        {
            _perfElapsed += dt;
            _perfFrames++;
            if (dt > _perfMaxDt) _perfMaxDt = dt;
            if (_perfElapsed < PerfPeriodSeconds) return;

            StudyLog.Event("sys/perf", "auto", StudyLog.Kv(
                "fps", Math.Round(_perfFrames / _perfElapsed, 1),
                "max_dt_ms", Math.Round(_perfMaxDt * 1000f, 1)));
            _perfElapsed = 0f;
            _perfFrames  = 0;
            _perfMaxDt   = 0f;
        }

        /// <summary>"x,y,z" with 3 decimals — one short string keeps the 5 Hz head-pose line compact.</summary>
        string Compact(Vector3 v)
        {
            _sb.Length = 0;
            _sb.Append(v.x.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
               .Append(v.y.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
               .Append(v.z.ToString("F3", CultureInfo.InvariantCulture));
            return _sb.ToString();
        }

        sealed class HandState
        {
            public readonly string Label;
            public IHand Hand;
            public bool  HasBaseline;
            public bool  Raw;         // latest polled state
            public bool  Logged;      // last state actually logged
            public float RawSince;    // unscaled time Raw last changed (debounce anchor)

            public HandState(string label) { Label = label; }
        }
    }
}
