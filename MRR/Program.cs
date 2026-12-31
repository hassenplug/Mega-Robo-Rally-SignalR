using MRR.Hubs;
using MRR.Services;
using Microsoft.AspNetCore.SignalR;
using MRR.Controller;
using MRR;
using MRR.Data;
using MRR.Admin;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// RobotConnections has no dependency on DataService -- it dials the Robots/RobotBodies/
// RobotBases tables itself via IConfiguration's connection string -- so it can register
// before it.
builder.Services.AddSingleton<MRR.Devices.RobotConnections>();

// Register DataService first so we can use its connection string
builder.Services.AddSingleton<DataService>();

/*
// Add database context factory using DataService's connection string
builder.Services.AddDbContextFactory<MRRDbContext>((serviceProvider, options) =>
{
    var dataService = serviceProvider.GetRequiredService<DataService>();
    options.UseMySql(
        dataService.ConnectionString,
        new MySqlServerVersion(new Version(8, 0, 0))
    );
});
*/

// Register SignalR before GameController so IHubContext<DataHub> is available
builder.Services.AddSignalR();
builder.Services.AddSingleton<GameController>();
builder.Services.AddSingleton<AdminAudit>();
builder.Services.AddSingleton<AdminAccess>();

var app = builder.Build();

// Where camera frames and grid-alignment debug images are saved. Relative paths resolve
// against the working directory (/srv/mrr/game under systemd).
GridAlignmentAgent.ImageDirectory =
    app.Configuration["GridAlignment:ImageDirectory"] ?? GridAlignmentAgent.ImageDirectory;
MRR.Devices.PhaseFrames.Enabled = app.Configuration.GetValue("GridAlignment:CapturePhaseFrames", false);
MRR.Devices.PhaseFrames.ImageDirectory =
    app.Configuration["GridAlignment:PhaseImageDirectory"] ?? MRR.Devices.PhaseFrames.ImageDirectory;
MRR.Devices.PhaseCorrection.Enabled = app.Configuration.GetValue("GridAlignment:PhaseCorrection", true);
MRR.Devices.PhaseCorrection.ForwardEnabled = app.Configuration.GetValue("GridAlignment:PhaseCorrectionForward", false);
MRR.Devices.PhaseCorrection.UseCalibration = app.Configuration.GetValue("GridAlignment:UseCameraCalibration", false);
MRR.Devices.PhaseCorrection.BoardCheckEnabled = app.Configuration.GetValue("GridAlignment:PhaseCorrectionBoardCheck", true);
MRR.Devices.PhaseCorrection.BeltsEnabled = app.Configuration.GetValue("GridAlignment:PhaseCorrectionBelts", false);
MRR.Devices.PhaseCorrection.LargeEnabled = app.Configuration.GetValue("GridAlignment:PhaseCorrectionLarge", false);
MRR.Devices.PhaseCorrection.FarEnabled = app.Configuration.GetValue("GridAlignment:PhaseCorrectionBeltsFar", false);
MRR.Devices.RobotConnection.CompensateDriveHeading = app.Configuration.GetValue("Movement:CompensateDriveHeading", true);
MRR.Devices.MoveLog.Enabled = app.Configuration.GetValue("Movement:LogMoves", true);
MRR.Devices.RobotConnection.TurnTrimRightDeg = app.Configuration.GetValue("Movement:TurnTrimRightDeg", 0.45);
MRR.Devices.RobotConnection.TurnTrimLeftDeg = app.Configuration.GetValue("Movement:TurnTrimLeftDeg", 0.75);
MRR.Devices.RobotConnection.RecalibrateImuEachTurn = app.Configuration.GetValue("Movement:RecalibrateImuEachTurn", true);
MRR.Devices.PhaseCorrection.SharedForwardReferenceMm =
    app.Configuration.GetValue("GridAlignment:SharedForwardReferenceMm", 104.0);
MRR.Devices.CameraCalibration.FilePath =
    app.Configuration["GridAlignment:CameraCalibrationFile"] ?? MRR.Devices.CameraCalibration.FilePath;
MRR.Devices.CameraCalibration.Load();

// Force GameController singleton construction at startup so LoadCurrentGame
// runs immediately (connects to robots, reloads game data).
app.Services.GetRequiredService<GameController>();

// UseDefaultFiles must come first, or "/" is never rewritten to index.html and returns
// 404 -- which is why phones had to be pointed at the explicit filename.
app.UseDefaultFiles();
// no-cache: browsers keep their copy but check it (ETag) on every load. Without it, a phone's
// normal reload re-checks only the page and can keep running an old js/loadrobots.js after a
// deploy -- the reason logout.html has a Hard Reload button.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache"
});

app.MapHub<DataHub>("/datahub");

