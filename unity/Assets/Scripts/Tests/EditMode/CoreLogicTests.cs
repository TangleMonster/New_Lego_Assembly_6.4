using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Lego.Core.Domain;

namespace Lego.Core.Tests
{
    /// <summary>
    /// Headless unit tests for the pure Domain kernel — the genuinely tricky logic that used to be
    /// buried in the 1557-line controller. These run with no scene, no server, no headset.
    /// </summary>
    public class CoreLogicTests
    {
        // ─────────────── AssemblyModel: new-piece diff ───────────────

        [Test]
        public void NewPieces_Step0_IsAllPieces()
        {
            var model = AssemblyModel.FromStepPieceNames(new List<IReadOnlyList<string>>
            {
                new[] { "a", "b" },
                new[] { "a", "b", "c" },
            });

            CollectionAssert.AreEquivalent(new[] { "a", "b" }, model.NewPieceNamesAt(0));
        }

        [Test]
        public void NewPieces_LaterStep_IsSetDifferenceFromPrevious()
        {
            var model = AssemblyModel.FromStepPieceNames(new List<IReadOnlyList<string>>
            {
                new[] { "a", "b" },
                new[] { "a", "b", "c", "d" },
            });

            CollectionAssert.AreEquivalent(new[] { "c", "d" }, model.NewPieceNamesAt(1));
        }

        [Test]
        public void NewPieces_OutOfRange_IsEmpty()
        {
            var model = AssemblyModel.FromStepPieceNames(new List<IReadOnlyList<string>> { new[] { "a" } });
            Assert.IsEmpty(model.NewPieceNamesAt(5));
            Assert.IsEmpty(model.NewPieceNamesAt(-1));
        }

        // ─────────────── StepState: navigation + reconcile ───────────────

        [Test]
        public void StepState_Navigation_ClampsAndTracksMovement()
        {
            var s = new StepState(stepCount: 3, startIndex: 0);
            Assert.IsFalse(s.CanPrev);
            Assert.IsFalse(s.TryPrev(out _));            // clamped at 0
            Assert.IsFalse(s.UserHasMoved);

            Assert.IsTrue(s.TryNext(out int i1));
            Assert.AreEqual(1, i1);
            Assert.AreEqual(2, s.ServerStep);            // index + StepOffset
            Assert.IsTrue(s.UserHasMoved);

            Assert.IsTrue(s.TryNext(out _));             // -> index 2 (last)
            Assert.IsFalse(s.CanNext);
            Assert.IsFalse(s.TryNext(out _));            // clamped at last
        }

        [Test]
        public void StepState_JumpToServerStep_IgnoredAfterUserMoves()
        {
            var s = new StepState(stepCount: 5, startIndex: 0);
            Assert.IsTrue(s.TryJumpToServerStep(3));     // index 2
            Assert.AreEqual(2, s.CurrentIndex);

            s.TryNext(out _);                             // user moves -> UserHasMoved = true
            Assert.IsFalse(s.TryJumpToServerStep(1));     // now ignored
            Assert.AreEqual(3, s.CurrentIndex);
        }

        // ─────────────── StepState.Reconfigure: model switch ───────────────

        [Test]
        public void StepState_Reconfigure_ResetsCountIndexAndMovement()
        {
            var s = new StepState(stepCount: 3, startIndex: 0);
            s.TryNext(out _); s.TryNext(out _);          // index 2 (last of 3), UserHasMoved = true
            Assert.IsFalse(s.CanNext);
            Assert.IsTrue(s.UserHasMoved);

            s.Reconfigure(10);                            // switch to a 10-step model

            Assert.AreEqual(0, s.CurrentIndex);          // back to the first step
            Assert.AreEqual(1, s.ServerStep);
            Assert.IsFalse(s.UserHasMoved);              // cleared so the post-switch reconcile can position
            // The new (larger) bound is in effect — navigation now reaches index 9.
            for (int i = 0; i < 9; i++) Assert.IsTrue(s.TryNext(out _), $"TryNext failed at step {i}");
            Assert.AreEqual(9, s.CurrentIndex);
            Assert.IsFalse(s.CanNext);
        }

