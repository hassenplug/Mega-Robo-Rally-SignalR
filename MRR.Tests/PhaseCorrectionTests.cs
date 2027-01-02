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

    // PhaseCorrection.LargeEnabled on for one plan (it is off by default, as the settings are).
    private static PhaseCorrection.Plan WithLarge(SeamAnalysis seams, CameraCalibration.Offset? offset = null, BoardSeams.View? board = null)
    {
        PhaseCorrection.LargeEnabled = true;
        try { return PhaseCorrection.PlanFor(seams, offset, false, board); }
        finally { PhaseCorrection.LargeEnabled = false; }
    }

    [Theory]
    [InlineData(26, -20)]     // 26 mm right of center: 20 mm left, the rest next phase
    [InlineData(-28.5, 20)]   // Spinbot 2026-12-30 T14 P1
    [InlineData(35, -20)]
    [InlineData(20, -20)]     // 20 mm and under: the whole reading, as before
    [InlineData(12, -12)]
    public void Large_SidewaysOver20Mm_IsNudgedCappedAt20(double side, int nudge)
    {
        var plan = WithLarge(Reading(0, side));
        Assert.Equal(nudge, plan.NudgeMm);
        if (Math.Abs(side) > 20) Assert.Contains("(capped)", plan.Reason);
    }

    [Fact]
    public void Large_Over35Mm_IsStillLeftForTheGm()
    {
        var plan = WithLarge(Reading(0, 36));
        Assert.Equal(0, plan.NudgeMm);
        Assert.Contains("is over 35 mm: left for the GM", plan.Reason);
    }

    [Theory]
    [InlineData(130)]    // 27 mm further back than when calibrated
    [InlineData(71.3)]   // Hulk 2027-01-01 T10 P1: -31.7 mm, a misread
    [InlineData(140)]    // 37 mm
    public void Large_ForwardOver20Mm_IsLeftForTheGm(double ahead)
    {
        // Sideways only since 2027-01-01: forward capped nudges were 2 of 4.
        var plan = WithLarge(WithAhead(Reading(0, 0), ahead), Offset(0, 0, aheadMm: 103));
        Assert.Equal(0, plan.ForwardNudgeMm);
        Assert.Contains("is over 20 mm: left for the GM", plan.Reason);
    }

    [Theory]
    [InlineData(115, 12)]    // 12 mm forward, as always
    [InlineData(123, 20)]    // 20 mm and under: the whole reading
    public void Forward_UpTo20Mm_StillNudged(double ahead, int nudge)
    {
        var plan = WithLarge(WithAhead(Reading(0, 0), ahead), Offset(0, 0, aheadMm: 103));
        Assert.Equal(nudge, plan.ForwardNudgeMm);
    }

    [Fact]
    public void Large_NeedsATrustedReading()
    {
        Assert.True(WithLarge(Reading(0, 26, trusted: false)).IsNone);
    }

    [Fact]
    public void Large_NotOnUnreadableSideSeams()
    {
        var plan = WithLarge(Reading(0, 26), null, Board(false, false, "side seams unreadable (left seam: Pit ahead)"));
        Assert.True(plan.IsNone);
    }

    [Fact]
    public void Large_NotForBeltReadings()
    {
        PhaseCorrection.BeltsEnabled = true;
        try
        {
            var seams = Reading(0, 0, trusted: false) with { BeltSideMm = 24, BeltVerdict = "right seam" };
            var plan = WithLarge(seams, Offset(0, 0), BeltAhead());
            Assert.True(plan.FromBelt);
            Assert.Equal(0, plan.NudgeMm);
            Assert.Contains("left for the GM", plan.Reason);
        }
        finally { PhaseCorrection.BeltsEnabled = false; }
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

    private static BoardSeams.View BeltAcross(bool left = true, bool right = true) =>
        BeltAhead() with { BeyondLeft = left, BeyondRight = right };

    private static PhaseCorrection.Plan WithFar(SeamAnalysis seams, BoardSeams.View board, CameraCalibration.Offset? offset = null)
    {
        PhaseCorrection.FarEnabled = true;
        try { return WithBelts(seams, board, offset); }
        finally { PhaseCorrection.FarEnabled = false; }
    }

    private static SeamAnalysis NoNearBelt(double farMm, string farVerdict) =>
        Reading(0, 30, trusted: false) with { BeltVerdict = "no seams", FarSideMm = farMm, FarVerdict = farVerdict };

    [Fact]
    public void Far_NoNearBeltReading_NudgesSidewaysFromTheSquareBeyond()
    {
        var plan = WithFar(NoNearBelt(9, "pair"), BeltAcross(), Offset(0, 1.5, aheadMm: 103));
        Assert.True(plan.FromBelt);
        Assert.True(plan.FromFar);
        Assert.Equal(-8, plan.NudgeMm);                 // 9 - 1.5 offset = 7.5 -> 8 left
        Assert.Equal(7.5, plan.SideMm!.Value, 6);
        Assert.Equal(0, plan.ForwardNudgeMm);
        Assert.Null(plan.HeadingCorrectionDeg);
        Assert.Equal("belt: no seams; beyond pair: sideways +7.5 mm: nudge 8 mm left", plan.Reason);
    }

    [Theory]
    [InlineData("left seam", true, false, true)]
    [InlineData("left seam", false, true, false)]
    [InlineData("right seam", false, true, true)]
    [InlineData("right seam", true, false, false)]
    [InlineData("pair", false, true, true)]
    public void Far_SingleSeam_OnlyOnAReadableSide(string verdict, bool left, bool right, bool acts)
    {
        var plan = WithFar(NoNearBelt(-10, verdict), BeltAcross(left, right));
        Assert.Equal(acts ? 10 : 0, plan.NudgeMm);
        Assert.Equal(acts, plan.FromFar);
        if (!acts) Assert.Equal($"belt: no seams; beyond: {verdict} on the unreadable side", plan.Reason);
    }

    [Fact]
    public void Far_Over20Mm_IsLeftForTheGm()
    {
        var plan = WithFar(NoNearBelt(-24, "pair"), BeltAcross());
        Assert.Equal(0, plan.NudgeMm);
        Assert.Contains("over 20 mm: left for the GM", plan.Reason);
    }

    [Fact]
    public void Far_NotUsedWhenTheNearBeltReads()
    {
        var seams = NoNearBelt(15, "pair") with { BeltSideMm = 6, BeltVerdict = "pair" };
        var plan = WithFar(seams, BeltAcross());
        Assert.False(plan.FromFar);
        Assert.Equal(-6, plan.NudgeMm);
    }

    [Fact]
    public void Far_SwitchedOffOrNoReadableSide_DoesNothing()
    {
        var off = WithBelts(NoNearBelt(9, "pair"), BeltAcross());
        Assert.True(off.IsNone);
        Assert.Equal("belt: no seams", off.Reason);
        var none = WithFar(NoNearBelt(9, "pair"), BeltAcross(false, false));
        Assert.True(none.IsNone);
        Assert.Equal("belt: no seams", none.Reason);
    }

    [Fact]
    public void Far_NoFarReading_SaysWhy()
    {
        var seams = Reading(0, 30, trusted: false) with { BeltVerdict = "no seams", FarVerdict = "samplings disagree" };
        var plan = WithFar(seams, BeltAcross());
        Assert.True(plan.IsNone);
        Assert.Equal("belt: no seams; beyond: samplings disagree", plan.Reason);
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
