# Mega Robo Rally — Project TODO

**Last updated:** 2026-10-21
**Legend:** `[x]` Done &nbsp; `[-]` Partial / In Progress &nbsp; `[ ]` Not started

Resolved items are removed from this file once done rather than kept as a checked-off log —
see git history / commit messages for what happened and when. Section numbers are kept stable
because other documents refer to them; sections with nothing open are omitted.

---

## Important

What to work on next, reordered by the user 2026-10-08.

- [ ] **`git.sh` verify step: warn if the kiosk files are missing** on a Pi with a screen
  (`~/.local/bin/mrr-kiosk.sh`, `~/.config/autostart/mrr-kiosk.desktop`). The GM kiosk on the
  Pi 4 + Hosyond 5" DSI screen works (confirmed 2026-10-21, `PROJECT_STATUS.md` §1.9) — it
  had only failed because its install step had never run on that Pi. `git.sh` already
  installs it by default (`--dsi-screen`); this check would catch a Pi set up some other way.
  Keep `install/git.sh` and `install/kiosk/*` LF, not CRLF, when committing from Windows.

- [ ] **Robot screen: show the last flag** the robot has reached (`RobotScreenUI.cs`; the value is
  `Robots.CurrentFlag`, already in the payload as part of `FlagEnergyCards`)

- [ ] **Robot screen: a small arrow that always points at the player's seat** (`RobotScreenUI.cs`)
  - May point to the player only when the robot is being placed
  