        [Test]
        public void StepState_Reconfigure_ToSmallerModel_ClampsToNewLastStep()
        {
            var s = new StepState(stepCount: 26, startIndex: 0);
            for (int i = 0; i < 25; i++) s.TryNext(out _);   // index 25 (last of 26)

            s.Reconfigure(4);                            // switch to a 4-step model

            Assert.AreEqual(0, s.CurrentIndex);
            Assert.IsTrue(s.TryJumpToServerStep(4));     // server step 4 -> index 3 (valid in the new model)
            Assert.AreEqual(3, s.CurrentIndex);
            Assert.IsFalse(s.CanNext);                   // index 3 is the last of 4 — cannot over-navigate
        }

        // ─────────────── StepState: SUB-STEP navigation (descend into submodels) ───────────────

        // A 3-top-level model where the middle step is a submodel with 2 sub-steps + its own SLIDE stop:
        //   nav0 -> top0 (flat reveal)
        //   nav1,nav2 -> top1 reveals    nav3 -> top1 SLIDE (attach to body)
        //   nav4 -> top2 (flat reveal)
        static StepState BuildSubStepModel()
        {
            var s = new StepState(0);
            int[] navToTop = { 0, 1, 1, 1, 2 };
            bool[] isAttach = { false, false, false, true, false };
            var positions = new[]
            {
                Pos((0, 3)),            // top-level step 1/3, flat
                Pos((1, 3), (0, 2)),    // step 2/3, sub-step 1/2
                Pos((1, 3), (1, 2)),    // step 2/3, sub-step 2/2
                Pos((1, 3)),            // step 2/3, SLIDE into body
                Pos((2, 3)),            // top-level step 3/3, flat
            };
            s.Reconfigure(navToTop, topLevelCount: 3, positions, isAttach);
            return s;
        }

        static StepPosition Pos(params (int idx, int count)[] levels)
        {
            var arr = new StepPosition.Level[levels.Length];
            for (int i = 0; i < levels.Length; i++) arr[i] = new StepPosition.Level(levels[i].idx, levels[i].count);
            return new StepPosition(arr);
        }

        [Test]
        public void StepState_SubStep_ServerStepChangesOnlyAtTopLevelBoundaries()
        {
            var s = BuildSubStepModel();

            // nav0: flat top-level step 1, next nav stop belongs to a different top-level → boundary.
            Assert.AreEqual(0, s.CurrentIndex);
            Assert.AreEqual(0, s.TopLevelIndex);
            Assert.AreEqual(1, s.ServerStep);
            Assert.IsTrue(s.AtTopLevelBoundary);
            Assert.IsFalse(s.CurrentIsAttach);

            // nav1: first reveal of the submodel — server step advances to 2, NOT a boundary yet.
            s.TryNext(out _);
            Assert.AreEqual(2, s.ServerStep);
            Assert.IsFalse(s.AtTopLevelBoundary);

            // nav2: second reveal — still mid-submodel (the SLIDE stop follows), so NOT a boundary.
            s.TryNext(out _);
            Assert.AreEqual(2, s.ServerStep);
            Assert.IsFalse(s.AtTopLevelBoundary);
            Assert.IsFalse(s.CurrentIsAttach);

            // nav3: the SLIDE/attach stop — same server step, NOW at a boundary (submodel attached).
            s.TryNext(out _);
            Assert.AreEqual(2, s.ServerStep);
            Assert.IsTrue(s.CurrentIsAttach);
            Assert.IsTrue(s.AtTopLevelBoundary);

            // nav4: crosses into top-level step 3.
            s.TryNext(out _);
            Assert.AreEqual(4, s.CurrentIndex);
            Assert.AreEqual(3, s.ServerStep);
            Assert.IsTrue(s.AtTopLevelBoundary);
            Assert.IsFalse(s.CanNext);                   // 5 nav stops total
        }