// ── Admin & Diagnostics ─────────────────────────────────────────────────────
// Replaces /api/table. Audited, reloads game state after every write. Loopback always;
// remote only when Admin:AllowRemote and Admin:ApiKey are configured (see AdminAccess).
app.MapAdminApi(app.Services.GetRequiredService<AdminAudit>(),
                app.Services.GetRequiredService<AdminAccess>());

// ── Turn execution control ──────────────────────────────────────────────────
// Stops a turn that is going wrong. Until now there was no way to do that short of
// restarting the process -- and freezing it mid-turn is worse, because already-sent robot
// commands keep running while the dispatch loop is suspended.
app.MapPost("/api/execution/abort", (GameController gameController) =>
    gameController.AbortTurn()
        ? Results.Ok(new { aborted = true, note = "Dispatch stopped. Commands already sent are still moving their robots. Use Reload Position (state 16) or Create Program (state 15) to recover." })
        : Results.Ok(new { aborted = false, note = "No turn is running." }));

// ── System power ────────────────────────────────────────────────────────────
// GM menu "Shut Down Pi": a clean power-off, so the SD card isn't mid-write when the power
// is pulled. Only from the Pi's own screen (loopback, the kiosk's 127.0.0.1:5000): the game
// host listens on the whole game WiFi, and no player's phone should be able to turn it off.
// Allowed by the polkit rule install/service/install.sh adds; without it systemctl fails
// and the error comes back here.
app.MapPost("/api/system/poweroff", (HttpContext context) =>
{
    if (!AdminAccess.IsLoopback(context.Connection.RemoteIpAddress))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    Console.WriteLine($"[system] power-off requested from {context.Connection.RemoteIpAddress}");
    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
    {
        FileName = "systemctl",
        ArgumentList = { "poweroff" },
        RedirectStandardError = true,
    });
    if (process == null)
        return Results.Problem("Could not run systemctl.");
    string error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        Console.WriteLine($"[system] power-off failed ({process.ExitCode}): {error}");
        return Results.Problem($"Power-off refused: {error.Trim()}");
    }
    return Results.Ok(new { poweringOff = true });
});

// ── Settings API ────────────────────────────────────────────────────────────

app.MapGet("/api/settings/robot-screen", (bool enabled, GameController gameController) =>
{
    GameController.UseRobotScreen = enabled;
    Console.WriteLine($"UseRobotScreen set to {enabled}");
    return Results.Ok(new { UseRobotScreen = enabled });
});

// Correction once per phase from the end-of-phase frames (MRR.Devices.PhaseCorrection; the GM
// menu's "Align" button). Without ?enabled it just reports the current setting.
app.MapGet("/api/settings/phase-correction", (bool? enabled, bool? forward, bool? boardCheck, bool? belts, bool? large, bool? far) =>
{
    if (enabled is bool on)
    {
        MRR.Devices.PhaseCorrection.Enabled = on;
        Console.WriteLine($"PhaseCorrection set to {on}");
    }
    if (forward is bool fwd)
    {
        MRR.Devices.PhaseCorrection.ForwardEnabled = fwd;
        Console.WriteLine($"PhaseCorrection forward set to {fwd}");
    }
    if (boardCheck is bool bc)
    {
        MRR.Devices.PhaseCorrection.BoardCheckEnabled = bc;
        Console.WriteLine($"PhaseCorrection board check set to {bc}");
    }
    if (belts is bool bt)
    {
        MRR.Devices.PhaseCorrection.BeltsEnabled = bt;
        Console.WriteLine($"PhaseCorrection belts set to {bt}");
    }
    if (large is bool lg)
    {
        MRR.Devices.PhaseCorrection.LargeEnabled = lg;
        Console.WriteLine($"PhaseCorrection large readings set to {lg}");
    }
    if (far is bool fr)
    {
        MRR.Devices.PhaseCorrection.FarEnabled = fr;
        Console.WriteLine($"PhaseCorrection belts read beyond set to {fr}");
    }
    return Results.Ok(new
    {
        phaseCorrection = MRR.Devices.PhaseCorrection.Enabled,
        forward = MRR.Devices.PhaseCorrection.ForwardEnabled,
        boardCheck = MRR.Devices.PhaseCorrection.BoardCheckEnabled,
        belts = MRR.Devices.PhaseCorrection.BeltsEnabled,
        large = MRR.Devices.PhaseCorrection.LargeEnabled,
        far = MRR.Devices.PhaseCorrection.FarEnabled,
        capturePhaseFrames = MRR.Devices.PhaseFrames.Enabled,
    });
});

