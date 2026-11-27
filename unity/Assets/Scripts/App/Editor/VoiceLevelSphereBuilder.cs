using UnityEditor;
using UnityEngine;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click builder for the head-locked voice HUD: drops a GameObject carrying a
    /// <see cref="VoiceLevelSphere"/> into the scene. The component puts your model in the centre, flanks it
    /// with a wave equaliser that appears only while listening, follows the head camera, and auto-finds the
    /// scene <see cref="VoiceController"/> — so there is nothing else to wire. Assign your model (Model Prefab
    /// or Model Instance) and tune placement / wave size on the component afterward.
    /// </summary>
    static class VoiceLevelSphereBuilder
    {
        [MenuItem("Tools/Lego/Build Voice Level Sphere")]
        static void Build()
        {
            var existing = Object.FindAnyObjectByType<VoiceLevelSphere>();
            if (existing != null)
            {
                Selection.activeGameObject = existing.gameObject;
                EditorGUIUtility.PingObject(existing.gameObject);
                Debug.Log("[Lego] A VoiceLevelSphere already exists in the scene — selected it.");
                return;
            }

            var go = new GameObject("VoiceLevelSphere");
            Undo.RegisterCreatedObjectUndo(go, "Build Voice Level Sphere");
            go.AddComponent<VoiceLevelSphere>();

            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
            Debug.Log("[Lego] Voice HUD built. It head-locks to the field of view, shows your model in the " +
                      "centre flanked by a wave equaliser while listening, and auto-finds the scene " +
                      "VoiceController at runtime — just assign your model (Model Prefab / Model Instance) and " +
                      "press Play. Adjust placement and wave size on the component to taste.");
        }
    }
}
