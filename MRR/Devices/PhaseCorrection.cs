namespace MRR.Devices
{
    /// <summary>
    /// Correction once per phase (ROBOT_MOVEMENT_DESIGN.md, "Correction once per phase"). From the
    /// frame PhaseFrames takes at the end of each phase, while every robot is stopped: a robot the
    /// seams show 5-20 mm off sideways gets one straight sideways nudge, one 5-20 mm off forward/back
    /// (since 2026-12-06, robots calibrated since then) one straight forward/back nudge, and a robot whose camera has
    /// been calibrated gets its heading-hold reference set to the heading the board says it should
    /// have (no motion; its next turn takes the error out). On by default since 2026-12-07: GM menu "Align",
    /// GET /api/settings/phase-correction, GridAlignment:PhaseCorrection.
    ///
    /// Numbers from the 2026-11-28 game (275 trusted readings): 80% of robots were within 8 mm,
    /// 20% at 8-20 mm, 2% further. Readings over 20 mm are rare and are where a misread would do
    /// the most harm, so they were logged and left for the GM. Since 2026-12-30 (LargeEnabled) a trusted
    /// two-seam reading of 20-35 mm gets a nudge capped at 20 mm instead; over 35 mm is still left for the GM.
    /// </summary>
    public static class PhaseCorrection
    {
        public static bool Enabled { get; set; } = true;

        /// <summary>
        /// Forward/back nudges (GridAlignment:PhaseCorrectionForward, /api/settings/phase-correction?forward=).
        /// With it off, forward is still measured and logged, just not acted on. Switched on 2026-12-07 after
        /// a game showed steady cross-seam readings and nudges that move what they are asked.
        /// </summary>
        public static bool ForwardEnabled { get; set; }

        /// <summary>
        /// Use the per-robot CameraCalibration offsets (GridAlignment:UseCameraCalibration). Off by default
        /// since 2026-12-07: the cameras are mounted identically, and the calibrations' spread between
        /// robots (-1.7..+0.3 degrees, -2.7..+2.4 mm) was no larger than re-placing one robot by hand (up to
        /// 2.6 degrees, 7 mm), so they measured the hand placement, not the camera. Every robot then uses
        /// SharedOffset: no heading or sideways offset, and the shared forward reference.
        /// </summary>
        public static bool UseCalibration { get; set; }

        /// <summary>
        /// Act only on seams the board says can be read (BoardSeams; GridAlignment:PhaseCorrectionBoardCheck,
        /// /api/settings/phase-correction?boardCheck=). On by default since 2026-12-12. With it off, the
        /// board's verdict is still logged, just not acted on.
        /// </summary>
        public static bool BoardCheckEnabled { get; set; } = true;

        /// <summary>
        /// When the board puts a belt in the square ahead, nudge sideways from the belt reading
        /// (SeamAnalysis.BeltSideMm) instead of leaving the robot alone (GridAlignment:PhaseCorrectionBelts,
        /// /api/settings/phase-correction?belts=). Needs the board check. Heading and forward are not used
        /// there. Built 2026-12-20 from the offline belt prototype; off unless the setting turns it on. When
        /// off, the belt reading is still logged.
        /// </summary>
        public static bool BeltsEnabled { get; set; }

        /// <summary>
        /// Nudge a trusted two-seam sideways reading of MaxReadingMm-MaxLargeReadingMm (20-35 mm)
        /// by at most MaxReadingMm, instead of leaving it for the GM (GridAlignment:PhaseCorrectionLarge,
        /// /api/settings/phase-correction?large=). Built 2026-12-30: "left for the GM" only reached the logs,
        /// and the offsets stayed. On board 17 (12-12 to 12-28) 42 trusted readings over 20 mm on readable
        /// squares, and where a later picture showed the same robot, 9 of 14 were still there; 12-30 had 6
        /// (Spinbot -21 then -28.5 mm). The cap keeps a misread's harm to a normal nudge, and the check picture
        /// after it, and the next phase's picture, take out the rest. Belt readings are not included: one seam
        /// read that far off may be the next column's. Sideways only since 2027-01-01: sideways capped nudges
        /// landed 7 of 7 over two games (18.4-24.5 mm), forward ones 2 of 4; on 01-01 both forward ones acted
        /// on readings about 20 mm off (T10 Hulk: odometry showed the robot moved as asked, the readings before
        /// and after did not fit it). Forward readings over 20 mm are left for the GM again.
        /// </summary>
        public static bool LargeEnabled { get; set; }

        /// <summary>
        /// When the belt reading over the square ahead has nothing (typically a belt across the view: its band
        /// hides the column seams), nudge sideways from the same reading over the square beyond
        /// (SeamAnalysis.FarSideMm), if the board says that square's seams can be read: a pair needs one readable
        /// side, a single seam must be on a readable side (GridAlignment:PhaseCorrectionBeltsFar,
        /// /api/settings/phase-correction?far=). Needs BeltsEnabled. Built 2026-12-30 from the offline across
        /// prototype (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Across prototype"): within 1.6-2.6 mm at p90 of the
        /// two-seam reading, about one more nudge a turn. Like the belt reading, sideways only, and over 20 mm is
        /// left for the GM.
        /// </summary>
        public static bool FarEnabled { get; set; }

        /// <summary>
        /// The offset every robot uses without calibration: no heading or sideways offset, and the shared
        /// forward reference: the cross-seam distance of a centered robot, AheadMm (GridAlignment:
        /// SharedForwardReferenceMm). 104 mm is the median of the 2026-12-07 game's 181 trusted readings
        /// (80% within 96-115 mm), so it assumes robots were centered forward-to-back on average, as they
        /// were sideways; the after-nudge checks will show if it is off.
        /// </summary>
        public static CameraCalibration.Offset SharedOffset { get; private set; } = new(0, 0, 0, DateTime.MinValue, 104);

        public static double? SharedForwardReferenceMm
        {
            get => SharedOffset.AheadMm;
            set => SharedOffset = SharedOffset with { AheadMm = value };
        }

        /// <summary>The offset a robot's readings are corrected with.</summary>
        public static CameraCalibration.Offset OffsetFor(string? hostname) =>
            UseCalibration ? CameraCalibration.Get(hostname) ?? SharedOffset : SharedOffset;

        // 5 mm since 2026-12-08 (was 8): nudges proved accurate (2026-12-08 game: 1.01x asked sideways, 0.99x
        // forward, 0.5-1 mm left over), and the remaining sideways error is slip that is new each phase. At 5 mm
        // that game would have nudged 79 of 206 readings instead of 43; players never waited at 8 mm.
        public const double ThresholdMm = 5;
        public const double MaxReadingMm = 20;
        // With LargeEnabled, readings up to this are nudged (capped at MaxReadingMm). Trusted readings on board 17
        // went up to 35.4 mm; past that the robot is near half a square (38 mm) off and the seams could be the
        // next column's or row's.
        public const double MaxLargeReadingMm = 35;
        // Nudge the full reading: in the 2026-12-07 game, 38 checks right after a nudge showed robots move
        // a median 1.02x what is asked (80% within 0.76-1.16x), so the earlier 0.8 left them ~2 mm short.
        public const double NudgeGain = 1.0;
        public const int NudgeSpeed = 50;
        // A heading this far off is not believed at all: it means the reading is wrong.
        public const double MaxYawDeg = 10;

        /// <summary>
        /// NudgeMm: sideways drive, positive = right. ForwardNudgeMm: straight drive, positive = forward.
        /// 0 = none. HeadingCorrectionDeg: clockwise degrees to add to the robot's current heading for its
        /// heading-hold reference, null = leave it. SideMm / ForwardMm / YawDeg: the reading after the
        /// camera offset (ForwardMm positive = further back than when calibrated), null when not used.
        /// FromBelt: SideMm is the belt reading; FromFar too, and it is the reading over the square beyond.
        /// </summary>
        public record Plan(int NudgeMm, int ForwardNudgeMm, double? HeadingCorrectionDeg,
            double? SideMm, double? ForwardMm, double? YawDeg, string Reason, bool FromBelt = false, bool FromFar = false)
        {
            public bool IsNone => NudgeMm == 0 && ForwardNudgeMm == 0 && HeadingCorrectionDeg == null;
        }

        /// <param name="seams">This phase's reading.</param>
        /// <param name="offset">The robot's camera calibration, or null.</param>
        /// <param name="robotAhead">Another robot stands in the square the robot faces: its outline
        /// sits right where the seams are, and the one wrong reading found in a by-eye check of 24
        /// came from exactly that.</param>
        /// <param name="board">What the board says about the seams in view, or null for no board
        /// check. Side seams that can't be read rule out everything (heading, sideways, and the
        /// camera height forward uses); a far seam that can't be read rules out forward. A belt ahead,
        /// with BeltsEnabled, uses the belt reading for sideways only, readable side seams or not.</param>
        public static Plan PlanFor(SeamAnalysis seams, CameraCalibration.Offset? offset, bool robotAhead,
            BoardSeams.View? board = null)
        {
            if (robotAhead) return new Plan(0, 0, null, null, null, null, "another robot directly ahead");
            bool checkBoard = board != null && BoardCheckEnabled;
            if (checkBoard && board!.BeltAhead && BeltsEnabled) return BeltPlan(seams, offset, board);
            if (checkBoard && !board!.SideSeams) return new Plan(0, 0, null, null, null, null, "board: " + board.Reason);
            if (!seams.Trusted) return new Plan(0, 0, null, null, null, null, seams.Verdict);

            double yaw = seams.YawDeg - (offset?.YawDeg ?? 0);
            double side = seams.SideMm!.Value - (offset?.SideMm ?? 0);
            if (Math.Abs(yaw) > MaxYawDeg)
                return new Plan(0, 0, null, side, null, yaw, $"heading {yaw:+0.0;-0.0}° is not believable");

            var notes = new List<string>();
            int nudge = Correction(-side, $"sideways {side:+0.0;-0.0} mm", "right", "left", notes, LargeEnabled);

            // Forward needs the robot's own centered distance from a calibration made since 2026-12-06.
            double? forward = seams.AheadMm is double z && offset?.AheadMm is double z0 ? z - z0 : null;
            int forwardNudge = 0;
            if (forward is double fb && checkBoard && !board!.CrossSeam) notes.Add($"forward {fb:+0.0;-0.0} mm not used (board: {board.Reason})");
            else if (forward is double fwd && !ForwardEnabled) notes.Add($"forward {fwd:+0.0;-0.0} mm (measured only)");
            else if (forward is double fwd2) forwardNudge = Correction(fwd2, $"forward {fwd2:+0.0;-0.0} mm", "forward", "back", notes);
            else notes.Add(offset?.AheadMm == null ? "forward not used (no forward calibration)" : "forward not used (no cross seam)");

            double? heading = offset != null ? yaw : null;
            notes.Add(offset != null ? $"heading reference set {yaw:+0.0;-0.0}°" : "heading not used (camera not calibrated)");
            return new Plan(nudge, forwardNudge, heading, side, forward, yaw, string.Join("; ", notes));
        }

        // A belt in the square ahead: sideways from the belt reading, nothing else. Its seams are told from the
        // belt print by the floor beside them, which says nothing about the heading or the far seam.
        private static Plan BeltPlan(SeamAnalysis seams, CameraCalibration.Offset? offset, BoardSeams.View board)
        {
            if (seams.BeltSideMm is not double belt)
            {
                string why = "belt: " + (seams.BeltVerdict ?? "not read");
                if (!FarEnabled || !(board.BeyondLeft || board.BeyondRight))
                    return new Plan(0, 0, null, null, null, null, why, FromBelt: true);
                // The square beyond: a pair needs one readable side, a single seam its own side readable.
                string? far = seams.FarVerdict;
                bool usable = seams.FarSideMm != null && (far == "pair"
                    || far == "left seam" && board.BeyondLeft || far == "right seam" && board.BeyondRight);
                if (!usable)
                    return new Plan(0, 0, null, null, null, null,
                        why + "; beyond: " + (seams.FarSideMm != null ? $"{far} on the unreadable side" : far ?? "not read"), FromBelt: true);
                double fs = seams.FarSideMm!.Value - (offset?.SideMm ?? 0);
                var fnotes = new List<string> { why };
                int fnudge = Correction(-fs, $"beyond {far}: sideways {fs:+0.0;-0.0} mm", "right", "left", fnotes);
                return new Plan(fnudge, 0, null, fs, null, null, string.Join("; ", fnotes), FromBelt: true, FromFar: true);
            }
            double side = belt - (offset?.SideMm ?? 0);
            var notes = new List<string>();
            int nudge = Correction(-side, $"belt {seams.BeltVerdict}: sideways {side:+0.0;-0.0} mm", "right", "left", notes);
            return new Plan(nudge, 0, null, side, null, null, string.Join("; ", notes), FromBelt: true);
        }

        // A drive of NudgeGain x `error` (positive = toward `plus`) when it is ThresholdMm-MaxReadingMm; otherwise none.
        // With `large`, MaxReadingMm-MaxLargeReadingMm gets a drive of MaxReadingMm toward `plus`/`minus` ("capped").
        private static int Correction(double error, string reading, string plus, string minus, List<string> notes, bool large = false)
        {
            if (Math.Abs(error) < ThresholdMm) { notes.Add($"{reading}, within {ThresholdMm} mm"); return 0; }
            if (Math.Abs(error) > MaxReadingMm)
            {
                if (!large || Math.Abs(error) > MaxLargeReadingMm)
                {
                    notes.Add($"{reading} is over {(large ? MaxLargeReadingMm : MaxReadingMm)} mm: left for the GM");
                    return 0;
                }
                int capped = (int)(Math.Sign(error) * MaxReadingMm);
                notes.Add($"{reading} is over {MaxReadingMm} mm: nudge {MaxReadingMm} mm {(capped > 0 ? plus : minus)} (capped)");
                return capped;
            }
            int mm = (int)Math.Round(error * NudgeGain);
            notes.Add($"{reading}: nudge {Math.Abs(mm)} mm {(mm > 0 ? plus : minus)}");
            return mm;
        }
    }
}
