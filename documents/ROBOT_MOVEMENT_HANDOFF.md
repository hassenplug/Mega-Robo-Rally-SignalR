# Robot movement — session handoff

## Status 2026-12-06 — resume here

**Where things are:** Phases 0–1 done; Phase 3 is the camera correction once per phase (GM menu **Align**), played
with Align on 2026-12-06. Details and numbers: [ROBOT_MOVEMENT_DESIGN.md](ROBOT_MOVEMENT_DESIGN.md), sections
"Game review", "Correction once per phase" and its "Second game", "Third game" and "Forward/back and a check after
each nudge" subsections.

- **The server runs an old build** (`/srv/mrr/game/MRR.dll` from 2026-11-29 09:54). It lacks the on-board /
  robot-ahead fix (committed in `9f5cf7f`, 2026-11-30) and everything below. Deploy with `mrrctl deploy game`.
- **Uncommitted on branch `robot-movement-phase3`** (built 2026-12-06, builds with 0 errors): a check frame after each
  nudge; forward/back measurement from the cross seam (`SeamAnalysis.AheadMm`); forward nudges for robots calibrated
  after this change; new `phase-log.csv` columns; Look draws the cross seam; forward tests; the design doc section;
  analysis scripts in `tools/movement_review/`.
- **Open before using forward nudges:** the C# cross-seam distance differs from the prototype's by more than 3 mm on
  106 of 725 frames (median 1.3 mm): find out why. Also run the full test suite (only the 41 seam/correction/
  calibration tests were run after the last change).

**2026-12-07:** forward nudges got their own switch, **off by default** (`GridAlignment:PhaseCorrectionForward`,
`/api/settings/phase-correction?forward=true`): forward is still measured and logged (`ahead_mm`). The next game runs
with it off, to check the cross-seam readings in play before acting on them.

**2026-12-07, owner's decision:** no per-robot camera calibration. The cameras are mounted identically, and the
calibrations differed between robots no more than between two hand placements of one robot, so every robot now uses
one shared offset of zero (`PhaseCorrection.UseCalibration`, `GridAlignment:UseCameraCalibration`, default false;
the calibration code stays). Heading correction now runs for every robot. Forward has no reference without a
calibration, so it is measured and logged only; a single shared forward reference can be set from game data later.

**Game 2026-12-07 (15 turns, Align on, shared zero offset, forward measured only):** 38 checks right after a nudge:
robots moved a median 1.02x what was asked (80% within 0.76-1.16x), always the right way, ending a median 2.2 mm
(max 5.8) from center. So `PhaseCorrection.NudgeGain` is now 1.0 (was 0.8); not yet deployed. No player waited (60
phases); 29 readings skipped for a robot directly ahead, 2 robots off the board left alone; heading median 0.6°, 90%
within 2.0° with no calibration; forward readings median 104.2 mm (80% within 96-115). Next decision: a shared forward
reference (e.g. 104 mm from game data) and switching forward nudges on.