// Game moves: drive-heading compensation and the per-move log (MRR.Devices.RobotConnection,
// MRR.Devices.MoveLog). Without parameters it just reports the current settings.
app.MapGet("/api/settings/movement", (bool? compensate, bool? log, double? trimRight, double? trimLeft, bool? recalibrateImu) =>
{
    // A turn trim is a fraction of a degree; anything past 3 is a typo that would leave turns visibly short.
    if (trimRight is double r && Math.Abs(r) > 3 || trimLeft is double lt && Math.Abs(lt) > 3)
        return Results.BadRequest("turn trims must be between -3 and 3 degrees");
    if (trimRight is double tr)
    {
        MRR.Devices.RobotConnection.TurnTrimRightDeg = tr;
        Console.WriteLine($"TurnTrimRightDeg set to {tr}");
    }
    if (trimLeft is double tl)
    {
        MRR.Devices.RobotConnection.TurnTrimLeftDeg = tl;
        Console.WriteLine($"TurnTrimLeftDeg set to {tl}");
    }
    if (compensate is bool c)
    {
        MRR.Devices.RobotConnection.CompensateDriveHeading = c;
        Console.WriteLine($"CompensateDriveHeading set to {c}");
    }
    if (log is bool l)
    {
        MRR.Devices.MoveLog.Enabled = l;
        Console.WriteLine($"LogMoves set to {l}");
    }
    if (recalibrateImu is bool ri)
    {
        MRR.Devices.RobotConnection.RecalibrateImuEachTurn = ri;
        Console.WriteLine($"RecalibrateImuEachTurn set to {ri}");
    }
    return Results.Ok(new
    {
        compensateDriveHeading = MRR.Devices.RobotConnection.CompensateDriveHeading,
        logMoves = MRR.Devices.MoveLog.Enabled,
        turnTrimRightDeg = MRR.Devices.RobotConnection.TurnTrimRightDeg,
        turnTrimLeftDeg = MRR.Devices.RobotConnection.TurnTrimLeftDeg,
        recalibrateImuEachTurn = MRR.Devices.RobotConnection.RecalibrateImuEachTurn,
    });
});

// One camera frame from every robot at the end of each phase (MRR.Devices.PhaseFrames).
// Without ?enabled it just reports the current setting.
app.MapGet("/api/settings/phase-frames", (bool? enabled) =>
{
    if (enabled is bool on)
    {
        MRR.Devices.PhaseFrames.Enabled = on;
        Console.WriteLine($"CapturePhaseFrames set to {on}");
    }
    return Results.Ok(new { capturePhaseFrames = MRR.Devices.PhaseFrames.Enabled, directory = MRR.Devices.PhaseFrames.ImageDirectory });
});

// Liveness probe for mrr-health.service. Deliberately cheap and side-effect free:
// no SignalR broadcast (unlike /api/alldata) and no dependency on a static file path
// (unlike /index.html, which the probe uses today only because "/" returns 404 —
// UseStaticFiles is registered before UseDefaultFiles above).
// Set MRR_HEALTH_URL=http://127.0.0.1:5000/api/health in /etc/default/mrr to use it.
app.MapGet("/api/health", (GameController gameController) =>
    Results.Ok(new { status = "ok", state = gameController.GameState }));

// Read-only twin of /api/alldata for polling clients (the ESP32 player stations,
// documents/ESP32_PLAYER_STATION_DESIGN.md): same json, but no SignalR broadcast -- /api/alldata
// pushes to every connected client on each call, so six stations polling it every second would
// flood every phone and the GM page.
app.MapGet("/api/state", (DataService dataService) =>
    Results.Content(dataService.GetAllDataJson(), "application/json"));

app.MapGet("/api/alldata", (DataService dataService, IHubContext<DataHub> hubContext) =>
{
    var dataout = dataService.GetAllDataJson();
    _ = hubContext.Clients.All.SendAsync("AllDataUpdate", dataout);

    return Results.Content(dataout, "application/json");
});

// GM's "start a game" picker (index.html, GM mode + GameState==25 i.e. not running):
// { games: [{GameDataID, Description}, ...], current: <GameDataID> }. Phone-reachable on purpose,
// unlike /api/admin/tables/GameData -- this only ever reads GameDataID/Description, never arbitrary
// SQL. `current` is the game the server has loaded (CurrentGameData.GameDataID, set by LoadGameData
// when a game is started): the GM station's picker starts on it. It was added after the first
// version; the GM page ignores it. 0 when none is recorded.
app.MapGet("/api/gamedata", (DataService dataService) =>
{
    string json = dataService.GetQueryResultsJson(
        "SELECT GameDataID, Description FROM GameData ORDER BY GameDataID;", "games").TrimEnd();
    int current = dataService.GetIntFromDB("SELECT IFNULL(MAX(iValue), 0) FROM CurrentGameData WHERE sKey='GameDataID'");
    // The payload is always {"games":[...]}: add the second property before the closing brace.
    if (json.EndsWith("}")) json = json[..^1] + ",\"current\":" + current + "}";
    return Results.Content(json, "application/json");
});

