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
