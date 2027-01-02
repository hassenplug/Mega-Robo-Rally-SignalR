# Mega Robo Rally (MRR) — Project Context

## What This Is
A computerized Robo Rally (Renegade edition) game engine built in C# / ASP.NET Core 9.
Physical playing pieces are 6 VEX AIM robots controlled via WebSocket.
A Raspberry Pi 4 runs the server.
Six phones connect to the Pi via SignalR and show each player's hand / programming UI.

## Hardware
| Device | Role |
|---|---|
| Raspberry Pi 4 | Game server (also drives the GM status screen, `gmindex.html`) |
| 6 × VEX AIM robots | Physical playing pieces on the board |
| 6 × phones (browser) | Player UI — show hand cards, accept programming input |

## Project Layout (MRR/)
```
Program.cs           REST API endpoints + startup
GameController.cs    State machine (states 0–16), orchestrates turns
DataService.cs       MySQL data layer (db: rally; conn string from appsettings.json)
DataHub.cs           SignalR hub for real-time phone/client updates
CreateCommands.cs    Converts move cards → PendingCommand rows
CommandProcess.cs    Background thread: executes PendingCommands in order
Players.cs           Player / Robot data model + AIM robot WebSocket methods
CardList.cs          MoveCard types + deck management
OptionCards.cs       Upgrade card definitions
BoardElement.cs      Board square / tile model
RobotLocations.cs    Position + direction tracking
RotationFunctions.cs Direction math helpers
PhaseFunctions.cs    Per-phase helpers
RobotScreenUI.cs     AIM robot touchscreen programming UI
GridAlignmentAgent.cs Camera-based grid alignment for navigation (manual; two-corner method)
SeamDetector.cs      Heading/sideways from the tile seams (once-per-phase correction)
Data/
  MRRDbContext.cs    Entity Framework DbContext
  CurrentGameData.cs CurrentGameDataEntity (keyed on iKey)
wwwroot/             Static web assets for phone UI
```

