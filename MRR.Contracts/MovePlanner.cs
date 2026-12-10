namespace MRR
{
    /// <summary>
    /// Pure math for robot moves and turns that aim at absolute targets
    /// (documents/ROBOT_MOVEMENT_DESIGN.md Phases 1 and 2). Used by the game's RobotConnection and by
    /// MRR.Tools.MoveTest, so what is tested on the board is the code the game runs.
    ///
    /// Frames, as measured on AIM-07 (Phase 0 #2): IMU heading in degrees, clockwise; odometry
    /// robot_x/robot_y in mm in a fixed frame where +y is heading 0 and +x is heading 90. Odometry
    /// does not follow a robot moved by hand; the IMU heading does (Phase 0 #5).
    /// </summary>
    public static class MovePlanner
    {
        /// <summary>One board square: a 3" tile.</summary>
        public const double MmPerSquare = 76.2;

        /// <summary>
        /// A heading gap bigger than this is not corrected: it means the robot was moved by hand.
        /// Motors were measured at about 2 degrees or less per turn and 1.4 or less per drive.
        /// </summary>
        public const double MaxHeadingCorrection = 10.0;

        /// <summary>
        /// A position gap bigger than this is not corrected: it means something other than drive error
        /// (a stall, a collision, a bad reading). Drives were measured within about 3 mm.
        /// </summary>
        public const double MaxPositionCorrection = 30.0;

        /// <summary>Wraps an angle difference into -180..180 degrees.</summary>
        public static double WrapDegrees(double degrees) => ((degrees % 360) + 540) % 360 - 180;

        /// <summary>Normalizes a heading into 0..360 degrees.</summary>
        public static double NormalizeHeading(double degrees) => ((degrees % 360) + 360) % 360;

        /// <summary>
        /// The turn_for angle for a turn of <paramref name="nominal"/> degrees that also takes out the
        /// gap between the robot's IMU <paramref name="heading"/> and the heading it should have
        /// (<paramref name="target"/>, null if none yet). Keeps the nominal direction (a U-turn stays a
        /// U-turn the same way round). A gap over <see cref="MaxHeadingCorrection"/> is not corrected:
        /// the current heading becomes the reference (Reanchored). NewTarget is in 0..360.
        ///
        /// The trims are turn_for's usual overshoot, in degrees past the target: the angle sent is that
        /// much short (<paramref name="trimRight"/> for clockwise turns, including a clockwise U-turn;
        /// <paramref name="trimLeft"/> for counter-clockwise), while NewTarget stays the full turn. The
        /// heading hold takes out whatever overshoot is left on the next turn either way; the trim keeps
        /// it from being there during the drives in between.
        /// </summary>
        public static (double Angle, double NewTarget, bool Reanchored) PlanTurn(double? target, double heading, double nominal,
            double trimRight = 0, double trimLeft = 0)
        {
            double correction = target is double t ? WrapDegrees(t - heading) : 0;
            bool reanchored = target == null || Math.Abs(correction) > MaxHeadingCorrection;
            if (reanchored) correction = 0;
            double aim = Math.Round(nominal + correction, 1);
            double angle = Math.Round(aim - (nominal >= 0 ? trimRight : -trimLeft), 2);
            return (angle, NormalizeHeading(heading + aim), reanchored);
        }

        /// <summary>Largest drive-angle compensation for a heading error (DriveAngle), degrees.</summary>
        public const double MaxDriveCompensationDeg = 3.0;

        /// <summary>
        /// The drive_for angle for a game move in direction <paramref name="nominal"/> (robot-relative:
        /// 0 ahead, 90 right, 180 back, 270 left) that keeps the robot travelling along the board when
        /// its body is turned off the heading it should have. drive_for's angle is relative to the body,
        /// so a body turned e degrees clockwise drives e degrees off course; sending nominal - e cancels
        /// it. Compensation is 0 with no <paramref name="target"/> or a gap over MaxHeadingCorrection (the
        /// robot was moved by hand; the next turn re-anchors), and capped at MaxDriveCompensationDeg.
        /// </summary>
        public static (double Angle, double CompensationDeg) DriveAngle(double nominal, double? target, double heading)
        {
            if (target is not double t) return (nominal, 0);
            double error = WrapDegrees(heading - t);
            if (Math.Abs(error) > MaxHeadingCorrection) return (nominal, 0);
            double compensation = Math.Round(Math.Clamp(error, -MaxDriveCompensationDeg, MaxDriveCompensationDeg), 1);
            return (nominal - compensation, compensation);
        }

        /// <summary>
        /// Splits an odometry change (dx, dy; +y = heading 0, +x = heading 90) into the part along a board
        /// direction (degrees, clockwise from heading 0) and the part across it (positive = to its right).
        /// </summary>
        public static (double Along, double Across) AlongAcross(double dx, double dy, double directionDeg)
        {
            double r = directionDeg * Math.PI / 180.0, ux = Math.Sin(r), uy = Math.Cos(r);
            return (dx * ux + dy * uy, dx * uy - dy * ux);
        }

        /// <summary>A planned drive_for, and where the robot should be after it.</summary>
        public readonly record struct MovePlan(double DistanceMm, double Angle, double TargetX, double TargetY, bool Reanchored);

        /// <summary>
        /// A game move of <paramref name="squares"/> squares in <paramref name="moveDegrees"/>
        /// (robot-relative: 0 ahead, 90 right, 180 back, 270 left), aimed at the center of the
        /// destination square instead of "N squares further than wherever it is now", so a miss on one
        /// move is taken out of the next.
        /// </summary>
        /// <param name="targetX">Odometry X the robot should be at now, or null if unknown.</param>
        /// <param name="targetY">Odometry Y the robot should be at now, or null if unknown.</param>
        /// <param name="facing">IMU heading of the robot's game facing (the heading it should have).</param>
        /// <param name="x">Odometry X now.</param>
        /// <param name="y">Odometry Y now.</param>
        /// <param name="heading">IMU heading now. drive_for's angle is relative to this.</param>
        /// <remarks>
        /// With no target, or a gap over <see cref="MaxPositionCorrection"/>, the current position is
        /// taken as correct (Reanchored) and the move is the plain one. Distance is rounded to 0.1 mm
        /// and angle to 0.1 degree.
        /// </remarks>
        public static MovePlan PlanMove(double? targetX, double? targetY, double facing,
            double x, double y, double heading, int squares, double moveDegrees)
        {
            bool reanchored = targetX is not double tx || targetY is not double ty
                || Math.Sqrt((tx - x) * (tx - x) + (ty - y) * (ty - y)) > MaxPositionCorrection;
            double fromX = reanchored ? x : targetX!.Value;
            double fromY = reanchored ? y : targetY!.Value;

            double world = (facing + moveDegrees) * Math.PI / 180.0;
            double newX = fromX + squares * MmPerSquare * Math.Sin(world);
            double newY = fromY + squares * MmPerSquare * Math.Cos(world);

            double dx = newX - x, dy = newY - y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double angle = distance < 0.05 ? 0 : WrapDegrees(Math.Atan2(dx, dy) * 180.0 / Math.PI - heading);
            return new MovePlan(Math.Round(distance, 1), Math.Round(angle, 1), newX, newY, reanchored);
        }

        /// <summary>
        /// Like <see cref="PlanMove"/>, but only corrects along the move: the drive angle is always the
        /// exact robot-relative <paramref name="moveDegrees"/> (0/90/180/270), and the distance is the
        /// gap to the destination square's center measured along that direction. A sideways gap is
        /// left in the target and taken out by a later move along that axis.
        /// </summary>
        /// <remarks>
        /// Why: an absolute move at an in-between angle (e.g. 2.3 degrees) made AIM-07's odometry miss
        /// ~15-25 mm of real sideways error over a 16-move loop (2026-11-28), presumably wheel slip,
        /// while loops at exact angles ended on the mark. Same anchoring as PlanMove.
        /// </remarks>
        public static MovePlan PlanMoveAlong(double? targetX, double? targetY, double facing,
            double x, double y, int squares, double moveDegrees)
        {
            bool reanchored = targetX is not double tx || targetY is not double ty
                || Math.Sqrt((tx - x) * (tx - x) + (ty - y) * (ty - y)) > MaxPositionCorrection;
            double fromX = reanchored ? x : targetX!.Value;
            double fromY = reanchored ? y : targetY!.Value;

            double world = (facing + moveDegrees) * Math.PI / 180.0;
            double ux = Math.Sin(world), uy = Math.Cos(world);
            double newX = fromX + squares * MmPerSquare * ux;
            double newY = fromY + squares * MmPerSquare * uy;

            double along = (newX - x) * ux + (newY - y) * uy;
            double angle = WrapDegrees(moveDegrees);
            if (along < 0)
            {
                along = -along;
                angle = WrapDegrees(moveDegrees + 180);
            }
            return new MovePlan(Math.Round(along, 1), angle, newX, newY, reanchored);
        }
    }
}