- [ ] **Robot grid alignment** (`GridAlignmentAgent.cs`; see
  [tools/ai_agent/grid_alignment_agent.md](../tools/ai_agent/grid_alignment_agent.md))
  - The correction loop has been run on several robots since 2026-11-01. 2026-11-28: local dark threshold,
    perspective check, `Look`. 2026-11-29: games use the seam-based correction once per phase instead (GM menu
    **Align**, off by default); see [ROBOT_MOVEMENT_DESIGN.md](../documents/ROBOT_MOVEMENT_DESIGN.md), "Correction once per phase".
    - [ ] Calibrate each robot's camera: robot squared by hand on a plain tile, **Calibrate** on `align.html`
    - [ ] Play a game with **Align** on; review `/home/mrr/images/phase/phase-log.csv` (do 8-20 mm nudges land? time per phase?)
    - [ ] Re-measure `TargetPlusHeightNorm` from a hand-centered robot with **Look** on `align.html` (0.575 is from an uncentered one; manual alignment only)
    - [ ] Tune `LateralScaleMm`/`ForwardScaleMm`
  - `ws_img` wire format, tested on AIM-07 2026-10-29:
    - [x] `GridAlignmentAgent.ExtractImageBytes()` succeeds and `FindPluses` returns `Found=true` on a real board — raw JPEG, 640×480, one binary message per `0x01`
    - [ ] Does `ws_img` stream frames continuously once connected, or only after a trigger command? (one `0x01` gave one frame; nothing read after that)
    - [ ] Is the frame rate controllable?
    - [x] Does `ws_img` require `program_init` first, the way `ws_cmd` does? — No: a frame came back with no `ws_cmd` connection at all
    - See `tools/ai_agent/ws_img_format.md` for what to update if the format differs from raw JPEG.
      The same open questions are echoed in `tools/ai_agent/grid_alignment_agent.md` ("Known
      Unknowns") and `tools/ai_agent/image_processing.md` ("pending hardware validation") — one
      hardware session should close all three docs' unknowns at once

- [ ] **Link to the board viewer for the GM**, showing current robot positions (Section 3)

- [ ] **Web control panel for `mrrctl`** (start/stop/restart/status via REST, called from a
  "System" panel in `gmindex.html`) — designed but explicitly deferred pending an auth story;
  `mrrctl` itself is CLI-only today (`install/PROCESS_MANAGER.md` §11)

---

## After the first event (notes added 2026-10-26)

Game software:
- [ ] Make a practice round
  - [ ] The players would program 2 cards, then play the round
  - [ ] Have a GM setting/button to skip/show the practice round
  - [ ] Maybe have another button to return robots to their starting position
  - [ ] Can we change the orientation of the robots for the practice round?
- [ ] Show the discard pile and Spam to the player
  - [ ] add a menu on the player screen
- [x] A GM wrap-up of standings (overlaps the **Game Report** item in Section 3 — decide whether
  standings belong on that page)
- [ ] A calendar of events, shared

Hardware / equipment:
- [x] New router (see `install/NETWORK_SETUP.md`)
- [ ] Order more AIM bots (`install/notes.txt` has the robot inventory; robot 6 has no address,
  `PROJECT_STATUS.md` §4.5)
- [ ] 3D print all the robots and paint them
- [ ] 3D-print a box for the Raspberry Pi
- [ ] Make a piece of wood to help with disassembling the factory floor

Promotion:
- [ ] Make a QR-code tile that links to the website

---

## On hold

Not being worked on now (user 2026-10-08).

- [ ] **Failed robot send silently applies the move anyway** (`CommandProcess.cs`,
  `DataService.Commands.cs` `ProcessDbCommand`) — `SendRobotCommandAsync`'s fault handler
  already stops the loop from hanging (sets `isConnected=false`, forces `StatusID=4`), but the
  next poll still calls `ProcessDbCommand(command, 5)`, which applies the move's position
  effect unconditionally. A robot whose send failed ends up with its DB position updated as
  though it moved — game state and the physical board quietly diverge, and nothing is visible
  to the GM. Needs a path that skips the position effect when the send is known to have
  failed. (`documents/API_DECOMPOSITION_DESIGN.md` §7, listed as High — the hang half of it is
  already fixed, the false-success half is not)

- [ ] **Haywire cards** — play 5 random cards from the deck. The card type exists; nothing deals
  or executes it (Spam damage is done). Trojan Horse is not part of this rules version.
  - [ ] Handle Haywire / Spam / option card notifications on the phone

- [-] **Option card effects** wired into phase processing (`CreateCommands.cs`)
  - Partial: ReverseGears, FourthGear, RammingGear referenced
  - Missing: Brakes, CrabLegs, Recompile, many others
  - Circuit Breaker confirmed **not used** in this rules version (2026-08-27) — do not
    implement it; the existing check in `CreateCommands.cs` (line ~604) is dead in practice

  **Note (2026-09-17, user instruction):** Option cards and Haywire cards are not being worked
  on yet. Do not remove "dead" code related to either (unwired `tOptionCardCommandType` entries,
  `OptionCard`/`OptionCardList`, Haywire handling in `CardList.cs`, etc.) until this is picked up.

- [ ] **Pushers** (`CreateCommands.cs`) — board element type not implemented at all
  - Activate only on specific phases (odd or even, marked per pusher)
  - Push robot one square; chain-pushes if another robot is in path

- [ ] **DB password committed in tracked `appsettings.json`** (`ConnectionStrings:Rally`,
  `pwd=rallypass`) in both `MRR/appsettings.json` and `MRR.Config/appsettings.json`
  (`PROJECT_STATUS.md` §4.7). Move to an untracked `appsettings.Production.json` or an
  environment variable before this repo is ever made public. Low priority: this is a totally
  closed system (isolated game network, no public exposure).

- [ ] **Every phone receives every player's hand** in the broadcast payload, not just its own
  (`documents/API_DECOMPOSITION_DESIGN.md` §7, Medium; the password leak this item used to
  also cover is already fixed). Needs per-seat SignalR groups or payload filtering. Low
  priority — closed system, consistent with the cookie-login item deciding "do not worry about
  sending all cards to all robots." Client-side login already hides it from a casual player;
  this item is only about the raw broadcast payload still carrying it.

---

## Section 1 — Game Mechanics
*Renegade rules completeness.*

- [-] Conveyor belts (`CreateCommands.cs`) — express-then-normal movement and chained belts are done
  - [-] Merge conveyor belts (splitting paths converge) — done 2026-10-21: normal merges
    SquareType 13-16 carry `SquareAction.OptionalRotate` (26) at seq 4, fast merges 23-26 at
    seq 2 and 4. It turns a robot the conveyor carried in from the side
    (`PlayerState.PreviousPos`, `CreateCommands.MergeRotation`; tests in
    `MRR.Tests/MergeBeltTests.cs`). `install/add_merge_belt_types.sql` adds them to the editor
    palette (applied to the Pi's `rally` DB 2026-10-21). Still open: placing merges on real
    boards.
  - [-] Conveyor belts can push a robot off the board (into a pit/off the edge) and through
    walls — off-board half fixed 2026-09-10: `InValidPos()` now guards the `SquareAction.Move`
    case in `CreateCommands.cs`, so a belt push toward an out-of-range square is skipped instead
    of writing a negative/out-of-bounds position. Still open: belt movement passing through a
    wall — it doesn't appear to run the same wall check as normal moves (see
    `CalcMoveDistance`'s wall check, Section 6).

---

## Section 2 — Robot Hardware
*VEX AIM physical integration.*

- [ ] Implement ws_audio upload if server-side audio needed (`ws://{ip}:80/ws_audio`)
  - Wire format is documented (AIM WebSocket Library v1.0.1):
    - Byte 0: format (`0`=WAV, `1`=MP3)
    - Byte 1: volume (0–100)
    - Bytes 4–7: data length (little-endian uint32)
    - Bytes 32–63: filename (null-padded, 32 chars max)
    - Followed by: raw audio data (max 255 KB)
  - `play_file` cmd_id (`ws_cmd`) plays a file uploaded via `ws_audio`
  - Only needed if server wants to push custom audio to robots; built-in sounds via `play_sound` need no upload

---

## Section 3 — UI
*`wwwroot/`*

### GM Control Page *(in program section of index.html)*

- [-] Game controls — Start, Restart, Reboot buttons (mapped to game state transitions) on a menu that appears when clicking on "Robots" — **partial, 2026-09-15.** The "Robot" header
  is now tappable (GM view only, see below) and opens a menu (`#gmMenu` in `index.html`,
  `toggleGmMenu()`/`gmAction()` in `js/loadrobots.js`) hitting the same `/api/state/{action}`
  routes `gmindex.html`'s links already use. Built with the game-state actions that actually
  exist today — Start Game, Next State, End Game — rather than literal "Restart"/"Reboot"
  buttons, since neither of those is a real distinct action in the codebase (no "restart game"
  endpoint, and "Reboot" is the per-robot mechanic in Section 1, not a game-level control).
- [ ] **Game Report** — a new web page, opened from the GM page (`gmindex.html` ☰ menu, next to
  Turn History). Shows:
  - Start time, end time (= now), and average move time, all from `HistoryRobotTurns.SavedAt`
    (start = the first turn's earliest SavedAt; average = mean gap between consecutive turns' latest
    SavedAt). Since 2026-11-27 SavedAt is each player's submit time (NULL if they never submitted),
    not the time the row was written; it only exists from 2026-10-21 on, so older turns have no times.
    See also documents/GAME_RESULTS_DESIGN.md, which covers this report.
  - One row per robot, sorted by most flags touched, then shortest Manhattan distance
    (|row − flag row| + |col − flag col|) from the robot's current square to its next flag.
  - Per-robot stats include Spam cards received = max(MoveCards.CardID) − 20 for that robot
    (CardIDs 1–20 are the starting deck). Check before relying on it: DealSpamToPlayer gives a
    new Spam card MAX(CardID)+1, so if the highest-numbered Spam cards were deleted at a deal,
    their IDs are reused and this undercounts. A running count would be exact.
    - Scan the command list to see when how many cards were received by a robot
    
### Direction arrows — inventory (2026-10-08, reference)

Every place a direction arrow is used, from a repo search; re-check before relying on it.

- [ ] **Consolidate the arrow tables** (optional cleanup). The ↑ → ↓ ← character map is in C#
  `Arrow()` and again in JS `DIRECTION_ARROWS` (GM page only); the rotation table
  `{1: 0, 2: 90, 3: 180, 4: 270}` is repeated in `loadrobots.js`, `gmindex.html` and the ESP32
  sketch. Candidate: have the GM page use the server's table.

| Where | What |
|---|---|
| `MRR.Contracts/Direction.cs` — `Arrow()` | The only C# arrow-character table (↑ → ↓ ←, "?" for None) |
| `MRR.Contracts/RobotLocations.cs` — `ToString()` | `R2C3↑`; feeds the move/command descriptions that print `StartPos`/`EndPos` |
| `MRR.Contracts/RobotLocations.cs` — `DirectionArrow(adjustment)` | Facing turned by the seat adjustment, then `Arrow()`; used by the respawn message (`CreateCommands.cs` ~1110) |
| `install/MRRDatabase.sql` — `RobotDirections.ShortDirDesc` | `^ > V <`, not arrows; sent as `sDir` in the payload (`DataService.Players.cs`). No page seems to display it — possibly unused |
| `MRR/wwwroot/gmindex.html` — `DIRECTION_ARROWS` | Own copy of the character table, shows `R3 C4 ↑` in the robot status |
| `MRR/wwwroot/index.html` + `js/loadrobots.js` | Direction picker: `images/Direction1.png` rotated; phone rotation also includes the seat's `DirectionAdjustment` |
| `MRR/wwwroot/gmindex.html` — `renderGmDirectionArrow` | Same picker image for the GM (no seat adjustment) |
| `MRR.Config/wwwroot/board-editor.html` ~889–895 | Four ↑ ← → ↓ rotation buttons (the ▼/► are collapse indicators, not directions) |
| `esp32-player-station/esp32-player-station.ino` — `drawArrow` | Own polygon arrow for the direction picker, same degree table |
| `MRR/Devices/RobotConnection.cs` ~211 | Forward-pointing arrow drawn on the robot's LCD |
| *(planned)* above, "Robot screen: a small arrow that always points at the player's seat" | `RobotScreenUI.cs` |

Unreferenced image files: `wwwroot/images/Direction2.png`–`Direction4.png`,
`arrow_000000.png`, `arrow_FFFFFF.png`.

---

## Section 5 — Network Setup

- [ ] `Urls: http://*:5000` in `appsettings.json` binds every network interface, not just the
  game LAN (`documents/API_DECOMPOSITION_DESIGN.md` §7, Low) — fine on an isolated game router,
  worth narrowing once the home-network port-forward is in place

- [ ] Battery power: decide how the Pi shuts down cleanly before the bank empties — there is
  no UPS HAT, so MySQL has no protection from a sudden cutoff (the DSI screen no longer blocks
  the GPIO header, so a HAT is now possible). Options: manual
  `sudo shutdown -h now`, a bank with a battery display, or a shutdown button on the GM menu

- [ ] Design a printable case for the Pi, its screen, and the router, in OpenSCAD
  (`cad/Pi_Router_enclosure.scad`; revised 2026-11-12 and rendered in OpenSCAD for the first time,
  never printed, several sizes still estimates — see
  [documents/ENCLOSURE_KB.md](../documents/ENCLOSURE_KB.md) for what it does and doesn't cover). Requirements:
  - Holds the Raspberry Pi and the screen, with a place to hold the router
  - Protects the front of the screen and its edge
  - The screen and Pi slide in from the top of the case (changed 2026-11-12; was "through the
    bottom") — modelled
  - The wire from the screen to the Pi is protected by a side of the case (added 2026-11-12) —
    modelled, on a guessed side (`ribbon_side`)
  - The arm and leg supports stay clear of the screen and the Pi (added 2026-11-12) — modelled
    and checked in OpenSCAD
  - The router holder has a ledge on both ends so the router cannot fall out, without blocking
    its power or network plugs (added 2026-11-12) — modelled
  - Below and above the opening for the router's Ethernet door, a lip keeps the router in place
    (added 2026-11-12) — modelled
  - The screen has four screw holes on its back; the case has matching holes so screws secure
    the screen — **not modelled**, hole positions unknown
  - The bottom of the case is angled so the screen tilts at the same angle as the screen's
    included legs — **not confirmed**, the leg angle is unknown (model uses 60°)
  - A pocket in the back holds the router, sitting at the same angle as the screen — modelled
  - Parts: Raspberry Pi 4 + Hosyond 5" DSI screen (`PROJECT_STATUS.md` §1.9) and the Ubiquiti
    UniFi Travel Router (`install/NETWORK_SETUP.md`)
  - Measure before printing (the KB's "Estimates and unknowns"): the screen's thickness, how far
    the Pi sticks out behind it, which side the ribbon is on, the router's flip-up Ethernet
    cover, the screw-hole positions and thread, and the leg angle. The KB's "Open points" has
    one to settle first: at 60° the Pi's lower rear corner may touch the table

---

## Section 6 — Infrastructure / Setup

- [ ] `SqlGateway.ExecuteSQL`/`GetQueryResults` silently swallow database errors and return
  empty results instead of surfacing them (`PROJECT_STATUS.md` §6.6) — a bad connection string
  or a bad query currently shows up later as an unrelated NullReferenceException instead of a
  clear DB error at the source

- [ ] Board editor `PUT` does its replace as a DELETE+INSERT with no surrounding transaction,
  and builds SQL by string concatenation rather than parameters (`Program.cs:453`,
  `documents/API_DECOMPOSITION_DESIGN.md` §7, Medium) — a failure mid-update can leave a board
  half-written, and the concatenation is worth checking for injection risk

- [ ] Split `DataService` further (`documents/API_DECOMPOSITION_DESIGN.md` §9 step 4, called out
  in `PROJECT_STATUS.md` as "the largest remaining piece"): extract a `RuleEffects` layer and a
  repository layer out of the current partial-class split. Sits on the turn-execution hot path
  (`ProcessDbCommand`, `CreateCommands`) — wants careful review, not a quick pass.

- [ ] Presentation-layer decomposition (`documents/API_DECOMPOSITION_DESIGN.md` §9 step 7 /
  §4 "landmine"): `RobotScreenUI` still writes game state, calls the DB, and broadcasts SignalR
  all from one method (`UpdateCardPlayed` then `SendAsync`) instead of separating render from
  report; per-seat SignalR groups (see the phone-hand-visibility item under On hold) are part
  of the same step

- [ ] Game-level turn pause, distinct from process-level pause (`install/PROCESS_MANAGER.md`
  §11): `GameController` holding the dispatch loop while continuing to serve phones, vs.
  `mrrctl pause` suspending the whole process. Explicitly out of scope when the process manager
  was built; still wanted.

- [ ] Remote alerting on repeated `mrr-server` restarts — no notification path exists yet
  (`install/PROCESS_MANAGER.md` §11)

- [-] `Robots.Password`'s source — found 2026-09-17 while designing the `GameState==1` seat-
  claim flow ("Operator Data Setup"). **Partially resolved 2026-09-21:** the new
  `DataService.SetupPlayersFromOperatorData()` (called from `GameController.StartGame()`) sets
  `Robots.Password = OperatorData.Password` when a preset roster auto-claims every seat. **Still
  open:** the interactive per-seat path, `DataService.SelectSeat` (used whenever players claim
  seats by hand instead of a preset roster), still never sets `Password` — a manually-claimed
  seat has no PIN. Note this is moot anyway until phone login actually checks a PIN, which it
  doesn't today — see `documents/PHONE_LOGIN_DESIGN.md`'s status note; the shipped login is a
  plain seat-number cookie, not password-based.

---

## Section 7 — Dead Code Removal

- [ ] `AdminApi.cs:155` computes `players = data.AllPlayers.Count` — cosmetic only, could become
  a `COUNT(*)` now that `AllPlayers` isn't the source of truth elsewhere; no correctness need

---

## Section 9 - Testing

- [ ] Add test coverage for other `CreateCommands` rules as they're touched (conveyor belts,
  pushers, lasers, option cards) — none of that is covered yet; `MRR.Tests` only has the
  position-bug regression tests so far. Run all tests from the repo root: `dotnet test MRR.Tests`.
