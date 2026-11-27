using System.Collections;
using UnityEngine;

/// <summary>
/// Requests the OS processor performance levels at boot. Without this the app runs on the system
/// DEFAULT levels — measured on Quest 3 (2026-07-08, VrApi): GPU pinned at level 2 (456 MHz) while
/// 99% saturated, i.e. the governor does NOT clock up on load. Forcing GPU level 5 (599 MHz) on the
/// same scene took the app from 51 fps / dynamic-resolution floor (SF 1.20) to a locked 72/72 with
/// zero stale frames AND the dynamic resolution climbing to SF 1.31–1.35 on its own — more fps and
/// more image quality from the same content.
///
/// GPU Boost is the top clock; the OS still owns thermal management (it will step down under
/// pressure — session temp measured stable at 47 °C). If long study sessions ever show thermal
/// throttling, drop gpuLevel to SustainedHigh here.
/// </summary>
public class PerformanceLevelSetup : MonoBehaviour
{
    [Tooltip("CPU suggestion. SustainedHigh keeps headroom for the ArUco detection windows; " +
             "measured CPU% is low (~0.3), so no need for Boost.")]
    [SerializeField] private OVRManager.ProcessorPerformanceLevel cpuLevel =
        OVRManager.ProcessorPerformanceLevel.SustainedHigh;

    [Tooltip("GPU suggestion. Boost = top clock (599 MHz on Quest 3) — required to hold 72 fps at " +
             "render scale 1.2–1.4 + MSAA2 with passthrough; SustainedHigh (545 MHz) measured only 62–67 fps.")]
    [SerializeField] private OVRManager.ProcessorPerformanceLevel gpuLevel =
        OVRManager.ProcessorPerformanceLevel.Boost;

    IEnumerator Start()
    {
        // The suggestion only sticks once the XR plugin is up.
        while (!OVRPlugin.initialized) yield return null;
        OVRManager.suggestedCpuPerfLevel = cpuLevel;
        OVRManager.suggestedGpuPerfLevel = gpuLevel;
        Debug.Log($"[PerformanceLevelSetup] suggested CPU={cpuLevel}, GPU={gpuLevel}");
    }
}
