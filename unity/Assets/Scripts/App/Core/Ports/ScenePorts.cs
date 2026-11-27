using System.Collections.Generic;
using Lego.Core.Domain;

namespace Lego.Core.Ports
{
    /// <summary>
    /// Port the scene (a Presentation StepView) implements to expose each step's representative
    /// step-local centroids for the one-time coordinate export. Keeps CoordinateExportModule a pure
    /// POCO that depends only on Core, not on UnityEngine.Transform.
    ///
    /// CONTRACT: the returned <see cref="StepCoordinates.Step"/> MUST be the 1-based SERVER step number
    /// (array index + <see cref="StepState.StepOffset"/>), and each piece id MUST be the new-piece
    /// enumeration order — so the exported coordinates.json aligns with the server and the floating id labels.
    /// </summary>
    public interface IStepCoordinateSource
    {
        List<StepCoordinates> BuildAllStepCoordinates();
    }
}