// Robot message / command timing for the GM page's Timing panel (MRR.Devices.CommandTiming).
app.MapGet("/api/timing", () => Results.Ok(MRR.Devices.CommandTiming.Snapshot()));
app.MapPost("/api/timing/reset", () =>
{
    MRR.Devices.CommandTiming.Reset();
    return Results.Ok();
});

// One saved turn's start positions + programmed cards, in that turn's priority order
// (turnhistory.html). No turn = the previous one.
app.MapGet("/api/history/turn/{turn:int?}", (int? turn, DataService dataService) =>
    Results.Ok(dataService.GetTurnHistory(turn)));

// Results for the current or most recent game (gmindex.html's Results view, index.html's
// ranking after End Game). documents/GAME_RESULTS_DESIGN.md.
app.MapGet("/api/results", (DataService dataService) =>
    Results.Ok(dataService.GetGameResults()));

// Every card one robot owns, by location (index.html's "Spam Cards" view).
app.MapGet("/api/cards/{robotId:int}", (int robotId, DataService dataService) =>
    Results.Ok(dataService.GetRobotCards(robotId)));

app.MapGet("/api/state/{newstate?}/{parameter1?}", async (string? newstate, string? parameter1, int? count, DataService dataService, IHubContext<DataHub> hubContext, GameController gameController,
           MRR.Devices.RobotConnections robotConnections) =>
{

    if (newstate == null) newstate = "";
    int paramInt = 0;
    if (parameter1 != null) int.TryParse(parameter1, out paramInt);

    switch (newstate)
    {
        case "nextstate":
            if (paramInt > 0) gameController.SetGameState(paramInt);
            // The GM's Next State stands in for the last player's Save (LastPlayerSave setting),
            // so a player who walks away cannot hold the game.
            dataService.MarkProgramsSavedByGm();
            gameController.NextState();
            //return Results.Ok(nextstate);
            break;
        case "startgame":
            if (paramInt > 0)
            {
                // Load specified GameData into CurrentGameData and start game
                gameController.LoadGameData(paramInt);
            }
            gameController.SetGameState(0);
            //gameController.StartGame();
            gameController.NextState();
            //return Results.Ok(result);
            break;
        case "endselection":
            // GM "End Selection" (gmindex.html Game Control, GameState==1 only): drop every
            // robot no player has picked, then let NextState() see that every remaining seat
            // is claimed and move on to GameState 2.
            if (gameController.GameState == 1)
            {
                int deleted = dataService.DeleteUnclaimedRobots();
                Console.WriteLine(deleted < 0
                    ? "End Selection ignored: no robot has been picked yet."
                    : $"End Selection: deleted {deleted} unpicked robot(s).");
                if (deleted >= 0)
                {
                    dataService.GetAllPlayers(true); // also closes the deleted robots' connections
                    gameController.NextState();
                }
            }
            break;
        case "fillcomputers":
            // GM "Fill with Computers" (gmindex.html, GameState==1 only): the first ?count= of the
            // robots no player has picked (lowest RobotID first; all of them if count is left out)
            // become computer players at level parameter1 (1-5, clamped), the rest of the unpicked
            // robots are removed as End Selection does, and NextState() moves on to GameState 2.
            // documents/COMPUTER_PLAYER_DESIGN.md §4.
            if (gameController.GameState == 1)
            {
                int level = MRR.Bot.BotProfile.ClampLevel(paramInt);
                var openIds = dataService.GetIntList("SELECT RobotID FROM Robots WHERE Status <> 1 ORDER BY RobotID");
                int wanted = Math.Clamp(count ?? openIds.Length, 0, openIds.Length);
                int claimed = wanted > 0 ? dataService.ClaimUnselectedAsComputers(level, wanted) : 0;
                // Remove the robots left unpicked. -1: nobody is in the game at all, so nothing is removed.
                int deleted = claimed < openIds.Length ? dataService.DeleteUnclaimedRobots() : 0;
                Console.WriteLine($"Fill with Computers: {claimed} of {wanted} computer(s) at level {level}; " +
                    (deleted < 0 ? "no robot picked, nothing removed." : $"{deleted} unpicked robot(s) removed."));

                if (claimed > 0 || deleted > 0)
                {
                    dataService.GetAllPlayers(true); // pick up Computer on each Player; drops removed robots' connections
                    gameController.NextState();

                    // Push each new computer's name/colour to its screen and LEDs, as /api/setup/select does.
                    foreach (int robotId in openIds.Take(claimed))
                    {
                        var connection = robotConnections.Get(robotId);
                        if (connection != null) _ = Task.Run(() => connection.RefreshIdentityDisplayAsync());
                    }
                }
            }
            break;
        case "resetgame":
            //dataService.ExecuteSQL("call procResetGameState();");
            break;
        case "endgame":
            gameController.EndGame();
            break;
        case "executeturn":
            Console.WriteLine("Executing turn...");
            await gameController.CreateTurn();
            break;
        case "processcommands":
            Console.WriteLine("Process Commands...");
            gameController.StartProcessCommandsThread();
            break;
        case "getalldata":
            var alldataout = dataService.GetAllDataJson();
            await hubContext.Clients.All.SendAsync("AllDataUpdate", alldataout);

            return Results.Ok(alldataout);
        case "clearcookies":
            // Broadcasts an AllDataUpdate with no robots listed, so every phone's
            // applyLogin() (js/loadrobots.js) finds nothing matching its login cookie and
            // shows the login screen again -- see DataService.GetAllDataJsonWithNoRobots().
            var clearedout = dataService.GetAllDataJsonWithNoRobots();
            await hubContext.Clients.All.SendAsync("AllDataUpdate", clearedout);

            return Results.Content(clearedout, "application/json");
        case "gametables":

            return Results.Content(dataService.GetTableDataAsHTML("CurrentGameData/Robots/CommandList"), "text/html");
        case "clearpause":
            gameController.ClearPausedCommands(SquareAction.SetButtonText, fromStatus: 4, toStatus: 6);
            gameController.NextState();
            break;
        default:
            Console.WriteLine("State change requested: " + newstate + " Param: " + parameter1);
        //        var setStatement = "Update " + tablename + " set " + setvalue + whereClause + ";";
        //        dataService.ExecuteSQL(setStatement);
            break;
    }   


//    var dataout = dataService.GetQueryResultsJson($"Select * from CurrentGameData;", "State");
//    hubContext.Clients.All.SendAsync("State", dataout);
//    return Results.Ok(dataout);
//    return Results.Ok(dataout);
    var dataout = dataService.GetAllDataJson();
    await hubContext.Clients.All.SendAsync("AllDataUpdate", dataout);

    return Results.Content(dataout, "application/json");
});


