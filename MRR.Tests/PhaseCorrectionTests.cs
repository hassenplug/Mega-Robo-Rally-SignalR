using MRR.Devices;

namespace MRR.Tests;

/// <summary>
/// PhaseCorrection.PlanFor: what the once-per-phase correction does with one seam reading, and
/// PhaseFrames.RobotAhead. Pure decisions; nothing here moves a robot.
/// </summary>
public class PhaseCorrectionTests
{
    // Forward nudges are switched off by default; these tests cover them switched on, except where noted.
    public PhaseCorrectionTests() => PhaseCorrection.ForwardEnabled = true;

    // A reading with this heading error and sideways offset, camera 46 mm up.
    private static SeamAnalysis Reading(double yawDeg, double sideMm, bool trusted = true) => new()
    {
        HasVanishingPoint = true,
        VanishingX = 0.5 + yawDeg * SeamDetector.VanishingShiftPerDeg,
        VanishingY = 0.2,
        LeftSlope = -(SeamDetector.SquareMm / 2 + sideMm) / 46,
        RightSlope = (SeamDetector.SquareMm / 2 - sideMm) / 46,
        Trusted = trusted,
        Verdict = trusted ? "trusted" : "unstable (the two samplings differ)",
    };

    private static CameraCalibration.Offset Offset(double yawDeg, double sideMm, double? aheadMm = null) =>
        new(yawDeg, sideMm, 3, DateTime.Now, aheadMm);

    private static SeamAnalysis WithAhead(SeamAnalysis reading, double aheadMm) => reading with { AheadMm = aheadMm };

    [Fact]
    public void UntrustedReading_DoesNothing()
    {
        var plan = PhaseCorrection.PlanFor(Reading(1, 12, trusted: false), Offset(0, 0), robotAhead: false);
        Assert.True(plan.IsNone);
        Assert.StartsWith("unstable", plan.Reason);
    }

    [Fact]
    public void RobotAhead_DoesNothingEvenWhenTrusted()
    {
        var plan = PhaseCorrection.PlanFor(Reading(1, 12), Offset(0, 0), robotAhead: true);
        Assert.True(plan.IsNone);
    }

    [Theory]
    [InlineData(4.9)]
    [InlineData(-4.5)]
    public void SmallOffsets_AreLeftAlone(double side)
    {
        Assert.Equal(0, PhaseCorrection.PlanFor(Reading(0, side), null, false).NudgeMm);
    }

    [Theory]
    [InlineData(10, -10)]   // 10 mm right of center: all of it, to the left
    [InlineData(-10, 10)]
    [InlineData(-8, 8)]
    [InlineData(5.2, -5)]
    [InlineData(-6.4, 6)]
    [InlineData(20, -20)]
    public void Offsets5To20Mm_AreNudgedBack(double side, int nudge)
    {
        Assert.Equal(nudge, PhaseCorrection.PlanFor(Reading(0, side), null, false).NudgeMm);
    }

    [Fact]
    public void ReadingsOver20Mm_AreLeftForTheGm()
    {
        var plan = PhaseCorrection.PlanFor(Reading(0, 26), null, false);
        Assert.Equal(0, plan.NudgeMm);
        Assert.Contains("left for the GM", plan.Reason);
    }

    [Fact]
    public void Heading_IsOnlyUsedWithACameraCalibration()
    {
        Assert.Null(PhaseCorrection.PlanFor(Reading(2.5, 0), null, false).HeadingCorrectionDeg);
        var plan = PhaseCorrection.PlanFor(Reading(2.5, 0), Offset(-1.5, 0), false);
        Assert.Equal(4.0, plan.HeadingCorrectionDeg!.Value, 6);   // the camera reads 1.5 degrees left of the robot
    }

    [Fact]
    public void CalibrationOffset_IsSubtractedFromSideways()
    {
        // 8 mm by the camera, but this camera reads 4 mm right of where the robot really is: 4 mm, left alone.
        var plan = PhaseCorrection.PlanFor(Reading(0, 8), Offset(0, 4), false);
        Assert.Equal(0, plan.NudgeMm);
        Assert.Equal(4.0, plan.SideMm!.Value, 6);
    }

    [Fact]
    public void UnbelievableHeading_DoesNothing()
    {
        Assert.True(PhaseCorrection.PlanFor(Reading(12, 12), Offset(0, 0), false).IsNone);
    }

