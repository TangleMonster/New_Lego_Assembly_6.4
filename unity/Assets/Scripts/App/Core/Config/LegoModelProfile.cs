using UnityEngine;

namespace Lego.Core.Config
{
    /// <summary>
    /// All per-model configuration that can live in an ASSET (no scene refs) — bundled so a model switch
    /// re-points everything together. The scene-object refs a model also needs (its model-root and
    /// steps-root GameObjects) live alongside this in a <c>ModelCatalog</c> entry, which an asset cannot
    /// hold. Authored once per LEGO set; the default model (car_easy) maps to the existing
    /// coordinates.json + 'lego_assembly' RAG collection on the server (zero migration).
    /// </summary>
    [CreateAssetMenu(menuName = "Lego/Model Profile", fileName = "LegoModelProfile")]
    public class LegoModelProfile : ScriptableObject
    {
        [Header("Identity")]
        [Tooltip("Human-readable name shown in the control-panel model selector.")]
        public string displayName = "Model";

        [Tooltip("Id sent to the server (POST /lego_model) to select this model's coordinates + RAG " +
                 "collection. The default model uses 'car_easy', which maps to the existing " +
                 "coordinates.json + 'lego_assembly' collection (no migration).")]
        public string serverModelId = "car_easy";

        [Header("Animation config (SO assets)")]
        [Tooltip("Per-piece fly-in directions for THIS model. Each model has its own FlyInConfig.")]
        public FlyInConfig flyInConfig;

        [Tooltip("Author the fly-in CSV in the PHYSICAL car frame (write the side you SEE) and let the bake " +
                 "convert. When ON, the importer maps every CSV direction to Unity through THIS model's body " +
                 "axes below (modelFront/Right/Up): physical Right/Left → ±modelRight, Front/Back → ±modelFront, " +
                 "Top/Bottom → ±modelUp. So for the hard car (right=-X, nose=-Z) it swaps Left↔Right AND " +
                 "Front↔Back; for a model whose axes are the positive Unity axes (easy car) it's identity. Same " +
                 "axis convention the 35° reveal/viewpoint uses, so both features agree. OFF (default) = import " +
                 "the CSV verbatim in Unity's frame (legacy). Re-bake (Tools/Lego/Reimport Fly-In Directions) to apply.")]
        public bool flyInCsvPhysicalFrame = false;

        [Tooltip("Placement-correction tuning. Optional — leave empty to keep the previously-active " +
                 "CorrectionConfig (it is typically model-independent).")]
        public CorrectionConfig correctionConfig;

        [Header("Study practice dialect")]
        [Tooltip("PRACTICE model (the 60399 training car): the Replay button and the failed-verify feedback " +
                 "both use the neutral RE-APPEAR dialect — the pieces briefly vanish and re-appear in place — " +
                 "in BOTH Set A and Set B. No fly-in replay, no highlight re-trigger, no red flash: practice " +
                 "must never preview either condition's real feedback form (S1 zero-contamination check). " +
                 "Leave OFF for measured models (77243).")]
        public bool practiceNeutralGuidance = false;

        [Tooltip("Authored per-step viewpoints for the 35° three-quarter reveal, as an EDITABLE asset " +
                 "(baked from the viewpoint txt via Tools/Lego/Reimport Viewpoints, then hand-tunable: " +
                 "quarter/flip + per-step pitch/yaw offsets; tick an entry's Manual Override to protect it " +
                 "from re-bakes). When assigned it WINS over the catalog entry's raw viewpointCsv; leave " +
                 "empty to keep reading the txt directly (legacy).")]
        public ViewpointConfig viewpointConfig;

        [Header("Board placement (ArUco)")]
        [Tooltip("Marker id this model is posed from on the shared baseplate.")]
        public int markerId = 0;

        [Tooltip("Position offset (meters) applied in the marker's local frame after the board pose.")]
        public Vector3 boardPositionOffset = Vector3.zero;

        [Tooltip("Local scale applied after the marker pose. (1,1,1) = native marker-implied size.")]
        public Vector3 boardScale = Vector3.one;

        [Tooltip("Rotation offset (Euler degrees) applied in the marker's local frame after the board pose.")]
        public Vector3 boardRotationEuler = Vector3.zero;

        [Header("Auto-rotate body axes (for the 35° three-quarter reveal)")]
        [Tooltip("This model's NOSE direction in its own local (steps-root) frame — picks which way is " +
                 "'front'. Measured (rear = the taller end, rear wing + airbox): the 60399 easy car's nose " +
                 "is +Z, the 77243 hard car's nose is -Z. Length runs along Z for both. (0,0,0) = feature off.")]
        public Vector3 modelFrontLocal = new Vector3(0f, 0f, 1f);

        [Tooltip("This model's RIGHT-flank direction in its own local frame (normally cross(up, front)). " +
                 "Only matters for symmetric steps (which side they're shown from); the .dae import mirrors X, " +
                 "so flip the sign if symmetric steps present the wrong flank. Easy car +X, hard car -X.")]
        public Vector3 modelRightLocal = new Vector3(1f, 0f, 0f);

        [Tooltip("This model's ROOF (up) direction in its own local frame. Measured +Y for both cars " +
                 "(the short/vertical axis that points skyward when the model rests on the baseplate).")]
        public Vector3 modelUpLocal = new Vector3(0f, 1f, 0f);
    }
}