## Design Documents
| Document | Covers |
|---|---|
| [API_DECOMPOSITION_DESIGN.md](documents/API_DECOMPOSITION_DESIGN.md) | Splitting the app into seven API contracts across two processes; migration order; open defects |
| [install/PROCESS_MANAGER.md](install/PROCESS_MANAGER.md) | systemd supervision, `mrrctl`, deploy/rollback. Implementation in [install/service/](install/service/) |
| [install/NETWORK_SETUP.md](install/NETWORK_SETUP.md) | **Plan, not yet configured.** Setting up a Ubiquiti UniFi Travel Router (UTR; replaced a TP-Link TL-WR802N 2026-10-25, model `UTR` confirmed from the unit's label) with a WiFi uplink as the game LAN (Pi + 6 robots + player devices), bridged to home WiFi for internet |
| [DB_SYNC_ISSUES.md](documents/DB_SYNC_ISSUES.md) | Open: DB deletes that don't clear the matching in-memory collections |
| ~~[ALLPLAYERS_REFACTOR_PLAN.md](documents/Archive/ALLPLAYERS_REFACTOR_PLAN.md)~~ | **Superseded** by ALLPLAYERS_REMOVAL_DESIGN.md — decided 2026-08-27 to remove the in-memory mirror rather than keep it synced. Kept for its inventory of the sync problems |
| [ALLPLAYERS_REMOVAL_DESIGN.md](documents/Archive/ALLPLAYERS_REMOVAL_DESIGN.md) | **Implemented** 2026-08-27 — all of §9's rollout steps done and build-verified. §11's "resolved, not a bug" framing is now moot: `Damage`/`Lives` were removed outright from `Robots`/`PlayerState` 2026-09-20 (see [install/todo.md](install/todo.md) Section 1), not just excluded from turn-planning reload. §10's manual verification checklist is still open — see todo.md Section 8 |
| [RobotConnections.md](documents/Archive/RobotConnections.md) | **Implemented** — confirms `RobotConnections` is the only place a robot socket is opened, and traces programming/simulation/processing mode each to the right (connected or connection-free) player list |
| [ESP32_PLAYER_STATION_DESIGN.md](documents/ESP32_PLAYER_STATION_DESIGN.md) | **Not in use — player devices are phones (confirmed 2026-11-30).** First firmware written 2026-10-06, compiles, never run on a board; kept for reference. An alternative that would replace the 6 player phones with dedicated Freenove ESP32-S3 CYD touchscreens — a separate Arduino/C++ project in [`esp32-player-station/`](esp32-player-station/README.md) that polls the read-only `GET /api/state` (still in `Program.cs`) and uses the existing `/api/player/...` endpoints |
| [ROBOT_EFFECTS_DESIGN.md](documents/ROBOT_EFFECTS_DESIGN.md) | **Plan only, not implemented.** LED + speaker effects on the AIM robots for events players can't see (laser fired/hit, flag, energy, cards, death). Hooks into `Player.SendRobotCommandAsync`'s currently-empty `default:` branch for the already-`RobotNoReply` commands |
| [BROWSER_PLAYER_STATION_DESIGN.md](documents/BROWSER_PLAYER_STATION_DESIGN.md) | **Not pursued** — ESP32 station preferred 2026-10-06, and neither is in use now (phones, 2026-11-30); kept for reference. A plan for an alternative to the ESP32 station: Pi Zero 2 W + 4" HDMI capacitive display running Chromium kiosk on the existing phone UI, linked to the game Pi over a USB Ethernet gadget. Includes a bill of materials with links |
| [PHONE_LOGIN_DESIGN.md](documents/PHONE_LOGIN_DESIGN.md) | **Not implemented as designed.** A simpler login shipped instead 2026-09-17/20: a plain client-side seat-number cookie (`mrr_seat`, `js/loadrobots.js`) plus a fixed GM code, checked against `GameState==1` (the new pre-game seat-claim screen, `GameController.NextState()`) and `DataService.SelectSeat`/`SetupPlayersFromOperatorData`. No PIN/password check against `Robots.Password`, no server-side `PhoneSessionRegistry`, no `whoami`/`login`/`logout` endpoints, no `PhoneConnected` broadcast field — this doc's design was not built |
| [SHUTDOWN_DESIGN.md](documents/Archive/SHUTDOWN_DESIGN.md) | **Implemented 2026-10-06, confirmed working 2026-10-07.** Phone toggle during programming (state 4), no "next turn" step; at lock-in all of the robot's cards are discarded, it still gets shot (Spam) and pushed but doesn't fire, and `ResetPlayers()` clears it next turn. Splits `IsRunning` into acts vs. on-board filters |
| [grid_alignment_agent.md](tools/ai_agent/grid_alignment_agent.md) | `GridAlignmentAgent.cs` (two-plus method 2026-10-28, reworked 2026-10-29 for the real camera's perspective; detection verified on real AIM-07 frames and unit-tested in `MRR.Tests/GridAlignmentTests.cs`, but the correction loop has run on several robots since 2026-11-01; 2026-11-28 added a local dark threshold, a perspective check, a Look endpoint and optional alignment after each game move — see [install/todo.md](install/todo.md)). Camera-based post-move centering: finds the two black-line pluses at the front corners of the robot's square and turns/strafes/drives until they are level, centered, and at a target height. Exposed as `GET /api/robot/alignthis/{robotId}` (and `/api/robot/align/{robotId}`). Related camera notes: [image_processing.md](tools/ai_agent/image_processing.md), [ws_img_format.md](tools/ai_agent/ws_img_format.md) |
| [ENCLOSURE_KB.md](documents/ENCLOSURE_KB.md) | **Revised and first rendered 2026-11-12 (OpenSCAD 2021.01, interference checks pass); never printed, key sizes still estimates.** Angled desk case for the Hosyond 5" screen + UniFi Travel Router (`cad/Pi_Router_enclosure.scad`): the screen slides in from the top with the Pi on its back; case and router pocket at the same tilt, joined by ground legs and arms that stay clear of the screen and Pi; parameters, assumptions, what was verified, and open points (the Pi may touch the table at 60°) |
| [TABLE_LAYOUTS.md](documents/TABLE_LAYOUTS.md) | **Working notes, not measured on a real field.** Physical layout of the 3" tiles / 9" VEX AIM field squares on the 8' round table: 22 squares on hand, 5×4 base layout, and the 2-extra-square variants on the 5-wide or 4-wide edge, with fit/clearance numbers. Border is ½"; panel-joining details still TBD |
| [code_reference/](documents/code_reference/README.md) | **Generated 2026-10-26** (`dotnet run --project MRR.Tools.CodeReference`). Every C# method/constructor and JS function with its doc comment and where it is called; HTTP endpoints, SignalR events, DB-table / robot-command / config-key touch points; functions with no call sites. Callers are matched by name only — read its README before trusting a caller list |
| [CARD_KNOWLEDGE_BASE.md](documents/CARD_KNOWLEDGE_BASE.md) | **Reference, 2026-10-26.** Haywire card rules and the cards the rulebook prints; the 40 rulebook upgrades (24 permanent / 16 temporary); and all 58 database `Options` rows with their implementation status. Flags that the two upgrade lists differ and that `robo-rally-dev.md`'s "Haywire = 5 random cards" contradicts the rulebook |
| [HAYWIRE_DESIGN.md](documents/HAYWIRE_DESIGN.md) | **Plan only, not implemented (2026-11-02).** Rulebook Haywire cards (face-down in a locked register, per-card effect) plus a real shared damage deck that Spam also moves onto. Lists the decisions made and the open questions |
| [BOARD_PHOTO_IMPORT_DESIGN.md](documents/BOARD_PHOTO_IMPORT_DESIGN.md) | **Built 2026-10-26; first real-photo check 2026-11-05: ~70–75% of cells correct** (default `Semantic` matching; flag/start numbers and the orange start tile are the main misses). With templates cut from real tiles (`MRR.Tools.RealTiles` → `MRR.Config/wwwroot/images/real/`, 2026-11-06) held-out boards score 69% and 86%; flag/start/reboot **numbers are not read from the photo**: those cells, plus close calls, are flagged for review (43 of 44 wrong cells caught), and the editor's "Number in order" button sets the numbers by clicking the tiles in order (browser test: [tools/board_editor_test/](tools/board_editor_test/README.md)). Scores are a regression test (`MRR.Tests/BoardImportEvalTests.cs`, cases in `install/Boards/photos/eval-cases.json`); see the doc's "Evaluation harness" section. Photo of physical tiles → board in the DB, via template matching in `MRR.Config/BoardPhotoImport/`; `board-import.html` → `POST /api/boardeditor/{id}/import-photo` → reviewed in the existing board editor. See its "Implementation status" section |
| [CONVENTIONS_KB.md](documents/CONVENTIONS_KB.md) | **Tracker created 2026-11-04, mostly empty.** Board game conventions to bring MRR to over the next year: event pipeline, open questions (IP/rights first), demo-kit readiness checklist pointing at the other docs, per-event checklist, lessons log, contacts, budget. Event list is unverified — no dates or prices researched |
| [GAME_RESULTS_DESIGN.md](documents/GAME_RESULTS_DESIGN.md) | **Step 1 built 2026-11-27, not yet tried in a game:** `/api/results`, GM Display > Results, phone ranking after End Game. Instructions not built. Results after End Game (full stats on the GM screen, ranking on phones) and player instructions during seat/robot selection (GameState 1). Counts come from executed `CommandList` rows (`StatusID = 6`, kept for the whole game); only timing is new (`CommandList.ExecutedAt`, lock-in/deal times). Finishing the last flag keeps resetting by design; only End Game ends a game |
| [COMPUTER_PLAYER_DESIGN.md](documents/COMPUTER_PLAYER_DESIGN.md) · [handoff](documents/COMPUTER_PLAYER_HANDOFF.md) | **Plan agreed 2026-11-22; M0 closed (Pi 4 ≈11–12× slower than dev; stage-1 target met); M1 (GM *Fill with Computers*, Level 1 random brain, `MRR.Bot`) built and played 2026-11-22; M2 (planner-based search for Levels 2–4), M3 (Spam sampling, reboot facing, shut-down) and M4 (Expert re-rank + grace time, arena) written and unit-tested 2026-11-22, not yet played; GM now picks how many computers (2026-11-27, not yet tried). A 30-game arena (2026-11-28) shows Beginner < Easy < Normal clearly, but Expert is indistinguishable from Hard.** Computer-controlled robots to fill empty seats: a GM button makes a chosen number of the unselected seats computers at a chosen level (Beginner–Expert, stored in the existing `Robots.Computer` column); a new DB-free `MRR.Bot` project scores candidate programs with the real turn planner. Levels 1–4 never take longer than the humans; Expert may take 5–10 s after. Start with the handoff note for status and next steps |
| [ROBOT_MOVEMENT_DESIGN.md](documents/ROBOT_MOVEMENT_DESIGN.md) · [handoff](documents/ROBOT_MOVEMENT_HANDOFF.md) | **Phase 0 partly measured on AIM-04/07 (2026-11-28, `MRR.Tools.MoveTest`); game drive speed 120 / turn rate 180 and Phase 1 heading hold built (`MRR.Contracts/MovePlanner.cs`), not yet played. Phase 2 absolute moves tried on the board 2026-11-28 and taken back out: odometry misses sideways slip. First game with the changes 2026-11-28 (phase pictures reviewed): heading within 3°, sideways 90% within 12 mm; the two-corner detector can read only 9% of game frames; see the doc's "Game review". Phase 3 is now a camera correction once per phase from the tile seams (`MRR/SeamDetector.cs`, `MRR/Devices/PhaseCorrection.cs`, per-robot `CameraCalibration`; GM menu **Align**, on by default since 2026-12-07), built 2026-11-29, not yet run on a robot. 2026-12-14: IMU recalibrated as each turn's programming starts (`RobotConnection.RecalibrateImuAsync`, `Movement:RecalibrateImuEachTurn`), against IMU heading creep of up to 1.1°/min; played 2026-12-19: creep fell to ~0. Since 2026-12-20 it waits for the last phase's picture round (skips 21-27 -> 5 per game); drive-heading compensation is off in appsettings.json (no measurable difference either way).** Improving physical move/turn accuracy. Finds that camera alignment is never called from the game's move path and that `MoveAndWaitAsync` ignores the IMU and odometry (its `correctionAngle` is computed and discarded). Plan: measure first (Phase 0), then IMU heading hold, absolute-target moves, and a bounded camera anchor; true in-motion `drive_with_vector` control last. Lists the hardware questions to settle on the board |
| [BOARD_AWARE_ALIGNMENT_DESIGN.md](documents/BOARD_AWARE_ALIGNMENT_DESIGN.md) | **Plan 2026-12-11; steps 1-2 built and played 2026-12-12 (board 15: positions match the pictures, board verdicts match what the detector can read, nudges 110 -> 27, all landed). Since 2026-12-20 (played that evening, both work): walls no longer block side seams, and the cross seam ignores belt print past the seam. One-seam test (offline, 2026-12-20): a fixed camera height (46 mm) rescues only ~8 readings a game safely (plain/flag squares ahead); 57% of pictures face a belt, which is the limit. Belt prototype (offline, same evening, `tools/movement_review/belt_proto.py`, not in the game): seams told from belt print by their light margins, guarded by a dark column middle. It reads 47% of belt pictures (85% of straight belts along the view) within 1.6 mm p90 of an independent print-profile fit. Built into the game the same evening (`SeamDetector.Analyze(..., belt: true)`, `GridAlignment:PhaseCorrectionBelts` true in appsettings.json: sideways nudges on belt squares, logged in new phase-log.csv columns). Played 2026-12-22 (board 17): 91% of 56 belt nudge checks within ±30%, none the wrong way; belt readings p90 10.3 mm. Played again 2026-12-23, unchanged: belt checks 90% of 78, none the wrong way; camera yaw p90 2.18° (1.40), leaning clockwise on every robot. Played 2026-12-28 (42 turns, unchanged): best yet, sideways p90 9.1 mm, camera yaw p90 1.19°, steady all game; body AIM-3A8A8B18 gives most over-20 mm readings, which only reach the logs; offline tile check (`tools/movement_review/tile_check.py`): no robot in the wrong square, but 5 far off within theirs on belts for up to 3 phases. Played 2026-12-30 (21 turns, movement unchanged): same level, sideways p90 9.6 mm; 6 trusted over-20 mm readings left for the GM; built the same day: trusted two-seam readings of 20-35 mm now get a nudge capped at 20 mm (`GridAlignment:PhaseCorrectionLarge`, true in appsettings.json); played that evening: 5 capped nudges moved 18.4-24.5 mm, none the wrong way. Across prototype (offline, 12-22, `tools/movement_review/across_proto.py`): belts across the view read from the square beyond, within ~2 mm p90, adding about one nudge a turn; built into the game 2026-12-30 as a fallback when the belt reading has nothing (`GridAlignment:PhaseCorrectionBeltsFar`, true in appsettings.json; new phase-log.csv columns `far_side_mm,far_verdict`), not yet played (not deployed for the 2027-01-01 game). Played 2027-01-01 on the 12-30 build: worse (sideways p90 12.6 mm, turns noisier on every robot); sideways capped nudges all landed, forward ones 0 of 2; built 2027-01-01, not yet played: capped nudges sideways only (a 3° camera-yaw limit on forward nudges was tried and removed the same day: a log replay showed it only skipped good nudges):** `phase-log.csv` gains the board position and squares ahead, the board layout is saved as `board-{id}-{time}.json`, and `MRR/Devices/BoardSeams.cs` stops the phase correction from acting on seams beside belts and pits, or behind a wall on the far seam (setting `GridAlignment:PhaseCorrectionBoardCheck`, on). Next step for the phase camera correction: use the known board layout to predict what the camera should see in the square ahead (belts, pits, walls, other robots) and fit the robot's sideways/forward/heading to that, instead of assuming plain tiles. Steps: log board position in `phase-log.csv`, a quick gate against belt/pit misreads, an offline prototype with pass criteria, C# in shadow mode, then switch over |
| [GM_STATION_DESIGN.md](documents/GM_STATION_DESIGN.md) | **Plan, plus M1+M2 firmware in [`esp32-gm-station/`](esp32-gm-station/README.md) (2026-12-10): Home/Game/Robots/Diagnostics with the GM's actions (Next State, End Game, Start, connect, Sit Out, computer level, confirm messages); compiles, never run on a board.** A handheld GM display on a Waveshare ESP32-S3-Touch-AMOLED-2.06 (410×502): joins the game Wi-Fi, polls `GET /api/state` plus a few read-only endpoints, and shows the GM page's Display panels as swipeable screens (drag up/down = screen, swipe left = detail, swipe right = back, tap the header = Home; axes swapped 2026-12-11). Includes a keep/change/drop/add review of every GM-screen item, per-screen content, firmware layout (`esp32-gm-station/`, LVGL 9.3.0 — not the player station's LVGL 8.4), milestones and open questions. No server change needed for v1 |

## Key Architecture Patterns
- **State machine** in `GameController.NextState()` (states 0–16) — do not bypass it
- **Command pipeline**: CreateCommands writes rows → CommandProcess reads and executes them sequentially
- **Robot communication**: dual WebSocket per robot (ws_cmd + ws_status) via `AIMRobot`
- **Real-time**: SignalR `DataHub` broadcasts to all phones after every state change
- **Database**: MySQL (`rally`), **tables only** — 38 base tables, and zero stored
  procedures, functions, triggers, or views. All that logic now lives in C#, mostly in
  `DataService` (e.g. `ResetPlayers()`, `MoveCardsShuffleAndDeal()`, `ProcessDbCommand()`).
  Do not add database-side logic, and do not call `proc*`/`func*` — they do not exist.
- **Renegade rules only.** `RulesVersion` was removed 2026-08-22; there is no Classic path.
- **One `TotalFlags` per game**, in `CurrentGameData` (iKey 7), taken from the board at game
  start. It is not a per-player value.
- **Thread safety**: `Interlocked` flags guard `NextState()` and `CreateTurn()`

## Game State Reference
| State | Meaning |
|---|---|
| 0 | StartGame (init) |
| 1 | Waiting for every seat to be claimed — pre-game player/robot setup screen (`DataService.SelectSeat`/`SetupPlayersFromOperatorData`) |
| 2 | Reset / shuffle / deal cards |
| 3 | Verify positions |
| 4 | Wait for player programming |
| 5 | Lock programs |
| 6 | CreateTurn (build command list) |
| 7 | Run phase — wait |
| 8 | Run phase — in progress |
| 9–11 | Sub-states of run phase |
| 12 | Next turn → back to state 2 |
| 13–14 | Exit / reset → state 0 |
| 15 | Recreate program → state 4 |
| 16 | Reload positions → state 3 |

## Working Principles

- Don't assume. Don't hide confusion. Surface tradeoffs.
- Minimum code that solves the problem. Nothing speculative.
- Touch only what you must. Clean up only your own mess.
- Define success criteria. Loop until verified.

## Coding Conventions
- All new code in C#, .NET 9, nullable-enabled
- New files go in `MRR/` or an appropriate subdirectory (`MRR/Services/`, `MRR/Sensors/`, etc.)
- Agents and agent-related files go in `.claude/agents/`
- Follow existing patterns (partial classes, singleton services, async/await throughout)
- No breaking changes to existing REST API contracts without discussion
- Server hostname: `mrobopi`. Never hardcode it — the DB connection string and the
  HTTP listen URL both come from [MRR/appsettings.json](MRR/appsettings.json)
  (`ConnectionStrings:Rally` and `Urls`), so the app can run on a host separate from the DB.

## Project Status & Operations

[PROJECT_STATUS.md](PROJECT_STATUS.md) — how to rebuild the SD card, run each part, run a
game, plus known issues and what remains. Start there for anything operational.

## Project TODO
See [install/todo.md](install/todo.md) for the active task list.

## Active Agents

| Agent | File | When to use |
|---|---|---|
| `robo-rally-dev` | [.claude/agents/robo-rally-dev.md](.claude/agents/robo-rally-dev.md) | Game logic, robot movement, board simulation, player UI, hardware integration. Contains the full Robo Rally Renegade rule set and implementation guidance. |
| ~~`sql-to-csharp`~~ | [.claude/agents/sql-to-csharp.md](.claude/agents/sql-to-csharp.md) | **Retired — migration complete.** The DB has no procedures, functions, or triggers left to convert. Kept only as a record of what the original SQL did. |
| `aim-robot-api` | [.claude/agents/aim-robot-api.md](.claude/agents/aim-robot-api.md) | Any VEX AIM robot command from C#. Documents every WebSocket command (drive, turn, LCD, LED, sound, vision, IMU, kicker), the JSON wire format, and `AIMRobot.cs` patterns. |
| `aim-screen-ui` | [.claude/agents/aim-screen-ui.md](.claude/agents/aim-screen-ui.md) | Robot touchscreen programming UI (`RobotScreenUI.cs`). Knows the 240×240 circular LCD layout, touch polling, the 9-card ring + 5 horizontal slot design, and GameController integration (states 4–5). |
| `gm-ui` | [.claude/agents/gm-ui.md](.claude/agents/gm-ui.md) | GM control panel (`gmindex.html`). Knows the full REST API surface, exact AllDataUpdate payload shape, state-by-state button logic, robot status panels, game message bar (titlemsg + CurrentGameData.Message), game selection, direction setter, Use Robots toggle (simulation vs. physical), pre-game player setup (robot body / base / seat assignment), and wwwroot/ conventions. |
| `aim-navigation` | [.claude/agents/aim-navigation.md](.claude/agents/aim-navigation.md) | Improving physical robot navigation accuracy. Knows the full IMU sensor pipeline (heading, gyro_rate, odometry via robot_x/robot_y), extending RobotStatus, IMU-guided turn correction (turn_to), odometry-based move verification (set_pose), and integrating camera grid alignment (GridAlignmentAgent) for post-move correction. |
| `mrr-database` | [.claude/agents/mrr-database.md](.claude/agents/mrr-database.md) | Maintains `install/MRRDatabase.sql` as the single source of truth for the rally schema — 37 tables and seed data. Use when adding/modifying DB schema, writing new queries, or updating the install script. Its procedure/function/trigger/view reference sections are **historical only**; none of those objects exist in the database. |
| ~~`move-to-memory`~~ | [.claude/agents/move-to-memory.md](.claude/agents/move-to-memory.md) | **Retired — direction reversed.** The project moved to reading `Robots` fresh from the DB per broadcast instead of caching it in memory; see [ALLPLAYERS_REMOVAL_DESIGN.md](documents/Archive/ALLPLAYERS_REMOVAL_DESIGN.md). Kept only as a historical record. |
| `convention-tracker` | [.claude/agents/convention-tracker.md](.claude/agents/convention-tracker.md) | Keeps [CONVENTIONS_KB.md](documents/CONVENTIONS_KB.md) current: researches events, fills dates/deadlines/costs with source and checked date, flags stale rows and upcoming deadlines. Edits only the pipeline table; never touches status decisions, lessons, contacts, or budget. Default task with no instructions: events within ~400 miles of West Lafayette, IN over the next year, noting which give badges to game runners. Created 2026-11-04, never run |
| `phone-kiosk-browser` | [.claude/agents/phone-kiosk-browser.md](.claude/agents/phone-kiosk-browser.md) | **Knowledge base only — no code yet, and a genuinely separate (Android/Kotlin) project from the rest of this repo.** Locks a player phone into full-screen MRR player UI via Android Device Owner + Lock Task mode. Documents a verified 2019 reference implementation in full and what has to change (JavaScript/DOM storage must be enabled, target URL, hostname allow-list, toolchain modernization) before it can point at MRR. |