    [Theory]
    [InlineData(113, 10)]    // 10 mm further back than when calibrated: forward
    [InlineData(93, -10)]    // 10 mm too far forward: back
    [InlineData(107, 0)]     // within 5 mm
    [InlineData(130, 0)]     // over 20 mm: left for the GM
    public void Forward_IsCorrectedAgainstTheCalibratedDistance(double ahead, int nudge)
    {
        var plan = PhaseCorrection.PlanFor(WithAhead(Reading(0, 0), ahead), Offset(0, 0, aheadMm: 103), false);
        Assert.Equal(nudge, plan.ForwardNudgeMm);
        Assert.Equal(0, plan.NudgeMm);
        Assert.Equal(ahead - 103, plan.ForwardMm!.Value, 6);
    }

    [Fact]
    public void Forward_NeedsAForwardCalibration()
    {
        var plan = PhaseCorrection.PlanFor(WithAhead(Reading(0, 0), 120), Offset(0, 0), false);
        Assert.Equal(0, plan.ForwardNudgeMm);
        Assert.Null(plan.ForwardMm);
        Assert.Contains("no forward calibration", plan.Reason);
    }

    [Fact]
    public void Forward_NeedsACrossSeam()
    {
        var plan = PhaseCorrection.PlanFor(Reading(0, 0), Offset(0, 0, aheadMm: 103), false);
        Assert.Equal(0, plan.ForwardNudgeMm);
        Assert.Contains("no cross seam", plan.Reason);
    }

    [Fact]
    public void SidewaysAndForward_CanBothBeNudged()
    {
        var plan = PhaseCorrection.PlanFor(WithAhead(Reading(0, 12), 93), Offset(0, 0, aheadMm: 103), false);
        Assert.Equal(-12, plan.NudgeMm);
        Assert.Equal(-10, plan.ForwardNudgeMm);
    }

    // What the board says, for the board check (BoardSeams.Look builds these from a real board).
    private static BoardSeams.View Board(bool sideSeams, bool crossSeam, string reason, bool beltAhead = false) =>
        new(1, 2, 3, MRR.Direction.Up, beltAhead ? "10:1" : "0:0", "0:0", "0:0", "0:0", sideSeams, crossSeam, reason, beltAhead);

    private static BoardSeams.View BeltAhead(bool sideSeams = false) =>
        Board(sideSeams, false, sideSeams ? "far seam unreadable (far seam: NormalBelt ahead)"
                                          : "side seams unreadable (left seam: NormalBelt ahead)", beltAhead: true);

    private static PhaseCorrection.Plan WithBelts(SeamAnalysis seams, BoardSeams.View board, CameraCalibration.Offset? offset = null)
    {
        PhaseCorrection.BeltsEnabled = true;
        try { return PhaseCorrection.PlanFor(seams, offset ?? Offset(0, 0, aheadMm: 103), false, board); }
        finally { PhaseCorrection.BeltsEnabled = false; }
    }

    [Fact]
    public void Belt_NudgesSidewaysFromTheBeltReading_Only()
    {
        var seams = WithAhead(Reading(2, 12, trusted: false), 93) with { BeltSideMm = 8, BeltVerdict = "pair" };
        var plan = WithBelts(seams, BeltAhead());
        Assert.True(plan.FromBelt);
        Assert.Equal(-8, plan.NudgeMm);
        Assert.Equal(8.0, plan.SideMm!.Value, 6);
        Assert.Equal(0, plan.ForwardNudgeMm);         // no forward, and no heading: the belt reading has neither
        Assert.Null(plan.HeadingCorrectionDeg);
        Assert.Equal("belt pair: sideways +8.0 mm: nudge 8 mm left", plan.Reason);
    }

    [Fact]
    public void Belt_ReplacesATrustedTwoSeamReading()
    {
        // The board says the belt's side seams are readable and the detector trusts its pair, but with a belt
        // ahead the belt reading (with its guard) decides.
        var seams = Reading(2, 12) with { BeltSideMm = -3, BeltVerdict = "left seam" };
        var plan = WithBelts(seams, BeltAhead(sideSeams: true));
        Assert.True(plan.IsNone);
        Assert.Equal("belt left seam: sideways -3.0 mm, within 5 mm", plan.Reason);
    }

    [Fact]
    public void Belt_NoBeltReading_DoesNothing()
    {
        var seams = Reading(0, 12) with { BeltVerdict = "column middle is light (+12.0 mm read; not the belt the board shows)" };
        var plan = WithBelts(seams, BeltAhead(sideSeams: true));
        Assert.True(plan.IsNone);
        Assert.Equal("belt: column middle is light (+12.0 mm read; not the belt the board shows)", plan.Reason);
    }

    [Fact]
    public void Belt_SwitchedOff_ActsAsBefore()
    {
        var seams = Reading(0, 12, trusted: false) with { BeltSideMm = 8, BeltVerdict = "pair" };
        var plan = PhaseCorrection.PlanFor(seams, Offset(0, 0), false, BeltAhead());
        Assert.True(plan.IsNone);
        Assert.False(plan.FromBelt);
        Assert.StartsWith("board: side seams unreadable", plan.Reason);
    }

