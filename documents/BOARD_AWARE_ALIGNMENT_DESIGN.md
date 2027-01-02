# Board-aware alignment: plan

**Status: steps 1 and 2 built 2026-12-12 and played since (boards 15 and 16). After the 2026-12-19 game:
walls no longer block side seams, the cross seam ignores belt print past the seam, and the IMU recalibration waits
for the picture round ("Built 2026-12-19"). Played 2026-12-20 evening: all three work, and drive compensation
off made no measurable difference ("Game 2026-12-20 evening"). The one-seam test (offline, same evening) found
one seam alone unsafe on the frames it would rescue. A fixed-height pair search is safe only on plain and flag
squares (~8 readings a game). 57% of pictures face a belt, and that is the limit ("One-seam test"). The belt
prototype (offline, same evening) reads 47% of belt pictures (85% of straight belts along the view) within
1.6 mm at p90 of an independent fit of the belt print ("Belt prototype"). Built into the game the same
evening, acting on belt squares (setting `GridAlignment:PhaseCorrectionBelts`); not yet played ("Belt reading in
the game"). First played 2026-12-22 (board 17): 91% of 56 belt nudge checks moved within ±30% of what was asked, and none
the wrong way ("Game 2026-12-22"). Played again 2026-12-23 with nothing changed: 90% of 78 belt checks, none the
wrong way, but camera yaw larger and leaning clockwise on every robot ("Game 2026-12-23"). Played 2026-12-28 (42 turns): the best yet, sideways p90 9.1 mm and steady all game; one robot body
(AIM-3A8A8B18) gives most readings over 20 mm, which are only logged ("Game 2026-12-28"). An offline tile check that night found no robot in a
different square from the game's, but 5 robots far off within theirs on belt squares, for up to 3 phases ("Tile
check"). Played 2026-12-30 (21 turns): the same level (sideways p90 9.6 mm); 6 trusted readings over 20 mm
were left for the GM ("Game 2026-12-30"). Built the same day, not yet played: those readings (20-35 mm,
trusted, two-seam) now get a nudge capped at 20 mm ("Capped nudge"). Played that evening: all 5 capped nudges
moved 18.4-24.5 mm, none the wrong way, and no offset over 20 mm lasted to the next picture ("Game 2026-12-30
evening"). An offline
prototype then read belts across the view from the square
beyond: within about 2 mm at p90, adding about one nudge a turn ("Across prototype"). Built into the game 2026-12-30 as a fallback when
the belt reading has nothing; it matches the prototype (p99 0.35 mm); not yet played ("Across-belt
fallback"). Played 2027-01-01 without it (not deployed): worse, sideways p90 12.6 mm, turns noisier on every
robot; sideways capped nudges all good, forward ones 0 of 2 ("Game 2027-01-01"). Built 2027-01-01, not yet played: capped nudges sideways only (a 3° yaw
limit on forward nudges was tried and taken back out: a replay showed it would only have skipped good nudges;
"Sideways-only cap"). Steps 4-6 are
a plan for the rest.** Follows [ROBOT_MOVEMENT_DESIGN.md](ROBOT_MOVEMENT_DESIGN.md)
Phase 3 (the camera correction once per phase) and the game reviews in
[ROBOT_MOVEMENT_HANDOFF.md](ROBOT_MOVEMENT_HANDOFF.md).

## Why

The phase correction reads the floor with `SeamDetector`, which assumes plain tiles: it looks for the
two thin dark seams along the robot's column and one across it. On other tiles that assumption breaks:

- 2026-12-11 (a board with many conveyors): only 19% of phase pictures were usable (38-50% on earlier
  boards). Most were rejected because the seam beside a dark belt doesn't show, so the detector took the
  belt edge or its row of dots instead.
- Some misreads still got through. 3 of 36 forward nudges "moved" 22-26 mm when 5-10 mm was asked: the
  before and after pictures had locked onto different lines.

The game always knows the board, and where it thinks each robot stands and faces. So it knows what the
camera *should* see. The plan is to predict that view from the board and find the robot position that
makes the picture match it.

## What the camera sees (measured earlier)

- **The square in front, not the robot's own square.** The camera can't see the floor closer than about
  48 mm. The first cross seam it sees is the far edge of the square ahead, about 104 mm away when the
  robot is centered.
- **Width:** about ±82 mm at that distance. That is the robot's column plus about half of each
  neighboring column, and more further away.
- **Camera model:** focal length 408 px at 640×480, camera 45-47 mm above the floor, horizon near row
  0.20-0.21 of the frame. All cameras are mounted the same way.
- **Detail on the floor at 104 mm ahead:** about 0.25 mm per pixel across, and 0.6 mm per pixel along the
  view.
- **Pitch matters.** A 1° tilt moves the horizon about 7 px, which changes the forward reading by about 4%
  (4 mm at 104 mm). The seam detector measures the tilt in every picture from where the two column seams
  meet. That is one reason it fails when a column seam is hidden.

## Approach

For each robot, at each phase picture:

1. **Top-down view.** Project the camera picture onto the floor, using the camera model, into a
   top-down image in mm, relative to the robot. For example 0.5 mm per pixel, ±120 mm across, 50-260 mm
   ahead.
2. **Expected view.** From the board, the robot's square and its heading, draw the same area as it should
   look. Use the tile picture for each square in view, turned to the square's direction. Draw walls as the
   raised bars they are. Mask out the squares where the game has another robot, and everything past the
   board edge.
3. **Match.** Compare edge maps (dark lines, and light-to-dark steps), not colors. The printed colors,
   glare and lighting all differ from the tile pictures, but the edges are in the same place. Search
   sideways ±38 mm, forward ±38 mm and heading ±8°, first on a coarse grid and then refined. Fit the camera
   tilt too, or estimate it from the lines that are visible, because of the 4 mm per degree above.
4. **Confidence for each direction separately.** Use a direction only if its best match clearly beats the
   next best. For example, a straight belt running ahead gives a good sideways reading, but its repeating
   arrows can make forward ambiguous. Then forward is left alone and sideways is still corrected.
5. **Act as today.** `PhaseCorrection` nudges and sets the heading reference exactly as it does now; only
   the reading changes.

Where the tile pictures come from:

| Source | What it is | Use |
|---|---|---|
| Real tile photos, `MRR.Config/wwwroot/images/real/` | 134 pictures, 64×64 px, cut from photos of the printed tiles for the board photo import | **Start here.** Same print as the table |
| Catalog art, `MRR.Config/wwwroot/images/element*_top.png` | 43 pictures, 300×300 px, the editor's art: same designs, different colors | For tile types with no real photo |
| Learned from the robots' own pictures | Once positions are logged (step 1), average the top-down views of each tile type | Later, if the first two don't match well enough |

## Steps

### 1. Log where the game thinks each robot is (no change in behavior)

The phase log has no position. So none of the 4,000+ saved pictures can be matched to the board today.

- Add the board square (X, Y), the direction and the board ID to every `phase-log.csv` row. Also add the
  square types ahead, ahead-left, ahead-right and two ahead.
- Write the board layout to the image folder once per game (`board-{id}-{date}.json`).
- Play one or two games, at least one on a board with many belts.

**Done when:** every row has a position, and a few of them have been checked against the GM screen.

**Built 2026-12-12.** `PhaseFrames` loads the game's board once per capture (`CommandProcess.CurrentBoard`, the
same load as the turn planner, none while `BoardID` is 0) and adds these columns to `phase-log.csv`:
`board_id, x, y, facing, sq_ahead, sq_ahead_left, sq_ahead_right, sq_ahead2, board_check`. Squares are
`{type}:{rotation}` as stored in `BoardItems`, or `off` past the board edge. The check-after-nudge rows use
the same position. The board goes to `board-{id}-{yyyyMMdd-HHmmss}.json` whenever it differs from the last
one written: each square's type, rotation and the sides its walls stand on. The new columns make the first
log line after deploy move the old log to `phase-log-until-{time}.csv`;
`tools/movement_review/game_review.py` reads both.

### 2. Quick win: don't trust readings across belts and pits

This can ship right after step 1 and doesn't depend on the rest.

- For each tile type and side, work out from the tile pictures whether its edge is light or dark, from
  the brightness in a band along each edge.
- A seam can be read only where both sides of it are light.
- Use a reading only if the seams it came from are readable: the cross seam at the far edge of the
  square ahead for forward, and the column seams for sideways.

**Check offline on the step 1 games:** how many readings this drops, and whether it drops the known
misreads.

**Built 2026-12-12, on by default.** `MRR/Devices/BoardSeams.cs` decides, from the robot's square and
facing:

- **Side seams** (the two along the square ahead) give sideways, heading, and the camera height forward
  needs. If either can't be read, nothing is done that phase.
- **Far seam** (across the far edge of the square ahead) gives forward. If it can't be read, forward isn't
  nudged, but sideways and heading still are.
- **Nothing can be read** when the robot faces the board edge or a wall stands right in front.

A seam can't be read if:

- a wall stands on it (stored on either square);
- the tile on either side has a dark edge there (both sides must be light, because the detector looks for
  a thin dark line). The edges come from `BoardSeams.LightEdges`, a table taken from the tile art and
  turned by the square's rotation as in the editor. The photos of the printed tiles agree, and
  `BoardSeamsTests.LightEdges_MatchTheTileArt` recomputes the table from the art. Tile types not in the
  table count as dark: the ones with no picture (Edge, CornerEdge, Pusher, Cannon, Wrench, WrenchHammer,
  ...) and Block.

Past the board edge counts as light: only the border and the rail are there. That is not checked on real
frames yet, and the log will show it.

`PhaseCorrection.PlanFor` takes the result. Its reason starts "board: ..." when it rules a reading out. The
setting is `GridAlignment:PhaseCorrectionBoardCheck` or `/api/settings/phase-correction?boardCheck=`. With
it off, `board_check` still logs what it would have done.

**What to expect on board 15, "All Belts"** (216 squares, only 7 of them plain), counted over every square
and facing, without walls: the side seams can be read from 31% of them and the far seam from 15%. So on
that board most phases get no correction. On 2026-12-11, 19% of its frames were trusted anyway.

### First game with steps 1-2: 2026-12-12, board 15 "All Belts"

Deployed 09:38; 19 turns, 552 phase frames. The server crashed once (10:38, not related, see below) and
restarted, so the layout file was written twice (identical).

- **Positions are right.** By eye on 4 frames, the squares the log names ahead, beside and beyond
  match the picture, including belt type and direction (e.g. Twitch T01 P2: normal belt ahead, fast belt
  left, plain right). One frame did not match: Smashbot T08 P4 was logged on a square with a fast belt
  ahead, but the picture shows plain floor with walls. That robot was not where the game thought (step 6).
- **The board's verdict matches what the detector can read.**

  | Board check | Frames | Detector trusted | Readings over 20 mm |
  |---|---|---|---|
  | Seams readable | 39 (7%) | 72% | none |
  | Side seams unreadable | 420 (76%) | 28% | 6 sideways, all 8 forward |
  | Far seam unreadable | 93 (17%) | 6% | 1 sideways |

- **Belt straight ahead:** the board counts the side seams as readable there, because a belt's sides are
  light. But the detector trusted only 2 of 88 such frames ("camera height": it takes the belt's own dark
  edge, just inside the seam, as the seam), and one of the 2 read 28.5 mm. So the seam detector can't use
  these squares either way. Step 3's matcher would; 16% of frames on this board are like this.
- **Corrections:** 19 sideways and 8 forward nudges (52 and 58 on 12-11). All 24 checked afterwards
  landed: sideways 1.00x asked, forward 1.02x, no misses (4 forward misses on 12-11).
- **Accuracy, compared with 12-11 on the same board:**
  - Sideways median 6.6 mm (5.2); under 8 mm 56% (67%); over 20 mm 4.6% (8.9%).
  - Forward median 5.6 mm (5.4), over 20 mm 8.
  - With fewer corrections the typical error grew a little, and the large errors halved.
- **On this board the seam method can't do much more:** only 7% of frames have every seam readable.
  Steps 3-5 are what would help here.
- **Crash at 10:38:57, from code that was already there:** robot 4's socket was reset while the command
  loop polled its touchscreen during a "Run Phase" prompt (`CommandProcess.cs` ~line 523 ->
  `RobotConnection.GetStatusAsync`). `GetStatusAsync` returns an empty status for a socket that is already
  closed, but doesn't catch a reset during the read, and the exception ended the process. systemd
  restarted it in 5 s and the game went on from turn 9.
  **Fixed 2026-12-12, deployed 11:35:** `GetStatusAsync` now catches a failure during the poll, logs it,
  marks the robot disconnected (as `SendCommandAsync` does) and returns an empty status, the same as for a
  closed socket. A garbled reply only skips that poll. Not yet tested by a real failure: no status read
  failed in the afternoon game (its 10 drops all happened elsewhere).

### Second game with steps 1-2: 2026-12-12 afternoon, same board

Deployed 11:35, which added only the crash fix. The game ran 11:55-13:50: 19 turns, 570 phase frames, no
restart.

- **Movement was the same as in the morning game:**

  | | Morning | Afternoon |
  |---|---|---|
  | Detector trusted | 28% | 23% |
  | Sideways median / p90 / over 20 mm | 6.6 / 16.2 mm / 4.6% | 6.4 / 18.2 mm / 5.3% |
  | Forward error median / under 8 mm / over 20 mm | 5.6 mm / 66% / 8 | 5.1 mm / 73% / 4 |
  | Turn end error p90: -90 / +90 / 180 | 1.44 / 1.37 / 2.94° | 1.35 / 1.34 / 1.51° |
  | Nudges: sideways / forward | 19 / 8 | 12 / 13 |
  | Checked nudges that landed | 24 of 24 | 20 of 21 (one was asked -5 mm and moved -11.9) |

- **Board check, by verdict:**
  - Readable: 42 frames, 67% trusted.
  - Side seams unreadable: 435 frames, 22% trusted.
  - Far seam unreadable: 93 frames, 8% trusted.
  - Straight belt ahead along the facing (types 10, 20 and 56, running the way the robot faces): 3 of 104
    trusted. The same count gives 2 of 112 for the morning. The "88" above was counted differently, with the
    same 2 trusted.
- **Robot drops:** there were 10 mid-game disconnects, against 1 in the morning (the crash).
  - AIM-12598D18 was on the seat for 6 of them: seat 5 at 12:43, seat 4 at 13:06, and seat 3 at 13:19,
    13:25, 13:31 and 13:43.
  - 426E8118 had two; 3A8A8B18 and 1A5E7918 had one each.
  - The hardware was moved between seats several times. That changes nothing for the camera: per-robot
    calibration has been off since 2026-12-07, so every robot uses the shared offset.
  - The battery level is read before every turn but not logged, so the logs can't show whether batteries
    caused the drops.
  - The evening game (below) had no mid-game drops, with the same six robots plus AIM-12598D18 as
    Smashbot.
- **Corrected after the evening review:** an earlier version of this section said AIM-1A5E7918 needed a camera
  calibration. It doesn't matter: `GridAlignment:UseCameraCalibration` is false (since 2026-12-07; see
  `PhaseCorrection.UseCalibration`), and the log's offset column is 0.00 for every robot.
- **Heading re-anchors:** there were 33 (12 in the morning).
  - 10 had gaps over 60°: reboots and robots placed by hand.
  - The rest were 10-21°. Across both games, 20 of these small re-anchors had a trusted camera frame
    within the next 4 phases. In 19 the camera read the robot within 3.3° of square; the other read 9.7°
    (in the morning).
  - So the IMU heading moved while the robot didn't turn, and accepting the new heading (instead of turning
    10-20° back) was right.
  - Seat 6's reference ended up about 18° from its starting frame, and its trusted camera frames still read
    it square.
  - Caveat: 11 small re-anchors had no trusted frame afterwards, and a crooked robot is less likely to
    give one.
  - No change suggested.

