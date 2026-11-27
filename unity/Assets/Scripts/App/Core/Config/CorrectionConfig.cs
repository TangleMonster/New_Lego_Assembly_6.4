using UnityEngine;

namespace Lego.Core.Config
{
    /// <summary>
    /// Designer-tunable placement-correction timing as a ScriptableObject asset (replaces the
    /// controller's "Placement Correction" header block). Pure config — only UnityEngine types.
    /// </summary>
    [CreateAssetMenu(menuName = "Lego/Correction Config", fileName = "CorrectionConfig")]
    public class CorrectionConfig : ScriptableObject
    {
        [Tooltip("Seconds the misplaced piece is held at the wrong spot before animating home.")]
        public float holdSeconds = 1.0f;

        [Tooltip("Seconds for the piece to slide from the wrong spot back to its correct position.")]
        public float moveDuration = 0.8f;

        [Tooltip("Highlight the misplaced piece while it animates back into place.")]
        public bool highlightDuringReproduce = true;

        [Tooltip("Model-RELATIVE (step-local) axis a piece spins about to reproduce a quarter-turn " +
                 "rotation error. Default (0,0,1): this build's vertical/stud axis is its local Z. " +
                 "Because the axis is LOCAL it rides the model's current pose after a GRAB in AR.")]
        public Vector3 reproduceSpinAxisLocal = Vector3.forward;
    }
}