**Built 2026-12-07 after that game (not deployed, uncommitted, 278 tests pass):**
- Forward nudges **on** (`GridAlignment:PhaseCorrectionForward: true`) against one shared reference of **104 mm**
  (`GridAlignment:SharedForwardReferenceMm`, the median of that game's readings).
- **Drive-heading compensation** (`MovePlanner.DriveAngle`, used in `RobotConnection.MoveAndWaitAsync`): each game
  move's drive angle is sent minus the body's heading error against the heading-hold reference, capped at 3°, so a
  slightly turned robot still travels along the board. Off with `Movement:CompensateDriveHeading: false` or
  `/api/settings/movement?compensate=false`. The old unused `set_pose(-target)` before each move is gone.
- **Per-move log** `/home/mrr/images/phase/move-log.csv` (`MoveLog`, `Movement:LogMoves`): every move and turn with
  the angle sent, compensation, IMU heading and odometry before/after, odometry along/across the intended direction.
- Still 75 mm sent per 76.2 mm square (unchanged on purpose, one change at a time).

**Game 2026-12-07 evening (12 turns, 20:43-21:23, the build above deployed, Align on):** analysis scripts were
scratch (`g5.py`, `checks.py`, `moves.py`, `fwd.py`, `side.py`, `comp.py`), not kept; numbers here.
- Camera, vs the afternoon game: sideways median 4.6 mm (was 5.2), 90% within 10.3 (was 14.9), over 20 mm 4 (was 7);
  heading 90% within 1.6° (was 2.0); forward within 8 mm of 104: 80% (was 75%). Better, but nudges at gain 1.0 and
  forward nudges changed at the same time, so this is not credited to any one change.
- Forward nudges: 27 made, 21 checked: moved a median 1.01x what was asked (80% within 0.80-1.09x), leaving a median
  1.0 mm. Forward readings median 104.8, so **104 mm is right**. **One went the wrong way** (Smashbot T12 P3: asked
  +14, robot really ~16 mm too far forward already): the cross seam was found on the conveyor tile's printed arrows
  inside the robot's column (row 0.54, the real seam is lower). Needs a guard against board graphics.
- Sideways nudges: 25 checked, 0.98x asked, median 0.5 mm left.
- **Distance:** odometry says 76.9 mm per 75 mm command (647 moves, p10-p90 75.4-78.5); the camera says ~76.6 mm per
  square (ahead reading drops 0.4 mm per square driven, 42 straight-move pairs). **Keep 75 mm** (76.2 would overshoot).
- **Sideways drift per square** (camera, straight-forward phases, no turns): median |change| 1.9 mm after 1 square,
  6.8 after 2. Odometry saw almost none (|across| p90 2.2 mm): sideways slip again invisible to odometry. Partly
  **per robot**: Twitch AIM-1AA57518 left ~3.6 mm/square (6 of 7), Twonky AIM-328D8418 right ~2.5, Hulk AIM-3A8A8B18
  right ~2.2, the others near 0.
- **Drive compensation: effect not shown.** Within each robot, drift per square still follows the compensation sent:
  slope +0.75 ± 0.37 mm/square per degree (0 if compensation steered as intended, +1.33 if it did nothing). n = 29;
  needs a controlled test on one robot (drive 4 squares at +3°, 0°, −3°, Look before and after).
- **Turns overshoot on every robot:** left turns end a median −0.74° past the target (141 turns; robots' own medians
  −0.28 to −0.99), right turns +0.44° (103; +0.25 to +0.70), clockwise U-turns +0.32° (14). A per-direction trim in the turn would remove most of the heading error the drives start with.
- 3 robots were placed by hand between turns (heading 90-180° from the reference): compensation correctly stood aside
  (gap over 10°); those 9 log lines have along/across against the stale reference.

**Built after that game (not deployed, uncommitted, 285 tests pass):** **turn trim**. Every game turn is sent short by
the usual overshoot, 0.45° for clockwise turns (and clockwise U-turns), 0.75° for counter-clockwise; the heading
target stays the full turn, so the heading hold still takes out what is left (`MovePlanner.PlanTurn` trimRight/
trimLeft; `RobotConnection.TurnTrimRightDeg/LeftDeg`; `Movement:TurnTrimRightDeg/LeftDeg`;
`/api/settings/movement?trimRight=&trimLeft=`, 0 = off, refused past ±3). Measure in the next game: turn rows in
`move-log.csv`, heading_after − target_heading should be near 0 both ways (it was −0.74 left, +0.44 right), and
compensation_deg on the move after a turn should shrink (it was −0.70 after left turns, +0.50 after right).

**Game 2026-12-08 (15 turns, 18:4x-19:26, turn trim + Align on by default):** the **turn trim works**: turns now end a median +0.19° (left, 120 turns), +0.08° (right, 141), −0.05° (U-turns, 12) from the target (were −0.74 / +0.44 / +0.32); heading error at the first move after a turn fell from −0.70/+0.47 to +0.12/+0.17; moves at the 3° compensation cap 15 (were 34). Camera vs 2026-12-07 evening: heading median 0.50° / 90% within 1.45° (were 0.74 / 1.60); sideways median 4.0 mm (4.6) but 90% within 13.8 (10.3), 4 over 20 mm (4); forward within 8 mm 82% (80%), median reading 104.0. Nudge checks: sideways 1.01x (29), forward 0.99x (23), none the wrong way. The sideways tail is 20 misses of 14-27 mm spread over all six robots and both sides, nearly all nudged back next phase; no robot drifted one way this game (signed means −2.1 to +0.8 mm; AIM-1AA57518, last game's left drifter, −2.1). Sideways is still the open problem; the drive-angle test is next.

**Drive-angle test, built 2026-12-08 (not yet run):** `MoveTest drive-angle` (MoveTest now references `MRR` for `SeamDetector`). Round trips of 4 game moves forward at +3°/0°/−3° and back at 180+angle, 2 reps, speed 120, a camera seam reading after every leg; prints each leg's sideways shift and a steering percentage (full steering = 15.7 mm per leg). Run with the game stopped: `mrrctl stop game`, then `dotnet run --project MRR.Tools.MoveTest -- --robot 3 drive-angle`, then `mrrctl start game`. Log and frames in `~/images/movetest/`.

**Drive-angle test run 2026-12-08 on AIM-1A5E7918 (robot 7), twice.** The tool's summary line had a sign bug (added the +3 and −3 shifts instead of subtracting; fixed, and `--angle D` added). Recomputed: **the angle steers about 40%**. Run 2 (19:40, all but one leg read): sideways shift per 4-square leg, in the direction +angle points, +3°: +15.9/+15.4; 0°: +12.6/+8.7/+15.8/+11.0; −3°: +4.5/+1.4/+6.9/+2.4. (+3 mean − −3 mean)/2 = 5.9 mm vs 15.7 for full steering = 38%. The 0° legs drift 12 mm per leg (≈2.3° of travel direction) with the camera reading the body ~1.3° off the board, the same sign: **the body heading sets the path**, and the drive angle only bends it ~40%. Also ~2 mm per leg rightward slip in both directions. Run 1 (19:37): started 2° off, drifted 28 mm off center by the third round trip, then the camera lost the square; only its 0° legs are usable (+17.8, +17.9). Small sample (one clean run).
**So:** the drive compensation does ~40% of what it assumes. Options: scale it ×2.5 if steering is linear (check with `drive-angle --angle 6`), or fix the body heading itself with a small corrective turn at the end-of-phase correction (needs a test of how well turn_for does 1–2° turns; turn_to could not refine sub-2° errors).

**Drive-angle test at ±6°, 2026-12-08 19:52, AIM-1A5E7918.** The +6° forward legs carried the robot into the next column, so the camera read from that column's center (frame 195251: the view shifted a whole column; the tool printed −22 to −30 and "−43%"). Corrected by one column (76.2 mm), shift per 4-square leg the way +6° points: +6°: +53.9/+46.5/+51.2/+54.0 (mean 51.4); −6°: +1.1/0.0/+5.3/+3.0 (mean 2.4); 0°: no reading (forward-0 frames untrusted). Steering (51.4 − 2.4)/2 = 24.5 mm of 31.4 = **78%** (≈4.7° of a 6° request), against **38%** (≈1.1° of 3°) at ±3°. So steering is **not proportional: it looks like a dead zone of about 1.5-2°** below which the drive angle hardly changes the path. The game's compensations are mostly under 2° (median 0.6°), which is why the game data could not see them. Scaling the compensation ×2.5 is therefore wrong. The robot's own drift differed between runs (≈27 mm per leg here with the camera reading the body −2.2° off, ≈10 at −1.3° in the ±3° run). Caveats: one robot, one run per angle, a column-jump correction. The tool does not unwrap column jumps; a leg that moves more than ~38 mm sideways reads wrong.
**Next:** straighten the body instead of bending the drive: test whether small `turn_for` turns (0.5-3°) turn reliably (IMU only, no camera); if they do, turn the robot by the camera's yaw at the end-of-phase correction.

**Small-turn test, built 2026-12-08 (not yet run):** `MoveTest small-turn`: turn_for ±0.5, 1, 1.5, 2, 3° (right then left, so the robot ends where it started), 3 reps, turn_rate 180; prints the IMU heading change at stop and 0.5 s later, and a summary of mean/sd/min/max and mean÷asked per size. Run: `mrrctl stop game`, `dotnet run --project MRR.Tools.MoveTest -- --robot 7 small-turn`, `mrrctl start game`.

**Small-turn test run 2026-12-08 20:05, AIM-1A5E7918, turn_rate 180: small turn_for turns are unusable at the game's rate.** Asked ±0.5/1/1.5/2/3°, the robot turned about **8-10° every time** (0.5 s after stop: ±0.5 → 8.1-8.7, ±1 → 6.9-8.6, ±1.5 → 8.5-9.7, ±2 → 8.4-10.3, ±3 → 9.5-11.0), the same sign as asked. Only the first three turns of the run were small (+0.5 → 0.1, −0.5 → 0.0, +1 → 3.8). At stop the readings were ~1° smaller (still settling). Looks like the turn controller's minimum swing at this rate. Next: the same test slower (`--turn-rate 50`, then 20); Phase 0 #6 showed rate 100 was *less* accurate on 90° turns for this robot, but small turns may differ.

**Small-turn test at turn_rate 50 and 20, 2026-12-08 20:11-20:13, AIM-1A5E7918.** Slower is better but still overshoots by a fixed amount, and small asks are unreliable. Rate 20 (degrees turned, 3 tries each way): ±0.5 → 0.0/1.3/0.0 and 0.0/1.6/1.0; ±1 → 1.9-2.5 and 0.6-2.1; ±1.5 → 2.7-3.4 and 2.6-4.0; ±2 → 3.5-4.1 and 3.2-3.7; ±3 → 3.9-4.3 and 3.8-4.6 (about asked + 1.2-1.7°). Rate 50: about asked + 1.5-2.5° (±1 → 2.6-3.7). **Verdict: small turn_for cannot fix the game's heading errors**, which are under 2° in 199 of 206 readings and never 2.5° or more (2026-12-08 game); a correction would need asks under 1°, where the robot turns 0 or 1-2.5°. The heading fix stays where it is: the heading hold folded into the next 90° turn, plus the turn trim (median 0.5° in that game). The drive compensation stays on (harmless; helps a little above ~2°).
**Where the sideways error is now:** slip and drift, not heading. The nudges are accurate (moved ~1.0x asked, median 0.5-1 mm left over). Lowering `PhaseCorrection.ThresholdMm` from 8 to 5 mm would have nudged 79 readings instead of 43 in the 2026-12-08 game (of 206 trusted).

**Built 2026-12-08 (not deployed, uncommitted, 287 tests pass): nudge threshold 5 mm** (`PhaseCorrection.ThresholdMm`, was 8), sideways and forward/back alike; still nothing over 20 mm. Next game: do sideways/forward readings drop, do 5-8 mm nudges land (check-after-nudge lines), and do players still never wait for the pictures?

**Game with the 5 mm threshold, 2026-12-08 evening (deployed 20:24; 25 turns, 744 frames, 375 trusted):** compared with the 8 mm game earlier that day (15 turns, 206 trusted):
- Sideways: median 3.2 mm (was 4.0), p90 12.3 (13.8), under 8 mm 80% (77%). A small gain, as expected: the error left is slip that is new each phase.
- Nudges 5-7 mm land: sideways moved 1.10x asked (p10 0.87, p90 1.45), 0.9 mm left over; forward 1.08x (p10 0.67, p90 1.58). Two misses in 93 sideways checks (one did not move, one moved 11.6 mm for 5 asked).
- Players did not wait: phase picture span median 1 s, max 3 s, the same as at 8 mm. 115 sideways and 106 forward nudges (was 43 and 31).
- Over 20 mm sideways: 14 of 375 (3.7%, was 1.9%); 7 are Hammerbot (AIM-427D7018), which swings ±22-29 mm between phases. Watch it; it may slip more than the others.
- Forward over 20 mm: 10 of the 20 read ~150 mm ahead. They are not real +46 mm errors: the robot was ~25 mm too far forward, its seam (~77 mm) fell just under the detector's window (78-161 mm), and the next seam, a square further, was taken. Twonky read 151, 152, then 80. All were left for the GM, so no wrong nudge.

**Built 2026-12-08 (not deployed, uncommitted, 290 tests pass): cross-seam window of half a square** (`SeamDetector.AheadWindowMm` = 38.1, was `AheadWindow` = 35% of the pixel offset). The seam taken is the one nearest 105 mm *in mm*, within ±38 mm, so only one seam can qualify. Rerun on all 3961 saved phase frames: heading and sideways unchanged on every frame; forward changed on 33. Of those, 25 were ~150 → ~77 (the case above, still over 20 mm, so still left for the GM), 3 lost a reading and 5 gained one. 5 moved 16-33 mm, where the old reading was a board graphic or wall base and the new one the real seam (checked by eye on Spinbot T16 P5 and Hammerbot T06 P5; on Hammerbot T20 P3 the check after nudge agrees with the new reading). Hammerbot T12 P4, facing the rail up close, is a misread both ways (135 → 82; still over 20 mm). Tests: `SeamDetectorTests.CrossSeam_IsTheOneWithinHalfASquare` (3 frames). A robot more than 38 mm off forward now reads a square the other way (like the column wrap); readings over 20 mm are left for the GM anyway.

**Game 2026-12-09 (seam fix deployed 18:34; 18 turns, 546 frames, 210 trusted = 38%, was 50%):**
- Seam fix: no ~150 mm forward readings (was 10). Forward over 20 mm: 5 of 198 (2.5%, was 5.4%). Forward nudges moved 0.97x asked, 1.4 mm left over.
- Sideways: median 4.2 mm (was 3.2), p90 12.4 (12.3), over 20 mm 5 of 210 (1.3%, was 3.7%). Sideways nudges 1.09x asked, no misses.
- Fewer trusted frames: more "no vanishing point" (41, was 23) and "robot ahead" (40, was 33). Picture span median 2 s, max 4 s (was 1 and 3).
- Heading worse: IMU error at moves median 0.97° (0.67), p90 3.8° (1.9); camera yaw median 1.15° (0.68). Mostly two robots:
  - **AIM-12598D18** (named Twitch): from ~19:20 the IMU saw it turn ~+1° clockwise on every straight move (last night +0.05°), and the camera read it ending phases 4-8° clockwise (yaw -4 to -8; camera yaw is positive when the robot points counterclockwise). Its board direction in the IMU frame also jumped by tens of degrees several times. The robot pulls when it drives: check its wheels for hair/debris and its battery. Only 25 of its frames were trusted, so most phases weren't corrected.
  - **AIM-1AA57518** (Trundlebot): camera read it 2-7° counterclockwise for much of the game.
  - The rest drift 0.3-0.6°/min in the IMU frame, which is normal and reset each phase.

**Games 2026-12-09 20:52 (8 turns) and 2026-12-11 (22 turns, board with many conveyors).** Review script now kept in the repo: `tools/movement_review/game_review.py` (`python3 game_review.py "label=FROM..TO" ...`).
- 12-09 second game: much like the first (trusted 41%, sideways median 3.9 mm, IMU heading at moves median 0.74°/p90 2.0°). AIM-12598D18 behaved (camera yaw -1.0°, IMU +0.06°/move).
- 12-11: only 19% of frames trusted (38-50% before): "camera height" rejections 48% (28-33% before). The frames looked at were robots on conveyor belts: the seam along a dark belt doesn't show, and the belt edge or its dot row is taken instead; the rejection is right. Trusted readings are also worse on belts and pits: sideways over 20 mm 8.9% (2.4%), and 3 of 36 forward nudge checks "moved" 22-26 mm for 5-10 asked (Spinbot T04 P1 on a belt facing the rail: before 113.8, after 88.5 read different lines). Sideways nudges were fine (1.02x, 0.6 mm left).
- AIM-12598D18 (Smashbot) pulled clockwise again: camera yaw median -3.9°, IMU +0.29°/move, 4 of the 11 sideways readings over 20 mm.
- Turns: end error |p90| 1.3-1.5° for 90° turns, 2.3° for 180°; IMU heading at moves median 0.77°, p90 2.8°.
- Suggested next: only correct from the camera when the board says the squares involved are plain (no belt, pit or other printed tile) — the robot's own square for sideways, the square ahead for forward.
- **Plan written 2026-12-11: [BOARD_AWARE_ALIGNMENT_DESIGN.md](BOARD_AWARE_ALIGNMENT_DESIGN.md)** — predict the view of the square ahead from the board and fit to it; the gate above is its step 2.
- **Steps 1 and 2 of that plan built 2026-12-12 (not deployed, 306 tests pass):** board position and squares ahead in `phase-log.csv`, `board-{id}-{time}.json`, and the board check (`BoardSeams`) on by default. Next game: does `board_check` match the pictures, how many corrections it holds back, and whether the wrong forward nudges on belts stop. Details in the plan's step 1 and 2 sections.
- **Played 2026-12-12 (board 15):** positions check out against the pictures. The board check matches what the detector can read (trusted 72% where it says readable, 28% where not). Nudges dropped from 110 to 27, all landed. Sideways median 6.6 mm (5.2), over 20 mm halved. A server crash (`GetStatusAsync` socket reset, older code) restarted the game once. See the plan's "First game with steps 1-2".
- **Played again 2026-12-12 afternoon (crash fix deployed 11:35):**
  - Movement was the same as in the morning: sideways median 6.4 mm, forward 5.1 mm, 20 of 21 checked nudges landed. No crash.
  - There were 10 robot drops: AIM-12598D18 for 6, then swapped between seats.
  - The 10-20° heading re-anchors were the IMU moving, not the robot (the camera read the robot square after 19 of 20).
  - See the plan's "Second game with steps 1-2". (An earlier note here said AIM-1A5E7918 needed a camera calibration. It doesn't: per-robot calibration has been off since 2026-12-07.)
- **Played 2026-12-12 evening on board 16 "Simple Race Track" (64 plain squares, same code):**
  - The camera was trusted on 47% of frames (79% where the board says readable).
  - There were 96 nudges, and all 84 checks landed. Sideways median 4.4 mm, the best yet. No drops.
  - Two problems are left:
    - 20-30 mm sideways offsets that are real (by eye) but over the 20 mm cap.
    - Robots sitting 2-3° crooked. The IMU heading creeps while the robot stands still (up to 1.1°/min tonight), and the camera's correction waits for the next turn.
  - In the morning game the creep dropped from up to 1.1°/min to about 0.1 after the 10:39 restart re-ran `imu_calibrate`.
  - See the plan's "Evening game: board 16".
- **Played 2026-12-14 on board 16 (same code): best game so far.**
  - Sideways median 3.3 mm, p90 10.5, 2 readings over 20 mm. Camera heading median 0.62°. Turns p90 1.4°.
  - All 67 checked nudges landed. No drops.
  - IMU creep was lower than Saturday on 5 of 6 robots. AIM-1AA57518 still crept +0.75°/min.
  - On each board, the session with less creep had a straighter heading and fewer big sideways errors.
  - See the plan's "Game 2026-12-14".
- **IMU recalibration each turn built 2026-12-14, played 2026-12-19 (board 16): it works.**
  - `imu_calibrate` runs as programming starts, then the heading reference is dropped (as at connect).
  - Moves and turns wait for it. Setting `Movement:RecalibrateImuEachTurn`.
  - `game_review.py` now prints the IMU creep per robot.
  - 87 recalibrations, 21 skipped because the last phase's picture round was still nudging. Creep 0.00-0.01°/min on
    all six robots.
  - Camera heading median 0.46°, p90 1.35. Sideways median 3.5 mm, p90 9.1, none over 20 mm.
  - All 48 checked sideways nudges landed. 4 forward nudges went the wrong way: with a belt in the square beyond,
    the detector took the belt print as the cross seam. One looked fine because its check read the same wrong line.
  - The board check blocked 42 good readings beside walls.
  - See the plan's "Game 2026-12-19".
- **Built 2026-12-19 after that game (not deployed, not played):**
  - The recalibration waits for the last phase's picture round (`PhaseFrames.WhenIdle`).
  - Walls no longer block side seams; a wall on the far seam still blocks forward.
  - The cross seam ignores printed lines more than 6 mm past the strong line nearest the camera.
  - Next game: no "IMU recalibration skipped" lines, no forward check that moves the wrong way, and readings
    beside walls acted on. See the plan's "Built 2026-12-19".
- **Played 2026-12-20 on board 16, still with the 12-19 code (the changes above weren't deployed).**
  - Creep ~0 again. 27 recalibrations skipped. One more wrong-way forward nudge (T02 P1 Smashbot), which the
    new detector reads right.
  - Trust 31%, but 77% on readable squares, the same as 12-19: the route ran beside more belts and pits.
  - Camera heading 0.70 / 1.81°, with every robot leaning clockwise (cause unknown).
  - ~~**Drive compensation looks harmful.**~~ *Wrong (a sign error), see the evening game below.* The sideways
    drift between pictures follows `compensation_deg` (slope 0.92, 281 sequences over 4 games). Across turns, the
    camera sees only 0.26x the IMU's heading-error change. The IMU's heading error is mostly not real.
  - `Movement:CompensateDriveHeading` set to `false` in `MRR/appsettings.json` (2026-12-20). See the plan's
    "Game 2026-12-20".
- **Played 2026-12-20 evening on board 16: the 12-19 changes deployed, drive compensation off.**
  - Recalibrations 97, skipped 5 (was 21-27). 27 readings beside walls were acted on, and their nudges landed. No
    wrong-way forward nudges: 40/40 sideways and 36/36 forward checks landed.
  - On frames the correction acts on: sideways 3.7 / 10.8 mm (median / p90), forward 2.5 / 8.0, as good as or
    better than before. The overall sideways numbers rose (4.3 / 13.7, 6 over 20 mm), from frames beside belts
    and pits that the board check blocks.
  - Compensation off made no measurable difference. The 12-20 "harmful" finding had the aiming direction's sign
    reversed. The robots drift the way the camera says they point, 1.3-2.1x that heading's prediction.
  - The IMU's turn-end error is partly real: the camera sees a third to two thirds of it.
  - 41% of frames fail the camera-height check, yet the height is 46 mm on every robot (sd 1.2). Next: read
    sideways from one seam with the height fixed, offline first. See the plan's "Game 2026-12-20 evening".
- **One-seam test, 2026-12-20 (offline, 3,885 frames from 7 games; `tools/movement_review/oneseam/`, `one_seam.py`).**
  - With the height fixed, one seam agrees with the two-seam reading within 1.3 mm at p90 on trusted frames.
  - It is unsafe on rejected frames: the seam it would take is often print inside the column.
  - A fixed-height pair search is safe on plain, flag, start and reboot squares ahead. It would add about 8
    readings a game.
  - 57% of pictures face a belt, where the pairs are ambiguous: that is the limit. Nothing built into the game.
    See the plan's "One-seam test".
- **Belt prototype, 2026-12-20 (offline, same frames; `tools/movement_review/belt_proto.py`).**
  - How it reads: it keeps only the lines with light margins on both sides (seams, not belt print), with the
    height fixed.
  - Guard: the middle of the column it reads must be dark (a belt's black band).
  - Reads 950 of 2,007 belt-ahead pictures (47%; 85% of straight belts along the view, 44% of turns and merges).
    The game acts on 10 of them today.
  - An independent fit of the belt print's profile agrees within 1.6 mm at p90 (420 frames).
  - Big sideways jumps between belt pictures are real movement: the fit sees them too.
  - Found by the guard: 2 of the game's 244 sideways nudges (12-12) centred a robot in the column next to its
    board square.
  - Nudges on belts are untested, because none have been made. See the plan's "Belt prototype".
- **Belt reading built into the game, 2026-12-20, not yet played.**
  - `SeamDetector.Analyze(image, belt: true)` runs whenever a belt is in the square ahead, and is logged
    (new `phase-log.csv` columns, so the log starts a new file).
  - With `GridAlignment:PhaseCorrectionBelts` (true in appsettings.json), the robot is nudged sideways from
    it; heading and forward are not used there.
  - Matches the prototype on 3,878 of 3,885 frames. Costs about 25 ms a frame.
  - Next game: review the "belt side checks" (`game_review.py`). See the plan's "Belt reading in the game".
- **Played 2026-12-22 (board 17, 23 turns): the belt reading works.**
  - 60 belt nudges; 51 of 56 checks within ±30% of what was asked; none the wrong way; median 0.8 mm left over.
  - Belt readings: p90 10.3 mm, against ~15 with nothing correcting them.
  - Trusted sideways: median 2.9 mm, p90 11.0.
  - About 8 nudges a turn, and the capture still fits: max 4.1 s of 7.
  - The guard rejected 2 pictures, both false alarms on turn tiles. See the plan's "Game 2026-12-22".
- **Across prototype, 2026-12-22 (offline, `tools/movement_review/across_proto.py`; not in the game).**
  - When a belt runs across the view, it reads the column seams in the square beyond instead (rows 110-175 mm).
  - Within 2 mm of the two-seam reading: p90 1.3 mm on plain squares, 1.6 mm (both sides) and 2.6 mm (one side)
    on belt frames. The drawn frames look right.
  - It adds 25-140 readings a game, about half of them 5 mm or more; about one more nudge a turn on 12-22.
  - Mostly it is limited by what lies beyond: another belt or the board edge.
  - Robots facing a belt drift sideways about twice as much over the next 2-3 squares as others, so these are
    the pictures worth correcting.
  - Recommended as a fallback for the belt reading. See the plan's "Across prototype".
- **Played 2026-12-28 (board 17, 42 turns, same code): the best game so far.**
  - Sideways median 2.8 mm, p90 9.1; camera yaw p90 1.19°. Steady from turn 1 to 42.
  - 118 belt checks, ratio median 1.01; no nudge went the wrong way (one check misread).
  - Robot body AIM-3A8A8B18 has 15 of 42 over-20 mm readings since 12-12. In turns 41-42 it sat 20-35 mm off
    for 2 turns, "left for the GM", which only reaches the logs.
  - Twitch's body was swapped to AIM-1A5E7918 at turn 41. That body has no camera calibration, but its belt
    nudges worked. See the plan's "Game 2026-12-28".
- **Tile check, 2026-12-28 (offline, `tools/movement_review/tile_check.py`).** It asks whether the square ahead
  in each picture looks like the tile the board says.
  - Matching tile templates is not reliable enough.
  - Comparing the dark share with the night's own pictures of the same tile flagged 11 of 1,054 pictures.
    Of 7 checked by eye, 5 were robots far off inside their square (Hulk 27 mm forward for 3 phases; Twitch
    half a square sideways for T11-T13), and 2 were false alarms.
  - None was in the wrong square.
  - The game's own verdicts (guard rejects, "seams on one side only" repeated, "left for the GM") flagged
    each case. Recommended: show them per robot on the GM screen. See the plan's "Tile check".
- **Played 2026-12-30 (board 17, 21 turns, movement code unchanged): the same level as 12-28.**
  - Sideways median 3.2 mm, p90 9.6; belt checks ratio 1.00; none the wrong way.
  - 6 trusted readings over 20 mm on readable squares were left for the GM. Spinbot (AIM-426E8118) went from
    -21 to -28.5 mm over two turns.
  - AIM-3A8A8B18 was fine this time.
  - A GM warning built from the game's verdicts would fire about every other turn, so it is too noisy.
  - **Next, in order:**
    1. ~~Nudge trusted over-20 readings on readable squares, capped at 20 mm.~~ **Built 2026-12-30, not yet
       played:** `PhaseCorrection.LargeEnabled` (`GridAlignment:PhaseCorrectionLarge`, true in appsettings.json)
       nudges trusted two-seam readings of 20-35 mm by 20 mm; over 35 mm and belt readings are still left for
       the GM. 343 tests pass. **Played 2026-12-30 evening:** 5 capped nudges, moved 18.4-24.5 mm for 20,
       none the wrong way; no robot read over 20 mm twice running. See the plan's "Game 2026-12-30 evening".
    2. ~~The across-belt fallback ("Across prototype").~~ **Built 2026-12-30, not yet played:**
       `PhaseCorrection.FarEnabled` (`GridAlignment:PhaseCorrectionBeltsFar`, true in appsettings.json): when a
       belt is ahead and the belt reading has nothing, nudge sideways from the square beyond. Matches the
       prototype (p99 0.35 mm); would have added about one nudge a turn on 12-28/12-30. 356 tests pass. See the
       plan's "Across-belt fallback". **Not deployed for the 2027-01-01 game** (still the 12-30 18:51 build).
- **Played 2027-01-01 (board 17, 20 turns, the 12-30 evening build): worse.**
  - Sideways median 3.1 mm, p90 12.6 (9.3 on 12-30 evening); camera yaw p90 2.16°; 39% trusted.
  - Turns noisier on every robot and in every hour (raw |p90| 2.3-3.3° against 1.3-2.2°), signed medians
    about 0: more likely physical (batteries, wheels, the table) than code. Battery level isn't logged.
  - Belt readings as good as before (p90 10.2 mm, 62 checks, none the wrong way).
  - Capped nudges: sideways 4 of 4 good (7 of 7 over two games); forward 0 of 2. T10 Hulk: odometry shows it
    moved back 21 mm as asked, but the forward readings before and after were about 20 mm off. T13 Trundlebot
    was really turned 8° after a push, and its forward reading was doubtful.
  - **Next, in order:** deploy the across-belt fallback; ~~cap sideways readings only~~ (built 2027-01-01);
    ~~skip forward nudges when camera yaw is over 3°~~ (built and taken back out 2027-01-01: a replay showed
    the 6 nudges it would have skipped since 12-28 all landed); check batteries, wheels and the
    board before the game, and log battery in `move-log.csv` if turns stay noisy. See the plan's "Game
    2027-01-01" and "Sideways-only cap".
    3. Forward nudges on belt squares when the far seam is readable (Hulk 12-28 T08: 27 mm forward for 3
       phases).
- Turns (trim 0.45/0.75): end error median 0.0° for ±90 and 180, |p90| 1.2-1.4°. Heading at moves median 0.67°, p90 1.9°.

**Align is on by default** since 2026-12-07 (`GridAlignment:PhaseCorrection: true`, also the fallback in `Program.cs` and `PhaseCorrection.Enabled`); the GM menu button still turns it off for a game.

**Next, from this game:** (1) deploy and play with the turn trim; (2) controlled drive-angle test, then keep or drop
compensation and decide on per-robot drift trims; (3) guard the forward reading against printed board graphics.

**Next, in order:**
1. Look into the 106 frames where the C# and prototype forward readings differ (`tools/movement_review/`: run
   `seams/` and `study.py` + `single.py`, compare); fix or accept.
2. Run all tests; commit; `mrrctl deploy game`.
3. Recalibrate every robot **twice** from fresh hand placements (Calibrate on `align.html`), keeping a result only if
   the two agree within ~0.5° (Hulk and Smashbot calibrations were doubtful, 2.6° and 1.4° apart) and the forward
   reference is present.
4. Play with **Align** on. Then read `/home/mrr/images/phase/phase-log.csv`: the "check after nudge" lines (do nudges
   move what they are asked?), forward nudges, and whether sideways/forward errors drop compared with the third game.

**Known so far:** heading within ~2° (90%) with the board reference; sideways median ~5 mm, 90% within ~13 mm, mostly
new each phase (correlation ~0.25 between phases), so sideways-only correction barely changed the distribution; after
a nudge, 73% of robots read under 8 mm next phase vs 62% without (small samples). Players never waited for the
pictures (all phases done before the "Run Phase" tap).

---

**Written 2026-11-28.** The short "where am I, what next" version of
[ROBOT_MOVEMENT_DESIGN.md](ROBOT_MOVEMENT_DESIGN.md), so a session on the Raspberry Pi (next to the robots) can start
in a few minutes. It is draft guidance written by an AI assistant from reading the code. **No robot was run to
write it** — verify against the code and the hardware before building from it.

## Start a session on the Pi with

> Read `documents/ROBOT_MOVEMENT_HANDOFF.md` and `documents/ROBOT_MOVEMENT_DESIGN.md`, then continue from "Next steps".

## Getting these files to the Pi

Both docs are **uncommitted** on the dev machine, and so is the one-line addition to `CLAUDE.md`. The working copy
also has changes that are not part of this plan: `documents/COMPUTER_PLAYER_DESIGN.md`,
`documents/COMPUTER_PLAYER_HANDOFF.md`, and the "30-game arena" text in `CLAUDE.md`'s `COMPUTER_PLAYER_DESIGN` row.
Commit only what you mean to:

```bash
# on the dev machine
git add documents/ROBOT_MOVEMENT_DESIGN.md documents/ROBOT_MOVEMENT_HANDOFF.md CLAUDE.md   # CLAUDE.md carries the unrelated row-63 edit too
git commit -m "Robot movement plan and handoff"
git push

# on the Pi
cd ~/Mega-Robo-Rally-SignalR && git pull
```

No git? Copy just the two `documents/ROBOT_MOVEMENT_*.md` files with `scp`; the `CLAUDE.md` row is only an index entry.

## The problem in four lines

1. Camera alignment only runs from `GET /api/robot/align*`. **The game's move path never calls it.**
2. `RobotConnection.MoveAndWaitAsync` ignores the IMU and odometry: `final_heading = 0`, `preHeading` forced to 0, and
   the `correctionAngle` it computes is discarded. `TurnAndWaitAsync` never reads the heading back.
3. So every move is dead reckoning from wherever the last one ended, and errors pile up across a turn's registers.
4. The camera can't correct *during* a drive (new websocket per frame, about 0.4 s per square). Only the IMU and
   odometry on `ws_status` can.

## The plan in one table

| Phase | What | Status |
|---|---|---|
| 0 | **Measure.** No error data exists. Standalone experiments, then in-game per-command logging | **In progress:** `MRR.Tools.MoveTest` built 2026-11-28, not yet run on a robot |
| 0+ | **Applied 2026-11-28 by owner's decision, before the tape check:** game `drive_speed` 200 → 120 and `turn_rate` 200 → 180 in `RobotConnection.MoveAsync` / `TurnAsync`, from Phase 0 #6 and #7 | built, not deployed or played |
| 1 | IMU heading hold: each turn aims at an absolute heading (`MovePlanner.PlanTurn`); `final_heading` and `turn_to` ruled out by Phase 0 | **played 2026-11-28: heading within ~3° (90%) all game** |
| 2 | Absolute-target moves | **`PlanMove` (bent angles) tried 2026-11-28: odometry missed ~15–25 mm of real sideways error; taken out of the game.** `PlanMoveAlong` (distance only, exact angles) built, to test with `MoveTest along-loop` |
| 3 | Camera correction once per phase from the tile seams (`SeamDetector`, `PhaseFrames`, `PhaseCorrection`, `CameraCalibration`); GM **Align** (off by default), **Calibrate**/**Look** on `align.html`; the per-move two-corner version was removed | **built 2026-11-29; game 2026-11-29 ran it with Align off (measuring only; players never waited); on-board/robot-ahead bug fixed after it, needs a redeploy**; next: redeploy, calibrate each robot twice, a game with **Align** on, review `phase-log.csv` |
| 4 | Streaming `drive_with_vector` control during a drive | only if 1–3 leave a gap |

## Code map

Line numbers drift; search by name.

| Where | What |
|---|---|
| `MRR/Devices/RobotConnection.cs` — `MoveAndWaitAsync`, `TurnAndWaitAsync`, `MoveAsync`, `TurnAsync`, `WaitForStopAsync`, `SendCommandAsync` (`_cmdLock`), `GetCameraImageAsync` | Everything the game sends to a robot's movement |
| `MRR/Players.cs` — `SendRobotCommandAsync` | Dispatches `CommandMoveType` 1 (move) and 2 (turn) to the methods above |
| `MRR/CommandProcess.cs` — `ProcessCommand`, `CommandDeadline` (10 s) | Runs commands in order; gives up on one after 10 s |
| `MRR.Rules/CreateCommands.cs` — `TurnRobot` | Makes moves robot-relative (`ValueB` 1 ahead, 2 right, 3 back, 4 left) |
| `MRR/GridAlignmentAgent.cs` — `AlignAsync`, `PlanMove`, `FindPluses` | Camera alignment; thresholds and scales are constants at the top |
| `MRR/Program.cs` — `/api/robot/alignthis/{robotId}`, `/api/timing` | Manual alignment endpoint; ack and status round-trip stats |
| `MRR.Tools.FirmwareCompare/AimTestClient.cs` | Standalone ws_cmd + ws_status client; the model for the Phase 0 tool |
| `tools/ai_agent/grid_alignment_agent.md`, `.claude/agents/aim-navigation.md`, `.claude/agents/aim-robot-api.md` | Camera notes, IMU recipes (draft), wire format |

## On the Pi

From [PROJECT_STATUS.md](../PROJECT_STATUS.md) as of its last update — confirm each on the Pi.

| | |
|---|---|
| Repo | `~/Mega-Robo-Rally-SignalR` |
| .NET | `~/.dotnet/dotnet` (a user install; not on the system path) |
| Game host | port 5000. The `mrr-*` services were **not installed** on 2026-08-22, so run by hand: `~/.dotnet/dotnet run --project MRR/MRR.csproj`. Check with `command -v mrrctl` |
| Stop a hand-started host | `kill $(ss -ltnp \| grep ':5000' \| sed -E 's/.*pid=([0-9]+).*/\1/')`. **Never `pkill -f`**: it kills your own shell and has corrupted the git database before |
| Alignment images | `/home/mrr/images/align/` (`GridAlignment:ImageDirectory` in `appsettings.json`) |
| Build | `~/.dotnet/dotnet build Mega-Robo-Rally-SignalR.sln` (expect 0 errors, 0 warnings) |
| Robot ids | `alignthis/{id}` takes the game's `RobotID`, not the AIM number. `GET /api/robot/info` lists them |

## Ground rules for a session with real robots

- **Never while a game is running.** Keep the table clear, one robot at a time, a hand near the robot, the lowest
  speed that still moves it on the first try.
- Stop a runaway robot with `drive` speed 0, or `POST /api/execution/abort` if the game host is running.
- **Don't change the game's move or turn code before the Phase 0 numbers are in.** The aim is to know what is wrong first.
- Don't `mrrctl pause` mid-turn.
- Treat numbers in the design doc (3°, 3 mm, 25 mm, 2 iterations) as proposals, not measurements.

## Next steps, in order

### 1. Phase 0a — standalone experiments (no change to the game code)

No existing endpoint reads a robot's live status or sends a raw command (checked in `Program.cs`), and the open
questions are about the firmware, not the game. So build a small console tool, **`MRR.Tools.MoveTest`**, modeled on
`MRR.Tools.FirmwareCompare/AimTestClient.cs` (it already does `program_init`, status poll, wait-until-stopped).
Run it with the **game host stopped**, so the server isn't holding the robot's sockets. Whether an AIM accepts two
controllers at once has not been tested, so don't rely on it.

Put the results in a "Phase 0 results" section of the design doc.

**Built 2026-11-28, never run on a robot.** `MRR.Tools.MoveTest` (in the solution, builds with 0 warnings) has one
experiment per row below except #8 (read `/api/timing` instead) and #9 (not built, on purpose), plus `moves`
(Phase 0 step 2) and `loop` (the 16-move loop). Checked so far: it refuses to start while anything listens on port
5000, and it exits cleanly when the robot can't be reached. The AIM hostnames did not resolve from the Pi on
2026-11-28 (no robot was on); use an IP if that persists.

```bash
~/.dotnet/dotnet run --project MRR.Tools.MoveTest -- --help
~/.dotnet/dotnet run --project MRR.Tools.MoveTest -- --robot 4 status         # no movement; try first
~/.dotnet/dotnet run --project MRR.Tools.MoveTest -- --robot 4 moves --measure
```

Logs go to `~/images/movetest/<host>-<experiment>-<time>.jsonl`, one line per command (pose before/after, ack,
elapsed ms, typed measurements). Moves copy the game's (75 mm per square, speed 200, `final_heading` 0, turn rate
200), except that the tool resets odometry with `set_pose 0,0` where it wants a clean displacement rather than the
game's `set_pose(-target)`. It waits 2 s after `imu_calibrate`, which is a guess. Ctrl+C, or a robot still moving
after 10 s, sends `drive` speed 0.

| # | Question | Experiment | Record |
|---|---|---|---|
| 1 | Does `final_heading` hold a heading? Absolute, relative to what? | Calibrate, turn by hand ~20° off, `drive_for` 150 mm with `final_heading` = 0, then 90, then the current heading | Heading before and after each; whether 0 behaves differently |
| 2 | Which way do `robot_x/y` point after a turn? | `set_pose` 0,0; `turn_for` 90; `drive_for` 75 forward; read the status. Repeat after 180 and 270 | Which axis moved, and its sign |
| 3 | Does `set_pose` accept a heading? | Send `set_pose` with a `heading` or `rotation` field, read the status | Accepted, rejected, or ignored |
| 4 | Is odometry accurate? | 16 × 75 mm drives (out and back) with a tape measure | Odometry vs. tape, per drive and total |
| 5 | Does the heading zero survive moving the robot by hand? | `imu_calibrate`, rotate the robot by hand 90°, read `heading` | The reading; decides how a per-robot zero offset is captured |
| 6 | Is `turn_rate = 200` clamped (docs say max 180)? | `turn_for` 90 at 100 / 180 / 200, timed, with heading read after | Duration and final heading for each |
| 7 | Speed vs. accuracy | `drive_for` 75 mm × 10 at 200 / 120 / 80 mm/s | Mean and spread of the end position and heading error |
| 8 | Real round-trip times | After any game: `curl -s http://127.0.0.1:5000/api/timing` | Ack and status avg/max ms |
| 9 | Does the robot stop by itself if commands stop? | **Only before Phase 4.** Low speed, robot held or blocked, kill the client mid-`drive` | Stops or keeps driving |

### 2. Phase 0b — in-game logging

In `MoveAndWaitAsync` and `TurnAndWaitAsync`, write one JSONL line per command (command, pre/post `robot_x`,
`robot_y`, `heading`, `rotation`, elapsed ms) to a file under the image directory's parent. Same pattern as
`SaveBattery`: off the move's path, never throws. Then play a practice game and a hand-measured loop, and fill in the
error table per move type and robot.

### 3. Pick the first fix from the data

Which of yaw, distance or turn error dominates decides the order of Phases 1–3. If it is turn error, start at
Phase 1; if it is distance and accumulation, start at Phase 2.

## Decisions still open (defaults in the design doc)

Time budget per move; camera alignment in games on by default with a GM off-switch; global constants before
per-robot calibration; the accuracy target.

## When results come in

- Update `tools/ai_agent/grid_alignment_agent.md` and `install/todo.md`: both say the correction loop "has never
  moved a robot", yet the doc records AIM-04 and AIM-07 correction runs from 2026-11-01.
- `install/todo.md` has no item for this plan yet; add one pointing at the design doc.
- Correct any command or number in `.claude/agents/aim-navigation.md` and `aim-robot-api.md` that Phase 0 shows
  to be wrong. Their recipes are drafts that have not been run.

## Not done

Only `MRR.Tools.MoveTest` exists (uncommitted). No game-code changes, no in-game logging (Phase 0b), no tests, no
`todo.md` entry, and nothing run on a robot.