### Evening game: board 16 "Simple Race Track", 2026-12-12

The code was the same as the afternoon. The Pi was powered off after that game and booted at about 20:54;
its first log lines read 14:45 until network time came back. The game ran 21:24-22:31: 16 turns,
482 phase frames. Board 16 has 64 plain squares (board 15 had 7). The server log is saved in
`/home/mrr/images/phase/server-log-20261212-evening.txt`, because journald keeps the log in RAM only.

- **The phase correction gets to work on this board:**

  | | Afternoon (board 15) | Evening (board 16) |
  |---|---|---|
  | Detector trusted | 23% | 47% |
  | Trusted where the board says readable | 67% of 42 | 79% of 183 |
  | Nudges: sideways / forward | 12 / 13 | 58 / 38 |
  | Checked nudges that landed | 20 of 21 | 84 of 84 (1.04x and 1.06x asked) |
  | Sideways median / under 8 mm / over 20 mm | 6.4 mm / 60% / 5.3% | 4.4 mm / 71% / 7.5% |
  | Forward error median / under 8 mm | 5.1 mm / 73% | 3.7 mm / 77% |
  | Mid-game drops / re-anchors / reboots | 10 / 33 / 8 | 0 / 5 / 2 |

  The over-20 share is higher, but many more frames were readable, so the two games aren't comparable on
  that number.
- **Real offsets over the 20 mm cap.** There were 17 trusted readings over 20 mm; 5 were on frames the board
  says are readable.
  - By eye, Hulk X90 T16 P3 and P4 (-23.8 and -28.4 mm) show the left seam near the middle of the picture
    and the right seam out of view: the robot really is about a third of a square (76.2 mm) to the left.
  - Smashbot T12 P2 (+25.5) is pressed against the robot beside it, and its next phase read +18.
  - The cap (`PhaseCorrection.MaxReadingMm`) left all of these for the GM.
  - Option: a higher cap (e.g. 35 mm) only where the board check says seams readable. Check first that
    20-35 mm readings on readable frames are steady from one phase to the next.
- **Robots sit 2-3° crooked, each its own way, because the IMU heading creeps while the robot stands still.**
  - Measured over idle gaps of 1-10 minutes between commands, excluding jumps over 5°:

    | Robot | Creep while still | Camera heading (median, trusted) |
    |---|---|---|
    | Spinbot (AIM-1AA57518) | +1.14°/min | +1.6° |
    | Trundlebot (AIM-427D7018) | +0.71°/min | +1.3° |
    | Twitch (AIM-328D8418) | +0.35°/min | +1.0° |
    | Hulk X90 (AIM-3A8A8B18) | +0.33°/min | +2.1° |
    | Twonky (AIM-426E8118) | +0.17°/min | +0.1° |
    | Smashbot (AIM-12598D18) | -0.23°/min | -2.8° |

  - All six signs match. The IMU creeps clockwise, the heading hold turns the robot counterclockwise at the
    next turn to follow it, and the camera then sees the robot pointing counterclockwise (positive).
  - The camera's heading reference catches it on trusted frames, but it only takes effect at the robot's
    next turn. Robots turned about half as often per phase as on board 15. Smashbot read -2 to -3° almost
    every phase.
  - The robots' references moved a long way over the hour: Smashbot -69° and Spinbot +84° (camera steps plus
    a few 12-16° IMU jumps). Five re-anchors tonight were 12-16° steps.
- **Recalibrating the IMU stops the creep (evidence from the morning game).** The 10:39 crash restart
  reconnected every robot, and `ConnectAsync` re-ran `imu_calibrate` with the robots sitting on the board.

  | | Creep while still, °/min (598D18, 1AA57518, 328D8418, 3A8A8B18, 426E8118, 427D7018) |
  |---|---|
  | Morning, before 10:38 | -1.11, +0.74, +0.30, +0.53, +0.12, +0.76 |
  | Morning, after 10:39 | -0.05, +0.13, +0.02, -0.27 (3 gaps), -0.02, +0.02 |
  | Afternoon (reconnected about 11:50) | 4 robots at 0.00-0.10; A57518 +0.56, 7D7018 +0.52, 1A5E7918 +0.42 |
  | Evening (robots switched on just before connecting) | see the table above |

  - Why a calibration at connect is sometimes poor is not settled: the robot may still be cold, or someone
    may be handling it while `imu_calibrate` runs. The game sends the command and carries on at once, and
    the robot's needs are undocumented (`MRR.Tools.MoveTest` waits 2 s, as an assumption).
  - Options:
    1. Re-run `imu_calibrate` when robots are known to be still and warm, e.g. at the start of
       programming. Then clear `_targetHeading`, as a new connection does, and check the creep afterwards.
    2. Apply the camera's heading correction at once, with a small turn at the phase picture, as the
       sideways nudge is applied.
  - Both are untested. Option 1 fixes the cause; option 2 also covers bumps and jumps.
- **Straight belt ahead:** 5 of 75 trusted. This is still step 3's job.

### Game 2026-12-14, board 16 again

The code was the same (deployed 2026-12-12 11:35). The game ran 17:46-18:26: 15 turns, 452 phase
frames. The robots were switched on just before connecting (17:45), as on Saturday. There were no mid-game
drops, 3 re-anchors and 4 reboots. The server log is saved as `server-log-20261214.txt`.

- **Best game so far, with nothing changed:**

  | | Sat 12-12 evening | Mon 12-14 |
  |---|---|---|
  | Trusted (where the board says readable) | 47% (79%) | 45% (80%) |
  | Sideways median / p90 / over 20 mm | 4.4 / 17.6 mm / 17 | 3.3 / 10.5 mm / 2 |
  | Forward error median / p90 | 3.7 / 14.5 mm | 3.2 / 9.6 mm |
  | Camera heading median / p90 | 1.53 / 3.15° | 0.62 / 1.72° |
  | Turn end error p90: -90 / +90 / 180 | 2.06 / 1.91 / 3.44° | 1.40 / 1.44 / 1.14° |
  | Nudges sideways / forward; checked that landed | 58 / 38; 84 of 84 | 35 / 38; 67 of 67 |

  Forward nudges moved a median 1.13x what was asked (Saturday 1.06x). The error left after them was
  1.2 mm.
- **The difference lines up with the IMU creep.** Mean creep per robot while standing still compared with
  the camera's heading and sideways readings, per session:

  | Session | Board | Mean creep | Camera heading median / p90 | Sideways p90 / over 20 mm |
  |---|---|---|---|---|
  | 12-12 morning, before 10:38 | 15 | 0.59°/min | 1.48 / 3.29° | 16.8 mm / 9.1% |
  | 12-12 morning, after 10:39 | 15 | 0.08°/min | 1.02 / 1.82° | 15.8 mm / 2.0% |
  | 12-12 afternoon | 15 | 0.24°/min | 0.99 / 2.51° | 18.2 mm / 5.3% |
  | 12-12 evening | 16 | 0.49°/min | 1.53 / 3.15° | 17.6 mm / 7.5% |
  | 12-14 | 16 | 0.30°/min | 0.62 / 1.72° | 10.5 mm / 1.0% |

  On each board the session with less creep had a straighter heading and fewer big sideways errors. That fits
  the explanation above, but it is two pairs of sessions, not proof.
- **AIM-1AA57518 crept again:** +0.75°/min (Hulk X90 today). It was over +0.5°/min in 4 of its 5 sessions;
  the exception was the morning after the 10:39 recalibration (+0.13).
