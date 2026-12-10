namespace MRR.Tests;

/// <summary>
/// MovePlanner.PlanMove: drive_for distance and angle for a game move aimed at the center of the
/// destination square (ROBOT_MOVEMENT_DESIGN.md Phase 2). Pure math in the frames measured on the
/// board (+y = heading 0, +x = heading 90); whether a robot drives what it is sent is a board test.
/// </summary>
public class MovePlannerTests
{
    private const double S = MovePlanner.MmPerSquare;

    private static void Near(double expected, double actual) => Assert.Equal(expected, actual, 1);

    [Fact]
    public void NoTarget_PlainMoveAndAnchor()
    {
        var p = MovePlanner.PlanMove(null, null, facing: 0, x: 5, y: 7, heading: 0, squares: 1, moveDegrees: 0);
        Near(S, p.DistanceMm);
        Near(0, p.Angle);
        Near(5, p.TargetX);
        Near(7 + S, p.TargetY);
        Assert.True(p.Reanchored);
    }

    [Fact]
    public void ShortLastMove_IsMadeUpOnThisOne()
    {
        // Robot should be at y=76.2 but stopped at 75.0: the next forward move is 1.2 mm longer.
        var p = MovePlanner.PlanMove(0, S, facing: 0, x: 0, y: 75.0, heading: 0, squares: 1, moveDegrees: 0);
        Near(S + 1.2, p.DistanceMm);
        Near(0, p.Angle);
        Near(2 * S, p.TargetY);
        Assert.False(p.Reanchored);
    }

    [Fact]
    public void SidewaysError_BendsTheDriveAngle()
    {
        // 2 mm to the left of the line: aim slightly right.
        var p = MovePlanner.PlanMove(0, 0, facing: 0, x: -2, y: 0, heading: 0, squares: 3, moveDegrees: 0);
        Near(Math.Sqrt(4 + 9 * S * S), p.DistanceMm);
        Near(Math.Atan2(2, 3 * S) * 180 / Math.PI, p.Angle);
    }

    [Theory]
    [InlineData(90, 0, 1, 0)]    // facing 90, forward: +x
    [InlineData(0, 90, 1, 0)]    // facing 0, strafe right: +x
    [InlineData(0, 180, 0, -1)]  // back: -y
    [InlineData(180, 0, 0, -1)]  // facing 180, forward: -y
    [InlineData(270, 270, 0, -1)] // facing 270, strafe left: -y
    public void DirectionsInTheOdometryFrame(double facing, double moveDegrees, double ux, double uy)
    {
        var p = MovePlanner.PlanMove(0, 0, facing, 0, 0, heading: facing, squares: 2, moveDegrees);
        Near(2 * S * ux, p.TargetX);
        Near(2 * S * uy, p.TargetY);
        Near(2 * S, p.DistanceMm);
        Near(MovePlanner.WrapDegrees(moveDegrees), p.Angle);
    }

    [Fact]
    public void AngleIsRelativeToTheActualHeading()
    {
        // Game facing 90 but the robot is at 91: the forward move goes along +x, which is -1 degree for it.
        var p = MovePlanner.PlanMove(0, 0, facing: 90, x: 0, y: 0, heading: 91, squares: 1, moveDegrees: 0);
        Near(-1, p.Angle);
        Near(S, p.TargetX);
        Near(0, p.TargetY);
    }

    [Fact]
    public void NegativeSquares_GoTheOtherWay()
    {
        var p = MovePlanner.PlanMove(0, 0, facing: 0, x: 0, y: 0, heading: 0, squares: -1, moveDegrees: 0);
        Near(-S, p.TargetY);
        Near(S, p.DistanceMm);
        Near(180, Math.Abs(p.Angle));
    }

    [Fact]
    public void BigGap_ReanchorsInsteadOfCorrecting()
    {
        var p = MovePlanner.PlanMove(0, 0, facing: 0, x: 40, y: 0, heading: 0, squares: 1, moveDegrees: 0);
        Assert.True(p.Reanchored);
        Near(S, p.DistanceMm);
        Near(0, p.Angle);
        Near(40, p.TargetX);
    }

    [Fact]
    public void Along_ShortLastMove_IsMadeUpAtTheExactAngle()
    {
        var p = MovePlanner.PlanMoveAlong(0, S, facing: 0, x: -2, y: 75.0, squares: 1, moveDegrees: 0);
        Near(S + 1.2, p.DistanceMm);
        Assert.Equal(0, p.Angle);
        Near(0, p.TargetX); // sideways gap stays in the target
        Near(2 * S, p.TargetY);
    }

