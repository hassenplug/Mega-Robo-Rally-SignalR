using System.Diagnostics;
using System.Globalization;

namespace MRR.Devices
{
    /// <summary>
    /// One camera frame from every connected robot at the end of each phase of a turn, taken while
    /// all robots are stopped: saved as a record of where they ended up (Enabled), read with
    /// SeamDetector, and acted on by PhaseCorrection when that is switched on.
    ///
    /// Timing: the end of phase N-1 is captured during phase N's "Run Phase" prompt (Start, from the
    /// command loop's User Input step), so the players don't wait for it; phase N's PhaseStart then
    /// waits for it to finish (Finish) before any robot moves. The end of the turn's last phase is
    /// captured in the background while the players program, and the next turn's command loop waits
    /// for it first (WaitForPending). Robots are handled in parallel, each within a few seconds, and
    /// nothing here throws.
    ///
    /// Files: {ImageDirectory}/T{turn}_P{phase}_{robot}_{hostname}_{time}.jpg, and one line per robot
    /// per phase in {ImageDirectory}/phase-log.csv (the reading and what was done), since the server
    /// log does not survive a reboot of the Pi.
    /// </summary>
    public static class PhaseFrames
    {
        /// <summary>Save the frames (GridAlignment:CapturePhaseFrames, /api/settings/phase-frames).</summary>
        public static bool Enabled { get; set; }

        public static string ImageDirectory { get; set; } = Path.Combine("images", "phase");

        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(7);
        private const int CameraTimeoutMs = 3000;
        // A nudge is only started this soon after the capture began, and given this long to finish,
        // so a robot is never still moving when the waiting command loop carries on.
        private static readonly TimeSpan LatestNudgeStart = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan NudgeTimeout = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan LatestForwardStart = TimeSpan.FromSeconds(4.5);
        // After a nudge, one more frame shows how far the robot really moved. Only started this
        // soon, with a short camera timeout, so it still ends inside MaxWait; it moves nothing.
        private static readonly TimeSpan LatestCheckStart = TimeSpan.FromSeconds(4.8);
        private const int CheckCameraTimeoutMs = 1500;

        private static readonly object _lock = new();
        private static readonly object _logLock = new();
        private static Task? _pending;
        private static (int Turn, int Phase) _pendingKey = (-1, -1);

        private static bool Active => Enabled || PhaseCorrection.Enabled;