        [Test]
        public void StepState_SubStep_JumpToServerStep_LandsOnFirstSubStep()
        {
            var s = BuildSubStepModel();
            Assert.IsTrue(s.TryJumpToServerStep(2));     // server step 2 -> FIRST sub-step of that step
            Assert.AreEqual(1, s.CurrentIndex);
            Assert.AreEqual(2, s.ServerStep);
        }

        [Test]
        public void StepState_SubStep_CurrentPositionIsHierarchicalBreadcrumb()
        {
            var s = BuildSubStepModel();
            s.TryNext(out _); s.TryNext(out _);          // sub2 = step 2/3, sub-step 2/2

            StepPosition p = s.CurrentPosition;
            Assert.AreEqual(2, p.Depth);
            Assert.AreEqual(1, p[0].Index); Assert.AreEqual(3, p[0].Count);   // top-level 2/3
            Assert.AreEqual(1, p[1].Index); Assert.AreEqual(2, p[1].Count);   // sub-step 2/2
        }

        [Test]
        public void StepState_FlatReconfigure_PositionIsSingleLevel()
        {
            var s = new StepState(0);
            s.Reconfigure(5);                            // identity (flat) model
            Assert.AreEqual(1, s.CurrentPosition.Depth);
            Assert.AreEqual(0, s.CurrentPosition[0].Index);
            Assert.AreEqual(5, s.CurrentPosition[0].Count);
            Assert.IsTrue(s.AtTopLevelBoundary);         // every flat step is its own boundary
        }

        [Test]
        public void AssemblyModel_RebuiltFromDifferentHierarchy_HasNewCountAndDiff()
        {
            var easy = AssemblyModel.FromStepPieceNames(new List<IReadOnlyList<string>>
            {
                new[] { "a" },
                new[] { "a", "b" },
            });
            Assert.AreEqual(2, easy.StepCount);

            // A switch rebuilds the model from the new model's hierarchy — independent of the old one.
            var hard = AssemblyModel.FromStepPieceNames(new List<IReadOnlyList<string>>
            {
                new[] { "x", "y" },
                new[] { "x", "y", "z" },
                new[] { "x", "y", "z", "w" },
            });
            Assert.AreEqual(3, hard.StepCount);
            CollectionAssert.AreEquivalent(new[] { "x", "y" }, hard.NewPieceNamesAt(0));
            CollectionAssert.AreEquivalent(new[] { "z" }, hard.NewPieceNamesAt(1));
            CollectionAssert.AreEquivalent(new[] { "w" }, hard.NewPieceNamesAt(2));
        }

        // ─────────────── AssemblyActionParser: routing rules ───────────────

        [Test]
        public void Parser_WrongPieces_TakePrecedence_EvenWhenIncomplete()
        {
            var msg = new BackendMessageContent
            {
                MessageType = "current step",
                IsComplete = false,
                WrongPieces = new[] { new WrongPieceData { PieceId = 0, PieceName = "x" } }
            };
            Assert.AreEqual(AssemblyActionType.WrongPieces, AssemblyActionParser.Parse(msg).Type);
        }

        [Test]
        public void Parser_NotComplete_IsNone()
        {
            var msg = new BackendMessageContent { MessageType = "next", IsComplete = false };
            Assert.AreEqual(AssemblyActionType.None, AssemblyActionParser.Parse(msg).Type);
        }