- **Connect timing doesn't explain it.** Both days the robots connected 1-2 minutes after being switched on.
  So a cold calibration is a weaker explanation than it looked. Whether a calibration comes out well may
  depend on whether the robot is still at that moment, which the logs can't show.

### IMU recalibration each turn: built 2026-12-14, first played 2026-12-19 (below)

This is option 1 above.
- **When:** as each turn's programming starts (`GameController`, state 3 -> 4), every connected robot runs
  `RobotConnection.RecalibrateImuAsync` in the background.
- **What it does:**
  - Skips a robot that is moving or gives no status.
  - Sends `imu_calibrate`, waits 2 s, then drops the heading-hold reference (`_targetHeading = null`), as a
    new connection does.
  - The first turn then re-anchors, and the camera sets the reference again at the next trusted phase
    picture. That is the path the 2026-12-12 10:39 restart took.
- **Waiting:** game moves, turns, nudges and `SetHeadingFromBoardAsync` wait for the robot's own
  recalibration. That only matters if programming takes under 2 s.
- **Setting:** `Movement:RecalibrateImuEachTurn` (on), and `/api/settings/movement?recalibrateImu=false` turns
  it off for a game.
- **Logging:**
  - A console line per robot: `IMU recalibrated: heading X before, Y at the ack (N ms), Z after 2000 ms`.
  - A move-log row of kind `imu_calibrate`.
  - `game_review.py` prints the creep per robot and the number of recalibrations.
- **Not unit-tested:** `RobotConnection` has no fake robot (port 80 is hardcoded). 306 tests pass. The build
  has no warnings in the changed files.
- **What the first game should show:**
  1. About 6 recalibrations per turn.
  2. The heading at the ack and after 2 s. If they differ, the robot was still settling at the ack. If the
     after-2-s heading isn't near 0, the wait may be too short or the heading doesn't restart.
  3. Creep per robot well under Saturday's (up to 1.1°/min), with AIM-1AA57518 the one to watch.
  4. Camera heading median and p90 against 12-14 (0.62 / 1.72°).
- **Known risk:** a robot handled during the 2 s gets a poor calibration until the next turn's.

### Game 2026-12-19, board 16: first game with the IMU recalibration

Deployed 19:12; the game ran 19:15-20:10: 18 turns, 523 phase frames. The server log is saved as
`server-log-20261219.txt`.

- **The recalibration works.**
  - 87 recalibrations, 21 skipped ("the robot is moving"), none failed.
  - The heading read 0 at the ack (median 93 ms, longest 2.9 s) and was within 0.01° of that 2 s later, in all 87.
    So the heading restarts at the ack, and 2 s is enough.
  - Creep while standing still fell to 0.00-0.01°/min on all six robots (12-14: up to +0.75).
- **Results against 12-14:**

  | | Mon 12-14 | Sat 12-19 |
  |---|---|---|
  | Trusted | 45% | 46% |
  | Sideways median / p90 / over 20 mm | 3.3 / 10.5 mm / 2 | 3.5 / 9.1 mm / 0 |
  | Forward error median / p90 | 3.2 / 9.6 mm | 3.3 / 10.3 mm |
  | Camera heading median / p90 | 0.62 / 1.72° | 0.46 / 1.35° |
  | Turn end error p90 | 1.14-1.44° | 1.25-1.55° |
  | Nudges sideways / forward | 35 / 38 | 49 / 41 |

  All 48 checked sideways nudges landed (they moved 1.05x what was asked). Of 38 checked forward nudges, 35 seemed
  to land and 3 went the wrong way (below). A fourth also went the wrong way: its check read the same wrong line,
  so it looked like it landed.
  The camera heading p90 per phase was 1.32-1.56°. Phase 1 is no worse than the others, even though the
  recalibration drops the heading reference the phase-5 picture set.
- **Why 21 recalibrations were skipped.** The last phase's picture round, with its nudges, runs in the background
  after the turn's commands end (`CommandProcess`, `PhaseFrames.Start`). The game reaches state 3 and starts the
  recalibration while that round is still going. For example, at 19:17:13 two robots were being nudged and were
  skipped, and one robot's ack took 1.4 s.
  Fix: start the recalibration after the round has finished. `PhaseFrames` needs a way to wait without blocking
  (for example its pending task), and `GameController.RecalibrateRobotImus` would wait on it first, at most
  `MaxWait` (7 s). Players take far longer than that to program.
- **The 3 forward "misses" were wrong plan readings, with a belt in the next square.** T13 P1 Twitch, T13 P3
  Smashbot and T13 P5 Hulk each faced a plain square with a belt running across the square beyond it (`sq_ahead2`
  10:3 or 11:4).
  - In each plan frame the detector took a line inside the belt print as the cross seam, at about 116-120 mm.
    The real seam was at 84-92 mm. Both distances were measured from the width of the robot's column at that row
    (column width = 76.2 mm x focal / distance), which doesn't depend on the vanishing point.
  - So the robots were already about 10-20 mm too far forward. The forward nudge of 12-16 mm moved them about that far,
    further the wrong way.
  - The check frames then read the belt line again (Twitch, Hulk) or the real seam (Smashbot). That is why the
    log showed "moved -3.5 mm" and "+35.4 mm".
  - Cause: `SeamDetector.WithCrossSeam` takes the strong row nearest 105 mm within half a square. Its comment says
    "Seams are a square apart, so only one can qualify". That holds on plain tiles, not with belt print beyond:
    the print's edges (tick row, black band) are strong rows too.
  - The other 9 forward nudges with a belt beyond agreed with their checks. That doesn't prove the plan reading
    was right: a check that reads the same wrong line shows the same movement. That happened once: T17 P3
    Spinbot read 112.2 mm and was nudged 8 mm forward, but its seam was at 88 mm.
  - The real seam scored 0.99-1.0 in all four. The belt lines scored 0.59-0.60 in the three T13 frames, and 0.96
    in T17 P3.
  - The 2026-12-12 evening game probably had the same thing once: T04 P5 Smashbot read 111.7 mm (score 0.82), and
    the strongest line was at 94.8 (1.0). This is from the line scores; it wasn't checked by eye.
- **The board check blocks walls it doesn't need to.** 78 trusted readings were blocked. By reason: a wall on the
  left/right seam 32, a pit beside it 11, a wall in front 10, a belt 7+3, merges and turns about 12. The blocked
  ones read like the readable ones (median |sideways| 3.4 mm, p90 8.9, none over 20; heading median 0.49°).
  - *Wall in front* (on the robot's own front edge) is under the camera, which sees nothing closer than about
    48 mm. The square ahead is clear in the frames (T10 P5 Spinbot, T09 P4 Twonky). It shouldn't block anything.
  - *Wall on a side seam:* the seam line still shows beside the wall's base (T10 P1 and T04 P3 Spinbot). Over the
    three board-16 games, frames with the wall on the square ahead were trusted 12 of 16 times (median |sideways|
    2.0 mm). With the wall on the neighbor it was 51 of 62 (3.1 mm), as often as plain squares.
  - Spinbot stayed 7-9 mm left of center for five phases beside a wall (T09 P5 to T10 P4) and was never corrected.
    The readings were right. At T10 P5 and T11 P1 it faced west and then east in the same square. Its forward
    readings, 98.3 and 110.2 mm, put it 6 mm west of center, which agrees.
  - *Pits:* the dark hazard border runs right up to the seam. These readings weren't checked, so keep pits
    blocked.
- **Flag and start tiles ahead** cost 7 frames, for example T11 P2/P3/P5 Spinbot. The flag's gear and triangle
  were taken as seams. The camera-height check rejected all 7, so nothing wrong was done.

### Built 2026-12-19 after that game, not yet played

1. **Recalibration after the picture round.**
   - `GameController.RecalibrateRobotImus` passes `PhaseFrames.WhenIdle()` to `RobotConnection.RecalibrateImuAsync(after)`.
     `WhenIdle()` is new: the pending round, at most `MaxWait` (7 s), and it never faults.
   - The recalibration waits for it before sending `imu_calibrate`.
   - Game moves and turns wait for the whole recalibration, from the moment it is scheduled (`_imuCalibration`).
   - Nudges and `SetHeadingFromBoardAsync` wait only for the calibration itself (`_imuCalibrating`).
     Otherwise the round's nudges and the recalibration would each wait for the other.
2. **Walls no longer block side seams** (`BoardSeams.Look`/`Blocker`).
   - Gone: "wall in front", and a wall on the left or right seam of the square ahead.
   - A wall on the far seam still blocks the forward reading.
   - On a side seam with a wall, a Walls tile's dark wall-bar edge in the art doesn't count either: on the
     board, that bar is the wall.
   - Pits are unchanged.
3. **Cross seam: printed lines past the seam are ignored** (`SeamDetector.WithCrossSeam`).
   - The strong line (score 0.9 or more) nearest the camera marks the seam.
   - Lines more than 6 mm from it are dropped: a belt's print is 16+ mm past the seam.
   - Of the rest, the one nearest 105 mm is taken, as before (a seam often shows as two lines 2-4 mm apart).
   - With no strong line, nothing changes.
   - Checked offline on all 870 trusted frames of the three board-16 games. On the 623 the board check passed,
     it changed 9 forward readings: the four wrong-way plans, three of their checks, and 12-12 T04 P5 (plan and
     check), each by 16-53 mm. Nothing else changed: heading, sideways and trust are the same, and the median is
     still 104.8 mm. The other 10 changes are on frames the board check blocks.
   - A first version, which always took the nearest strong line, also moved 54 readings by 2-4 mm (the other line
     of a double line) and broke the three 12-08 cross-seam tests. That is why lines within 6 mm still pick
     the one nearest 105 mm.
   - Known limit: a robot a whole square from where the game thinks (12-14 T08 P2 Spinbot) faces a belt where
     the board says plain. A belt's lines are nearer than its seam. This frame happens to be unchanged.
4. **Tests:** 312 pass. New: 4 `BoardSeamsTests` (walls), 3 `SeamDetectorTests` frames
   (`TestData/seams/T13_P1_Twitch...`, `T13_P5_Hulk...`, `T17_P3_Spinbot...`). The recalibration timing has no unit
   test: `RobotConnection` has no fake robot.
5. **Next game, check:**
   - No "IMU recalibration skipped" lines.
   - Forward checks with a belt beyond that move the way they were asked.
   - Readings beside walls acted on, with their checks landing.

### Game 2026-12-20, board 16: the 12-19 code again

The changes above were not deployed: `/srv/mrr/game/MRR.dll` still has "wall in front" and no `WhenIdle`. The game ran
16:53-17:51: 16 turns, 480 phase frames. The server log is saved as `server-log-20261220.txt`.

- **Results against 12-19:**

  | | Sat 12-19 | Sun 12-20 |
  |---|---|---|
  | Trusted | 46% | 31% |
  | Trusted where the board says readable | 77% (151/195) | 77% (94/122) |
  | Sideways median / p90 / over 20 mm | 3.5 / 9.1 mm / 0 | 3.4 / 10.7 mm / 1 |
  | Camera heading median / p90 | 0.46 / 1.35° | 0.70 / 1.81° |
  | Checked nudges that landed, sideways / forward | 48/48, 35/38 | 30/30, 27/28 |
  | IMU recalibrations / skipped | 87 / 21 | 75 / 27 |

  Creep was ~0 again (-0.01 to +0.01°/min). The drop in trust comes from the route: only 122 of 480 frames
  were on squares the board says are readable (12-19: 195 of 523). On those squares, trust was the same.
- **Offline with the undeployed changes:**
  - The new cross-seam rule changes 4 of today's 198 trusted readings.
    - T02 P1 Smashbot (merge belt beyond) read 111.1 mm and was nudged 7 mm forward; its seam was at 94.5 mm
      (checked by eye). That is a fifth wrong-way nudge, which the fix would have stopped.
    - Two changes are on frames the board check blocks. One of them, T06 P1 Smashbot, faces the board edge with
      a belt as the square ahead. There the new rule takes the belt print and the old one the board edge. That is
      the known limit (the square ahead isn't plain), and the board check blocks it.
  - The wall change would have freed 13 trusted readings: 10 beside a side wall, 3 with a wall in front.
- **Every robot leaned clockwise.** The signed camera heading median per robot ran from -0.28 to -1.41°, and per
  phase from -0.47 to -0.73° (12-19: -0.17 to -0.46°). The cause isn't known; turn direction and facing don't
  explain it.
- **The IMU's heading error after a turn is mostly not real** (pairs of consecutive trusted pictures, games
  12-12 evening to 12-20). *Overstated: a cleaner test in "Game 2026-12-20 evening" finds it partly real
  (the camera sees 25-70% of it).*
  - Across a single 90° turn, the camera's heading change is 0.26x the IMU's change in heading error
    (173 turns; 0.18-0.42 per game). The IMU's change has an sd of 1.4-2.7° per game, the camera's 0.5-0.9°.
  - The IMU holds its reading after a turn (median change 0.00° over the ~10 s to the next move), so it isn't
    settling.
  - Drives check it independently. `MovePlanner.DriveAngle` aims each drive against the IMU heading error. If
    that error were real, the robot would go straight. Instead, the camera's sideways change between pictures
    is 0.92x the drift that aiming would cause if the error weren't real (281 drive sequences; 0.43-1.15 per
    game). So the drive compensation pushes robots sideways, by an estimated 2-4 mm (sd) per phase.
    **Wrong, corrected 2026-12-20 evening: the sign was reversed.** The robot is sent `nominal - compensation`,
    and positive angles go right (a right nudge is sent at 90°). So aiming moves the robot by -d·sin(compensation).
    The drift went the other way: the way the robot pointed. And right after a trusted picture, the IMU error
    equals the camera's error by construction (the reference is set from the camera), so the regression mostly
    measured the camera's heading. See "Game 2026-12-20 evening".
  - The camera's heading reference corrects only part of the error. After a reference and the robot's next turn,
    the heading kept 0.59-0.77x of the error it had before (0.15 on 12-20); a working correction would keep
    about 0. The turns do aim at the corrected heading (IMU target minus camera correction: median 0.0°).
  - These are regressions on game data, not a controlled test.