    [Fact]
    public void Belt_NeedsTheBoardCheck()
    {
        PhaseCorrection.BoardCheckEnabled = false;
        try
        {
            var seams = Reading(0, 12) with { BeltSideMm = 8, BeltVerdict = "pair" };
            var plan = WithBelts(seams, BeltAhead());
            Assert.False(plan.FromBelt);
            Assert.Equal(-12, plan.NudgeMm);              // the two-seam reading, as without a board
        }
        finally { PhaseCorrection.BoardCheckEnabled = true; }
    }

    [Fact]
    public void Board_SideSeamsUnreadable_DoesNothing()
    {
        var plan = PhaseCorrection.PlanFor(WithAhead(Reading(2, 12), 93), Offset(0, 0, aheadMm: 103), false,
            Board(false, false, "side seams unreadable (right seam: NormalBelt beside it)"));
        Assert.True(plan.IsNone);   // no heading reference either: it comes from the same seams
        Assert.Equal("board: side seams unreadable (right seam: NormalBelt beside it)", plan.Reason);
    }

    [Fact]
    public void Board_FarSeamUnreadable_NudgesSidewaysButNotForward()
    {
        var plan = PhaseCorrection.PlanFor(WithAhead(Reading(0, 12), 93), Offset(0, 0, aheadMm: 103), false,
            Board(true, false, "far seam unreadable (far seam: NormalBelt ahead)"));
        Assert.Equal(-12, plan.NudgeMm);
        Assert.Equal(0, plan.ForwardNudgeMm);
        Assert.Contains("forward -10.0 mm not used (board: far seam unreadable", plan.Reason);
    }

    [Fact]
    public void Board_CheckSwitchedOff_ActsAsWithoutABoard()
    {
        PhaseCorrection.BoardCheckEnabled = false;
        try
        {
            var plan = PhaseCorrection.PlanFor(WithAhead(Reading(0, 12), 93), Offset(0, 0, aheadMm: 103), false,
                Board(false, false, "side seams unreadable (left seam: Pit beside it)"));
            Assert.Equal(-12, plan.NudgeMm);
            Assert.Equal(-10, plan.ForwardNudgeMm);
        }
        finally { PhaseCorrection.BoardCheckEnabled = true; }
    }

    [Fact]
    public void Forward_IsOnlyMeasuredWhenSwitchedOff()
    {
        PhaseCorrection.ForwardEnabled = false;
        try
        {
            var plan = PhaseCorrection.PlanFor(WithAhead(Reading(0, 0), 113), Offset(0, 0, aheadMm: 103), false);
            Assert.Equal(0, plan.ForwardNudgeMm);
            Assert.Equal(10.0, plan.ForwardMm!.Value, 6);   // still measured and logged
            Assert.Contains("measured only", plan.Reason);
        }
        finally { PhaseCorrection.ForwardEnabled = true; }
    }

    [Fact]
    public void WithoutCalibration_EveryRobotGetsTheSharedOffset_AndHeadingIsUsed()
    {
        PhaseCorrection.UseCalibration = false;
        var offset = PhaseCorrection.OffsetFor("AIM-ANY");
        Assert.Same(PhaseCorrection.SharedOffset, offset);
        var plan = PhaseCorrection.PlanFor(Reading(2.0, 0), offset, false);
        Assert.Equal(2.0, plan.HeadingCorrectionDeg!.Value, 6);
        Assert.Equal(104.0, offset.AheadMm);   // the shared forward reference
        Assert.Equal(10, PhaseCorrection.PlanFor(WithAhead(Reading(0, 0), 114), offset, false).ForwardNudgeMm);
    }

    [Fact]
    public void RobotAhead_IsTheSquareTheRobotFaces()
    {
        var robot = new PlayerState { ID = 1, CurrentPos = new RobotLocation(Direction.Right, 3, 3) };
        var front = robot.CurrentPos.CalcNewLocation(1);
        var other = new PlayerState { ID = 2, CurrentPos = new RobotLocation(Direction.Up, front.X, front.Y) };
        var beside = new PlayerState { ID = 3, CurrentPos = new RobotLocation(Direction.Up, 3, 4) };

        Assert.True(PhaseFrames.RobotAhead(robot, [robot, other]));
        Assert.False(PhaseFrames.RobotAhead(robot, [robot, beside]));
        other.PlayerStatus = tPlayerStatus.Dead;   // off the board: not in the way
        Assert.False(PhaseFrames.RobotAhead(robot, [robot, other]));
    }
}