// Player update API — replaces DataHub.UpdatePlayer SignalR method
app.MapGet("/api/player/{command:int}/{playerId:int?}/{data1:int?}/{data2:int?}",
    async (int command, int? playerId, int? data1, int? data2,
           DataService dataService, IHubContext<DataHub> hubContext, GameController gameController) =>
{
    int pid  = playerId ?? 0;
    int d1   = data1   ?? 0;
    int d2   = data2   ?? 0;

    switch (command)
    {
        case 1:
            dataService.UpdateCardPlayed(pid, d1, d2);
            gameController.RefreshPlayerScreenUI(pid);
            break;
        case 3:
            int markCommand = dataService.GetIntFromDB(
                $"SELECT MessageCommandID FROM Robots WHERE RobotID={pid}");
            //Console.WriteLine($"Mark command for robot {pid} is {markCommand}");
            gameController.ProcessDbCommand(markCommand,-1);
            break;
        case 4: // Set facing direction (direction-picker arrow) -- d1 is a Direction int
            dataService.SetRobotDirection(pid, d1);
            break;
        case 5: // Set facing-chosen flag ("Set Direction" button) -- d1 is the PositionValid
                // value to write (1 to confirm; GM's button can also toggle back to 0)
            dataService.ConfirmRobotDirection(pid, d1);
            break;
        case 6: // Toggle shutdown for this turn (programming phase only; additive command)
            if (dataService.ToggleShutDown(pid))
                gameController.RefreshPlayerScreenUI(pid); // turning it on may have filled the program
            break;
        case 7: // GM: toggle Sit Out (shut down every turn until cleared) -- gmindex.html's F/E/C column
            if (dataService.ToggleSitOut(pid))
                gameController.RefreshPlayerScreenUI(pid);
            break;
        case 8: // Save: the last player's button (CurrentGameData LastPlayerSave setting) --
                // lets NextState() below lock in the turn once every robot is Ready
            dataService.MarkProgramsSaved(pid);
            break;
    }

    gameController.NextState();

    var dataout = dataService.GetAllDataJson();
    await hubContext.Clients.All.SendAsync("AllDataUpdate", dataout);
    return Results.Content(dataout, "application/json");
});