- **Next:**
  1. Deploy the 12-19 changes.
  2. Play with drive compensation off. It's set off in `MRR/appsettings.json` since 2026-12-20, so it applies
     from the next deploy (`/api/settings/movement?compensate=true` turns it back on until a restart). Then check
     that the sideways change between pictures no longer follows `compensation_deg` (0 in the move log), and that
     sideways p90 drops.
  3. If the IMU's turn-end error isn't real either, the heading hold's IMU term (`MovePlanner.PlanTurn`) puts
     errors in. Turning toward the camera's reference only would be the change to test after that.

### Game 2026-12-20 evening, board 16: the 12-19 changes, drive compensation off

Deployed 18:52 (`MRR.dll` without "wall in front", with `WhenIdle`; `CompensateDriveHeading: false`). The game
ran 19:10-20:04: 16 turns, 480 phase frames. The server log is saved as `server-log-20261220-evening.txt`.
Robot 2 (Spinbot) moved from AIM-426E8118 to AIM-1A5E7918 at about 19:33 (turn 7 on). AIM-1A5E7918 isn't in
`camera-calibration.json`; that doesn't matter while `UseCameraCalibration` is false (every robot uses the shared
offset).

- **Results:**

  | | Sat 12-19 | Sun 12-20 pm | Sun 12-20 eve |
  |---|---|---|---|
  | Trusted | 46% | 31% | 39% |
  | Sideways median / p90 / over 20 mm, all trusted | 3.5 / 9.1 / 0 | 3.4 / 10.7 / 1 | 4.3 / 13.7 / 6 |
  | ... where the board check passes (acted on) | 3.6 / 9.1 / 0 | 3.4 / 10.0 / 1 | 3.7 / 10.8 / 3 |
  | ... where the board check blocks the side seams | 3.4 / 8.9 / 0 | 4.0 / 13.7 / 0 | 5.8 / 18.0 / 3 |
  | Forward error median / p90, where used | 3.4 / 8.8 | 3.0 / 7.7 | 2.5 / 8.0 |
  | Camera heading median / p90 | 0.46 / 1.35° | 0.70 / 1.81° | 0.74 / 1.57° |
  | Checked nudges that landed, sideways / forward | 48/48, 35/38 | 30/30, 27/28 | 40/40, 36/36 |
  | IMU recalibrations / skipped | 87 / 21 | 75 / 27 | 97 / 5 |

  The worse overall sideways numbers come from frames the board check blocks, which nothing corrects. On the
  frames it acts on, this game matched the last three.
- **The 12-19 changes work:**
  - *Recalibration:* 5 skipped instead of 21-27. The 5 came right after picture rounds with no nudges; 3 of
    the robots had last moved 5-11 s before. Something else sets the status's moving bits (`flags & 0xFF`); the
    API notes don't say what. Re-reading the status for a second or two before skipping would likely catch these.
  - *Walls:* 27 trusted readings with a Walls tile ahead or beside were acted on. Their sideways readings were
    within ±8 mm, except one (20.4 mm, beside a far wall), which was over the 20 mm limit and left alone. Their
    4 sideways and 8 forward nudges all landed.
  - *Cross seam:* 12 forward nudges had a belt two squares ahead. 11 checks moved the way asked. The twelfth,
    T15 P4 Twonky (a flag ahead, read 117.1 mm, nudged 13 mm forward), had its check rejected (camera height
    57 mm, from the flag's gear). By column width the seam was at about 117 mm before and 104 mm after, so it
    landed. No wrong-way nudges.
- **Drive compensation off: no measurable change.** `compensation_deg` was 0 on all 775 moves. Drift between
  consecutive trusted pictures of a robot (same facing, only drives between):
  - The robot drifts the way the camera says it points, 1.3-2.1x what that heading alone predicts:
    slope on d·sin(camera heading error) 1.39, 1.57, 1.31, 1.52, 2.10 (12-12 evening to tonight; r 0.42-0.72).
    The extra may come from the drive itself; these data can't tell.
  - Tonight the IMU's error adds nothing once the camera heading is in the fit (coefficient -0.07).
  - With compensation on, the aiming drift (-d·sin(compensation)) should have a coefficient of 1 next to the
    camera heading. It came out +0.94, +0.28, -0.02, -0.37 (12-12 to 12-20 pm). The aim is small (sd 2.4-2.9 mm
    per pair against drift of 4-11 mm), so this can't tell a small benefit from none. The "harmful" finding
    above was a sign error.
  - The sd of the sideways change between pictures was 10.7, 6.6, 5.1, 4.2 and 7.8 mm. Tonight's rise is in
    pairs whose first picture the board check blocked (sd 14.0, 12 pairs). After an acted-on picture it was
    5.7 mm (12-19: 5.3; 12-20 pm: 4.0).
- **The IMU's turn-end error is partly real.** For each turn, the robot's next trusted picture with only drives
  between: the camera's heading error against the IMU's error at the last drive has a slope of +0.60, +0.69,
  +0.41, +0.33 and +0.39 (r 0.28-0.55, 59-97 turns per game). The camera sees a third to two thirds of the IMU's
  error. Compensation against an error that is k real leaves |1-k| of it instead of k, so it helps only if
  more than half is real: about break-even, which fits the drift data.
- **Not explained:** T04 P3 to P4, Twitch moved 32 mm sideways over two straight plain squares (+23.8 to
  -8.4 mm, both frames checked by eye). Odometry shows 1 mm across, and no robot entered its squares. Both
  frames were beside a pit, so neither was acted on.
- **Where the big errors are:**
  - 196 of 480 frames (41%) failed the camera-height check, usually because one side seam was misread.
  - 266 had their side seams blocked by the board check.
  - The camera height on trusted frames is 46 mm on every robot: median 45.5-46.4, sd 1.2 mm, 37-306 frames
    per robot since 12-12.
  - In `SeamAnalysis`, the right seam's slope is (38.1 - sideways)/height and the left seam's is
    -(38.1 + sideways)/height. That's how `CameraHeightMm` and `SideMm` come from the pair. With the height
    fixed, one clean seam gives sideways to about ±1 mm without the vanishing point. Heading would
    still need the vanishing point. With one seam that means a fixed horizon row, which wanders 2-5 px per
    robot (about ±0.35°).
- **Next:**
  1. Keep drive compensation off. Neither setting measurably helps, and off is simpler.
  2. **One-seam sideways readings, offline first.** *Done the same evening: see "One-seam test".* Fix each
     robot's camera height at its median and read sideways from each side seam alone.
     - Pass criteria: on trusted frames, each seam alone agrees with the two-seam reading within 2 mm at p90.
     - Then measure what it adds: frames where the board check blocks one side only, and frames that fail the
       camera height because one seam was misread.
     - This is step 3's "fit to what the board predicts" in a small form.
  3. A bench test would settle the heading questions that game data can't:
     - drives at -2°, 0 and +2° on plain tiles, with pictures before and after;
     - small camera-guided turns.
  4. Recalibration: re-read the status for up to 2 s before skipping it as "moving".

### One-seam test, 2026-12-20 (offline, after the evening game)

All 3,885 logged frames since 2026-12-12: seven games on boards 15 and 16 (24 log rows have no picture). Tools:
`tools/movement_review/oneseam/` writes every line the detector finds in each sampling, and which pass through the
vanishing point (its private steps, by reflection; MRR unchanged). `tools/movement_review/one_seam.py` does the
rest (see the README). The board check's side test is ported to Python; it matches the 542 verdicts the game
logged that evening.

- **Camera height is fixed per robot.** Daily medians were 45.4-46.7 mm on every robot, and each robot's sd
  over all days was 0.7-1.0 mm. The test uses each robot's median from the other days (about 46.2).
- **Pass criterion met.** On 1,252 trusted frames with both side seams readable, sideways from one seam with the
  height fixed agrees with the two-seam reading within 1.28 mm (left) and 1.26 mm (right) at p90. 98-99% agree
  within 2 mm.
- **But one seam alone is unsafe on the frames it was meant to rescue.** On frames the detector rejects, the
  seam it would take is often print inside the column. This happens even on the side the board calls readable:
  those 455 readings are 17.3 mm off center at the median, and the 23 nudge checks of rejected frames are
  14-16 mm off at p90.
- **The pair search is the better rescue.** From all the lines through the vanishing point, it takes the
  left/right pair whose spacing implies the robot's height within 3 mm.
  - On trusted frames it agrees with the two-seam reading within 1.05 mm at p90.
  - It rescued 16 of the 19 rejected nudge checks, all within 2.8 mm of plan sideways + nudge asked.
  - Whether it can be trusted depends on the square ahead (both side seams readable, end-of-phase frames). The
    "next picture" column is the same robot's next picture, same facing, only drives between, the first not
    acted on. Two trusted pictures in a row change by a median of 2.6 mm (p90 10.0, 169 pairs).

  | Square ahead | Trusted now | Rejected | Rescued | Rescued \|side\| median / p90 / over 15 mm | Next picture \|change\| median / p90 (n) | Rescued nudge checks |
  |---|---|---|---|---|---|---|
  | Plain (or Walls) | 694 | 132 | 17 | 2.0 / 6.8 / 0 | 1.5 / 9.2 (6) | within 2.4 mm (5) |
  | Flag, start, reboot | 135 | 103 | 38 | 3.1 / 8.2 / 0 | 1.9 / 5.0 (9) | within 2.8 mm (10) |
  | Gear | 62 | 5 | 4 | 6.2 / 16.5 / 1 | 12.5 (1) | 2.4 mm (1) |
  | Belt running the robot's way | 10 | 430 | 345 | 7.1 / 16.8 / 53 | 3.9 / 24.6 (80) | none |

  - On belts the pair isn't unique. The arrows and stripes are lines spaced ~16 mm apart that pass through
    the vanishing point too. Example: T14 P2 Twonky (12-20 evening), where (-0.88, 0.83) gives +1 mm and
    (-0.52, 1.18) gives -15 mm. Refusing frames with two different fitting pairs didn't remove the bad
    rescues (they are often the only pair).
- **So the gain that can be had now is small:** 55 readings over the seven games since 12-12 (plain, flag, start
  and reboot squares ahead): about 8 a game, on top of about 110 acted on (761 in all).
- **Belts are the real limit.** 2,007 of the 3,515 end-of-phase pictures (57%) face a belt square, and the game
  acted on 10 of them. The rest: plain 26%, flag/start/reboot 7%, off the board 4%, pit 3%, gear 2%.
- **Side note:** those 10 trusted belt-ahead readings were mostly wrong-looking. 5 read +23 to +29 mm and were
  left alone (over 20 mm). 3 were nudged; one check moved 2.4x what was asked. Small: 3 nudges in 7 games.
- **Next, if wanted:**
  1. Build the pair rescue for plain, flag, start and reboot squares ahead (small, low risk; ~8 readings a game).
  2. Belts: fit the lines through the vanishing point to the belt's known print pattern (from the tile art),
     with the height fixed. This is step 3 for the 57% of pictures that face a belt. `oneseam.csv` already has
     every line, so it can be prototyped offline. The checks are the robot's next picture and frames by eye; no
     nudge checks exist on belts yet. *Done the same evening: see "Belt prototype".*

### Belt prototype, 2026-12-20 (offline, same frames as the one-seam test)

`tools/movement_review/belt_proto.py` (about 2 min for 3,900 frames on the Pi, in Python). It uses the same
`oneseam.csv` and each robot's fixed camera height.

**How it reads.** By position alone, the belt print's lines can't be told from the seams. What is beside them
differs. A seam has the tiles' light margins on both sides (a belt's edge is light grey from 1.8 to 9.1 mm in from
the seam). A print line has the green rollers or the black band on at least one side.
  - The test samples the brightness 4.5 mm either side of each line, over the rows of the square ahead.
  - It keeps the lines that are light on both sides: at least 0.75 of the floor's light level, its 95th
    percentile in those rows.
  - From those lines it takes a left/right pair a square apart (height within 3 mm), or else one seam alone.
  - Both samplings must agree within 2.5 mm.

