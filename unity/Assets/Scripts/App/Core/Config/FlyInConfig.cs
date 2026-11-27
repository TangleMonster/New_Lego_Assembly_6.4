using System.Collections.Generic;
using UnityEngine;

namespace Lego.Core.Config
{
    /// <summary>Side a piece flies in from (step-local). Serialized as int — keep the order stable.
    /// <see cref="None"/> = no fly-in: the piece/submodel appears directly at its end position
    /// (zero offset, table token "no"/"none").</summary>
    public enum FlyInDirection { Top = 0, Bottom = 1, Left = 2, Right = 3, Front = 4, Back = 5, Custom = 6, None = 7 }

    /// <summary>One per-piece fly-in override, keyed by piece NAME (as in the step hierarchy /
    /// coordinates.json). A piece not listed uses the config's global default.</summary>
    [System.Serializable]
    public class FlyInPieceOverride
    {
        public string pieceName;
        [Tooltip("Hand-edited: the CSV importer preserves this entry VERBATIM on re-import (even if the " +
                 "piece's CSV row changes or disappears). Untick to let the CSV refresh it again.")]
        public bool manualOverride = false;
        public FlyInDirection direction = FlyInDirection.Top;
        [Tooltip("Step-local direction used ONLY when Direction == Custom. Need not be normalized.")]
        public Vector3 customDirection = Vector3.up;
        [Tooltip("Per-piece travel distance in step-local units. Leave <= 0 to use the global Default Distance.")]
        public float distance = 0f;

        // What the LAST bake wrote (hidden bookkeeping): a current direction differing from this is a HAND
        // EDIT and survives a re-bake even without Manual Override; customDirection/distance are never in
        // the CSV so they always survive.
        [HideInInspector] public FlyInDirection bakedDirection = FlyInDirection.Top;
    }

    /// <summary>Per-submodel override of the global <see cref="FlyInConfig.autoPlaySlide"/> toggle.</summary>
    public enum AutoSlideMode { Global = 0, On = 1, Off = 2 }

    /// <summary>Per-submodel override of the global <see cref="FlyInConfig.parallelSiblingSubmodels"/> toggle —
    /// whether sibling submodels attaching in the SAME combined slide stop move together or one after another.</summary>
    public enum SiblingSlideMode { Global = 0, Together = 1, Sequential = 2 }

    /// <summary>One submodel/sub-submodel fly-in override, keyed by the GROUP NODE name in the step
    /// hierarchy (e.g. "step_17", "step_69_06", "step_74_11"). Gives the direction the assembled
    /// (sub-)submodel travels FROM its external staging position INTO its parent. A group not listed
    /// uses the config's default direction at its <see cref="FlyInConfig.stagingDistance"/>.</summary>
    [System.Serializable]
    public class FlyInSubmodelEntry
    {
        public string groupName;
        [Tooltip("Hand-edited: the CSV importer preserves this entry VERBATIM on re-import (even if the " +
                 "group leaves the scene hierarchy). Untick to let the CSV refresh it again.")]
        public bool manualOverride = false;
        [Tooltip("Auto-play THIS submodel's slide stop: Global = follow the config's Auto Play Slide toggle; " +
                 "On/Off = per-submodel override. (Survives CSV re-import.)")]
        public AutoSlideMode autoSlide = AutoSlideMode.Global;
        [Tooltip("When THIS submodel attaches in a combined slide stop with its siblings: Global = follow the " +
                 "config's Parallel Sibling Submodels toggle; Together = simultaneously; Sequential = one after " +
                 "another (Submodel Slide Stagger). Any sibling set to Sequential makes the whole stop " +
                 "sequential. (Survives CSV re-import.)")]
        public SiblingSlideMode siblingSlide = SiblingSlideMode.Global;
        [Tooltip("Build THIS submodel IN LOCKSTEP with its siblings (symmetric left/right assemblies): the k-th " +
                 "build sub-steps of every sibling merge into ONE nav stop — one advance reveals both sides at " +
                 "their own staging spots simultaneously; a sibling that runs out of sub-steps waits, and the " +
                 "combined slide comes only after ALL siblings are fully built. Tick it on EVERY sibling under " +
                 "the same parent — ignored unless all are ticked (or any nests a deeper submodel). " +
                 "(Survives CSV re-import.)")]
        public bool lockstepSiblings = false;
        [Tooltip("Build THIS submodel FLIPPED at its staging spot: while its sub-steps assemble, the whole " +
                 "sub-assembly is rotated 180° about Flip Axis through its own center; its slide stop first " +
                 "rotates it back upright, THEN slides it into the body — like flipping a real sub-build over " +
                 "before attaching. Unsupported (ignored, warned) when the submodel nests a deeper submodel. " +
                 "(Survives CSV re-import.)")]
        public bool buildFlipped = false;
        [Tooltip("Step-local axis the flipped sub-assembly rotates 180° about (RAW Unity axes, like Custom " +
                 "Direction — no physical-frame conversion). Custom uses this entry's Custom Direction vector.")]
        public FlyInDirection flipAxis = FlyInDirection.Front;
        public FlyInDirection direction = FlyInDirection.Top;
        [Tooltip("Step-local direction used ONLY when Direction == Custom. Need not be normalized.")]
        public Vector3 customDirection = Vector3.up;
        [Tooltip("Staging distance (step-local units) for THIS group. Leave <= 0 to use the global Staging Distance.")]
        public float distance = 0f;

