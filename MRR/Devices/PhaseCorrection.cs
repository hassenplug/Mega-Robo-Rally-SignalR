namespace MRR.Devices
{
    /// <summary>
    /// Correction once per phase (ROBOT_MOVEMENT_DESIGN.md, "Correction once per phase"). From the
    /// frame PhaseFrames takes at the end of each phase, while every robot is stopped: a robot the
    /// seams show 8-20 mm off sideways gets one straight sideways nudge, and a robot whose camera has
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
        /// NudgeMm: sideways drive, positive = right, 0 = none. HeadingCorrectionDeg: clockwise degrees
        /// to add to the robot's current heading for its heading-hold reference, null = leave it.
        /// SideMm / YawDeg: the reading after the camera offset, null when not used.
        /// </summary>
        public record Plan(int NudgeMm, double? HeadingCorrectionDeg, double? SideMm, double? YawDeg, string Reason)
        {
            public bool IsNone => NudgeMm == 0 && HeadingCorrectionDeg == null;
        }

        /// <param name="seams">This phase's reading.</param>
        /// <param name="offset">The robot's camera calibration, or null.</param>
        /// <param name="robotAhead">Another robot stands in the square the robot faces: its outline
        /// sits right where the seams are, and the one wrong reading found in a by-eye check of 24
        /// came from exactly that.</param>
        public static Plan PlanFor(SeamAnalysis seams, CameraCalibration.Offset? offset, bool robotAhead)
        {
            if (robotAhead) return new Plan(0, null, null, null, "another robot directly ahead");
            if (!seams.Trusted) return new Plan(0, null, null, null, seams.Verdict);

            double yaw = seams.YawDeg - (offset?.YawDeg ?? 0);
            double side = seams.SideMm!.Value - (offset?.SideMm ?? 0);
            if (Math.Abs(yaw) > MaxYawDeg)
                return new Plan(0, null, side, yaw, $"heading {yaw:+0.0;-0.0}° is not believable");

            double? heading = offset != null ? yaw : null;
            string headingNote = offset != null
                ? $"heading reference set {yaw:+0.0;-0.0}°"
                : "heading not used (camera not calibrated)";

            if (Math.Abs(side) < ThresholdMm)
                return new Plan(0, heading, side, yaw, $"sideways {side:+0.0;-0.0} mm, within {ThresholdMm} mm; {headingNote}");
            if (Math.Abs(side) > MaxReadingMm)
                return new Plan(0, heading, side, yaw, $"sideways {side:+0.0;-0.0} mm is over {MaxReadingMm} mm: left for the GM; {headingNote}");

            int nudge = (int)Math.Round(-side * NudgeGain);   // right of center (+) -> move left (-)
            return new Plan(nudge, heading, side, yaw,
                $"sideways {side:+0.0;-0.0} mm: nudge {Math.Abs(nudge)} mm {(nudge > 0 ? "right" : "left")}; {headingNote}");
        }
    }
}