        [Test]
        public void Parser_RoutesKnownTypes()
        {
            Assert.AreEqual(AssemblyActionType.Next,
                AssemblyActionParser.Parse(new BackendMessageContent { MessageType = "check", IsComplete = true }).Type);
            Assert.AreEqual(AssemblyActionType.Next,
                AssemblyActionParser.Parse(new BackendMessageContent { MessageType = "next", IsComplete = true }).Type);
            Assert.AreEqual(AssemblyActionType.PlacementAllCorrect,
                AssemblyActionParser.Parse(new BackendMessageContent { MessageType = "placement", IsComplete = true }).Type);
            Assert.AreEqual(AssemblyActionType.ZoomIn,
                AssemblyActionParser.Parse(new BackendMessageContent { MessageType = "zoom in", IsComplete = true }).Type);
        }

        [Test]
        public void Parser_UnknownType_DefaultsToHighlight()
        {
            var msg = new BackendMessageContent { MessageType = "current step", IsComplete = true };
            Assert.AreEqual(AssemblyActionType.HighlightCurrent, AssemblyActionParser.Parse(msg).Type);
        }

        // ─────────────── PlacementMath: displaced pose ───────────────

        [Test]
        public void PlacementMath_ZeroRotation_IsPureTranslation()
        {
            Vector3 home = new Vector3(1, 2, 3);
            Vector3 correct = new Vector3(1, 2, 3);
            Vector3 wrong = new Vector3(4, 2, 3);

            PlacementMath.ComputeDisplacedPose(home, Quaternion.identity, correct, wrong, 0, Vector3.forward,
                out Vector3 displacedPos, out Quaternion displacedRot);

            Assert.That(Vector3.Distance(displacedPos, home + (wrong - correct)), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(displacedRot, Quaternion.identity), Is.LessThan(1e-3f));
        }

        [Test]
        public void PlacementMath_RotationPivotsAboutCentroid()
        {
            // A piece whose home == centroid only rotates in place: displaced position stays at the centroid.
            Vector3 centroid = new Vector3(5, 0, 0);
            PlacementMath.ComputeDisplacedPose(centroid, Quaternion.identity, centroid, centroid, 90, Vector3.forward,
                out Vector3 displacedPos, out _);

            Assert.That(Vector3.Distance(displacedPos, centroid), Is.LessThan(1e-4f));
        }

        [Test]
        public void PlacementMath_SnapQuarterTurn_Normalizes()
        {
            Assert.AreEqual(90, PlacementMath.SnapQuarterTurn(87));
            Assert.AreEqual(0, PlacementMath.SnapQuarterTurn(-2));
            Assert.AreEqual(270, PlacementMath.SnapQuarterTurn(-90));
            Assert.AreEqual(0, PlacementMath.SnapQuarterTurn(360));
        }

        // ─────────────── RevealOrientation: three-quarter view choice + target pose ───────────────

        // Easy-car convention: nose = +Y, right = +X, roof = +Z.
        static readonly RevealOrientation.AxisMap EasyAxes =
            new RevealOrientation.AxisMap(new Vector3(0, 1, 0), new Vector3(1, 0, 0), new Vector3(0, 0, 1));

        static RevealOrientation.Choice Choose(params Vector3[] pieces) =>
            RevealOrientation.Choose(pieces, Vector3.zero, EasyAxes, lateralTol: 5f, verticalTol: 5f);

        [Test]
        public void Reveal_SymmetricFront_ViewsFromRightFront()
        {
            // Pieces straddle the centreline (±50 on X) and sit toward the nose (+Y) ⇒ symmetric, front-biased.
            var c = Choose(new Vector3(50, 30, 0), new Vector3(-50, 30, 0));
            Assert.AreEqual(RevealOrientation.Quarter.RightFront, c.quarter);
            Assert.IsFalse(c.flipBottomUp);
        }

        [Test]
        public void Reveal_SymmetricBack_ViewsFromRightRear()
        {
            var c = Choose(new Vector3(50, -30, 0), new Vector3(-50, -30, 0));
            Assert.AreEqual(RevealOrientation.Quarter.RightRear, c.quarter);
        }