    [Fact]
    public void Along_SidewaysGap_IsTakenOutByAMoveAlongThatAxis()
    {
        // 2 mm left of the target line; a strafe right of one square is 2 mm longer.
        var p = MovePlanner.PlanMoveAlong(0, 0, facing: 0, x: -2, y: 0, squares: 1, moveDegrees: 90);
        Near(S + 2, p.DistanceMm);
        Assert.Equal(90, p.Angle);
    }

    [Theory]
    [InlineData(90, 0, 1, 0)]
    [InlineData(0, 180, 0, -1)]
    [InlineData(270, 270, 0, -1)]
    public void Along_DirectionsInTheOdometryFrame(double facing, double moveDegrees, double ux, double uy)
    {
        var p = MovePlanner.PlanMoveAlong(0, 0, facing, 0, 0, squares: 2, moveDegrees);
        Near(2 * S * ux, p.TargetX);
        Near(2 * S * uy, p.TargetY);
        Near(2 * S, p.DistanceMm);
        Assert.Equal(MovePlanner.WrapDegrees(moveDegrees), p.Angle);
    }

    [Fact]
    public void Along_NegativeSquares_DriveTheOtherWay()
    {
        var p = MovePlanner.PlanMoveAlong(0, 0, facing: 0, x: 0, y: 0, squares: -1, moveDegrees: 0);
        Near(S, p.DistanceMm);
        Assert.Equal(-180, p.Angle);
        Near(-S, p.TargetY);
    }

    [Fact]
    public void LoopWithSteadyShortfall_DoesNotBuildUp()
    {
        // Robot always drives 98% of what it is sent. 8 moves out: without targets it would be
        // 8 x 1.5 = 12 mm short; with them, only the last move's shortfall remains.
        double? tx = null, ty = null;
        double x = 0, y = 0;
        for (int i = 0; i < 8; i++)
        {
            var p = MovePlanner.PlanMove(tx, ty, 0, x, y, 0, 1, 0);
            y += p.DistanceMm * 0.98;
            tx = p.TargetX; ty = p.TargetY;
        }
        Assert.InRange(ty!.Value - y, 0, 0.03 * MovePlanner.MmPerSquare + 0.5);
        Near(8 * MovePlanner.MmPerSquare, ty.Value);
    }

    // ── Drive-heading compensation and along/across (2026-12-07) ──

    [Theory]
    [InlineData(0, 90, 91.5, -1.5, 1.5)]    // body 1.5 degrees clockwise of where it should be: aim 1.5 left
    [InlineData(90, 180, 179.0, 91.0, -1.0)] // strafing right with the body 1 degree counterclockwise
    [InlineData(0, 0, 359.2, 0.8, -0.8)]     // across 0/360
    [InlineData(180, 270, 275.0, 177.0, 3.0)] // 5 degrees off: capped at 3
    public void DriveAngle_CancelsTheHeadingError(double nominal, double target, double heading, double angle, double comp)
    {
        var (a, c) = MovePlanner.DriveAngle(nominal, target, heading);
        Assert.Equal(angle, a, 6);
        Assert.Equal(comp, c, 6);
    }

    [Theory]
    [InlineData(null, 93.0)]   // no reference yet
    [InlineData(90.0, 105.0)]  // 15 degrees off: moved by hand, the next turn re-anchors
    public void DriveAngle_LeavesTheMoveAlone(double? target, double heading)
    {
        Assert.Equal((90.0, 0.0), MovePlanner.DriveAngle(90, target, heading));
    }

    [Theory]
    [InlineData(0, 10, 0, 10, 0)]     // heading 0 = +y: all along
    [InlineData(10, 0, 90, 10, 0)]    // heading 90 = +x
    [InlineData(2, 10, 0, 10, 2)]     // drifted 2 mm to the right of travel
    [InlineData(-10, 0, 0, 0, -10)]   // straight left of a robot facing 0
    public void AlongAcross_SplitsOdometry(double dx, double dy, double direction, double along, double across)
    {
        var (al, ac) = MovePlanner.AlongAcross(dx, dy, direction);
        Assert.Equal(along, al, 6);
        Assert.Equal(across, ac, 6);
    }
}
