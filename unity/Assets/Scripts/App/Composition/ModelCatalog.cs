using System;
using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Config;

namespace Lego.Composition
{
    /// <summary>
    /// The single home of the per-model SCENE references a <see cref="LegoModelProfile"/> asset cannot
    /// hold: each registered model's root GameObject (toggled active on a switch) and its steps-root (the
    /// parent whose children are the per-step groups, fed to StepView). Lives in the scene so it can hold
    /// scene refs; authored once (by hand or via the Tools/Lego/Setup Multi-Model editor tool).
    /// <see cref="CompositionRoot"/> reads it to drive LoadModel.
    /// </summary>
    public sealed class ModelCatalog : MonoBehaviour
    {
        [Serializable]
        public sealed class Entry
        {
            [Tooltip("Asset config for this model (name, server id, fly-in, board placement).")]
            public LegoModelProfile profile;
            [Tooltip("The model's root GameObject — SetActive(true) for the active model, false for the rest.")]
            public GameObject modelRoot;
            [Tooltip("Parent whose direct children are this model's per-step assembly groups (StepView.stepsRoot). " +
                     "Must be a descendant of modelRoot so toggling the root hides/shows it.")]
            public GameObject stepsRoot;

            [Tooltip("Optional fly-in directions CSV (a TextAsset in the project) for this model. Saving/re-importing " +
                     "it auto-bakes this entry's profile.flyInConfig (per-piece + submodel directions, boundaries " +
                     "resolved from stepsRoot). Leave empty for models whose directions are authored by hand.")]
            public TextAsset flyInCsv;

            [Tooltip("Optional per-step VIEWPOINT-direction source (a TextAsset/CSV in the project) for this model — " +
                     "the authored 35° three-quarter the model rotates to BEFORE each step's fly-in. One token per " +
                     "nav-stop: RightFront / RightRear / LeftFront / LeftRear, optional '+Flip' (a 180° nose-tail " +
                     "roll for from-below builds). Seeded into the viewpoint_direction column of steps_fly_in_*.xlsx " +
                     "and exported here. Leave empty to fall back to the geometric auto-decision (RevealOrientation).")]
            public TextAsset viewpointCsv;
        }

        [SerializeField] private List<Entry> entries = new List<Entry>();
        [Tooltip("Which entry loads at startup (clamped to a valid index).")]
        [SerializeField] private int defaultIndex = 0;

        public int Count => entries?.Count ?? 0;
        public int DefaultIndex => Count == 0 ? 0 : Mathf.Clamp(defaultIndex, 0, Count - 1);
        public Entry Get(int i) => entries != null && i >= 0 && i < entries.Count ? entries[i] : null;

        void OnValidate()
        {
            if (entries == null) return;
            for (int i = 0; i < entries.Count; i++)
            {
                Entry e = entries[i];
                if (e == null || e.modelRoot == null || e.stepsRoot == null) continue;
                if (!e.stepsRoot.transform.IsChildOf(e.modelRoot.transform))
                    Debug.LogWarning(
                        $"[ModelCatalog] Entry {i} ('{(e.profile != null ? e.profile.displayName : "?")}'): " +
                        $"stepsRoot '{e.stepsRoot.name}' is not under modelRoot '{e.modelRoot.name}'. " +
                        "Toggling the root active won't hide/show its steps.", this);
            }
        }
    }
}