        [Test]
        public void Reveal_LeftOnly_BringsLeftSideToFront()
        {
            // Both pieces on the left (-X) ⇒ populated side toward the viewer = left-front.
            var c = Choose(new Vector3(-50, 10, 0), new Vector3(-40, -5, 0));
            Assert.AreEqual(RevealOrientation.Quarter.LeftFront, c.quarter);
        }

        [Test]
        public void Reveal_RightOnly_BringsRightSideToFront()
        {
            var c = Choose(new Vector3(50, 10, 0), new Vector3(40, 5, 0));
            Assert.AreEqual(RevealOrientation.Quarter.RightFront, c.quarter);
        }

        [Test]
        public void Reveal_FromBelow_SetsFlip()
        {
            // Pieces well BELOW the body centroid (−Z roof axis ⇒ underside build) ⇒ flip; still symmetric+front.
            var c = Choose(new Vector3(50, 0, -40), new Vector3(-50, 0, -40));
            Assert.IsTrue(c.flipBottomUp);
            Assert.AreEqual(RevealOrientation.Quarter.RightFront, c.quarter);
        }

        [Test]
        public void Reveal_PieceLandingOnTop_DoesNotFlip()
        {
            // The COMMON case: a piece landing ABOVE the body must NOT be treated as a from-below build.
            var c = Choose(new Vector3(50, 0, 40), new Vector3(-50, 0, 40));
            Assert.IsFalse(c.flipBottomUp);
        }

        [Test]
        public void Reveal_BottomUpFlipDisabled_NeverFlips()
        {
            var pieces = new[] { new Vector3(50, 0, -40), new Vector3(-50, 0, -40) };
            var c = RevealOrientation.Choose(pieces, Vector3.zero, EasyAxes, 5f, 5f, allowBottomUpFlip: false);
            Assert.IsFalse(c.flipBottomUp);
        }

        [Test]
        public void Reveal_TargetRotation_AlignsChosenFaceWithHeadset()
        {
            // With pitch=0,yaw=0 the "toward-camera" local direction IS the nose (+Y), so the target rotation
            // must map the model's nose onto the world direction to the headset.
            var choice = new RevealOrientation.Choice(RevealOrientation.Quarter.RightFront, false);
            Vector3 camDir = new Vector3(0.3f, 0.2f, 1f);
            Quaternion R = RevealOrientation.TargetWorldRotation(choice, EasyAxes, camDir, Vector3.up, 0f, 0f);

            Vector3 noseWorld = R * EasyAxes.front.normalized;
            Assert.That(Vector3.Angle(noseWorld, camDir.normalized), Is.LessThan(0.5f));
        }

        [Test]
        public void Reveal_BottomUpFlip_KeepsNoseHeading_FlipsRoof()
        {
            var camDir = new Vector3(0.3f, 0.2f, 1f);
            var noFlip = new RevealOrientation.Choice(RevealOrientation.Quarter.RightFront, false);
            var flip   = new RevealOrientation.Choice(RevealOrientation.Quarter.RightFront, true);

            Quaternion Rn = RevealOrientation.TargetWorldRotation(noFlip, EasyAxes, camDir, Vector3.up, 35f, 45f);
            Quaternion Rf = RevealOrientation.TargetWorldRotation(flip,   EasyAxes, camDir, Vector3.up, 35f, 45f);

            // Nose heading unchanged by the 180° nose-tail roll; roof flips ~180°.
            Assert.That(Vector3.Angle(Rn * EasyAxes.front, Rf * EasyAxes.front), Is.LessThan(0.5f));
            Assert.That(Vector3.Angle(Rn * EasyAxes.up,    Rf * EasyAxes.up),    Is.GreaterThan(179f));
        }

        // ─────────────── ExplodedLayout: exploded-view spread + gap enforcement ───────────────

        static ExplodedLayout.Box Cube(float x, float y, float z, float half = 0.5f) =>
            new ExplodedLayout.Box(new Vector3(x, y, z), Vector3.one * half);

