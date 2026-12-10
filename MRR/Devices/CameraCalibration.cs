using System.Text.Json;

namespace MRR.Devices
{
    /// <summary>
    /// Per-robot camera offsets, keyed by AIM hostname: what SeamDetector reads for a robot placed by
    /// hand squarely in the middle of a plain tile (GET /api/robot/calibrate/{robotId}, the Calibrate
    /// button on align.html). PhaseCorrection subtracts them from every reading, so a camera mounted
    /// slightly turned (Trundlebot read about -2 degrees all game on 2026-11-28) doesn't steer its
    /// robot crooked. Kept in a JSON file outside the deployed app (GridAlignment:CameraCalibrationFile)
    /// so a deploy doesn't erase it.
    /// </summary>
    public static class CameraCalibration
    {
        /// <summary>
        /// YawDeg/SideMm: what the camera reads for a squared, centered robot. AheadMm: its distance to
        /// the cross seam ahead (SeamAnalysis.AheadMm) when centered; null in calibrations made before
        /// 2026-12-06 or when the frames had no cross seam, and then forward is not corrected.
        /// </summary>
        public record Offset(double YawDeg, double SideMm, int Frames, DateTime MeasuredAt, double? AheadMm = null);

        public static string FilePath { get; set; } = Path.Combine("images", "camera-calibration.json");

        // A hand-placed robot further off than this was not placed squarely (or the reading is wrong).
        public const double MaxYawDeg = 6, MaxSideMm = 15;
        // The calibration frames must agree with each other this closely.
        public const double MaxSpreadYawDeg = 0.5, MaxSpreadSideMm = 2.0, MaxSpreadAheadMm = 3.0;

        private static readonly object _lock = new();
        private static Dictionary<string, Offset> _offsets = new(StringComparer.OrdinalIgnoreCase);

        public static void Load()
        {
            lock (_lock)
            {
                _offsets = new(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (!File.Exists(FilePath)) return;
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, Offset>>(File.ReadAllText(FilePath));
                    if (loaded != null) _offsets = new(loaded, StringComparer.OrdinalIgnoreCase);
                    Console.WriteLine($"[camera calibration] {_offsets.Count} robot(s) from {FilePath}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[camera calibration] could not read {FilePath}: {ex.Message}");
                }
            }
        }

        public static Offset? Get(string? hostname)
        {
            if (string.IsNullOrEmpty(hostname)) return null;
            lock (_lock) return _offsets.TryGetValue(hostname, out var offset) ? offset : null;
        }

        public static IReadOnlyDictionary<string, Offset> All
        {
            get { lock (_lock) return new Dictionary<string, Offset>(_offsets, StringComparer.OrdinalIgnoreCase); }
        }

        /// <summary>Stores one robot's offset and rewrites the file. Throws if the file can't be written.</summary>
        public static void Set(string hostname, Offset offset)
        {
            lock (_lock)
            {
                var updated = new Dictionary<string, Offset>(_offsets, StringComparer.OrdinalIgnoreCase) { [hostname] = offset };
                var dir = Path.GetDirectoryName(Path.GetFullPath(FilePath));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(updated, new JsonSerializerOptions { WriteIndented = true }));
                _offsets = updated;
            }
        }

        /// <summary>
        /// The offset from several frames of a hand-placed robot: at least two trusted readings that
        /// agree, averaged, and small enough to believe. Null with the reason otherwise.
        /// </summary>
        public static (Offset? Offset, string Reason) FromReadings(IReadOnlyList<SeamAnalysis> readings, DateTime now)
        {
            var trusted = readings.Where(r => r.Trusted).ToList();
            if (trusted.Count < 2)
                return (null, $"only {trusted.Count} of {readings.Count} frames gave a trusted seam reading " +
                              $"({string.Join("; ", readings.Select(r => r.Verdict))}); use a plain tile with nothing in front of the robot");
            var yaws = trusted.Select(r => r.YawDeg).ToList();
            var sides = trusted.Select(r => r.SideMm!.Value).ToList();
            if (yaws.Max() - yaws.Min() > MaxSpreadYawDeg || sides.Max() - sides.Min() > MaxSpreadSideMm)
                return (null, $"the frames disagree (heading {yaws.Min():F1} to {yaws.Max():F1}°, sideways {sides.Min():F1} to {sides.Max():F1} mm); try again");
            double yaw = yaws.Average(), side = sides.Average();
            if (Math.Abs(yaw) > MaxYawDeg || Math.Abs(side) > MaxSideMm)
                return (null, $"the robot reads {yaw:+0.0;-0.0}° and {side:+0.0;-0.0} mm off; place it squarely in the middle of the tile and try again");
            // Forward reference: only from frames that found the cross seam, and only if they agree.
            var aheads = trusted.Where(r => r.AheadMm != null).Select(r => r.AheadMm!.Value).ToList();
            double? ahead = aheads.Count >= 2 && aheads.Max() - aheads.Min() <= MaxSpreadAheadMm ? Math.Round(aheads.Average(), 1) : null;
            string note = ahead != null ? "ok"
                : $"ok, but no forward reference ({aheads.Count} frames found the cross seam{(aheads.Count >= 2 ? $", {aheads.Min():F1} to {aheads.Max():F1} mm" : "")}): forward will not be corrected";
            return (new Offset(Math.Round(yaw, 2), Math.Round(side, 1), trusted.Count, now, ahead), note);
        }
    }
}
