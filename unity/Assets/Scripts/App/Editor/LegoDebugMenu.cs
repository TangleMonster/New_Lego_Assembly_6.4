using UnityEditor;
using UnityEngine;
using Lego.Core.Messaging;
using Lego.Composition;
using Lego.Study;

namespace Lego.EditorTools
{
    /// <summary>
    /// Editor menu items for the one-time / debug operations that used to be context-menus on the monolith.
    /// They publish commands onto the RUNNING bus (Play mode), so the same Application modules + adapters
    /// handle them as at runtime — no duplicate server/animation code in the editor layer.
    /// </summary>
    static class LegoDebugMenu
    {
        const string DefaultVerifyImage = "test_metacam.jpg";   // matches the monolith's debugVerifyImage default

        [MenuItem("Tools/Lego/Export Step Coordinates → Server")]
        static void ExportCoordinates()
        {
            if (!RequireRunning()) return;
            using (StudyInput.With(StudySource.Debug))
                CompositionRoot.Active.Send(new ExportCoordinatesCommand());
            Debug.Log("[Lego] ExportCoordinatesCommand sent — see the run log for the /coordinates/store result.");
        }

        [MenuItem("Tools/Lego/Test Verify (fixed server image)")]
        static void TestVerifyFixedImage()
        {
            if (!RequireRunning()) return;
            using (StudyInput.With(StudySource.Debug))
                CompositionRoot.Active.Send(new DebugVerifyFixedImageCommand(DefaultVerifyImage));
            Debug.Log($"[Lego] DebugVerifyFixedImageCommand('{DefaultVerifyImage}') sent — verifies the CURRENT step; " +
                      "navigate to the step matching the image first.");
        }

        [MenuItem("Tools/Lego/Switch Model → Next")]
        static void NextModel() => CycleModel(+1);

        [MenuItem("Tools/Lego/Switch Model → Prev")]
        static void PrevModel() => CycleModel(-1);

        static void CycleModel(int delta)
        {
            if (!RequireRunning()) return;
            int n = CompositionRoot.Active.ModelCount;
            if (n <= 1) { Debug.LogWarning($"[Lego] Only {n} model(s) registered — nothing to switch to."); return; }
            int next = ((CompositionRoot.Active.ActiveModelIndex + delta) % n + n) % n;
            using (StudyInput.With(StudySource.Debug))
                CompositionRoot.Active.Send(new SwitchModelCommand(next));
            Debug.Log($"[Lego] SwitchModelCommand({next}) sent.");
        }

        static bool RequireRunning()
        {
            // Fully-qualified: bare 'Application' would bind to the Lego.Application namespace, not UnityEngine.Application.
            if (UnityEngine.Application.isPlaying && CompositionRoot.Active != null) return true;
            Debug.LogWarning("[Lego] Enter Play mode with a CompositionRoot in the scene first — these operations " +
                             "publish onto the running message bus.");
            return false;
        }
    }
}