        static void AssertAllSeparated(IReadOnlyList<ExplodedLayout.Box> boxes, Vector3[] offsets, float gap)
        {
            for (int i = 0; i < boxes.Count; i++)
                for (int j = i + 1; j < boxes.Count; j++)
                    Assert.IsTrue(ExplodedLayout.Separated(boxes[i], offsets[i], boxes[j], offsets[j], gap),
                                  $"pieces {i} and {j} still closer than the gap");
        }

        [Test]
        public void Exploded_EmptyAndSingle_NeverMove()
        {
            Assert.IsEmpty(ExplodedLayout.ComputeOffsets(new List<ExplodedLayout.Box>(), 2f, 0.1f));
            Vector3[] one = ExplodedLayout.ComputeOffsets(new List<ExplodedLayout.Box> { Cube(3, 1, 2) }, 2f, 0.1f);
            Assert.AreEqual(Vector3.zero, one[0]);
        }

        [Test]
        public void Exploded_RadialSpread_ScalesAboutUnionCentre()
        {
            // Two well-separated cubes: no gap work needed, so the result is the pure radial phase.
            var boxes = new List<ExplodedLayout.Box> { Cube(-5, 0, 0), Cube(5, 0, 0) };
            Vector3[] off = ExplodedLayout.ComputeOffsets(boxes, 2f, 0.1f);

            // Centre is the origin; spread 2 doubles each centre distance → offset = the centre itself.
            Assert.That((off[0] - new Vector3(-5, 0, 0)).magnitude, Is.LessThan(1e-4f));
            Assert.That((off[1] - new Vector3(5, 0, 0)).magnitude, Is.LessThan(1e-4f));
        }

        [Test]
        public void Exploded_StackedPieces_ComeApartWithGap()
        {
            // A vertical stack of touching bricks with NO radial spread (1.0) — only the gap phase
            // can separate them. This is the stacked/nested case that motivates phase 2.
            const float gap = 0.25f;
            var boxes = new List<ExplodedLayout.Box>
            {
                Cube(0, 0.0f, 0), Cube(0, 1.0f, 0), Cube(0, 2.0f, 0), Cube(0, 3.0f, 0),
            };
            Vector3[] off = ExplodedLayout.ComputeOffsets(boxes, 1.0f, gap);
            AssertAllSeparated(boxes, off, gap - 1e-4f);
        }

        [Test]
        public void Exploded_CoincidentCentres_StillSeparateDeterministically()
        {
            const float gap = 0.1f;
            var boxes = new List<ExplodedLayout.Box> { Cube(0, 0, 0), Cube(0, 0, 0), Cube(0, 0, 0) };
            Vector3[] a = ExplodedLayout.ComputeOffsets(boxes, 2f, gap);
            Vector3[] b = ExplodedLayout.ComputeOffsets(boxes, 2f, gap);

            AssertAllSeparated(boxes, a, gap - 1e-4f);
            for (int i = 0; i < a.Length; i++)
                Assert.AreEqual(a[i], b[i], "layout must be deterministic (no randomness)");
        }

        [Test]
        public void Exploded_DenseCluster_AllPairsClearTheGap()
        {
            // A 3×3×3 block of touching unit cubes, spread low enough (1.1) that the radial phase
            // alone cannot clear the gap — every neighbour pair needs phase-2 separation.
            const float gap = 0.2f;
            var boxes = new List<ExplodedLayout.Box>();
            for (int x = 0; x < 3; x++)
                for (int y = 0; y < 3; y++)
                    for (int z = 0; z < 3; z++)
                        boxes.Add(Cube(x, y, z));

            Vector3[] off = ExplodedLayout.ComputeOffsets(boxes, 1.1f, gap);
            AssertAllSeparated(boxes, off, gap - 1e-4f);
        }
    }
}