        // What the LAST bake wrote (hidden bookkeeping): a current direction differing from this is a HAND
        // EDIT and survives a re-bake even without Manual Override; every other field here is never in the
        // CSV so it always survives.
        [HideInInspector] public FlyInDirection bakedDirection = FlyInDirection.Top;
    }

    /// <summary>A piece that is only PARTIALLY inserted at its own reveal — it rests `direction × distance`
    /// (step-local) OUT of its final pose — and seats fully (animated) once the nav stop of
    /// <see cref="seatAfterNode"/> completes. Navigating past that stop snaps it seated; navigating back
    /// before it restores the partial pose.</summary>
    [System.Serializable]
    public class PartialInsertEntry
    {
        [Tooltip("Piece NAME (as in the step hierarchy).")]
        public string pieceName;
        [Tooltip("Scene NODE whose nav stop completes the insert (e.g. \"step_13_01\" or \"step_13\"). When " +
                 "that stop's animation lands, this piece animates from its partial pose into its final pose.")]
        public string seatAfterNode;
        [Tooltip("Direction the piece sticks OUT of its final pose while partially inserted. RAW Unity " +
                 "step-local axes (like Custom Direction — hand-authored, NO physical-frame conversion: on the " +
                 "hard car physical LEFT = Unity Right).")]
        public FlyInDirection direction = FlyInDirection.Top;
        [Tooltip("Step-local direction used ONLY when Direction == Custom. Need not be normalized.")]
        public Vector3 customDirection = Vector3.up;
        [Tooltip("How far out of the final pose it rests (step-local units).")]
        public float distance = 10f;

        /// <summary>The step-local partial offset (direction × distance).</summary>
        public Vector3 Offset => FlyInConfig.DirectionToVector(direction, customDirection) * distance;
    }

    /// <summary>Resolves a per-piece step-local fly-in start offset. Implemented by <see cref="FlyInConfig"/>
    /// so the runtime animation never depends on the editor auto-detect tool, and both share one direction
    /// semantic.</summary>
    public interface IFlyInDirectionProvider
    {
        Vector3 ResolveOffset(string pieceName);

        /// <summary>The step-local STAGING offset for a submodel/sub-submodel group — the vector from its
        /// final body position to the external location it assembles at. <paramref name="depth"/> is 1 for a
        /// top-level submodel, 2 for a sub-submodel, etc. (used only to scale the distance).</summary>
        Vector3 ResolveGroupOffset(string groupName, int depth);
    }

    /// <summary>
    /// Designer-tunable fly-in configuration as a ScriptableObject asset (replaces the controller's
    /// Fly-In header block). Survives a model re-import because overrides are keyed by name, not scene
    /// refs, and is the write-target of the editor auto-detect tool.
    /// </summary>
    [CreateAssetMenu(menuName = "Lego/Fly-In Config", fileName = "FlyInConfig")]
    public class FlyInConfig : ScriptableObject, IFlyInDirectionProvider
    {
        [Tooltip("Animate each step's new pieces flying into place when advancing.")]
        public bool enableFlyIn = true;

        [Tooltip("Global DEFAULT direction for any piece not listed in Overrides.")]
        public FlyInDirection defaultDirection = FlyInDirection.Top;

        [Tooltip("Default distance (step-local units) each piece travels in.")]
        public float defaultDistance = 20f;

        [Tooltip("Seconds for a single piece's fly-in.")]
        public float duration = 0.5f;

        [Tooltip("Seconds of delay between consecutive pieces (0 = all together).")]
        public float stagger = 1f;

