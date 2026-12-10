using System;
using System.Data;
using System.Text;
using System.IO;
using MySqlConnector;
using Newtonsoft.Json;
using Microsoft.EntityFrameworkCore;
using MRR.Data;
using MRR.Data.Entities;
using System.Xml.Serialization;

namespace MRR.Services
{
    /// <summary>
    /// DataService — CommandList: building a turn request, storing a plan, applying command effects.
    ///
    /// Part of the step 4 split (API_DECOMPOSITION_DESIGN.md section 4): DataService is
    /// one class doing several jobs, so it is first separated by concern into partials.
    /// Splitting the file changes nothing semantically, but it makes each concern's real
    /// dependencies visible, which is what the repository extraction needs.
    /// </summary>
    public partial class DataService
    {

        /// <summary>
        /// Stores a planned turn's commands, replacing whatever was there for that turn.
        /// Master's job, not the planner's: CommandList is a Master-owned table.
        ///
        /// One DbContext and one SaveChanges for the whole batch. The previous version
        /// created a DbContext inside the per-command loop and saved each command
        /// individually -- roughly 130 contexts and 130 round trips per turn.
        /// </summary>
        /// <summary>
        /// Assembles everything the planner needs for one turn. Refreshes live state first,
        /// so the plan is made from what is actually on the board.
        /// </summary>
        public TurnRequest BuildTurnRequest()
        {
            ReloadAllData();

            var request = new TurnRequest
            {
                Turn             = Turn,
                Phase            = Phase,
                PhaseCount       = PhaseCount,
                GameState        = GameState,
                BoardID          = BoardID,
                BoardFileName    = BoardFileName,
                TotalFlags       = TotalFlags,
                FieldEnclosed    = FieldEnclosed,
                LaserDamage      = LaserDamage,
                GameType         = GameType,
                OptionsOnStartup = OptionsOnStartup,
                Board            = BoardLoadFromDB(BoardID),
                Players          = GetPlayerStatesFromDB(),
                GameCards        = GameCards,
                OptionCards      = OptionCards,
                PhasePromptRobotID = GetIntFromDB(
                    "SELECT COALESCE(MIN(RobotID), 0) FROM Robots WHERE Computer = 0 AND Priority = " +
                    "(SELECT MIN(Priority) FROM Robots WHERE Computer = 0)"),
            };

            foreach (var player in request.Players)
                request.DrawPiles[player.ID] = BuildDrawPile(player.ID);

            return request;
        }

        public int PersistCommands(CommandList commands, int turn)
        {
            using var ctx = CreateDbContext();
            using var transaction = ctx.Database.BeginTransaction();

            // Delete and insert in ONE transaction. The turn's commands are the durable
            // record used to resume after a restart, so a half-written CommandList is worse
            // than no change at all: replacing the rows must be all-or-nothing.
            ctx.Database.ExecuteSqlRaw(
                "DELETE FROM CommandList WHERE Turn = {0} AND Phase > 0;", turn);

            foreach (var command in commands)
            {
                command.Turn = turn;
                ctx.CommandItems.Add(command);
            }
            ctx.SaveChanges();

            transaction.Commit();
            return commands.Count;
        }

