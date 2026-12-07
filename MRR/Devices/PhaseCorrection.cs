namespace MRR.Devices
{
    /// <summary>
    /// Correction once per phase (ROBOT_MOVEMENT_DESIGN.md, "Correction once per phase"). From the
    /// frame PhaseFrames takes at the end of each phase, while every robot is stopped: a robot the
    /// seams show 8-20 mm off sideways gets one straight sideways nudge, one 8-20 mm off forward/back
    /// (since 2026-12-06, robots calibrated since then) one straight forward/back nudge, and a robot whose camera has
    /// been calibrated gets its heading-hold reference set to the heading the board says it should
    /// have (no motion; its next turn takes the error out). Off by default: GM menu "Align",
    /// GET /api/settings/phase-correction, GridAlignment:PhaseCorrection.
    ///
    /// Numbers from the 2026-11-28 game (275 trusted readings): 80% of robots were within 8 mm,
    /// 20% at 8-20 mm, 2% further. Readings over 20 mm are rare and are where a misread would do
    /// the most harm, so they are logged and left for the GM.
    /// </summary>
    public static class PhaseCorrection
    {
        public static bool Enabled { get; set; }

        public const double ThresholdMm = 8;
        public const double MaxReadingMm = 20;
        // Small drives seem to overshoot (2-4 mm alignment nudges moved ~1.4x what was asked), so
        // ask for less; whatever is left is seen and corrected at the end of the next phase.
        public const double NudgeGain = 0.8;
        public const int NudgeSpeed = 50;
        // A heading this far off is not believed at all: it means the reading is wrong.
        public const double MaxYawDeg = 10;

        /// <summary>
        /// NudgeMm: sideways drive, positive = right. ForwardNudgeMm: straight drive, positive = forward.
        /// 0 = none. HeadingCorrectionDeg: clockwise degrees to add to the robot's current heading for its
        /// heading-hold reference, null = leave it. SideMm / ForwardMm / YawDeg: the reading after the
        /// camera offset (ForwardMm positive = further back than when calibrated), null when not used.
        /// </summary>
        public record Plan(int NudgeMm, int ForwardNudgeMm, double? HeadingCorrectionDeg,
            double? SideMm, double? ForwardMm, double? YawDeg, string Reason)
        {
            public bool IsNone => NudgeMm == 0 && ForwardNudgeMm == 0 && HeadingCorrectionDeg == null;
        }

        /// <param name="seams">This phase's reading.</param>
        /// <param name="offset">The robot's camera calibration, or null.</param>
        /// <param name="robotAhead">Another robot stands in the square the robot faces: its outline
        /// sits right where the seams are, and the one wrong reading found in a by-eye check of 24
        /// came from exactly that.</param>
        public static Plan PlanFor(SeamAnalysis seams, CameraCalibration.Offset? offset, bool robotAhead)
        {
            if (robotAhead) return new Plan(0, 0, null, null, null, null, "another robot directly ahead");
            if (!seams.Trusted) return new Plan(0, 0, null, null, null, null, seams.Verdict);

            double yaw = seams.YawDeg - (offset?.YawDeg ?? 0);
            double side = seams.SideMm!.Value - (offset?.SideMm ?? 0);
            if (Math.Abs(yaw) > MaxYawDeg)
                return new Plan(0, 0, null, side, null, yaw, $"heading {yaw:+0.0;-0.0}° is not believable");

            var notes = new List<string>();
            int nudge = Correction(-side, $"sideways {side:+0.0;-0.0} mm", "right", "left", notes);

            // Forward needs the robot's own centered distance from a calibration made since 2026-12-06.
            double? forward = seams.AheadMm is double z && offset?.AheadMm is double z0 ? z - z0 : null;
            int forwardNudge = 0;
            if (forward is double fwd) forwardNudge = Correction(fwd, $"forward {fwd:+0.0;-0.0} mm", "forward", "back", notes);
            else notes.Add(offset?.AheadMm == null ? "forward not used (no forward calibration)" : "forward not used (no cross seam)");

            double? heading = offset != null ? yaw : null;
            notes.Add(offset != null ? $"heading reference set {yaw:+0.0;-0.0}°" : "heading not used (camera not calibrated)");
            return new Plan(nudge, forwardNudge, heading, side, forward, yaw, string.Join("; ", notes));
        }

        // A drive of 80% of `error` (positive = toward `plus`) when it is 8-20 mm; otherwise none.
        private static int Correction(double error, string reading, string plus, string minus, List<string> notes)
        {
            if (Math.Abs(error) < ThresholdMm) { notes.Add($"{reading}, within {ThresholdMm} mm"); return 0; }
            if (Math.Abs(error) > MaxReadingMm) { notes.Add($"{reading} is over {MaxReadingMm} mm: left for the GM"); return 0; }
            int mm = (int)Math.Round(error * NudgeGain);
            notes.Add($"{reading}: nudge {Math.Abs(mm)} mm {(mm > 0 ? plus : minus)}");
            return mm;
        }
    }
}
