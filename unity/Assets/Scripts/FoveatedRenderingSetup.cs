using UnityEngine;

/// <summary>
/// Enables Quest Fixed Foveated Rendering (FFR) at runtime by driving the Meta/OVR foveation API
/// (<see cref="OVRManager.SetFoveatedRenderingLevel"/>). FFR shades the lens periphery at a lower
/// resolution than the centre — a large, near-free GPU win on Quest with minimal perceptible loss,
/// because the fovea (where you actually look) is left at full rate. It buys back exactly the GPU
/// headroom needed once the eye-buffer render scale is pinned to 1.0 for clarity.
///
/// WHY *NOT* XRDisplaySubsystem (the previous, silently-broken approach): the Unity
/// <c>XRDisplaySubsystem.foveatedRenderingLevel</c> path is serviced by Unity's OWN OpenXR
/// "Foveated Rendering" feature (com.unity.openxr.feature.foveatedrendering) — which is DISABLED in
/// this project. Writing that property here is a pure no-op. Meta FFR is a completely separate
/// backend: the ENABLED "Meta XR Foveation" feature exposes it through
/// OVRManager -> MetaXRFoveationFeature -> native FBSetFoveationLevel. (Verified against Meta XR SDK
/// source; the two foveation systems are decoupled.)
///
/// TIMING (the subtle part): FBSetFoveationLevel needs a live OpenXR session (captured in
/// MetaXRFoveationFeature.OnSessionCreate). Setting the level before the session exists targets
/// session handle 0 and is SILENTLY ignored — no error, no effect. So we cannot fire-and-forget in
/// Awake/OnEnable. Instead we re-apply every frame until a native READ-BACK
/// (OVRManager.GetFoveatedRenderingLevel -> FBGetFoveationLevel) confirms the level actually landed,
/// then fall back to a slow periodic re-assert to survive pause/resume/remount resets.
///
/// ZERO WIRING: a <see cref="RuntimeInitializeOnLoadMethod"/> bootstrap creates one instance on
/// startup, so FFR turns on without touching any scene. Drop the component on a GameObject yourself
/// to tune it and the bootstrap defers to your instance.
/// </summary>
public sealed class FoveatedRenderingSetup : MonoBehaviour
{
    [Tooltip("Fixed-foveation strength. High is the EFFECTIVE ceiling on this SDK (HighTop is clamped " +
             "to High internally). Use Medium if the peripheral softening reads too strong.")]
    public OVRManager.FoveatedRenderingLevel level = OVRManager.FoveatedRenderingLevel.High;

    [Tooltip("Dynamic FFR lets the runtime lower the level when the GPU has spare time. Leave OFF for a " +
             "constant, guaranteed periphery saving (max, steady FPS headroom); ON trades some of that " +
             "saving for slightly sharper periphery under light load.")]
    public bool useDynamic = false;

    [Tooltip("Seconds between re-asserting the level after it has taken (covers pause/resume/remount " +
             "resets). 0 = set once and stop re-asserting.")]
    public float reassertInterval = 5f;

    [Tooltip("If FFR is still not confirmed after this many seconds of retrying (e.g. an unexpected " +
             "runtime/provider mismatch), log a warning and stop hammering. 0 = never give up.")]
    public float giveUpSeconds = 15f;

    bool _applied;
    float _reassertTimer;
    float _tryingSeconds;
    bool _loggedGaveUp;

    // Auto-create one instance so FFR is enabled without manual scene wiring. If you place the
    // component yourself, this no-ops and your (tunable) instance wins.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (FindAnyObjectByType<FoveatedRenderingSetup>() != null) return;
        var go = new GameObject("[FoveatedRendering]");
        DontDestroyOnLoad(go);
        go.AddComponent<FoveatedRenderingSetup>();
    }

    void OnEnable()
    {
        // Force a fresh (re)apply + re-verify after enable / domain reload.
        _applied = false;
        _reassertTimer = 0f;
        _tryingSeconds = 0f;
        _loggedGaveUp = false;
    }

    void Update()
    {
        if (_applied)
        {
            if (reassertInterval <= 0f) return;
            _reassertTimer += Time.unscaledDeltaTime;
            if (_reassertTimer < reassertInterval) return;
            _reassertTimer = 0f;
            _applied = false;       // periodic re-assert: set + re-verify again (heals pause/resume resets)
            _tryingSeconds = 0f;
            return;
        }

        if (_loggedGaveUp) return;  // stopped retrying after giveUpSeconds
        TryApply();
    }

    // Keeps trying every frame until the level is confirmed applied. This is how we wait out the
    // OpenXR session becoming valid without reaching into MetaXRFoveationFeature's private session state.
    void TryApply()
    {
        try
        {
            if (OVRManager.GetFixedFoveatedRenderingSupported())
            {
                OVRManager.SetFoveatedRenderingLevel(level);
                OVRManager.SetDynamicFoveatedRenderingEnabled(useDynamic);

                // Confirm the set actually landed by reading the native runtime state. This guards the
                // "session not ready yet -> silent no-op" case. With dynamic OFF the read-back is stable
                // at `level`; with dynamic ON the runtime may report a lower (but non-Off) level, so we
                // only require that FFR engaged at all.
                var readback = OVRManager.GetFoveatedRenderingLevel();
                bool confirmed = useDynamic
                    ? readback != OVRManager.FoveatedRenderingLevel.Off || level == OVRManager.FoveatedRenderingLevel.Off
                    : readback == level;

                if (confirmed)
                {
                    _applied = true;
                    _reassertTimer = 0f;
                    Debug.Log($"[FoveatedRendering] FFR applied & confirmed: level={level}, dynamic={useDynamic}.");
                    return;
                }
            }
        }
        catch (System.Exception)
        {
            // XR subsystem / native plugin not ready this early frame — swallow and retry next frame.
        }

        // Not confirmed yet — count time and bail out if it never takes.
        if (giveUpSeconds > 0f)
        {
            _tryingSeconds += Time.unscaledDeltaTime;
            if (_tryingSeconds >= giveUpSeconds)
            {
                _loggedGaveUp = true;
                Debug.LogWarning($"[FoveatedRendering] FFR not confirmed after {giveUpSeconds:0}s — giving up. " +
                                 "Check that the 'Meta XR Foveation' OpenXR feature is enabled and the OpenXR provider is 1.5.3+.");
            }
        }
    }
}
