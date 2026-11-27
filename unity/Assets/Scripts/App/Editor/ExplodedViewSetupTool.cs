using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click scene wiring for the EXPLODED-VIEW feature: adds <see cref="ExplodedGestureTracker"/>
    /// (two-hand fist↔open detection) and <see cref="ExplodedRotationLock"/> (position+scale pin,
    /// rotation-only manipulation) to the GestureControl GameObject — the object that already hosts the
    /// other gesture/controller input components — plus an <see cref="ExplodedModeIndicator"/> (the
    /// head-locked mode badge) on its OWN child GameObject, because the indicator drives its transform
    /// every LateUpdate and must not drag GestureControl around. Everything else is code-wired: the
    /// X-button binding lives in ControllerCommandRouter, the piece motion in AnimationView, and the
    /// components self-resolve their targets at runtime (CompositionRoot.Active / FindAnyObjectByType).
    ///
    /// Run AFTER the new scripts have compiled. Idempotent — re-running skips components that exist.
    /// Remember to SAVE the scene afterwards.
    /// </summary>
    static class ExplodedViewSetupTool
    {
        [MenuItem("Tools/Lego/Setup Exploded View")]
        static void Setup()
        {
            GameObject host = GameObject.Find("GestureControl");
            if (host == null)
            {
                // The input object may start inactive — search everything, but only ever ADD components.
                foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (t.name == "GestureControl") { host = t.gameObject; break; }
            }
            if (host == null)
            {
                Debug.LogError("[SetupExplodedView] No 'GestureControl' GameObject in the open scene — " +
                               "open Main.unity first.");
                return;
            }

            int added = 0;
            if (host.GetComponent<ExplodedGestureTracker>() == null)
            {
                Undo.AddComponent<ExplodedGestureTracker>(host);
                added++;
            }
            if (host.GetComponent<ExplodedRotationLock>() == null)
            {
                Undo.AddComponent<ExplodedRotationLock>(host);
                added++;
            }

            // The mode badge follows the head by writing ITS transform each LateUpdate — give it a
            // dedicated child so it can never drag the shared input object around.
            if (host.GetComponentInChildren<ExplodedModeIndicator>(true) == null)
            {
                Transform child = host.transform.Find("ExplodedModeIndicator");
                GameObject indicatorGo = child != null ? child.gameObject : null;
                if (indicatorGo == null)
                {
                    indicatorGo = new GameObject("ExplodedModeIndicator");
                    Undo.RegisterCreatedObjectUndo(indicatorGo, "Create ExplodedModeIndicator");
                    indicatorGo.transform.SetParent(host.transform, false);
                }
                Undo.AddComponent<ExplodedModeIndicator>(indicatorGo);
                added++;
            }

            if (added > 0)
            {
                EditorSceneManager.MarkSceneDirty(host.scene);
                Debug.Log($"[SetupExplodedView] Added {added} component(s) to '{host.name}'. SAVE the scene. " +
                          "Flow: left-controller X arms the mode → both hands fist→open explodes, open→fist " +
                          "collapses → X exits (screenshot mode is blocked while armed).");
            }
            else
            {
                Debug.Log("[SetupExplodedView] Already set up — nothing to do.");
            }
        }
    }
}