// Setup-phase (GameState==1) seat claim -- install/todo.md "Operator Data Setup". seat is the
// player's own seat identity (js/loadrobots.js's LOGIN_COOKIE, claimed via the seat-login box
// and reused as the player's identity for the rest of the game -- a robot's PlayerSeat is what
// applyLogin() matches it against once claimed); startPosition is the RobotID of the still-open
// placeholder row (StartGame) the player picked; robotBodyId is the still-unclaimed skin they
// picked. No operator name is collected -- DataService.SelectSeat names the row "Seat {seat}".
// DataService.SelectSeat re-validates turn order and both uniqueness constraints atomically, so
// a false return just means someone else got there first.
app.MapGet("/api/setup/select/{seat:int}/{startPosition:int}/{robotBodyId:int}",
    async (int seat, int startPosition, int robotBodyId,
           DataService dataService, IHubContext<DataHub> hubContext, GameController gameController,
           MRR.Devices.RobotConnections robotConnections) =>
{
    bool claimed = dataService.SelectSeat(seat, startPosition, robotBodyId);
    if (claimed)
    {
        gameController.NextState(); // may advance GameState 1 -> 2 if this was the last seat

        // Push the newly-picked body's name/color to the robot's own screen and LEDs.
        // RefreshIdentityDisplayAsync re-reads Robots itself, so no need to refresh AllPlayers
        // first. Fire-and-forget: it's a long run of sequential WebSocket round trips and
        // shouldn't hold up this response or the broadcast below.
        var connection = robotConnections.Get(startPosition);
        if (connection != null) _ = Task.Run(() => connection.RefreshIdentityDisplayAsync());
    }

    var dataout = dataService.GetAllDataJson();
    await hubContext.Clients.All.SendAsync("AllDataUpdate", dataout);
    return claimed
        ? Results.Content(dataout, "application/json")
        : Results.Conflict(dataout);
});

// Grid-alignment endpoint: download a camera frame, find the two black-line pluses at the
// front corners of the robot's square, and nudge the robot until they are centered.
// GET /api/robot/align/{robotId}
app.MapGet("/api/robot/alignthis/{robotId:int}", async (int robotId, DataService dataService, GameController gameController) =>
{
    // Use the shared AllPlayers connection registry instead of dialing a second,
    // throwaway socket to the same robot -- see Players.cs / DataService.AllPlayers.
    var robot = dataService.AllPlayers.GetPlayer(robotId);
    if (robot == null)
        return Results.NotFound(new { error = $"Robot {robotId} not found" });

    if (!robot.isConnected)
    {
        gameController.ConnectToRobot(robotId);
        // ConnectToRobot replaces the robot's connection and force-refreshes AllPlayers, so
        // the Player instance captured above is stale -- re-fetch it to see the outcome.
        robot = dataService.AllPlayers.GetPlayer(robotId);
    }

    if (robot == null || !robot.isConnected)
        return Results.Problem($"Could not connect to robot {robotId}");

    var result = await robot.AlignAsync();
    return Results.Ok(result);
});

// One camera frame analyzed without moving the robot: what alignment sees and would do. For
// calibrating TargetPlusHeightNorm with a hand-centered robot (ROBOT_MOVEMENT_DESIGN.md Phase 3).
app.MapGet("/api/robot/look/{robotId:int}", async (int robotId, DataService dataService, GameController gameController) =>
{
    var robot = dataService.AllPlayers.GetPlayer(robotId);
    if (robot == null)
        return Results.NotFound(new { error = $"Robot {robotId} not found" });
    if (!robot.isConnected)
    {
        gameController.ConnectToRobot(robotId);
        robot = dataService.AllPlayers.GetPlayer(robotId);
    }
    if (robot == null || !robot.isConnected)
        return Results.Problem($"Could not connect to robot {robotId}");

    var (analysis, plausible, planned, seams) = await robot.LookAsync();
    var offset = MRR.Devices.PhaseCorrection.OffsetFor(robot.Connection?.Hostname);
    // Positions come from the database: AllPlayers only holds the robot connections.
    var states = dataService.GetPlayerStatesFromDB();
    var state = states.FirstOrDefault(s => s.ID == robotId);
    return Results.Ok(new
    {
        analysis,
        plausible,
        planned,
        targetPlusHeightNorm = GridAlignmentAgent.TargetPlusHeightNorm,
        seams,
        calibration = offset,
        // What the once-per-phase correction would do with this frame (not done here).
        phaseCorrection = MRR.Devices.PhaseCorrection.PlanFor(seams, offset,
            state != null && MRR.Devices.PhaseFrames.RobotAhead(state, states)),
        onBoard = state?.IsOnBoard == true,
    });
});

