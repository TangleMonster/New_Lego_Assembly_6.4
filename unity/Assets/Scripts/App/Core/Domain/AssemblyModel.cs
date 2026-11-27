using System;
using System.Collections.Generic;

namespace Lego.Core.Domain
{
    /// <summary>
    /// Immutable build structure: the ordered set of piece NAMES present at each step, and the
    /// "new pieces" introduced at each step (children absent from the previous step; all children
    /// at step 0). This is the single home of the "new pieces at step i" rule that several
    /// features need. Pure data + queries — no UnityEngine, no scene, fully unit-testable.
    /// </summary>
    public sealed class AssemblyModel
    {
        readonly IReadOnlyList<IReadOnlyList<string>> _piecesPerStep;
        readonly IReadOnlyList<IReadOnlyList<string>> _newPerStep;

        AssemblyModel(IReadOnlyList<IReadOnlyList<string>> piecesPerStep,
                      IReadOnlyList<IReadOnlyList<string>> newPerStep)
        {
            _piecesPerStep = piecesPerStep;
            _newPerStep = newPerStep;
        }

        public int StepCount => _piecesPerStep.Count;

        /// <summary>All piece names present at <paramref name="step"/> (empty if out of range).</summary>
        public IReadOnlyList<string> PiecesAt(int step) =>
            step < 0 || step >= _piecesPerStep.Count ? Array.Empty<string>() : _piecesPerStep[step];

        /// <summary>Piece names first introduced at <paramref name="step"/> (empty if out of range).</summary>
        public IReadOnlyList<string> NewPieceNamesAt(int step) =>
            step < 0 || step >= _newPerStep.Count ? Array.Empty<string>() : _newPerStep[step];

        /// <summary>
        /// Build the model from each step's child piece NAMES, in hierarchy order. "New" at step i =
        /// names not present at step i-1; step 0 introduces all of its pieces. Mirrors the old
        /// AssemblyStepController.GetNewPiecesAt diff so on-screen ids stay aligned with the server.
        /// </summary>
        public static AssemblyModel FromStepPieceNames(IReadOnlyList<IReadOnlyList<string>> stepPieceNames)
        {
            if (stepPieceNames == null) throw new ArgumentNullException(nameof(stepPieceNames));

            var pieces = new List<IReadOnlyList<string>>(stepPieceNames.Count);
            var news = new List<IReadOnlyList<string>>(stepPieceNames.Count);
            var prev = new HashSet<string>();   // reused across steps (cleared each iter) — no per-step alloc/LINQ

            for (int i = 0; i < stepPieceNames.Count; i++)
            {
                IReadOnlyList<string> cur = stepPieceNames[i] ?? (IReadOnlyList<string>)Array.Empty<string>();
                pieces.Add(cur);

                var newAtStep = new List<string>();   // the output for this step — must persist (stored in news)
                for (int j = 0; j < cur.Count; j++)
                    if (i == 0 || !prev.Contains(cur[j])) newAtStep.Add(cur[j]);
                news.Add(newAtStep);

                prev.Clear();
                for (int j = 0; j < cur.Count; j++) prev.Add(cur[j]);
            }

            return new AssemblyModel(pieces, news);
        }
    }
}
