using UnityEngine;
using HighlightPlus;

namespace Lego.Presentation
{
    /// <summary>
    /// Designer-tunable highlight configuration (replaces the controller's Highlight header block). Lives in
    /// Presentation (Assembly-CSharp) rather than Lego.Core because it references HighlightPlus, which Core
    /// must not depend on. Shared by <see cref="HighlightView"/> (step highlight) and the AnimationView's
    /// placement-correction highlight.
    /// </summary>
    [CreateAssetMenu(menuName = "Lego/Highlight Config", fileName = "HighlightConfig")]
    public sealed class HighlightConfig : ScriptableObject
    {
        [Tooltip("Optional profile applied to dynamically-added HighlightEffect components.")]
        public HighlightProfile profile;

        [Tooltip("How long (seconds) new pieces stay highlighted.")]
        public float duration = 2f;
    }
}