// Camera calibration for one robot (MRR.Devices.CameraCalibration). Place the robot by hand
// squarely in the middle of a plain tile, with nothing in front of it, first. Takes three frames
// and stores the average seam heading and sideways reading as that robot's camera offset.
app.MapGet("/api/robot/calibrate/{robotId:int}", async (int robotId, DataService dataService, GameController gameController) =>
{
    var robot = dataService.AllPlayers.GetPlayer(robotId);
    if (robot == null)
        return Results.NotFound(new { error = $"Robot {robotId} not found" });
    if (!robot.isConnected)
    {
        gameController.ConnectToRobot(robotId);
        robot = dataService.AllPlayers.GetPlayer(robotId);
    }
    var connection = robot?.Connection;
    if (robot == null || !robot.isConnected || connection == null || string.IsNullOrEmpty(connection.Hostname))
        return Results.Problem($"Could not connect to robot {robotId}");

    var readings = new List<SeamAnalysis>();
    for (int i = 0; i < 3; i++)
    {
        var bytes = await connection.GetCameraImageAsync(3000);
        readings.Add(bytes == null ? SeamAnalysis.None : SeamDetector.Analyze(GridAlignmentAgent.ExtractImageBytes(bytes)));
    }
    var (offset, reason) = MRR.Devices.CameraCalibration.FromReadings(readings, DateTime.Now);
    if (offset == null)
        return Results.BadRequest(new { error = reason, readings });
    MRR.Devices.CameraCalibration.Set(connection.Hostname, offset);
    Console.WriteLine($"[camera calibration] {connection.Hostname}: heading {offset.YawDeg:+0.00;-0.00}°, sideways {offset.SideMm:+0.0;-0.0} mm, " +
                      (offset.AheadMm is double ahead ? $"ahead {ahead:F1} mm" : "no forward reference"));
    return Results.Ok(new { hostname = connection.Hostname, offset, note = reason, readings });
});

// Every robot's stored camera offset, by hostname.
app.MapGet("/api/robot/calibration", () => Results.Ok(MRR.Devices.CameraCalibration.All));

// The marked-up image named by an align result's imageFile, for align.html. Only bare
// "*_pluses.jpg" names inside GridAlignmentAgent.ImageDirectory -- no paths.
app.MapGet("/api/robot/alignimage/{file}", (string file) =>
{
    if (file != Path.GetFileName(file) || !file.EndsWith("_pluses.jpg"))
        return Results.BadRequest(new { error = "not an alignment image name" });
    var path = Path.GetFullPath(Path.Combine(GridAlignmentAgent.ImageDirectory, file));
    return File.Exists(path) ? Results.File(path, "image/jpeg") : Results.NotFound();
});

app.MapGet("/api/robot/{function?}/{parameter1?}", async (string? function, string? parameter1, DataService dataService, IHubContext<DataHub> hubContext, GameController gameController) =>
{

    if (function == null) function = "";
    if (parameter1 == null) parameter1 = "all";
    //var robot = AllPlayers.GetPlayer(parameter1); // Replace 1 with the actual player ID

    switch (function)
    {
        case "align":
            // Use the shared AllPlayers connection registry (same one "connect"/"disconnect"
            // use below) instead of dialing a second, throwaway socket to the robot.
            if (int.TryParse(parameter1, out var alignRobotId))
            {
                var robotToAlign = dataService.AllPlayers.GetPlayer(alignRobotId);
                if (robotToAlign != null)
                {
                    if (!robotToAlign.isConnected)
                    {
                        gameController.ConnectToRobot(robotToAlign.ID);
                        // ConnectToRobot replaces the connection and force-refreshes
                        // AllPlayers, so re-fetch rather than trust the stale reference above.
                        robotToAlign = dataService.AllPlayers.GetPlayer(alignRobotId);
                    }
                    if (robotToAlign?.isConnected == true)
                        await robotToAlign.AlignAsync();
                }
            }
            break;
        case "connect":
            if (parameter1 == "all")
            {
                gameController.ConnectToAllRobots();
            }
            else
            {
                gameController.ConnectToRobot(Convert.ToInt32(parameter1));
            }

            break;  
        case "disconnect":
            if (parameter1 == "all")
            {
                gameController.DisconnectAllRobots();
            }
            else
            {
                gameController.DisconnectRobot(Convert.ToInt32(parameter1));
            }

            break;
        default:
            break;
    }   

    var dataout = dataService.GetQueryResultsJson($"Select * from CurrentGameData;", "State");
    await hubContext.Clients.All.SendAsync("State", dataout);
    return Results.Ok(dataout);
});

// Sets a robot's hostname without going through the DB editor. No page calls this since the
// connection screen was removed; call it directly. Writes to both RobotBases.Hostname and Robots.Hostname (the copy RobotConnection
// dials), so they stay in sync. Parameterized in DataService.UpdateRobotHostname since this
// value is user-typed.
app.MapGet("/api/robot/sethostname/{robotId:int}/{hostname}", (int robotId, string hostname, DataService dataService, IHubContext<DataHub> hubContext, GameController gameController) =>
{
    if (hostname.Length > 25 || Uri.CheckHostName(hostname) == UriHostNameType.Unknown)
        return Results.BadRequest(new { error = $"'{hostname}' is not a valid hostname" });

    bool updated = dataService.UpdateRobotHostname(robotId, hostname);
    if (!updated)
        return Results.NotFound(new { error = $"Robot {robotId} not found" });

    gameController.UpdateGameState();
    return Results.Ok(new { robotId, hostname });
});