        [Tooltip("Seconds the new pieces HOVER at their fly-in start offsets when ENTERING a step, before " +
                 "the entry motion begins (advancing navigation only — flat fly-ins and submodel staging; " +
                 "replay has its own hold, slides are unaffected). Gives the participant a beat to notice " +
                 "the new pieces before they move. 0 = fly immediately.")]
        public float entryDelay = 0.5f;

        [Tooltip("Per-piece direction overrides, keyed by piece NAME.")]
        public List<FlyInPieceOverride> overrides = new List<FlyInPieceOverride>();

        [Header("Submodel fly-in")]
        [Tooltip("Default staging distance (step-local units) a submodel travels from its external assembly " +
                 "spot into the body. Make this larger than the model's extent so submodels assemble clearly outside.")]
        public float stagingDistance = 150f;

        [Tooltip("Multiplies the staging distance once per nesting level (depth 1 = submodel, 2 = sub-submodel). " +
                 "Keeps deeper sub-submodels from overlapping their parent's staging area. 1 = same distance at every depth.")]
        public float stagingDistancePerDepthScale = 1f;

        [Tooltip("Seconds for one piece flying into the submodel's external assembly (per-piece phase).")]
        public float submodelLeafDuration = 0.35f;

        [Tooltip("Seconds of delay between consecutive pieces while assembling a submodel externally.")]
        public float submodelLeafStagger = 0.06f;

        [Tooltip("Seconds for an assembled (sub-)submodel to slide rigidly into its parent.")]
        public float rigidSlideDuration = 0.45f;

        [Tooltip("When several sibling submodels of one node attach in a single combined slide stop, the delay " +
                 "between consecutive submodels sliding in (0 = all together). Ignored when Parallel Sibling " +
                 "Submodels is on. Gives the 'one after another' sequence, like a flat step's staggered pieces.")]
        public float submodelSlideStagger = 0.2f;

        [Tooltip("Slide sibling submodels (e.g. left/right) into the body AT THE SAME TIME in the combined attach " +
                 "stop, rather than one after another (Submodel Slide Stagger). Off = staggered sequence. " +
                 "Each submodel entry can override this via its Sibling Slide field (Global/Together/Sequential).")]
        public bool parallelSiblingSubmodels = false;

        [Tooltip("AUTO-PLAY the slide/attach stop: when a forward fly-in finishes and the NEXT nav stop is a " +
                 "slide, advance into it automatically (after Auto Play Slide Delay) — no manual swipe needed. " +
                 "Chains through consecutive slide stops. Off = every slide waits for a manual advance. " +
                 "Each submodel entry can override this via its Auto Slide field (Global/On/Off).")]
        public bool autoPlaySlide = false;

        [Tooltip("Seconds between a fly-in landing and the automatic advance into the following slide stop " +
                 "(Auto Play Slide only).")]
        public float autoPlaySlideDelay = 0.5f;

        [Tooltip("Per-group submodel staging overrides, keyed by the GROUP NODE name (e.g. \"step_17\", \"step_69_06\").")]
        public List<FlyInSubmodelEntry> submodels = new List<FlyInSubmodelEntry>();

        [Header("Partial inserts (multi-stage placement)")]
        [Tooltip("Pieces that are only PARTIALLY inserted at their own reveal and seat fully once a LATER " +
                 "step completes — e.g. an axle pushed halfway at step 12, seated after step 13. Hand-authored; " +
                 "the CSV importer never touches this list.")]
        public List<PartialInsertEntry> partialInserts = new List<PartialInsertEntry>();

        Dictionary<string, FlyInPieceOverride> _map;
        Dictionary<string, FlyInSubmodelEntry> _groupMap;
        readonly HashSet<string> _warnedGroups = new HashSet<string>();

        void OnEnable() => RebuildMap();

        /// <summary>(Re)builds the name → override lookups. Call after editing the lists at runtime.</summary>
        public void RebuildMap()
        {
            _map = new Dictionary<string, FlyInPieceOverride>();
            if (overrides != null)
                foreach (FlyInPieceOverride ov in overrides)
                    if (ov != null && !string.IsNullOrEmpty(ov.pieceName))
                        _map[ov.pieceName] = ov;   // last entry wins on a duplicate name

            _groupMap = new Dictionary<string, FlyInSubmodelEntry>();
            if (submodels != null)
                foreach (FlyInSubmodelEntry s in submodels)
                    if (s != null && !string.IsNullOrEmpty(s.groupName))
                        _groupMap[s.groupName] = s;

            _warnedGroups.Clear();
        }