        /// <summary>
        /// Fallback used only when no PendingCommands loop is live (GameController.
        /// ProcessDbCommand routes there first). Loads the command straight from the DB --
        /// there is no in-memory copy to keep in sync when nothing is iterating one.
        /// </summary>
        public int ProcessDbCommand(int p_CommandID, int p_NewStatus)
        {
            using var db = CreateDbContext();
            var command = db.CommandItems.FirstOrDefault(c => c.CommandID == p_CommandID);
            Console.WriteLine($"ProcessDbCommand: commandID={p_CommandID}, newStatus={p_NewStatus}, command={command}");
            if (command == null)
                return -1; // or throw an exception if preferred

            return ProcessDbCommand(command, p_NewStatus);
        }
        /// <summary>
        /// C# equivalent of funcProcessCommand(p_CommandID, p_NewStatus).
        /// Loads the command row, performs any DB-side effect based on CommandTypeID,
        /// applies position updates when p_NewStatus==5, then writes the final StatusID
        /// back to CommandList. Returns the resulting StatusID.
        /// Pass p_NewStatus=-1 to auto-complete (equivalent to SQL default).
        /// </summary>
        public int ProcessDbCommand(CommandItem p_Command, int p_NewStatus)
        {
            //int cType       = (int)p_Command.CommandType;
            int cRobotID    = p_Command.RobotID;
            int cParameter  = p_Command.Value;
            int cParameterB = p_Command.ValueB;
            int cRow        = p_Command.PositionRow;
            int cCol        = p_Command.PositionCol;
            int cDir        = p_Command.PositionDir;

            if (p_NewStatus == -1)
                p_NewStatus = 6; // command complete

            // Process side-effects by CommandTypeID
            switch (p_Command.CommandType)
            {
                case SquareAction.PlayerLocation: // Player Location — handled below in the status==5 block
                    p_NewStatus = 5;
                    break;

                case SquareAction.Damage: // Board-action marker only (mine/laser damage feeding
                    // CreateCommands.AddDamage() during planning) -- never actually queued as a
                    // dispatched command, so this never fires. Robots.Damage column removed;
                    // log and skip rather than delete the case, same as DeathPoints below.
                    Console.WriteLine($"ProcessDbCommand: Damage is not supported — skipped.");
                    break;

                case SquareAction.Archive: // Set Archive position
                    ExecuteSQL($"Update Robots set " +
                        $" ArchivePosRow = {cRow}, " +
                        $" ArchivePosCol = {cCol}, " +
                        $" ArchivePosDir = {cDir} " +
                        $" where RobotID = {cRobotID}");
                    break;

                case SquareAction.Flag: // Set Current Flag
                    ExecuteSQL($"UPDATE Robots SET CurrentFlag = {cParameter} " +
                        $" WHERE RobotID = {cRobotID}");
                    RefreshFlagEnergyCards(cRobotID);
                    break;

                case SquareAction.Option: // Deal option card to robot
                {
                    int optionID = cParameter;
                    if (optionID == 0)
                        optionID = GetNextOption(cRobotID);
                    ExecuteSQL(
                        $"INSERT INTO RobotOptions (RobotID, OptionID, DestroyWhenDamaged, Quantity, IsActive, PhasePlayed, DataValue) " +
                        $"SELECT {cRobotID}, OptionID, false, Quantity, false, 0, 0 " +
                        $"FROM `Options` WHERE OptionID = {optionID}");
                    // Sync in-memory OptionCards to match the INSERT above -- otherwise the
                    // next turn's BuildTurnRequest plans against a hand missing this option
                    // until some other reload happens to run first.
                    LoadOptionCardsFromDatabase();
                    break;
                }

                case SquareAction.LostLife: // Robots.Lives column removed (not tracked under
                    // Renegade rules) -- never actually queued as a dispatched command anywhere
                    // in CreateCommands.cs, so this never fires. Log and skip, same as
                    // DeathPoints below.
                    Console.WriteLine($"ProcessDbCommand: LostLife is not supported — skipped.");
                    break;

                case SquareAction.DealCard: // Deal card to player (assign card owner)
                    ExecuteSQL(
                        $"UPDATE MoveCards SET Owner = {cRobotID} WHERE CardID = {cParameter}");
                    // Sync the matching GameCards entry -- Player.CardsPlayer is computed live
                    // off this shared collection (see PlayerState.CardsPlayer), so leaving it
                    // stale here would show the card under its old owner until the next reload.
                    var dealtCard = GameCards.FirstOrDefault(c => c.ID == cParameter);
                    if (dealtCard != null) dealtCard.Owner = cRobotID;
                    break;

                case SquareAction.GameWinner: // Game Winner
                    GameState = 11;
                    ExecuteSQL(
                        $"UPDATE CurrentGameData SET iValue = {cRobotID} WHERE iKey = 13");
                    break;

                case SquareAction.Card: // Mark card as executed
                {
                    ExecuteSQL(
                        $"UPDATE MoveCards SET Executed = 1 WHERE CardID = {cParameter} AND Owner = {cRobotID}");
                    ExecuteSQL(
                        $"UPDATE CurrentGameData SET sValue = 'Played Card' WHERE iKey = 21");

                    // A card drawn to replace Spam is still in the deck or discard pile
                    // (CardLocation 0/3). Once it runs it takes over the register, so the
                    // register shows the card that actually ran, and the card is discarded with
                    // the rest of the program at the next deal instead of staying in the deck.
                    // Whatever held the register leaves it, so only one card is left there: a
                    // Spam (already retired, CardLocation 5, when the turn was planned), or an
                    // Again in register 1, which counts as Spam and is discarded as usual.
                    bool drawnForSpam = GetIntFromDB(
                        $"SELECT COUNT(*) FROM MoveCards WHERE CardID = {cParameter} AND Owner = {cRobotID} AND CardLocation IN (0, 3)") > 0;
                    if (drawnForSpam)
                    {
                        ExecuteSQL(
                            $"UPDATE MoveCards SET PhasePlayed = 0 WHERE Owner = {cRobotID} AND PhasePlayed = {p_Command.Phase} AND CardID <> {cParameter}");
                        ExecuteSQL(
                            $"UPDATE MoveCards SET PhasePlayed = {p_Command.Phase}, CardLocation = 2 WHERE CardID = {cParameter} AND Owner = {cRobotID}");
                    }

                    // Refresh Robots.CardsDealt/CardsPlayed/StatusToShow so the just-executed
                    // card's short description shows instead of 'X' -- GetRobotsFromTable()
                    // (DataService.Players.cs), what AllDataPayload actually sends to phones
                    // (DataService.cs:135), reads those columns straight off Robots, so without
                    // this refresh the Executed flag set above never reaches the display. Pass
                    // the robot's own current Status through so this mid-turn refresh doesn't
                    // reset it back to newStatus's ReadyToProgram default.
                    int currentStatus = GetIntFromDB($"SELECT Status FROM Robots WHERE RobotID = {cRobotID}");
                    using (var connection = _sql.OpenConnection())
                        RebuildRobotCardsSummary(connection, cRobotID, currentStatus);

                    // Sync in-memory GameCards too, matching the SquareAction.DealCard pattern
                    // above, since PlayerState.CardsPlayer/StatusToShow are computed off it.
                    var executedCard = GameCards.FirstOrDefault(c => c.ID == cParameter && c.Owner == cRobotID);
                    if (executedCard != null)
                    {
                        executedCard.Executed = true;
                        if (drawnForSpam)
                        {
                            foreach (var spam in GameCards.Where(c => c.Owner == cRobotID && c.PhasePlayed == p_Command.Phase && c.ID != cParameter))
                                spam.PhasePlayed = 0;
                            executedCard.PhasePlayed = p_Command.Phase;
                            executedCard.CardLocation = 2;
                        }
                    }
                    break;
                }

                case SquareAction.SetPlayerStatus: // Set robot Status
                    ExecuteSQL($"UPDATE Robots SET Status = {cParameter} " +
                        $" WHERE RobotID = {cRobotID}");
                    break;

                case SquareAction.DeathPoints: // Set DamagePoints — column does not exist in schema; log and skip
                    Console.WriteLine($"ProcessDbCommand: DeathPoints is not supported — skipped.");
                    break;

                case SquareAction.DealOptionCard: // no-op in original SQL
                    break;

                case SquareAction.SetFlash: // Already applied by SendRobotCommandAsync
                    // (CommandMoveType 4, RobotConnection.Flash) -- no DB-side effect.
                case SquareAction.RobotShutDown: // Same: CommandMoveType 5, RobotConnection.ShutDown
                    break;

                case SquareAction.Respawn: // Respawn robot at reboot token
                    ExecuteSQL($"UPDATE Robots SET RespawnID = 0 " +
                        $" WHERE RobotID = {cRobotID}");
                    break;

                case SquareAction.DestroyOptionCard: // Delete Option from player
                    ExecuteSQL(
                        $"DELETE FROM RobotOptions WHERE RobotID = {cRobotID} AND OptionID = {cParameter}");
                    break;

                case SquareAction.OptionCountSet: // Set option quantity
                    ExecuteSQL(
                        $"UPDATE RobotOptions SET Quantity = {cParameterB} WHERE RobotID = {cRobotID} AND OptionID = {cParameter}");
                    break;

                case SquareAction.SetDamagePointTotal: // Set MaxDamage
                    ExecuteSQL(
                        $"UPDATE CurrentGameData SET iValue = {cParameter} WHERE iKey = 17");
                    break;

                case SquareAction.DealSpamCard: // Deal Spam card to player
                    // DealSpamToPlayer refreshes CardCount and FlagEnergyCards itself. Its
                    // return value is the new card's CardID, not a count -- CardIDs have gaps
                    // (Spam is deleted at each deal), so writing it to CardCount inflated F/E/C
                    // until the next deal recounted.
                    DealSpamToPlayer(cRobotID);
                    break;

                case SquareAction.SetShutDownMode: // Set ShutDown
                    // A GM's Sit Out outlasts anything the board does to ShutDown.
                    ExecuteSQL($"UPDATE Robots SET ShutDown = {cParameter} " +
                        $" WHERE RobotID = {cRobotID} AND ShutDown <> {(int)tShutDown.SitOut}");
                    break;

                case SquareAction.SetCurrentGameData: // Set CurrentGameData iValue by iKey
                    ExecuteSQL(
                        $"UPDATE CurrentGameData SET iValue = {cParameterB} WHERE iKey = {cParameter}");
                    // iKey is caller-chosen (PhaseCount, LaserDamage, FieldEnclosed, ...), so
                    // there's no single cached field to target -- refresh every GameStateStore
                    // scalar from the DB instead of leaving whichever one this touched stale.
                    UpdateGameState();
                    break;

                case SquareAction.EndOfGame: // End of game
                    GameState = 12;
                    break;

                case SquareAction.DeleteRobot: // Delete robot
                    ExecuteSQL($"DELETE FROM Robots WHERE RobotID = {cRobotID}");
                    break;

                case SquareAction.SetGameState: // Set GameState
                    GameState = cParameter;
                    ExecuteSQL(
                        $"UPDATE CurrentGameData SET iValue = {cRobotID} WHERE iKey = 13");
                    break;

                // The following are no-ops in the SQL original
                case SquareAction.BlockDirection:
                case SquareAction.RobotPush:
                case SquareAction.PhaseStart:
                case SquareAction.PlayOptionCard:
                case SquareAction.BeginBoardEffects:
                case SquareAction.Water:
                case SquareAction.DeletedMove:
                case SquareAction.FireCannon:
                    break;
                case SquareAction.SetButtonText:
                    ExecuteSQL($"UPDATE Robots SET PlayerMsg = '', MessageCommandID = NULL " +
                        $" WHERE RobotID = {cRobotID}");
                    break;
                //case SquareAction.Respawn:
                //    RespawnRobotAtRebootToken(cRobotID);
                //    break;
                case SquareAction.SetEnergy:
                    ExecuteSQL($"UPDATE Robots SET Energy = {cParameter} " +
                        $" WHERE RobotID = {cRobotID}");
                    RefreshFlagEnergyCards(cRobotID);
                    break;

                default:
                    // Unknown type — no side-effect, fall through to status update
                    break;
            }

            // Status 5 means "move complete — update robot position then mark done"
            if (p_NewStatus == 5)
            {
                if (cCol >= 0 && cRow >= 0)
                {
                    ExecuteSQL($"UPDATE Robots SET CurrentPosRow = {cRow}, " +
                        $" CurrentPosCol = {cCol}, " +
                        $" CurrentPosDir = {cDir}, " +
                        $" SeatArrow = {SeatArrowSql(cDir.ToString())}, " +
                        $" Score = {cParameterB} " +
                        $" WHERE RobotID = {cRobotID}");
                    //Console.WriteLine($"ProcessDbCommand: Robot {cRobotID} moved to row={cRow}, col={cCol}, dir={cDir}, score={cParameterB}");
                }
                p_NewStatus = 6; // command complete
            }

            // Write final status back to CommandList
            if (p_Command.CommandID > 0)
                ExecuteSQL($"UPDATE CommandList SET StatusID = {p_NewStatus} WHERE CommandID = {p_Command.CommandID}");

            return p_NewStatus;
        }

        /// <summary>
        /// Recomputes Robots.FlagEnergyCards ("CurrentFlag/Energy/CardCount") for one robot.
        /// Call whenever any of those three values changes -- CurrentFlag (SquareAction.Flag)
        /// or Energy (SquareAction.SetEnergy) above -- so the denormalized column doesn't wait
        /// on the next full RefreshRobotDenormalizedFields sweep (DataService.Players.cs) to
        /// catch up. See the connection-scoped overload (DataService.Cards.cs) for the
        /// CardCount-driven call sites (DealSpamToPlayer, MoveCardsShuffleAndDeal).
        /// </summary>
        private void RefreshFlagEnergyCards(int p_RobotID) =>
            ExecuteSQL($"UPDATE Robots SET FlagEnergyCards = CONCAT(CurrentFlag, '/', Energy, '/', CardCount) " +
                $" WHERE RobotID = {p_RobotID}");
    }
}
