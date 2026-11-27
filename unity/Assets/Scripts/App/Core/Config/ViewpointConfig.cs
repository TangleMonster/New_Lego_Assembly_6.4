using System.Collections.Generic;
using UnityEngine;
using Lego.Core.Domain;

namespace Lego.Core.Config
{
    /// <summary>One authored per-step viewpoint, keyed by the step's NODE name in the step hierarchy
    /// (e.g. "step_07", "step_18_02_01"). Baked from the model's viewpoint table (viewpoint_*.txt) by the
    /// editor importer, then hand-tunable in the Inspector: change the quarter/flip and fine-tune the
    /// camera pitch/yaw per step. Tick <see cref="manualOverride"/> to protect an edited entry — the
    /// importer then preserves it verbatim on every re-bake of the txt.</summary>
    [System.Serializable]
    public class ViewpointEntry
    {
        [Tooltip("Step-hierarchy node this viewpoint applies to (a nav-stop: leaf sub-step or slide node).")]
        public string node;

        [Tooltip("Which three-quarter corner faces the user for this step.")]
        public RevealOrientation.Quarter quarter = RevealOrientation.Quarter.RightFront;

        [Tooltip("Roll 180° about the nose-tail axis AFTER the quarter is set (reveal the underside).")]
        public bool flip;

        [Tooltip("Added to the global three-quarter PITCH (default 35°) for THIS step only. " +
                 "Positive = more top-down, negative = more level.")]
        [Range(-35f, 55f)]
        public float pitchOffsetDeg;

        [Tooltip("Added to the global three-quarter YAW/azimuth (default 45°) for THIS step only. " +
                 "The sum is clamped to [0, 90]: 0 = the chosen face dead-on, 90 = the chosen side dead-on.")]
        [Range(-45f, 45f)]
        public float yawOffsetDeg;

        [Tooltip("Protect this entry from the txt importer: a re-bake keeps it EXACTLY as edited here " +
                 "(direction, flip and angle offsets). Unticked entries are refreshed from the txt.")]
        public bool manualOverride;

        // What the LAST bake wrote (hidden bookkeeping). On re-bake, a current quarter/flip differing from
        // these is a HAND EDIT and is kept even without Manual Override; pitch/yaw offsets are never in the
        // txt so they always survive. Only a txt row change for an UNTOUCHED entry updates its values.
        [HideInInspector] public RevealOrientation.Quarter bakedQuarter = RevealOrientation.Quarter.RightFront;
        [HideInInspector] public bool bakedFlip;
    }

    /// <summary>
    /// Per-model authored viewpoints as a ScriptableObject asset — the editable/overridable counterpart of
    /// the raw viewpoint_*.txt (same pattern as <see cref="FlyInConfig"/> vs the fly-in CSV). The txt stays
    /// the bulk-authoring source; this asset is what the runtime reads and where per-step hand tweaks
    /// (quarter, flip, pitch/yaw fine-tuning) live. Assign it on <see cref="LegoModelProfile.viewpointConfig"/>;
    /// when present it wins over ModelCatalog.Entry.viewpointCsv.
    /// </summary>
    [CreateAssetMenu(menuName = "Lego/Viewpoint Config", fileName = "ViewpointConfig")]
    public class ViewpointConfig : ScriptableObject
    {
        [Tooltip("One entry per nav-stop node. Baked from the viewpoint txt; hand-edit + tick Manual " +
                 "Override to protect an entry from re-bakes. A node with no entry falls back to the " +
                 "geometric auto-decision.")]
        public List<ViewpointEntry> entries = new List<ViewpointEntry>();

        Dictionary<string, ViewpointEntry> _map;

        /// <summary>Rebuild the node→entry lookup (call after editing <see cref="entries"/> at runtime;
        /// the getters rebuild lazily so a missed call is safe).</summary>
        public void RebuildMap()
        {
            _map = new Dictionary<string, ViewpointEntry>(entries.Count);
            foreach (ViewpointEntry e in entries)
                if (e != null && !string.IsNullOrEmpty(e.node))
                    _map[e.node] = e;   // last one wins on duplicates
        }

        public bool TryGet(string node, out ViewpointEntry entry)
        {
            if (_map == null || _map.Count != entries.Count) RebuildMap();
            entry = null;
            return !string.IsNullOrEmpty(node) && _map.TryGetValue(node, out entry);
        }
    }
}
