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
            bool saved = false, nudged = false;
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
                var offset = CameraCalibration.Get(connection.Hostname);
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
                        if (plan.NudgeMm != 0)
                        {
                            if (stopwatch.Elapsed > LatestNudgeStart) done.Add("too late to nudge");
                            else
                            {
                                nudged = true;
                                done.Add(await connection.NudgeSidewaysAsync(plan.NudgeMm, PhaseCorrection.NudgeSpeed, NudgeTimeout)
                                    ? $"nudged {plan.NudgeMm:+0;-0} mm" : $"nudged {plan.NudgeMm:+0;-0} mm, stopped at the time limit");
                            }
                        }
                        action = done.Count > 0 ? string.Join(", ", done) : "nothing done";
                    }
                    Console.WriteLine($"[phase fix] {player.Name}: {plan.Reason} -> {action}");
                }
                Log(turn, phase, player, connection.Hostname, saved ? file : "", seams, offset, ahead, plan, action);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[phase frames] robot {player.ID}: {ex.Message}");
            }
            return (saved, nudged);
        }

        /// <summary>Another robot on the board stands in the square this robot faces.</summary>
        public static bool RobotAhead(PlayerState robot, IEnumerable<PlayerState> all)
        {
            var ahead = robot.CurrentPos.CalcNewLocation(1);
            return all.Any(other => other.ID != robot.ID && other.IsOnBoard
                                    && other.CurrentPos.X == ahead.X && other.CurrentPos.Y == ahead.Y);
        }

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
                    plan?.NudgeMm.ToString(inv) ?? "", F(plan?.HeadingCorrectionDeg, "F2"), Q(plan?.Reason ?? ""), Q(action));
                lock (_logLock)
                {
                    Directory.CreateDirectory(ImageDirectory);
                    var path = Path.Combine(ImageDirectory, "phase-log.csv");
                    if (!File.Exists(path))
                        File.WriteAllText(path, "time,turn,phase,robot_id,robot,host,frame,verdict,yaw_deg,side_mm,camera_height_mm," +
                                                "offset_yaw_deg,offset_side_mm,robot_ahead,nudge_mm,heading_correction_deg,plan,action\n");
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
