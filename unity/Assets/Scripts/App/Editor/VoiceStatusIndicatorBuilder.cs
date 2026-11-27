using UnityEditor;
using UnityEngine;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the head-locked voice status badge: drops a GameObject carrying a
    /// <see cref="VoiceStatusIndicator"/> into the scene. The component self-builds its canvas/dot/label at
    /// runtime, follows the head camera, and auto-finds the scene <see cref="VoiceController"/> — so there is
    /// nothing else to wire. Tune placement (distance / vertical offset) on the component afterward.
    /// </summary>
    static class VoiceStatusIndicatorBuilder
    {
        [MenuItem("Tools/Lego/Build Voice Status Indicator")]
        static void Build()
        {
            var existing = Object.FindAnyObjectByType<VoiceStatusIndicator>();
            if (existing != null)
            {
                Selection.activeGameObject = existing.gameObject;
                EditorGUIUtility.PingObject(existing.gameObject);
                Debug.Log("[Lego] A VoiceStatusIndicator already exists in the scene — selected it.");
                return;
            }

            var go = new GameObject("VoiceStatusIndicator");
            Undo.RegisterCreatedObjectUndo(go, "Build Voice Status Indicator");
            go.AddComponent<VoiceStatusIndicator>();

            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
            Debug.Log("[Lego] Voice status indicator built. It head-locks to the field of view and auto-finds " +
                      "the scene VoiceController at runtime — just press Play. Adjust distance / vertical " +
                      "offset on the component to taste.");
        }
    }
}