        /// <summary>The step-local start offset (direction * distance) for one piece — its override if it
        /// has one, otherwise the global default.</summary>
        public Vector3 ResolveOffset(string pieceName)
        {
            if (_map == null) RebuildMap();

            FlyInDirection dir = defaultDirection;
            Vector3 custom = Vector3.up;
            float dist = defaultDistance;

            if (!string.IsNullOrEmpty(pieceName) && _map.TryGetValue(pieceName, out FlyInPieceOverride ov) && ov != null)
            {
                dir = ov.direction;
                custom = ov.customDirection;
                if (ov.distance > 0f) dist = ov.distance;
            }

            return DirectionToVector(dir, custom) * dist;
        }

        /// <summary>The step-local STAGING offset for a submodel group — direction * (staging distance scaled by
        /// depth). A group with no entry uses the default direction at the global staging distance and warns once.</summary>
        public Vector3 ResolveGroupOffset(string groupName, int depth)
        {
            if (_groupMap == null) RebuildMap();

            FlyInDirection dir = defaultDirection;
            Vector3 custom = Vector3.up;
            float dist = stagingDistance;

            if (!string.IsNullOrEmpty(groupName) && _groupMap.TryGetValue(groupName, out FlyInSubmodelEntry s) && s != null)
            {
                dir = s.direction;
                custom = s.customDirection;
                if (s.distance > 0f) dist = s.distance;
            }
            else if (!string.IsNullOrEmpty(groupName) && _warnedGroups.Add(groupName))
            {
                Debug.LogWarning($"[FlyInConfig] No submodel entry for group '{groupName}' — using default " +
                                 $"direction {defaultDirection} at staging distance {stagingDistance}. Import/author one.");
            }

            float scale = Mathf.Pow(Mathf.Max(0.0001f, stagingDistancePerDepthScale), Mathf.Max(0, depth - 1));
            return DirectionToVector(dir, custom) * (dist * scale);
        }

        /// <summary>Whether <paramref name="groupName"/> builds FLIPPED at staging; when true,
        /// <paramref name="axisStep"/> is the step-local 180° rotation axis (normalized-able, raw Unity).</summary>
        public bool TryGetFlip(string groupName, out Vector3 axisStep)
        {
            if (_groupMap == null) RebuildMap();
            if (!string.IsNullOrEmpty(groupName) && _groupMap.TryGetValue(groupName, out FlyInSubmodelEntry s)
                && s != null && s.buildFlipped)
            {
                axisStep = DirectionToVector(s.flipAxis, s.customDirection);
                return true;
            }
            axisStep = Vector3.forward;
            return false;
        }

        /// <summary>The per-entry sibling-slide override of <paramref name="groupName"/> (Global for an
        /// unlisted group). The caller combines the modes of every boundary sharing one combined stop.</summary>
        public SiblingSlideMode SiblingSlideModeOf(string groupName)
        {
            if (_groupMap == null) RebuildMap();
            return !string.IsNullOrEmpty(groupName) && _groupMap.TryGetValue(groupName, out FlyInSubmodelEntry s) && s != null
                ? s.siblingSlide : SiblingSlideMode.Global;
        }

        /// <summary>Whether the slide stop of <paramref name="groupName"/> auto-plays: the entry's
        /// <see cref="FlyInSubmodelEntry.autoSlide"/> when it is On/Off, else the global
        /// <see cref="autoPlaySlide"/> (also the answer for an unlisted group).</summary>
        public bool AutoSlideEnabled(string groupName)
        {
            if (_groupMap == null) RebuildMap();
            if (!string.IsNullOrEmpty(groupName) && _groupMap.TryGetValue(groupName, out FlyInSubmodelEntry s)
                && s != null && s.autoSlide != AutoSlideMode.Global)
                return s.autoSlide == AutoSlideMode.On;
            return autoPlaySlide;
        }

        /// <summary>Maps a <see cref="FlyInDirection"/> (step-local) to a unit offset vector.</summary>
        public static Vector3 DirectionToVector(FlyInDirection dir, Vector3 custom)
        {
            switch (dir)
            {
                case FlyInDirection.Bottom: return Vector3.down;
                case FlyInDirection.Left:   return Vector3.left;
                case FlyInDirection.Right:  return Vector3.right;
                case FlyInDirection.Front:  return Vector3.forward;
                case FlyInDirection.Back:   return Vector3.back;
                case FlyInDirection.Custom: return custom.sqrMagnitude > 1e-6f ? custom.normalized : Vector3.up;
                case FlyInDirection.None:   return Vector3.zero;   // no fly-in — appear at the end position
                default:                    return Vector3.up;   // Top
            }
        }
    }
}
