using System;
using System.Collections.Generic;

namespace Lego.Core.Domain
{
    /// <summary>
    /// A hierarchical breadcrumb for the current sub-step: one (Index, Count) level per nesting depth,
    /// TOP-LEVEL FIRST. Level 0 = the top-level step's index among all top-level steps; each deeper level =
    /// a group node's index among its parent's sibling GROUP nodes (i.e. the position within a submodel /
    /// sub-submodel). A flat top-level step has a single level. Pure data, unit-testable — the Presentation
    /// layer formats it (e.g. "Step 69/83 › sub-step 6/7 › sub-sub-step 1/2").
    /// </summary>
    public readonly struct StepPosition
    {
        public readonly struct Level
        {
            public readonly int Index;   // 0-based index among siblings
            public readonly int Count;   // sibling count
            public Level(int index, int count) { Index = index; Count = count; }
        }

        readonly Level[] _levels;

        public StepPosition(Level[] levels) { _levels = levels; }

        /// <summary>Number of nesting levels (1 = flat top-level step, ≥2 = inside a submodel).</summary>
        public int Depth => _levels?.Length ?? 0;

        public Level this[int i] => _levels[i];

        public IReadOnlyList<Level> Levels => _levels ?? Array.Empty<Level>();
    }
}
