using System.Globalization;

namespace MRR.Devices
{
    /// <summary>
    /// One CSV line per game move and turn (ROBOT_MOVEMENT_DESIGN.md: the in-game logging Phase 0
    /// planned): what was sent, the IMU heading and wheel odometry before and after, and the odometry
    /// change split into along the intended board direction and across it. Matched by time with the
    /// camera's end-of-phase readings in phase-log.csv, it shows which moves the remaining error comes
    /// from. Odometry does not see wheel slip, so "across" is what the wheels did, not the truth.
    /// Kind "imu_calibrate" rows (RobotConnection.RecalibrateImuAsync) give the heading before and after an
    /// IMU recalibration, and the heading-hold reference it dropped as target_heading.
    ///
    /// {PhaseFrames.ImageDirectory}/move-log.csv. Written in the background; never throws, never holds
    /// up a move. Movement:LogMoves, on by default.
    /// </summary>
    public static class MoveLog
    {
        public static bool Enabled { get; set; } = true;

        private const string Header =
            "time,robot_id,host,kind,squares,nominal_deg,sent_deg,compensation_deg,target_heading," +
            "heading_before,heading_after,heading_change,x_before,y_before,x_after,y_after,along_mm,across_mm,elapsed_ms";
        private static readonly object _lock = new();

        public record Entry(DateTime Time, int RobotId, string? Host, string Kind, int Squares, double Nominal, double Sent,
            double Compensation, double? Target, RobotStatus Before, RobotStatus After, long ElapsedMs);

        public static void Write(Entry e)
        {
            if (!Enabled) return;
            _ = Task.Run(() =>
            {
                try
                {
                    var inv = CultureInfo.InvariantCulture;
                    string F(double? v, string fmt = "F1") => v is double d ? d.ToString(fmt, inv) : "";
                    var b = e.Before.Robot; var a = e.After.Robot;
                    // Moves: along/across the direction the robot should travel on the board. Turns: the
                    // robot's center shift, against the heading it started from.
                    double direction = e.Kind == "move" ? (e.Target ?? b.Heading) + e.Nominal : b.Heading;
                    var (along, across) = MovePlanner.AlongAcross(a.RobotX - b.RobotX, a.RobotY - b.RobotY, direction);
                    var line = string.Join(",",
                        e.Time.ToString("yyyy-MM-dd HH:mm:ss.fff", inv), e.RobotId, e.Host ?? "", e.Kind, e.Squares,
                        F(e.Nominal), F(e.Sent, "F2"), F(e.Compensation, "F2"), F(e.Target, "F2"),
                        F(b.Heading, "F2"), F(a.Heading, "F2"), F(MovePlanner.WrapDegrees(a.Heading - b.Heading), "F2"),
                        F(b.RobotX), F(b.RobotY), F(a.RobotX), F(a.RobotY), F(along), F(across), e.ElapsedMs);
                    lock (_lock)
                    {
                        Directory.CreateDirectory(PhaseFrames.ImageDirectory);
                        var path = Path.Combine(PhaseFrames.ImageDirectory, "move-log.csv");
                        if (!File.Exists(path)) File.WriteAllText(path, Header + "\n");
                        File.AppendAllText(path, line + "\n");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[move log] {ex.Message}");
                }
            });
        }
    }
}