// GM screen (gmindex.html): swap a disconnected robot onto a different physical base for the
// current game. "bases" lists the choices; "setbase" applies one. See DataService.SetRobotBase.
app.MapGet("/api/robot/bases/{robotId:int}", (int robotId, DataService dataService) =>
    Results.Ok(dataService.GetAvailableRobotBases(robotId)));

app.MapGet("/api/robot/setbase/{robotId:int}/{robotBaseId:int}", (int robotId, int robotBaseId, DataService dataService, GameController gameController) =>
{
    string? error = dataService.SetRobotBase(robotId, robotBaseId);
    if (error != null) return Results.BadRequest(new { error });

    gameController.UpdateGameState();
    return Results.Ok(new { robotId, robotBaseId });
});

// GM screen's Shut Down view: Computer Player for one robot -- 0 = None (a human plays it),
// 1-5 = Beginner..Expert. See GameController.SetComputerLevel.
app.MapGet("/api/robot/computer/{robotId:int}/{level:int}", (int robotId, int level, GameController gameController) =>
{
    string? error = gameController.SetComputerLevel(robotId, level);
    return error != null ? Results.BadRequest(new { error }) : Results.Ok(new { robotId, level });
});

// GM screen's Game Control view: which way each player faces. No game running -> the
// SeatOrientation table (used by the next game); during a game -> that robot's
// Robots.DirectionAdjustment. See DataService.SetSeatOrientation/SetRobotDirectionAdjustment.
app.MapGet("/api/seatorientation", (DataService dataService) =>
    Results.Ok(dataService.GetSeatOrientations()));

app.MapGet("/api/seatorientation/{seatId:int}/{direction:int}", (int seatId, int direction, DataService dataService) =>
{
    string? error = dataService.SetSeatOrientation(seatId, direction);
    return error != null ? Results.BadRequest(new { error }) : Results.Ok(new { seatId, direction });
});

app.MapGet("/api/robot/seatdirection/{robotId:int}/{direction:int}", (int robotId, int direction, DataService dataService, GameController gameController) =>
{
    string? error = dataService.SetRobotDirectionAdjustment(robotId, direction);
    if (error != null) return Results.BadRequest(new { error });

    gameController.UpdateGameState();
    return Results.Ok(new { robotId, direction });
});

// GM screen's battery view: battery + board position per robot (not part of AllDataUpdate).
app.MapGet("/api/robot/info", (DataService dataService) =>
    Results.Ok(dataService.GetRobotInfo()));

// GM page's Flag Positions panel: the current board (CurrentGameData BoardID, the board of the
// game last started) with its flag squares. Read from the DB, not dataService.BoardID, which is
// only a cache and reads 0 after a restart until something reloads it.
app.MapGet("/api/board/current", (DataService dataService) =>
{
    int boardId = dataService.GetIntFromDB("SELECT iValue FROM CurrentGameData WHERE iKey=20;");
    var name = dataService.GetQueryResults($"SELECT BoardName FROM Boards WHERE BoardID={boardId};");
    var flags = dataService.GetQueryResults(
        $"SELECT X, Y, Parameter FROM BoardItemActions WHERE BoardID={boardId} AND SquareAction={(int)SquareAction.Flag};");
    return Results.Ok(new
    {
        boardId,
        boardName = name.Rows.Count > 0 ? name.Rows[0]["BoardName"]?.ToString() : null,
        flags = flags.Rows.Cast<System.Data.DataRow>()
            .Select(r => new { flag = Convert.ToInt32(r["Parameter"]), row = Convert.ToInt32(r["Y"]), col = Convert.ToInt32(r["X"]) })
            .OrderBy(f => f.flag).ThenBy(f => f.row).ThenBy(f => f.col),
    });
});

app.MapGet("/api/board/{boardID?}",(int? boardID, DataService dataService, IHubContext<DataHub> hubContext, GameController gameController) =>
{
    if (boardID == null) boardID = dataService.BoardID;
    else dataService.BoardID = boardID.Value;
//    var dataout = dataService.GetQueryResultsJson($"Select * from BoardItems where BoardID={boardID};", "board");
    var dataout = dataService.GetQueryResultsJson(
        $"Select bi.*, bia.SquareAction, bia.Parameter from BoardItems bi left join BoardItemActions bia " +
        $" on bi.BoardID=bia.BoardID and bi.X=bia.X and bi.Y=bia.Y and (bia.SquareAction=19 or bia.SquareAction=16) " +
        $" where bi.BoardID={boardID};", "board");
    //hubContext.Clients.All.SendAsync("board", dataout);
    return Results.Content(dataout, "application/json");
});



// ────────────────────────────────────────────────────────────────────────────

// Listen URL comes from configuration ("Urls" in appsettings.json, overridable by
// the ASPNETCORE_URLS environment variable) so the host is not baked into the build.

app.Run();