**Guard.** Every belt tile has its black band through the middle. So the middle ±15 mm of the column the reading
puts the robot in must be dark: below 0.75 of the floor's light level. Over the seven games, belt columns had a
median of 0.38 (p99 0.79), and plain columns 0.94 (p5 0.87). When the middle is light, the camera is looking down
a plain column. The robot is then more than half a square out, or not where the game thinks, and the seams belong
to the wrong column. The guard drops 13 belt frames.

**Results.**
- **Plain squares ahead (sanity):** against the two-seam reading on 680 trusted frames, p90 1.52 mm, 96% within 2 mm.
- **Independent check: the belt print's profile.** For straight belts running along the robot's view, the
  check fits the art's brightness profile across the column (`element10/20_top.png`) to the frame. This uses
  the brightness along lines through the vanishing point and none of the seam logic. The column centre it finds:
  - agrees with the seam reading within a median of 0.7 mm and a p90 of 1.6 mm (420 frames, fit correlation
    ≥ 0.7, max 4.1 mm);
  - pairs: p90 1.6 mm (310 frames). One seam alone: p90 2.0 mm (110 frames).
  - The large differences (up to 27 mm) all come from fits with correlation below 0.7 (10 frames).
- **Nudge checks the game took on frames it rejected:** 16, all within 2.8 mm of plan sideways + nudge asked.
- **By eye:** 10 frames with a reading all matched the picture (the column edges, and the arrow's and black
  band's centre). 3 more, which the guard drops, showed the camera looking down a plain column.
- **Coverage:** 950 of the 2,007 end-of-phase pictures that face a belt (47%), against 10 acted on today.

  | Belt ahead | Frames | Read | \|side\| median / p90 | 5-20 mm (would nudge) | over 20 mm |
  |---|---|---|---|---|---|
  | Straight, running along the view | 504 | 430 (85%) | 6.8 / 17.4 | 245 | 30 |
  | Turn or merge | 1,162 | 515 (44%) | 4.5 / 13.6 | 219 | 18 |
  | Straight, running across the view | 341 | 5 (1%) | (no light seams to read) | 2 | 1 |

  - That is about 136 readings a game, more than the ~110 acted on now. About 67 of them would be nudged
    (5-20 mm), against ~35 sideways nudges a game now.
  - Robots on belts sit further off centre (median 6.8 mm on straight belts) because nothing corrects them there.
- **The next-picture check cannot judge it.** Belt to belt, the next picture changes by p90 13.5 mm, against
  10.0 for trusted to trusted. But the profile fit sees the same spread on its own: p90 16.5 mm, against 16.1 for
  the seam reading, on the 92 pairs both read. So the spread is real movement.
  - The four worst belt-to-belt jumps were 31-47 mm over 2-3 forward squares. Every reading in them was confirmed
    by the fit (within 1.5 mm) or by eye (T13 P4 Spinbot, 12-12). The exception is T03 P5 Spinbot (12-12
    evening), which the guard now drops.
  - In one of them (Twitch T11 P5 -> T12 P1, 12-12 evening) the move log shows the robot 10.5° off its heading
    target, at 13 mm sideways per square.
  - Turns and merges, which the fit can't check, change by p90 10.3 mm (48 pairs), like trusted pictures.
- **What the game does today (found by the guard):**
  - 2 of the 244 sideways nudges in the seven games came on a belt-ahead frame whose column middle is light.
    Both were checked by eye.
  - T08 P4 Smashbot (12-12 morning): the column ahead is plain, and the fast belt the board puts there is a
    column to the left. The game's position was a whole square off; the +8 mm nudge centred it in the wrong column.
  - T03 P5 Trundlebot (12-12 evening): about 62 mm left of its board square. The -14 mm nudge centred it one full
    square off.
  - No nudge with a plain square ahead had a dark middle.
- **Heading on belt frames: no evidence it helps.** The vanishing point comes from all the parallel lines,
  belt print included. But the yaw read at a belt picture barely predicts the sideways change to the next one
  (correlation -0.15, 203 pairs). Trusted pictures where the heading was not set look the same (+0.14, 40 pairs).
- **Against step 3's criteria:**
  - Plain tiles within 1.5 mm: met (p90 1.52 mm).
  - A reading on 70% of belt pictures: met on straight belts along the view (85%), not on turns and merges
    (44%) or overall (47%).
  - Nudge moves within ±30% of what was asked: cannot be tested offline, because the game has never nudged on
    a belt reading.
- **Next, if wanted:** build it in C# next to `SeamDetector` (the classify, pair/single and guard steps; the
  lines are already there), behind a setting. Play one game with it acting, and review the after-nudge checks
  on belts. That is the one criterion left. The guard could also go into the current game's trusted readings on
  belt squares (2 nudges in 7 games). *Built the same evening: see "Belt reading in the game".*

### Belt reading in the game: built 2026-12-20, not yet played

The prototype, ported to C# and acting. Nothing changes where no belt is in the square ahead.

- **Reading:** `SeamDetector.Analyze(image, belt: true)` adds `BeltSideMm`, `BeltVerdict` and `BeltCentre`
  to the reading. It runs the prototype's steps on the lines both samplings already found:
  - keep the lines light 4.5 mm either side;
  - take a pair a square apart, else one seam alone;
  - both samplings must agree within 2.5 mm;
  - the guard: the column middle must be below 0.75.
  - The camera height is fixed at 46.2 mm for every robot. Each robot's daily median over the seven games was
    45.4-46.7 mm.
- **When:** `PhaseFrames` asks for it whenever the board puts a belt of any kind in the square ahead
  (`BoardSeams.View.BeltAhead`: normal, fast or water; straight, turn or merge), whether it is acted on or
  not. It costs about 25 ms a frame on the Pi (66 -> 91 ms, 30 belt frames).
- **Acting:** setting `GridAlignment:PhaseCorrectionBelts` (true in `appsettings.json`; the code default is
  false), or `/api/settings/phase-correction?belts=true|false`. It needs the board check on.
  - With a belt ahead, `PhaseCorrection.PlanFor` nudges sideways from the belt reading only. The usual
    5-20 mm band applies. No heading reference is set and no forward nudge is made: the belt reading says
    nothing about either.
  - This replaces the two-seam reading on belt squares even where the board calls the side seams readable.
    That is where the 2 wrong-column nudges came from.
  - The plan reads e.g. `belt pair: sideways +8.0 mm: nudge 8 mm left`, or `belt: <why not>`.
  - Switched off, belt squares are left alone as before, and the belt reading is still logged.
- **Check after a belt nudge:** uses the belt reading:
  `check after nudge: belt sideways +8.0 -> +0.5 mm, moved -7.5 mm (asked -8)`. `game_review.py` reports
  these as "belt side checks", apart from the two-seam ones.
- **Log:** `phase-log.csv` gains `belt_side_mm`, `belt_verdict` and `belt_centre`.
  - The first line logged after the deploy moves the old log to `phase-log-until-*.csv`, as on any column
    change. `game_review.py` already read every log; `one_seam.py` and `belt_proto.py` now do too.