        /// <summary>
        /// Starts the end-of-phase capture for every connected robot in the background, unless it
        /// was already started for this turn and phase. All robots must be stopped.
        /// </summary>
        /// <param name="connections">DataService.AllPlayers: the robot connections. It carries no
        /// game state (no position, no status), so that comes from loadStates.</param>
        /// <param name="loadStates">The robots' positions and status from the database
        /// (DataService.GetPlayerStatesFromDB), read once here when a capture starts.</param>
        public static void Start(IEnumerable<Player> connections, Func<IReadOnlyList<PlayerState>> loadStates, int turn, int phase)
        {
            if (!Active) return;
            try
            {
                lock (_lock)
                {
                    if (_pending != null && _pendingKey == (turn, phase)) return;
                    var robots = connections.ToList();
                    IReadOnlyList<PlayerState> states;
                    try { states = loadStates(); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[phase frames] could not read robot positions: {ex.Message}; no corrections this phase");
                        states = [];
                    }
                    var previous = _pending;
                    _pendingKey = (turn, phase);
                    _pending = Task.Run(async () =>
                    {
                        if (previous != null) await Task.WhenAny(previous, Task.Delay(MaxWait));
                        await RunAsync(robots, states, turn, phase);
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[phase frames] turn {turn} phase {phase}: {ex.Message}");
            }
        }

        /// <summary>Start (if not started yet) and wait for this turn and phase's capture.</summary>
        public static void Finish(IEnumerable<Player> connections, Func<IReadOnlyList<PlayerState>> loadStates, int turn, int phase)
        {
            Start(connections, loadStates, turn, phase);
            WaitForPending();
        }

        /// <summary>Waits (at most MaxWait) for whatever capture is running.</summary>
        public static void WaitForPending()
        {
            Task? pending;
            lock (_lock) pending = _pending;
            if (pending == null) return;
            try
            {
                if (!pending.Wait(MaxWait))
                    Console.WriteLine($"[phase frames] still running after {MaxWait.TotalSeconds:0} s; carrying on");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[phase frames] {ex.Message}");
            }
        }

        private static async Task RunAsync(List<Player> connections, IReadOnlyList<PlayerState> states, int turn, int phase)
        {
            var robots = connections.Where(p => p.isConnected && p.Connection != null).ToList();
            if (robots.Count == 0) return;
            var stopwatch = Stopwatch.StartNew();
            var results = await Task.WhenAll(robots.Select(p => OneRobotAsync(p, states, turn, phase, stopwatch)));
            Console.WriteLine($"[phase frames] turn {turn} phase {phase}: {results.Count(r => r.Saved)} saved, " +
                              $"{results.Count(r => r.Nudged)} nudged, of {robots.Count}, in {stopwatch.ElapsedMilliseconds} ms");
        }

        private static async Task<(bool Saved, bool Nudged)> OneRobotAsync(Player player, IReadOnlyList<PlayerState> states, int turn, int phase, Stopwatch stopwatch)
        {
            bool saved = false, nudged = false, nudgeStopped = false;
            try
            {
                var connection = player.Connection!;
                var bytes = await connection.GetCameraImageAsync(CameraTimeoutMs, saveCopy: false);
                if (bytes == null)
                {
                    Log(turn, phase, player, connection.Hostname, "", SeamAnalysis.None, null, false, null, "no frame");
                    return (false, false);
                }
                var image = GridAlignmentAgent.ExtractImageBytes(bytes);
                var file = $"T{turn:00}_P{phase}_{Safe(player.Name)}_{Safe(connection.Hostname)}_{DateTime.Now:HHmmss_fff}.jpg";
                if (Enabled)
                {
                    Directory.CreateDirectory(ImageDirectory);
                    await File.WriteAllBytesAsync(Path.Combine(ImageDirectory, file), image);
                    saved = true;
                }

                var seams = SeamDetector.Analyze(image);
                var offset = PhaseCorrection.OffsetFor(connection.Hostname);
                // Position and status come from the database snapshot: a robot without one is
                // treated as off the board, so it is never nudged.
                var state = states.FirstOrDefault(s => s.ID == player.ID);
                bool onBoard = state?.IsOnBoard == true;
                bool ahead = state != null && RobotAhead(state, states);
                var plan = PhaseCorrection.PlanFor(seams, offset, ahead);

                string action = onBoard ? "measured only" : "measured only (not on the board)";
                if (PhaseCorrection.Enabled)
                {
                    if (!onBoard) action = "not on the board";
                    else if (plan.IsNone) action = "nothing to do";
                    else
                    {
                        var done = new List<string>();
                        if (plan.HeadingCorrectionDeg is double h && await connection.SetHeadingFromBoardAsync(h))
                            done.Add("heading reference set");
                        // Sideways first, then forward/back, each straight and each only while it can
                        // still finish inside MaxWait.
                        bool allStopped = true;
                        foreach (var (mm, sideways, latest, word) in new[] {
                                     (plan.NudgeMm, true, LatestNudgeStart, "sideways"),
                                     (plan.ForwardNudgeMm, false, LatestForwardStart, "forward") })
                        {
                            if (mm == 0) continue;
                            if (stopwatch.Elapsed > latest) { done.Add($"too late to nudge {word}"); continue; }
                            nudged = true;
                            bool stopped = await connection.NudgeAsync(mm, sideways, PhaseCorrection.NudgeSpeed, NudgeTimeout);
                            allStopped &= stopped;
                            done.Add($"nudged {word} {mm:+0;-0} mm" + (stopped ? "" : ", stopped at the time limit"));
                        }
                        nudgeStopped = nudged && allStopped;
                        action = done.Count > 0 ? string.Join(", ", done) : "nothing done";
                    }
                    Console.WriteLine($"[phase fix] {player.Name}: {plan.Reason} -> {action}");
                }
                Log(turn, phase, player, connection.Hostname, saved ? file : "", seams, offset, ahead, plan, action);

                if (nudgeStopped && stopwatch.Elapsed < LatestCheckStart)
                    await CheckAfterNudgeAsync(player, connection, turn, phase, seams, offset, plan);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[phase frames] robot {player.ID}: {ex.Message}");
            }
            return (saved, nudged);
        }

        /// <summary>
        /// One frame right after a nudge, logged as its own line ("check after nudge"): the sideways and
        /// forward readings before and after, to compare with what was asked. The next phase's frame
        /// can't show this, because that phase's own moves come first.
        /// </summary>
        private static async Task CheckAfterNudgeAsync(Player player, RobotConnection connection, int turn, int phase,
            SeamAnalysis before, CameraCalibration.Offset? offset, PhaseCorrection.Plan plan)
        {
            var bytes = await connection.GetCameraImageAsync(CheckCameraTimeoutMs, saveCopy: false);
            if (bytes == null)
            {
                Log(turn, phase, player, connection.Hostname, "", SeamAnalysis.None, offset, false, null,
                    $"check after nudge {plan.NudgeMm:+0;-0}/{plan.ForwardNudgeMm:+0;-0} mm: no frame");
                return;
            }
            var image = GridAlignmentAgent.ExtractImageBytes(bytes);
            var file = $"T{turn:00}_P{phase}_{Safe(player.Name)}_{Safe(connection.Hostname)}_{DateTime.Now:HHmmss_fff}_check.jpg";
            if (Enabled) await File.WriteAllBytesAsync(Path.Combine(ImageDirectory, file), image);

            var after = SeamDetector.Analyze(image);
            var parts = new List<string>();
            if (!after.Trusted) parts.Add(after.Verdict);
            else
            {
                if (plan.NudgeMm != 0 && before.SideMm is double b && after.SideMm is double a)
                    parts.Add($"sideways {b - (offset?.SideMm ?? 0):+0.0;-0.0} -> {a - (offset?.SideMm ?? 0):+0.0;-0.0} mm, moved {a - b:+0.0;-0.0} mm (asked {plan.NudgeMm:+0;-0})");
                if (plan.ForwardNudgeMm != 0 && before.AheadMm is double zb && after.AheadMm is double za)
                    parts.Add($"ahead {zb:F1} -> {za:F1} mm, moved forward {zb - za:+0.0;-0.0} mm (asked {plan.ForwardNudgeMm:+0;-0})");
                if (parts.Count == 0) parts.Add("no comparable reading");
            }
            string action = "check after nudge: " + string.Join("; ", parts);
            Console.WriteLine($"[phase fix] {player.Name}: {action}");
            Log(turn, phase, player, connection.Hostname, Enabled ? file : "", after, offset, false, null, action);
        }

        /// <summary>Another robot on the board stands in the square this robot faces.</summary>
        public static bool RobotAhead(PlayerState robot, IEnumerable<PlayerState> all)
        {
            var ahead = robot.CurrentPos.CalcNewLocation(1);
            return all.Any(other => other.ID != robot.ID && other.IsOnBoard
                                    && other.CurrentPos.X == ahead.X && other.CurrentPos.Y == ahead.Y);
        }

        private const string LogHeader =
            "time,turn,phase,robot_id,robot,host,frame,verdict,yaw_deg,side_mm,camera_height_mm," +
            "offset_yaw_deg,offset_side_mm,robot_ahead,nudge_mm,heading_correction_deg,plan,action," +
            "ahead_mm,offset_ahead_mm,forward_nudge_mm";
        private static bool _logChecked;

        private static void Log(int turn, int phase, Player player, string? host, string file, SeamAnalysis seams,
            CameraCalibration.Offset? offset, bool ahead, PhaseCorrection.Plan? plan, string action)
        {
            try
            {
                var inv = CultureInfo.InvariantCulture;
                string F(double? v, string fmt) => v is double d ? d.ToString(fmt, inv) : "";
                string Q(string s) => "\"" + s.Replace("\"", "'") + "\"";
                var line = string.Join(",",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv), turn, phase, player.ID, Q(player.Name), host ?? "", file,
                    Q(seams.Verdict), F(seams.HasVanishingPoint ? seams.YawDeg : null, "F2"), F(seams.SideMm, "F1"),
                    F(seams.CameraHeightMm, "F1"), F(offset?.YawDeg, "F2"), F(offset?.SideMm, "F1"), ahead ? "1" : "0",
                    plan?.NudgeMm.ToString(inv) ?? "", F(plan?.HeadingCorrectionDeg, "F2"), Q(plan?.Reason ?? ""), Q(action),
                    F(seams.AheadMm, "F1"), F(offset?.AheadMm, "F1"), plan?.ForwardNudgeMm.ToString(inv) ?? "");
                lock (_logLock)
                {
                    Directory.CreateDirectory(ImageDirectory);
                    var path = Path.Combine(ImageDirectory, "phase-log.csv");
                    // A log written with older columns is kept under a dated name and a new one started.
                    if (!_logChecked && File.Exists(path) && File.ReadLines(path).FirstOrDefault() != LogHeader)
                        File.Move(path, Path.Combine(ImageDirectory, $"phase-log-until-{DateTime.Now:yyyyMMdd-HHmmss}.csv"));
                    _logChecked = true;
                    if (!File.Exists(path)) File.WriteAllText(path, LogHeader + "\n");
                    File.AppendAllText(path, line + "\n");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[phase frames] log: {ex.Message}");
            }
        }

        private static string Safe(string? text) =>
            string.Concat((text ?? "unknown").Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
    }
}
