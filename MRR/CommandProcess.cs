using System.Threading.Tasks;
using System.Text;
using System.Net.Sockets;
using System.Net;
using System.Net.Cache;
using MRR.Services;
using MRR.Devices;
using Microsoft.AspNetCore.SignalR;
using MRR.Hubs;
using MRR.Data;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace MRR
{
    // command id
    // command type
    // robot id
    // command to send
    // status id
    // command cat id

    // check for connection to each active robot
    // get list of active commands

    public class PendingCommands : IDisposable
    {
        private readonly DataService _dataService;
        private readonly IHubContext<DataHub> _hubContext;
        private MRRDbContext? _dbContext;

        private List<CommandItem> _commandList;

        public PendingCommands(DataService dataService, IHubContext<DataHub> hubContext)
        {
            _dataService = dataService;
            _hubContext = hubContext;
            _dbContext = _dataService.CreateDbContext();
            _commandList = _dbContext.CommandItems
                .Where(c => c.Turn == _dataService.Turn)
                .ToList();

            // Attach the robot to each command. EF only materializes RobotID; this used to
            // happen invisibly inside CommandItem's RobotID setter via a static Players
            // reference. Doing it here keeps CommandItem.Description and ToString() able to
            // name the robot and its cards, without a static that can silently be unset.
            var players = _dataService.AllPlayers;
            foreach (var command in _commandList)
            {
                command.Robot = players.GetPlayer(p => p.ID == command.RobotID);
            }
        }

        //private Players RobotList => _dataService.AllPlayers;
        
        private MRRDbContext Db
        {
            get
            {
                if (_dbContext == null)
                {
                    _dbContext = _dataService.CreateDbContext();
                }
                return _dbContext;
            }
        }

        public void Dispose()
        {
            if (_dbContext != null)
            {
                _dbContext.Dispose();
                _dbContext = null;
            }
        }

        private List<CommandItem> GetActiveCommandList()
            => _commandList.Where(c => c.StatusID >= 2 && c.StatusID <= 4).ToList();

        public bool ProcessCommands() // make sure state = 7 or 8
        {
            // Both loops below end purely on active.Count (plus _aborted) -- a command blocked
            // on something outside this loop (a "User Input" continue-button command, StatusID
            // stuck at 4) looks no different from one still in flight, so this instance just
            // keeps polling in place until it's unblocked.
            //
            // An earlier version bailed out as soon as one full pass made no progress, on the
            // theory that GameController's background thread would notice, dispose this
            // instance, and call NextState() to try again. In practice that recreated a brand
            // new PendingCommands (a fresh EF DbContext + DB query) and a brand new Thread every
            // ~PollInterval for as long as the wait lasted -- burning a thread and a DB round
            // trip per cycle, spamming "ProcessCommands thread is already running." whenever an
            // external call (the player's continue click) landed while one of those short-lived
            // threads happened to be alive, and occasionally losing outright: GameController.
            // ProcessDbCommand only syncs a *live* PendingCommands' in-memory copy when it finds
            // one, so a write landing in the gap between one incarnation disposing and the next
            // constructing itself fell through to the DB-only fallback, and the next
            // incarnation's fresh query could still lose that race and spin again.
            //
            // Staying alive removes the gap: GameController.ProcessDbCommand always finds this
            // instance non-null while it waits, so a completion lands directly on the same
            // in-memory CommandItem this loop is already polling -- no recreation, no race.
            // The previous turn's end-of-phase capture (and any corrections) runs in the background
            // while the players program; make sure it has finished before any robot moves.
            PhaseFrames.WaitForPending();

            while (!_aborted && MarkCommandsReady() > 0)
            {
                var active = GetActiveCommandList();
                while (!_aborted && active.Count > 0)
                {
                    foreach (CommandItem onecommand in active)
                    {
                        //Console.WriteLine($"{active.Count} Active Command: {onecommand.CommandID}, Robot: {onecommand.RobotID}, Type: {onecommand.CommandType}");

                        ProcessCommand(onecommand);
                    }
                    // refresh active set for the next inner loop iteration
                    active = GetActiveCommandList();
                    PublishSnapshot();

                    // Commands in flight complete on their own threads, and a "User Input"
                    // command completes whenever GameController.ProcessDbCommand is called from
                    // outside this loop -- without this sleep the loop would spin a core polling
                    // either kind of wait.
                    if (active.Count > 0) Thread.Sleep(PollInterval);
                }

                // The loop above skips a publish when one went out moments earlier, so make
                // sure the state the phones end on is the real one.
                PublishSnapshot(force: true);

                if (_aborted) break;

                //Console.WriteLine("Process Commands:Done ");
                // update to next state (post execute state)
                _dataService.ReloadAllData();

            }

            if (_aborted) AbandonTurn();
            else if (_lastPhase > 0)
            {
                // The turn's commands have run out: the end of its last phase. Captured in the
                // background while the players program; the next turn waits for it (above).
                PhaseFrames.Start(_dataService.AllPlayers, _dataService.GetPlayerStatesFromDB, CurrentBoard, _dataService.Turn, _lastPhase);
                _lastPhase = 0;
            }
            return false;
        }

        /// <summary>Phase of the last PhaseStart run, for the end-of-turn PhaseFrames capture.</summary>
        private int _lastPhase;

        // The game's board, for the phase frames' board check (PhaseFrames.Start). The same load the
        // turn planner uses (DataService.Commands), so the check sees the board the moves were planned on.
        // BoardID 0 is the editor's template, never a game board (and what BoardID reads after a
        // restart until something reloads it): no board check then.
        private (int Id, BoardElementCollection? Board) CurrentBoard() =>
            _dataService.BoardID > 0 ? (_dataService.BoardID, _dataService.BoardLoadFromDB(_dataService.BoardID)) : (0, null);

        /// <summary>
        /// Retires whatever never ran, so the turn cannot resume on the next pass or after a
        /// restart. Commands already sent to a robot are left alone: the robot is moving and
        /// its result still has to be recorded.
        ///
        /// The state machine is deliberately not touched. Aborting says "stop"; what to do
        /// next -- reload the previous positions (state 16) or reprogram (state 15) -- is the
        /// GM's call, using controls that already exist.
        /// </summary>
        private void AbandonTurn()
        {
            var pending = _commandList.Where(c => c.StatusID == 1 || c.StatusID == 2).ToList();
            AbandonedCount = pending.Count;

            foreach (var command in pending) command.StatusID = 6; // complete, never executed
            if (pending.Count > 0) Db.SaveChanges();

            Console.WriteLine($"Turn aborted: {AbandonedCount} command(s) abandoned, " +
                              $"{_commandList.Count(c => c.StatusID is 3 or 4)} still in flight.");
            PublishSnapshot(force: true);
        }

        private volatile bool _aborted;

        /// <summary>
        /// Whether Abort() was called during this run. GameController checks this after
        /// ProcessCommands() returns to decide whether to auto-advance the state machine --
        /// an aborted turn leaves that to the GM (see AbandonTurn's remarks).
        /// </summary>
        public bool Aborted => _aborted;

        /// <summary>How many commands were still pending when the turn was aborted.</summary>
        public int AbandonedCount { get; private set; }

        /// <summary>
        /// Stops the turn. The loop notices between commands and stops dispatching; anything
        /// already handed to a robot is beyond recall, since the robot is physically moving.
        ///
        /// This is the safe alternative to freezing the process mid-turn. "mrrctl pause"
        /// suspends the dispatch loop while already-sent AIM commands keep running, so the
        /// board drifts out of step with the state the process resumes believing. See
        /// install/PROCESS_MANAGER.md section 10.1.
        /// </summary>
        public void Abort() => _aborted = true;

        /// <summary>When each command was handed to a robot, for the deadline check.</summary>
        private readonly Dictionary<int, DateTime> _sentAtUtc = [];

        /// <summary>
        /// How long to wait for a robot to finish a command before giving up on it. Generous:
        /// a full-square move plus an IMU-corrected turn takes a few seconds.
        /// </summary>
        private static readonly TimeSpan CommandDeadline = TimeSpan.FromSeconds(10);

        /// <summary>Gap between polls of the in-flight command set.</summary>
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

        private DateTime _lastPublishUtc = DateTime.MinValue;
        private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(100);

        /// <summary>
        /// Pushes the game snapshot to the clients, at most once every 100 ms.
        ///
        /// This loop runs per command, and each publish rebuilt and re-serialized the whole
        /// payload -- for a turn of roughly 130 commands that is 130 full serializations and
        /// broadcasts, on a Pi that is driving robot I/O at the same time. Phones cannot
        /// render faster than this anyway. Pass force to bypass the interval, which the end
        /// of the turn does so the last state is never the one that got skipped.
        /// </summary>
        private void PublishSnapshot(bool force = false)
        {
            var now = DateTime.UtcNow;
            if (!force && now - _lastPublishUtc < PublishInterval) return;
            _lastPublishUtc = now;

            var allDataJson = _dataService.GetAllDataJson();
            _hubContext.Clients.All.SendAsync("AllDataUpdate", allDataJson).GetAwaiter().GetResult();
        }

        public int MarkCommandsReady()
        {
            var result = _commandList.Count(c => c.StatusID >= 2 && c.StatusID <= 4);
            if (result > 0) return result;

            var minSequence = _commandList
                .Where(c => c.StatusID == 1)
                .Min(c => (int?)c.NormalSequence) ?? -1;

            if (minSequence == -1) return 0; // no commands waiting

            // Update DB
            using var db = _dataService.CreateDbContext();
            var affected = db.CommandItems
                .Where(c => c.NormalSequence == minSequence && c.Turn == _dataService.Turn)
                .ExecuteUpdate(s => s.SetProperty(b => b.StatusID, 2));

            // Sync in-memory list
            foreach (var item in _commandList.Where(c => c.NormalSequence == minSequence))
                item.StatusID = 2;

            return affected;
        }

        /// <summary>
        /// GM recovery action (e.g. "clearpause"): forces stuck commands of one type from
        /// one status to another, in both the DB and this instance's in-memory list.
        ///
        /// Without the in-memory sync, a live ProcessCommands loop never sees the DB change
        /// -- it keeps iterating its stale copy of the CommandItem -- and the next
        /// Db.SaveChanges() on that same object (e.g. ProcessCommand's StatusID=4 branch)
        /// silently overwrites the GM's fix. See DB_SYNC_ISSUES.md for the general pattern.
        /// </summary>
        public int ClearStuckCommands(SquareAction commandType, int fromStatus, int toStatus)
        {
            using var db = _dataService.CreateDbContext();
            var affected = db.CommandItems
                .Where(c => c.CommandType == commandType && c.StatusID == fromStatus)
                .ExecuteUpdate(s => s.SetProperty(b => b.StatusID, toStatus));

            foreach (var item in _commandList.Where(c => c.CommandType == commandType && c.StatusID == fromStatus))
                item.StatusID = toStatus;

            return affected;
        }

        /// <summary>
        /// GameController.LoadCurrentGame's startup/new-game sweep: resets any command stuck
        /// "In Progress" (3) or "Script Complete" (4) back to "Ready" (2), across every command
        /// type, in both the DB and this instance's in-memory list. Same reason as
        /// ClearStuckCommands above -- without the in-memory sync, a live ProcessCommands loop
        /// keeps iterating its stale copy and its next SaveChanges() would overwrite the reset.
        /// </summary>
        public int ResetStuckCommands()
        {
            using var db = _dataService.CreateDbContext();
            var affected = db.CommandItems
                .Where(c => c.StatusID == 3 || c.StatusID == 4)
                .ExecuteUpdate(s => s.SetProperty(b => b.StatusID, 2));

            foreach (var item in _commandList.Where(c => c.StatusID == 3 || c.StatusID == 4))
                item.StatusID = 2;

            return affected;
        }

        /// <summary>
        /// Looks up a command by ID in this instance's in-memory list (the live turn's
        /// working set) rather than the DB, so the status DataService.ProcessDbCommand
        /// writes lands on the same object this loop is iterating -- otherwise the loop's
        /// next SaveChanges() on its stale copy would overwrite it. Used by the "player
        /// clicked continue" REST path (Program.cs, /api/player/3) to complete a User Input
        /// command.
        /// </summary>
        public int ProcessDbCommand(int commandId, int newStatus)
        {
            var command = _commandList.FirstOrDefault(c => c.CommandID == commandId);
            if (command == null) return -1;

            var statusId = _dataService.ProcessDbCommand(command, newStatus);
            command.StatusID = statusId;
            return statusId;
        }

        /*
        1	Robot wReply	1	0	0
        2	Robot No Reply	1	0	0
        3	DB	0	1	0
        4	PI	0	0	1
        5	Node 	0	0	0
        6	User Input	0	0	0
        7	Connection	1	0	0

# CommandStatus
#1-Waiting
#2-Ready (should execute now)
#3-Script Command (waiting for Python)
#4-In Progress (python is running)
#5-Script Complete (now update position)
#6-Command Complete

# - Game States
#7 - Run Phase (wait for input)
#8 - Running Phase (in process)

        */
//        private static void LogCommand(CommandItem command, string text)
//            => Console.WriteLine($"");
        private static void LogCommand(CommandItem command, string text)
            => Console.WriteLine($"{text}({command.RobotID})[{command.CommandCatID}]{{{command.CommandType}}}-{command.Value},{command.ValueB}:{command.Description}");

//        public async Task<bool> ExecuteCommand(CommandItem onecommand)

        public bool ProcessCommand(CommandItem onecommand)
        {
            //Console.WriteLine($"Process Command({onecommand.CommandID})[{onecommand.CommandCatID}]{{{onecommand.CommandType}}}{onecommand.Value},{onecommand.ValueB}");

            var robot = _dataService.AllPlayers.GetPlayer(p => p.ID == onecommand.RobotID);
            //var robot = onecommand.Robot;
            switch (onecommand.CommandCatID)
            {
                case 1: // Robot with Reply
                case 2: // Robot No Reply
                    //var robot = _dataService.AllPlayers.GetPlayer(p => p.ID == onecommand.RobotID);
                    if (robot == null)
                    {
                        LogCommand(onecommand, "Robot not found for Command");
                        onecommand.StatusID = 6; // command complete
                        Db.SaveChanges();
                        return true;
                    }

                    if (!robot.isConnected)
                    {
                        LogCommand(onecommand, "Robot not connected for Command");
                        // The socket already dropped (RobotConnection.IsConnected went false
                        // inside SendCommandAsync/ConnectAsync's own catch blocks -- Device
                        // Gateway code, no DB access there), but nothing had told Robots.
                        // ConnectStatusID yet: only an explicit manual Connect/Disconnect used
                        // to write it, so the connection screen kept showing green/Connected
                        // for a robot that had actually gone silent mid-turn. This is the first
                        // point in the turn-execution path that notices, so it's the one that
                        // writes it -- connect-status columns only, never Robots.Status/
                        // StatusColor. PublishSnapshot(), called later in this same polling
                        // loop iteration, broadcasts it; no separate broadcast needed here.
                        _dataService.SetRobotConnectStatus(onecommand.RobotID, tPlayerStatus.NotConnected);
                        onecommand.StatusID = _dataService.ProcessDbCommand(onecommand, 5);
                        return true;
                    }

                    if (onecommand.StatusID == 2)
                    {
                        if (onecommand.CommandCatID != 2)LogCommand(onecommand, "Robot Command    ");
                        
                        onecommand.StatusID = 3; // executing
                        _sentAtUtc[onecommand.CommandID] = DateTime.UtcNow;

                        // Deliberately not awaited: SendRobotCommandAsync waits for the robot
                        // to finish moving and sets StatusID = 4 itself when it does, so the
                        // loop stays responsive meanwhile. What was missing is observing the
                        // failure -- "_ = task" discarded it, so a socket dropping mid-move
                        // left the command at StatusID 3 forever and the loop spinning on it
                        // with no message anywhere.
                        var sentTo = robot;
                        var sentCommand = onecommand;
                        // GM page Timing panel: only commands the loop waits on (with reply).
                        bool timed = onecommand.CommandCatID == 1;
                        long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (timed) CommandTiming.CommandStarted();
                        _ = robot.SendRobotCommandAsync(onecommand).ContinueWith(t =>
                        {
                            if (timed)
                                CommandTiming.CommandFinished(sentTo.ID,
                                    System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                            if (!t.IsFaulted) return;
                            var error = t.Exception?.GetBaseException();
                            Console.WriteLine(
                                $"[robot {sentTo.ID} {sentTo.Name}] send FAILED for command " +
                                $"{sentCommand.CommandID} ({sentCommand.CommandType}): {error?.Message}");
                            sentTo.isConnected = false;   // the socket really is gone
                            sentCommand.StatusID = 4;     // let the turn move on instead of hanging
                        }, TaskScheduler.Default);

                        if (onecommand.CommandCatID == 2)
                        {
                            // don't wait for reply
                            onecommand.StatusID = 4; // not waiting for reply
                        }
                        Db.SaveChanges();
                        return true;
                    }

                    if (onecommand.StatusID == 3)
                    {
                        // Still moving. If it has been too long the robot is not coming back
                        // -- a lost ack, a robot switched off mid-turn -- so say so and move
                        // on rather than spinning here for the rest of the evening.
                        if (_sentAtUtc.TryGetValue(onecommand.CommandID, out var sentAt)
                            && DateTime.UtcNow - sentAt > CommandDeadline)
                        {
                            Console.WriteLine(
                                $"[robot {onecommand.RobotID}] command {onecommand.CommandID} " +
                                $"({onecommand.CommandType}) did not complete within " +
                                $"{CommandDeadline.TotalSeconds:0}s; giving up on it.");
                            _sentAtUtc.Remove(onecommand.CommandID);
                            onecommand.StatusID = 4;
                            Db.SaveChanges();
                        }
                    }

                    if (onecommand.StatusID == 4)
                    {
                        // no reply expected
                        onecommand.StatusID = _dataService.ProcessDbCommand(onecommand, 5);
                    }
                    return true;


                case 3: // DB
                    //LogCommand(onecommand, "Database Command ");
                    // Start of phase N = end of phase N-1: every earlier batch has finished, so all
                    // robots are stopped. One camera frame each, and any corrections (PhaseFrames,
                    // PhaseCorrection; both off unless set). Normally already started during the
                    // "Run Phase" prompt (User Input below); this waits for it before anything moves.
                    if (onecommand.CommandType == SquareAction.PhaseStart)
                    {
                        _lastPhase = onecommand.Phase;
                        if (onecommand.Phase > 1)
                            PhaseFrames.Finish(_dataService.AllPlayers, _dataService.GetPlayerStatesFromDB, CurrentBoard, onecommand.Turn, onecommand.Phase - 1);
                    }
                    // Fire-and-forget LED/sound effect; Play() returns immediately and ignores
                    // commands with no effect or a robot that isn't connected.
                    if (robot != null) RobotEffects.Play(robot, onecommand);
                    onecommand.StatusID = _dataService.ProcessDbCommand(onecommand, -1);
                    return true;

                case 6: // User Input
                    CommandTiming.UserWait(); // waiting on a person -- not a server gap
                    var robotPlayer = _dataService.AllPlayers.GetPlayer(p => p.ID == onecommand.RobotID);
                    if (onecommand.StatusID < 4)
                    {
                        // Phase N's "Run Phase" prompt (its PhaseStart is still to come): all robots
                        // stay stopped until the player taps, so take the end-of-phase N-1 frames now
                        // and the player doesn't wait for them. PhaseStart waits for the result.
                        if (onecommand.Phase > 1 && _commandList.Any(c => c.CommandType == SquareAction.PhaseStart
                                && c.Phase == onecommand.Phase && c.StatusID == 1))
                            PhaseFrames.Start(_dataService.AllPlayers, _dataService.GetPlayerStatesFromDB, CurrentBoard, onecommand.Turn, onecommand.Phase - 1);

                        LogCommand(onecommand, "User Input       ");

                        if (robotPlayer != null)
                        {
                            // MessageCommandID records which CommandList row this message came
                            // from; PlayerMsg is the text itself, read directly by
                            // GetRobotsFromTable() for the broadcast payload. Both are set here
                            // directly rather than relying on RefreshRobotDenormalizedFields() to
                            // join and populate PlayerMsg later, since that join is not run on
                            // every broadcast (see DataService.Players.cs's GetRobotsFromTable()).
                            var escapedMsg = onecommand.Description.Replace("'", "''");
                            _dataService.ExecuteSQL(
                                $"UPDATE Robots SET MessageCommandID = {onecommand.CommandID}, " +
                                $" PlayerMsg = '{escapedMsg}' " +
                                $" WHERE RobotID = {onecommand.RobotID}");

                            onecommand.StatusID = 4;
                            Db.SaveChanges();
                            return false; // wait for user input
                        }
                        return false;
                    }

                    // Still waiting (StatusID==4). ShowMessageToPlayer (CreateCommands.cs)
                    // always wraps a User Input message with SetFlash on/off around it, so the
                    // robot's ring LEDs are flashing for exactly as long as this command blocks.
                    // While that's happening, poll the robot's own touchscreen too, so tapping
                    // the physical robot confirms the prompt the same way tapping the phone's
                    // button does (Program.cs's /api/player/3 -> GameController.ProcessDbCommand
                    // -> this same class's ProcessDbCommand(int, int) below). This loop already
                    // polls every PollInterval while a User Input command is outstanding, so no
                    // extra timer is needed -- just piggyback on it.
                    if (robotPlayer?.Connection?.Flash == true)
                    {
                        var status = robotPlayer.GetStatusAsync().GetAwaiter().GetResult();
                        if (status.Robot.TouchFlags != "0x0000")
                        {
                            LogCommand(onecommand, "Touch Confirmed  ");
                            ProcessDbCommand(onecommand.CommandID, -1);
                            return true;
                        }
                    }
                    return false;

                default:
                    LogCommand(onecommand, "Not processed here");
                    onecommand.StatusID = _dataService.ProcessDbCommand(onecommand, -1);
                    break;
            }

            return false;
        }
    }
}