- **Verified:**
  - The port against the prototype (`oneseam/` now writes the game's belt reading for every frame): the same
    outcome on 3,878 of 3,885 frames, and within 0.006 mm at p99 where both read (1,035).
  - The 7 that differ sit on a 0.75 threshold: a margin or the guard's measure within 0.01 of it, from the two
    JPEG decoders.
  - Tests: 5 belt frames (pair, left seam, right seam, guard, belt across the view), with the room above the
    rail blanked out; plan and board cases. All 330 pass.
- **After the first game, look at:**
  - the belt side checks: is the move within ±30% of the nudge asked on 90% of them (step 3's last criterion);
  - any check that moved the wrong way;
  - how many belt readings and nudges there were (offline: ~136 readings and ~67 nudges a game, on top of
    ~35 sideways nudges now);
  - the picture span per phase.
  - If the checks fail, set `PhaseCorrectionBelts` false: the game is then as before, and still logs the
    belt reading.

### Game 2026-12-22, board 17: first game with the belt reading

20:30-21:56, 23 turns, 692 end-of-phase pictures. It carried on through two server restarts (21:12, 21:26: web
page changes). `game_review.py "12-22=2026-12-22 20:25..2026-12-22 22:00"`. Server log saved as
`/home/mrr/images/phase/server-log-20261222.txt`. A new board, so the comparison with 12-20 (board 16) is rough.

- **Belt nudges work.** There were 289 pictures with a belt ahead.
  - The belt reading read 146 of them and nudged 60.
  - The rest: no seam light on both sides 138, guard 2, other 3.
  - 56 belt nudges were checked:
    - 51 (91%) moved within ±30% of what was asked, which meets step 3's 90%. None moved the wrong way.
    - Ratio median 0.98 (p10 0.85, p90 1.21).
    - Left over afterwards: median 0.8 mm, p90 2.1, max 4.1.
  - The two-seam nudges, for comparison: 64 checks, 94% within ±30%.
  - The worst (0.32x, T19 P5 Spinbot) was a 6 mm nudge on a turn tile. Both pictures read the same by eye.
- **Robots on belts stay nearer the middle.** Belt readings at the end of a phase: |side| median 4.5 mm,
  p90 10.3, 2 over 20 mm. Offline, with nothing correcting them, it was median 4.5-6.8 and p90 13.6-17.4. It
  held through the game (turns 1-8 / 9-16 / 17-23: p90 9.5 / 11.3 / 10.3).
- **Overall, trusted readings:** sideways median 2.9 mm, p90 11.0, over 20 mm 4 (1.2%), against 4.3 / 13.7 / 6
  (3.2%) on 12-20. Forward median 2.9, p90 10.2. Camera yaw median 0.50°, p90 1.40°.
- **Nudges:** 130 sideways (60 from belts) and 59 forward/back over 23 turns, about 8 a turn, against 5 on 12-20.
  - The capture still fits: median 1.8 s, p90 3.4 s, max 4.1 s of the 7 s allowed.
  - One nudge was stopped at the time limit. 3 pictures were missing.
- **Guard: 2 rejects, both harmless false alarms on turn tiles.** The guard measured 0.79 and 0.80, against
  0.75. In T09 P5 Trundlebot (NormalTurnCCW ahead) the turn's arc fills only the bottom of the frame, so the
  middle of the right column reads light. Nothing was done. If it happens more often, the guard could be
  raised to 0.85 on turn tiles (plain columns read p5 0.87).
- **Turns and IMU** as before: end error |p90| 1.2-1.4°; IMU creep about 0; 140 recalibrations.
- **Small log quirk:** a value that rounds to zero from below is logged as `-+0.0`. This comes from .NET's
  `+0.0;-0.0` format and is older than this change. `game_review.py` already reads it.

### Game 2026-12-23, board 17: second game with the belt reading

18:29-20:23, 25 turns, 755 end-of-phase pictures. Same code, settings and board layout as 12-22 (the saved
`board-17-*.json` files are identical). `game_review.py "12-23=2026-12-23 18:25..2026-12-23 20:30"`. Server log
saved as `/home/mrr/images/phase/server-log-20261223.txt`. No robot dropped during the game: the log's
connection failures are at 18:19, before the robots were on. Turns 14-15 took 10 and 8 minutes, all of it in
programming (state 4).

- **Belt nudges hold up.** 365 pictures had a belt ahead. The belt reading read 202 (55%; 12-22: 50%) and
  nudged 87.
  - 78 belt nudges were checked: 70 (90%) within ±30%, none the wrong way. Ratio median 1.01 (p10 0.81,
    p90 1.28). Left over afterwards: median 0.8 mm, p90 1.7.
  - The misses are small nudges (5-8 mm) that moved 2.5-4.4 mm too far, or one 6 mm nudge that moved 3.2.
- **Two-seam nudges:** 75 checks, 88% within ±30% (12-22: 94%), none the wrong way. The misses are 5 mm
  nudges that moved 7.5-7.9 mm. Forward: 58 checks, ratio median 1.00 (p10 0.73, p90 1.16).
- **Belt readings at the end of a phase:** |side| median 4.7 mm, p90 11.0, 7 over 20 mm (12-22: 4.5 / 10.3 / 2).
  Turns 1-8 / 9-16 / 17-25: p90 9.9 / 15.2 / 11.1.
- **Overall, trusted readings:** 39% of pictures trusted (12-22: 48%). More pictures faced belts this time
  (365 against 289), and the board check found side seams unreadable on 330 (257).
  - Sideways median 4.3 mm, p90 12.7, over 20 mm 9 (3.1%). That is the same as the 12-20 evening game
    (4.3 / 13.7 / 3.2%); 12-20 afternoon was 3.4 / 10.7 / 0.7%. 12-22 (2.9 / 11.0 / 1.2%) is still the best.
  - Forward median 3.9, p90 13.3.
  - Zoombot (AIM-3A8A8B18) was the worst: sideways p90 19.5 mm, 3 of the 9 readings over 20 mm (T14 P1,
    T17 P2, T19 P2), all left for the GM. By eye all three are real offsets: the robot sits near one column
    seam, with a camera height of 45-47 mm (the fixed height is 46.2). T19 P2 faces a belt across the view, so
    the board check blocked it anyway.
  - **Zoombot ended phases 2-5° clockwise from T15 to T23** (about 0° before and after). In T14-T15 it rode
    belts along the board edge and was pushed twice. Its IMU heading jumped between commands while it wasn't
    driving (-6° during T15 programming, then -10.6° and +22.8° within seconds at 19:33:55-19:34:00). It
    was square again only after the GM removed and re-placed it by hand (20:15-20:18).
  - **The heading reference does not straighten the body.** At 19:47:01 the camera set Zoombot's target 2.6°
    anticlockwise of the IMU heading (150.77° against 153.37°). The next two drives ended at 153.6° and the
    camera still read -2.8°. The hold bends the drive and leaves the body crooked, which is the open "Next"
    item in ROBOT_MOVEMENT_HANDOFF.md. Sideways went from +3.3 to +23.1 mm over those two squares, more than a
    2.6° crab explains (about 7 mm); not explained.
  - IMU jumps over 2° between commands (move-log.csv): 45 tonight against 20 on 12-22. Trundlebot
    (AIM-1AA57518) had 19, Twitch (AIM-426E8118) none. Many came in the pushes of T15 (19:33-19:35).
- **Camera yaw is larger, and leans clockwise on every robot.** Median 0.86°, p90 2.18° (12-22: 0.50 / 1.40;
  12-20: 0.70-0.74 / 1.57-1.81).
  - The signed median is clockwise for all six robots (-0.39° to -1.02°), for all four facings, and through
    the whole game (turns 1-8 / 9-16 / 17-25: -0.65 / -0.80 / -0.78°). On 12-22 it was -0.3 to -0.5°.
  - The IMU heading change per straight move was slightly clockwise for 4 of 6 robots (+0.06 to +0.10°;
    about 0 on 12-22).
  - The heading reference is reset from every trusted reading, so robots still end phases about 0.8°
    clockwise after it. Cause not found.
- **Nudges:** 171 sideways (87 from belts) and 68 forward/back over 25 turns, about 9.6 a turn (12-22: about 8).
  - The capture still fits: picture span median 2 s, max 4 s.
  - 7 pictures were missing (`ws_img` fetch cancelled).
- **Turns and IMU** as before: end error |p90| 1.1-1.4°; IMU creep about 0; 151 recalibrations.

### Game 2026-12-28, board 17: the best game so far

19:24-21:44, 42 turns, 1,260 end-of-phase pictures. Same code, settings and board layout as 12-22 and 12-23.
`game_review.py "12-28=2026-12-28 19:20..2026-12-28 21:50"`. Server log saved as
`/home/mrr/images/phase/server-log-20261228.txt`.

- **Best numbers yet.** Trusted readings: 47% of pictures.
  - Sideways: median 2.8 mm, p90 9.1, 5 over 20 mm (0.9%). 12-22: 2.9 / 11.0 / 1.2%. 12-23: 4.3 / 12.7 / 3.1%.
  - Forward: median 3.2 mm, p90 9.4.
  - Camera yaw: median 0.46°, p90 1.19°. The clockwise lean of 12-23 is gone (signed medians -0.17 to -0.52°).
- **It held for all 42 turns.** By turns 1-14 / 15-28 / 29-42:
  - sideways p90 8.5 / 8.0 / 10.8 mm;
  - camera yaw p90 1.34 / 1.10 / 1.06°;
  - nudge-check ratios between 0.97 and 1.06 in every third.
- **Nudges:** 260 sideways (123 from belts) and 133 forward/back, about 9.4 a turn. The capture still fits:
  picture span median 1 s, max 4 s.
  - 118 belt checks: ratio median 1.01 (p10 0.85, p90 1.19), none the wrong way.
  - 135 two-seam sideways checks: ratio 1.03 (0.82-1.28).
  - 127 forward checks: ratio 1.00 (0.71-1.34).
  - The one forward "miss" (T26 P3 Trundlebot, asked +14 mm, read -22.7) was the check misreading a line
    (camera height 51.3 mm against 46.7). By eye, the belt band ahead sits lower in the check picture, so the
    robot moved forward as asked.
- **The belt reading** read 301 of 526 belt-ahead pictures (57%; 12-22: 50%, 12-23: 55%).
- **Turns and IMU** as before: end error |p90| 1.2-1.3°; IMU error at moves median 0.60°, p90 1.49; creep
  about 0; 253 recalibrations.
- **One robot body is the outlier: AIM-3A8A8B18** (Spinbot tonight; Zoombot on 12-23, Hulk X90 on 12-12 and
  12-20).
  - Tonight 3 of the 5 sideways readings over 20 mm were Spinbot's, and its sideways p90 was 11.0 mm, the
    highest.
  - On the squares the board check reads (12-12 to 12-28), this body has 15 of the 42 readings over 20 mm
    (sideways or forward). Six bodies share the rest.
  - Its camera calibration has the largest yaw of the six (-1.72°, measured 2026-11-29).
  - In turns 41-42 it ran 20-35 mm off centre for 2 turns.
    - T41 P1: sideways +23.7 mm. T41 P3: forward +20.2 mm, the same board axis after a turn.
    - T42 P1: +29.0 mm.
    - By T42 P4 the right column seam runs almost straight up the middle of the picture, so the camera sat
      nearly over the seam. The detector read about 22 mm there, with a camera height of 37 mm, and did not
      trust it.
    - Each over-20 reading was "left for the GM". That only goes to `phase-log.csv` and the server log;
      nothing shows on the GM screen.
- **Over-20 readings are often real.** Across 12-12 to 12-28 there were 19 sideways and 23 forward readings
  over 20 mm on readable squares. 14 had a trusted picture of the same robot and facing within the next 3
  pictures (some are the same offset seen twice in a row):
  - in 9 the offset was still there (18-28 mm);
  - in 5 it was smaller or gone (-13.6, -10.2, 3.0, 0.9 and 0.6 mm), from a move, a push or the GM.
  - Turn 1 P2 Spinbot (forward -28.5 mm, sideways +18) was a real offset by eye.
- **A body swap mid-game.** Between turns 40 and 41 (21:31), Twitch's body changed from AIM-328D8418 to
  AIM-1A5E7918.
  - AIM-1A5E7918 has no camera calibration (`camera-calibration.json` lists the other six).
  - It worked anyway: 3 belt nudge checks moved 5.4, 5.5 and 6.7 mm for 7, 6 and 7 asked.
  - Its untrusted two-seam pictures (camera height 57-88 mm) were beside the board-edge rail, where the rail's
    top edge is taken for a seam. The board check blocks those squares anyway.
- **Not movement:** at 20:41 the server log shows `[CPU 6] applying a program failed: Record has changed since
  last read in table 'MoveCards'` during programming (a DB concurrency error).

### Sideways-only cap: built 2027-01-01, not yet played

A change to `PhaseCorrection.PlanFor` after "Game 2027-01-01" (below). No new setting.

- **Capped nudges are sideways only.** `LargeEnabled` no longer applies to forward readings: a forward reading
  over 20 mm is "left for the GM" again, as before 12-30. Sideways capped nudges had landed 7 of 7 over two
  games, forward ones 2 of 4. Replaying the logs since 12-28: those 4 forward capped nudges would now be left.
- **A 3° camera-yaw limit on forward nudges was built the same day and taken back out.**
  - Since 12-28 it would have skipped 6 ordinary forward nudges (yaw 3.07-6.19°, asked 6-18 mm), and all 6
    landed: moved within 0.5-3.2 mm of what was asked, ending 101.0-103.6 mm ahead.
  - The bad case it was meant for (T13 Trundlebot, 7.75°) was a capped nudge, which the first change already
    stops. So it would cost about 2 good nudges a game and prevent nothing.
  - If a wrong forward nudge at large yaw shows up later, a limit just under `MaxYawDeg` (10°) is the place to
    start.
- **Tests:** `Large_ForwardOver20Mm_IsLeftForTheGm` replaces the forward capped test; new
  `Forward_UpTo20Mm_StillNudged`.

### Game 2027-01-01, board 17: noisier turns; forward capped nudges unreliable

19:46-21:14, 20 turns, 604 end-of-phase pictures. **The across-belt fallback was not running:** it was
committed (16558f4) but not deployed. `/srv/mrr/game` is still the 12-30 18:51 build (capped nudge), and
`phase-log.csv` has no `far_*` columns. `game_review.py "0101=2027-01-01 19:00..2027-01-01 22:00"`. Server log
saved as `/home/mrr/images/phase/server-log-20270101.txt` (scanned: no secrets; 7 cancelled image fetches, no
other errors).

- **Worse than the last three games:**

  | | 01-01 | 12-30 evening | 12-28 |
  |---|---|---|---|
  | Sideways median / p90 (mm) | 3.1 / **12.6** | 3.0 / 9.3 | 2.8 / 9.1 |
  | Trusted pictures | **39%** | 50% | 47% |
  | Camera yaw p90 | **2.16°** | 1.46° | 1.19° |
  | Forward p90 (mm) | 12.1 | 9.7 | 9.4 |
  | Turn end error \|p90\|, ±90 (game_review) | **1.56° / 1.43°** | 1.21° / 1.27° | 1.34° / 1.29° |

  - Worst in the middle third (T7-13: sideways p90 15.8 mm, camera yaw |p90| 2.58°); the last third was back
    to 8.7 mm.
  - Belt readings were as good as before (p90 10.2 mm; 62 belt checks, ratio 1.02, none the wrong way). The
    loss is on plain squares ahead (trusted p90 11.2 mm against 7.8-9.1).
  - More belt pictures than usual (299 of 604 faced a belt, against 237), so fewer trusted.
- **Turns were noisier on every robot and in every hour.** Raw heading change against the nominal ±90°: |p90|
  2.3-3.3° per robot (1.3-2.2° on 12-30 evening), signed medians still about 0. IMU heading error at moves p90
  1.81° (1.50). A common cause is more likely physical (batteries, wheels, the table or how the board was laid
  that night) than one robot or the code: the build and settings were the same as 12-30 evening. Battery level
  is not in `move-log.csv`, so it can't be checked afterwards.
- **Capped nudges: sideways 4 of 4 good, forward 0 of 2.**

  | Picture | Reading | Moved (asked 20) | Check after |
  |---|---|---|---|
  | T04 P1 Spinbot | sideways +20.4 | -21.8 | -1.4 |
  | T06 P4 Smashbot | sideways -25.4 | +22.0 | -3.3 |
  | T09 P4 Spinbot | sideways +21.3 | -23.2 | -1.9 |
  | T10 P1 Hulk X90 | forward -31.7 (ahead 72.3) | -59.9 by the camera | ahead 132.2 |
  | T13 P5 Trundlebot | forward +32.3 (ahead 136.3), yaw -7.75° | -5.1 by the camera (asked +20) | ahead 141.5 |
  | T20 P3 Trundlebot | sideways -21.6 | +19.9 | -1.8 |

  - T10 Hulk: odometry says the robot went back 21 mm, as asked (y 122.9 -> 144.0 between the turn and the next
    move). The camera readings before (72.3) and after (132.2) don't fit that, or each other, and the next
    phase read 113.2. Camera height was normal (46.0, 47.2). So the reading was wrong, not the move: the forward
    reading can jump by about 20 mm, and a capped nudge acts on exactly those large readings.
  - T13 Trundlebot: the robot really was turned about 8° (the seams are plainly slanted in the picture), on a
    gear square after a push. The IMU had not seen it; the camera set the heading reference (-7.8°). The forward
    reading at that yaw is doubtful, and the nudge didn't move it by the camera.
  - Across both games with the capped nudge: sideways 7 of 7 moved 18.4-24.5 mm; forward 2 of 4.
  - 3 readings left for the GM, all single-seam belt readings of 20.4-27.8 mm, as designed.
- **Otherwise:** sideways checks ratio 1.05 (49, no misses); forward checks 0.95 (46, the 2 misses above). IMU
  creep about 0, 125 recalibrations. Picture round max 4 s.
- **Suggested next:**
  1. Deploy the across-belt fallback (`mrrctl deploy game`) and play with it.
  2. ~~Cap sideways readings only.~~ Built 2027-01-01 ("Sideways-only cap", above).
  3. ~~Skip the forward nudge when the camera yaw is over 3°.~~ Built and taken back out 2027-01-01: the 6
     forward nudges it would have skipped since 12-28 all landed.
  4. Before the next game, check the robots: charged batteries, clean wheels, the board flat. If turns stay
     noisy, log the battery level in `move-log.csv` (it is already read with the status) to find out.

### Game 2026-12-30 evening, board 17: first game with the capped nudge

19:09-20:23, 20 turns, 602 end-of-phase pictures. The capped nudge was deployed at 18:51; nothing else in the
movement code changed, and the board layout was the same.
`game_review.py "12-30b=2026-12-30 19:05..2026-12-30 20:30"`. Server log saved as
`/home/mrr/images/phase/server-log-20261230-evening.txt`.

- **The capped nudge works.** 5 readings of 20.1-27.8 mm were nudged 20 mm. Only one reading over 20 mm was left
  for the GM: a belt reading (T09 P2 Trundlebot, -21.7 mm), as designed.

  | Picture | Reading | Moved (asked 20) | Check after |
  |---|---|---|---|
  | T02 P5 Twitch | sideways -27.4 | +20.3 | -7.1 |
  | T07 P4 Trundlebot | forward +20.2 | +20.4 | 103.8 mm ahead (centred) |
  | T13 P4 Trundlebot | sideways -26.2 | +24.5 | -1.7 |
  | T16 P1 Spinbot | sideways -20.1 | +18.4 | -1.7 |
  | T19 P3 Hulk X90 | forward +27.8 | +20.0 | +7.8 |

  - None went the wrong way.
  - Where the next picture had the same facing, the robot was within 5.3 mm (T07 P5, T16 P2, T19 P4).
  - No robot read over 20 mm in two pictures running (12-30 afternoon: Spinbot -21 then -28.5).
- **Overall, as before:**
  - Sideways median 3.0 mm, p90 9.3, 6 over 20 (2.0%). The over-20 count is taken before the nudges, so it
    doesn't fall.
  - Forward median 3.2, p90 9.7. Camera yaw p90 1.46°.
  - Belt checks ratio 1.03, sideways checks 1.05, forward checks 1.02; no misses.
  - Turns |p90| 1.21-1.36°. IMU creep about 0.
- Two robots were named Hulk X90 (AIM-12598D18 and AIM-3A8A8B18). The uncalibrated body AIM-1A5E7918 played
  as Trundlebot. Camera calibration is off in appsettings.json (`UseCameraCalibration` false), so a missing
  calibration doesn't matter.

### Across-belt fallback: built 2026-12-30, not yet played

The across prototype ("Across prototype", below) is now in the game, behind `PhaseCorrection.FarEnabled`
(setting `GridAlignment:PhaseCorrectionBeltsFar`, true in appsettings.json; `/api/settings/phase-correction?far=`;
needs the belt reading on).

- **When:** a belt is ahead and the belt reading over the square ahead has nothing (typically a belt across the
  view, whose band hides the column seams there).
- **The reading:** `SeamDetector.Analyze(..., beyond: true)` runs the same belt reading over the rows of the
  square beyond (110-175 mm from the camera), without the column-middle guard. Results: `FarSideMm`,
  `FarVerdict`. It is made only when the board says a side of the square beyond is readable.
- **The board:** `BoardSeams.View.BeyondLeft/BeyondRight` say whether the side seams of the square two ahead
  are readable (that square and its neighbour light on that seam; walls do not hide them). No square beyond
  (board edge) means neither.
- **What it acts on:** a pair a square apart if either side is readable, or a single seam on a readable side.
  Sideways only, the same 5 mm threshold, and over 20 mm is left for the GM. The plan reads e.g.
  `belt: no seams; beyond pair: sideways +7.5 mm: nudge 8 mm left`. The check after the nudge uses the same
  reading: `beyond sideways +7.5 -> +0.4 mm, moved -7.1 mm (asked -8)`.
- **Log:** two new `phase-log.csv` columns, `far_side_mm,far_verdict` (so the log rotates once).
  `game_review.py` prints a "beyond" line (read, nudged, by verdict) and a "beyond side" row of checks.
- **Parity with the prototype** (12-28 and 12-30 frames, `oneseam` now writes the far columns): of 1,267
  belt-ahead frames both read 834, the method agrees on 833, |C# - prototype| p90 0.00 mm, p99 0.35, max 1.13;
  5 frames read by only one of the two, all at the "a square apart" limit.
- **What it would have done on those two days** (about 83 turns): of 1,028 end-of-phase belt-ahead pictures,
  the near belt reading read 578; of the rest, 174 had a usable far reading: 82 within 5 mm, 82 nudges of
  5-20 mm, 10 over 20 mm left for the GM. About one more nudge a turn, as the prototype found.
- **Tests:** 13 new (3 in `BoardSeamsTests`, 10 in `PhaseCorrectionTests`); all 356 pass.
- **Next game:** do the "beyond side" checks move by about what was asked, and none the wrong way? Is the next
  picture within about 10 mm?

### Capped nudge for readings over 20 mm: built 2026-12-30, played that evening (above)

Until now, any reading over 20 mm was logged as "left for the GM", which only reached the logs, and the offset
stayed (see "Game 2026-12-30"). Now `PhaseCorrection.LargeEnabled` (setting `GridAlignment:PhaseCorrectionLarge`,
true in appsettings.json; `/api/settings/phase-correction?large=`) handles them:

- **What gets nudged:** a trusted two-seam reading of 20-35 mm (`MaxLargeReadingMm`), sideways or forward. The
  usual checks still apply: no robot ahead, and the board check says the seams can be read.
- **The cap:** the robot is nudged 20 mm toward the centre. The check picture after it, and the next phase's
  picture, take out the rest.
- **Still left for the GM:**
  - over 35 mm, where the seams could be the next column's or row's (trusted readings on board 17 went up to
    35.4 mm);
  - belt readings over 20 mm, because one seam read that far off may be the next column's.
- **Log:** the plan reads e.g. `sideways -28.5 mm is over 20 mm: nudge 20 mm right (capped)`.
  `game_review.py` prints "over 20 mm: capped nudges N, left for the GM M", and each capped nudge with its
  check.
- **Tests:** 13 new in `PhaseCorrectionTests` (cap, 35 mm limit, forward, untrusted, unreadable side seams,
  belts); all 343 pass.
- **Next game:** do the capped nudges' checks move about 20 mm? Is the robot within 15 mm at the next picture?
  Did any go the wrong way?

### Game 2026-12-30, board 17: same level as 12-28

17:21-18:27, 21 turns, 630 end-of-phase pictures. Same board layout. The server was redeployed at 17:31 (after
turn 2) with UI and robot-effect changes (wall crash); the movement code is unchanged.
`game_review.py "12-30=2026-12-30 17:15..2026-12-30 18:30"`. Server log saved as
`/home/mrr/images/phase/server-log-20261230.txt`.

- **About the same as 12-28.**
  - Sideways: median 3.2 mm, p90 9.6, 4 over 20 mm (1.4%). 12-28: 2.8 / 9.1 / 0.9%.
  - Forward: median 3.6 mm, p90 11.4. Camera yaw: median 0.46°, p90 1.42°.
  - Turns: |p90| 1.25-1.50° for ±90° and 1.92° for 180° (24 turns).
- **Nudges are accurate.** 130 sideways (61 from belts) and 72 forward/back, about 9.6 a turn. None went the
  wrong way.
  - 58 belt checks: ratio median 1.00 (p10 0.75, p90 1.12).
  - 64 two-seam sideways checks: 1.03.
  - 64 forward checks: 1.00.
  - Two forward checks overshot. T20 P3 Twitch was asked -18 mm and moved -31.5. T07 P5 Hulk was asked -5
    and moved -16.4, but its check read a camera height of 43.5 mm against 48.1, so that check may be a
    misread.
- **AIM-3A8A8B18 was fine this time** (Smashbot: sideways p90 9.7 mm, none over 20). The "one bad body" pattern
  from 12-12 to 12-28 did not hold. This time Spinbot (AIM-426E8118) had 3 of the 4 sideways readings over 20.
  T13 P2 read -21.0 mm and T14 P1 -28.5, both trusted on readable squares, both "left for the GM", so the
  offset stayed and grew.
- **Over 20 mm, trusted, on readable squares: 6 pictures** (sideways or forward), all left for the GM:
  - T06 P5 Hulk, forward -26.1;
  - T09 P3 Smashbot, sideways -20.0;
  - T13 P2 and T14 P1 Spinbot, sideways -21.0 and -28.5;
  - T17 P5 Twitch, sideways +21.1 and forward -23.0;
  - T20 P4 Hammerbot, forward -23.3.

  12-12 to 12-28: 42 such readings, and where a later picture showed the same robot, 9 of 14 were still there.
- **A GM warning would be too noisy.** "Two or more phases running with nothing done and a sign (left for the
  GM, guard reject, seams on one side only)" fires 13 times in 21 turns (28 in 42 on 12-28), most of them
  harmless. Acting on the trusted over-20 readings is the better fix (see the handoff's next steps).

### Tile check, 2026-12-28 (offline, the 12-28 pictures)

The game never reads tiles from the picture. What is ahead comes from the board layout and the square the game
thinks the robot is on. The only check against the picture is the belt guard ("column middle is light: not
the belt the board shows"). `tools/movement_review/tile_check.py` checks offline whether the square ahead looks
like the tile the board says:
- it warps the part of the square ahead the camera sees (50-100 mm, ±28 mm) to a top-down patch;
- it scores the patch against every tile on the board, turned to its rotation and the robot's facing;
- the templates are the real-tile photos (`MRR.Config/wwwroot/images/real`), with the catalog art for merges.

Run: `python3 -I tile_check.py oneseam.csv FROM TO [--draw N]`. It takes about 10 minutes for 1,260 pictures on
the Pi, so don't run it during a game.

- **Matching against templates is not good enough to say where a robot is.**
  - Correlation tells printed tiles apart (the right kind for 70-92% of gears, flags and belts), but fails on
    plain squares, where it mostly measures the lighting gradient (37%).
  - A dark/light mask comparison fixes plain squares (90%), but belts, pits and merges all look alike to it.
  - The templates differ from the pictures. Fast belts read 70% dark in the pictures and 32% in their photo.
    Orange gears read dark in dim light.
- **What works: the dark share against the game's own pictures.** This compares how much of the patch is dark
  print with the median of the night's pictures of the same tile, seen the same way.
  - Flagged: a light tile (plain, gear, flag) over 35% dark, or a belt or pit under 25% dark. That was 11 of
    1,054 pictures.
  - 7 checked by eye: 5 are robots far off within their square, 2 are false alarms (orange gears in dim light).
    - **Hulk X90, T08 P4-T09 P1:** about 27 mm too far forward for 3 phases. The trusted forward reading
      (77.4 mm) was not acted on because a belt was ahead. The belt guard did notice ("not the belt the board
      shows"). At T09 P1 the offset was -24.6 mm, "left for the GM".
    - **Twitch (AIM-328D8418), T11-T13:** about half a square sideways, the camera over the seam between a belt
      and a plain tile. At T12 P1 it was also turned well off the grid. The detector said "seams on one side
      only" phase after phase, so nothing was done.
    - **Hulk X90, T30 P3,** and **Spinbot, T42 P4:** the camera nearly over a column seam.
- **No picture showed a robot in a different square from the game's.** Every flagged robot was in the square
  the game said, but far off inside it. That can't rule out a whole-square error between tiles that look alike
  (plain next to plain).
- **A seam straight ahead is no use as a signal.** "A seam within 12 mm of straight ahead, in both samplings"
  fires on 177 pictures (15%), mostly belts along the view, where the arrow print also runs straight ahead.
- **What it shows:** the big offsets build up on belt squares, where the camera correction is held back, and
  last several phases. The game already has signs of them:
  - the guard reject;
  - "seams on one side only" several phases running;
  - "left for the GM".
  
  Showing those per robot on the GM screen is cheaper than tile recognition, and would have caught every case
  above.

### Across prototype, 2026-12-22 (offline, all board-era frames)

A belt running across the view, or a turn whose sides run out, puts its black band right up to both column
seams of the square ahead, so neither the two-seam nor the belt reading sees them. The seams carry on into the
square beyond, though. `tools/movement_review/across_proto.py` runs the belt reading (light margins, a pair a
square apart or one seam, height fixed at 46.2 mm) over that square's rows (110-175 mm from the camera instead
of 50-100). It does this only when the board file says the side seams there are readable. Run:
`python3 -I across_proto.py oneseam.csv [--draw N]` (about 40 s for 4,771 frames).

- **The board files match the log.** For all 4,744 frames, the saved board layouts give the same square ahead as
  `phase-log.csv`.
- **Accurate where it can be checked.** "Far − two-seam" means the far reading minus the detector's own two-seam
  reading of the same frame.
  - On plain squares ahead (the sanity set, 636 read) it is within 2 mm for 97%, p90 1.34 mm:
    - pairs: p90 1.13 mm;
    - a single seam: p90 1.8-2.1 mm.
  - With a belt ahead, on frames the detector trusted but the board check blocked:
    - both sides of the square beyond readable (112): p90 1.59 mm;
    - one side readable (88): p90 2.55 mm, 80% within 2 mm.
  - It agrees with the in-game belt reading on 31 frames where both read: p90 1.95 mm.
- **By eye** (10 frames drawn): the green column lines follow real tile seams in every frame, including two read
  from one seam. One of those had the square beyond half hidden by the board-edge rail.
- **The middle of the column beyond is no guard here.** It reads dark (median 0.42) when the square beyond is
  another belt along the view, which is expected. It reads light on plain squares (0.94) and flag squares (0.86).
  The light-margin test and the board's readable-sides check are what keep it safe.
- **Coverage is small.** It is limited by what lies beyond.
  - Belts across the view (707 frames):
    - the square beyond is readable on 165 and read on 103;
    - otherwise the square beyond is another belt 379 times (wide belts, or a belt turning), off the board 150
      times, or a pit 9 times.
  - Counting every belt picture the near belt reading misses, and allowing one readable side, the far reading
    adds per game day:

    | Day | Far readings added | Of them 5 mm or more |
    |---|---|---|
    | 12-12 (three games) | 139 | 105 |
    | 12-14 | 37 | 18 |
    | 12-19 | 25 | 15 |
    | 12-20 | 74 | 47 |
    | 12-22 | 51 | 28 |

    On 12-22 that is 7% of 689 pictures, about one more nudge a turn.
- **The next-picture check can't score it, but shows why it matters.** After a far reading, the next picture
  differs by median 8.8 mm after 2 squares (12.1 after 3+), against 4.4 / 4.2 between trusted readings. The
  reading isn't the cause:
  - On the 23 such pairs where the detector also trusted the first frame, its own two-seam reading gives the
    same spread (median 7.9 mm, p90 21.6; the far reading: 7.4 and 21.7).
  - Robots that start facing a belt drift sideways more over their next moves, for example T16 P2 Smashbot,
    whose odometry shows 21-22 mm sideways on each of two 1-square drives.
- **Recommendation: build it as a fallback for the belt reading.**
  - When to read: a belt is ahead, the near belt reading has nothing, and the board says at least one side of
    the square beyond is readable.
  - What to accept: a pair, or a single seam on a readable side.
  - What to do: a sideways nudge only. Log it in its own columns, with "far" in the verdict, so its nudge
    checks can be scored apart.
  - No column-middle guard.
  - Cost: one more `BeltSide` pass on the samplings already made, a few ms.

### 3. Prototype offline

Use Python on the logged pictures, the way the seam detector was first built: the top-down view, the
expected view, the match.

**Done when:**

- **Plain tiles:** it agrees with the seam detector within 1.5 mm sideways, 2 mm forward and 0.3° heading
  on 90% of the pictures both read.
- **Belts and pits:** it gives a reading on at least 70% of the pictures (19-38% today). For 90% of the
  pictures taken after a nudge, the measured move is within ±30% of the nudge asked.
- **Speed:** each picture takes under 300 ms on the Pi 4 that runs the server. Six robots run in parallel, inside the 7 s
  the phase pictures may take today.

### 4. Build it in C#, in shadow mode

- Write `MRR/BoardAligner.cs`, with tests on saved pictures like `SeamDetectorTests`.
- Run it next to the seam detector for one game. Log both readings, and act only on the seam detector.

### 5. Switch over

- Use the board-aware reading when it is confident, and keep the seam detector as the fallback. If the
  board-aware reading is better everywhere, retire the seam detector.
- Add a GM setting for it, like **Align**.

### 6. Extras once it works

- **"This robot isn't where the game thinks."** If the picture matches the layout one square away much
  better, or matches nothing, tell the GM. That catches a robot that was pushed, or a move that failed.
- **Raise the 20 mm limit** when confidence is high, so bigger errors are corrected automatically
  instead of being left for the GM.

## Risks and open questions

- **The board in the database must match the table.** A wrong tile or a wrong belt direction gives a
  poor match. The confidence check must catch that, and the log will show which squares never match.
- **Glare** on the glossy tiles shows in many pictures. Edge maps help; also mask pixels that are fully
  white.
- **Tilt and camera height change a little in every picture**, because the robot rocks after it stops.
  They have to be fitted or measured (see "Pitch matters" above).
- **Repeating patterns** (belt arrows, the dot rows) can match one step off. Hence the separate
  confidence for each direction.
- **Things the board doesn't know about:** robots off the board, hands, and the rail and objects past the
  board edge. The match score has to reject these, as the seam detector's checks do now.
- **The robot's own square is out of view.** The reading is always taken from the square ahead and the
  ones beyond it.

## Decisions for you (recommendation in bold)

- Build the step 2 gating first: **yes**, it is small and stops wrong nudges on belts right away.
- Tile pictures: **the real tile photos to start**, the catalog art where none exist, and learned ones
  only if needed.
- **One game in shadow mode** before the new reading moves any robot.

## Files this will touch

- `MRR/Devices/PhaseFrames.cs`: log the position, square types and board layout; pass the board in.
- `MRR/CommandProcess.cs`: hand the board to `PhaseFrames.Start`.
- `MRR/Devices/PhaseCorrection.cs`: the step 2 gating; later, which reading to use.
- New: `MRR/BoardAligner.cs`, `MRR.Tests/BoardAlignerTests.cs` and test pictures, and the prototype in
  `tools/movement_review/`.
