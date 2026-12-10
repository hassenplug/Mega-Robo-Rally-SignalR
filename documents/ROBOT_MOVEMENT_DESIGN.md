# Robot Movement Accuracy — Plan

**Status (2026-11-29): Phase 0 partly measured on AIM-04 and AIM-07; speed/turn-rate change, Phase 1 heading hold played 2026-11-28 (heading within ~3°); Phase 2 absolute moves tried on the board and taken back out; Phase 3 became "Correction once per phase" (seams, built 2026-11-29, off by default), not yet run on a robot.** The plan was first written from reading the code; Phase 0 and the game review below are measurements on the board.

## The problem

Camera alignment ([grid_alignment_agent.md](../tools/ai_agent/grid_alignment_agent.md)) works some, but it only ever fixes a robot **after** it has stopped, and in a real game it is **never called at all**. Nothing corrects a robot during or between game moves, so small errors pile up over a turn's five registers.

## What the code does today

| Step | Where | What happens |
|---|---|---|
| Card → move | `CreateCommands.TurnRobot` ([MRR.Rules/CreateCommands.cs:877](../MRR.Rules/CreateCommands.cs#L877)) | Moves are **robot-relative** (`ValueB` 1=ahead, 2=right, 3=back, 4=left). The AIM is holonomic, so a robot strafes or reverses without turning. Only `Rotate` commands change its facing. |
| Move | `RobotConnection.MoveAndWaitAsync` ([MRR/Devices/RobotConnection.cs:538](../MRR/Devices/RobotConnection.cs#L538)) | `set_pose` to the *negative* of the expected displacement, then `drive_for` of `squares × 75 mm` (deliberately 1 mm short per square) at 200 mm/s, `final_heading = 0`. Then `WaitForStopAsync` (polls `ws_status` every 50 ms). It then computes `correctionAngle` from `DirToOrigin` and **throws it away**. The odometry check was started and never finished. |
| Heading | same method, line 547 | `preHeading = 0;` with the comment "ignore heading for now, since the robot's odometry is not accurate enough". |
| Turn | `TurnAndWaitAsync` ([:567](../MRR/Devices/RobotConnection.cs#L567)) | `turn_for` of `direction × 90°`, `turn_rate = 200`. The resulting heading is never read back. |
| Camera alignment | `GridAlignmentAgent.AlignAsync` | Called only from `GET /api/robot/align*` ([Program.cs:398](../MRR/Program.cs#L398), [:421](../MRR/Program.cs#L421)). Not from `MoveAndWaitAsync`, `TurnAndWaitAsync` or `CommandProcess`. |

So today each move is dead reckoning from wherever the previous one ended, with the IMU and odometry both ignored.

## Why camera-only "adjust while moving" is the wrong target

- One camera frame costs a **new websocket per frame** ([GetCameraImageAsync](../MRR/Devices/RobotConnection.cs#L810)), a JPEG decode and plus detection. A single square takes about 0.4 s at 200 mm/s. The camera cannot be in a control loop during a drive without a persistent frame stream, and whether `ws_img` streams is still an open question ([todo.md](../install/todo.md) Section "Robot grid alignment").
- When the robot reverses, the front pluses recede out of view. When it strafes they slide sideways. The camera only reliably sees a plus at rest, facing the front line.
- The sensors that *are* readable during motion are the IMU (`heading`, `gyro_rate`) and odometry (`robot_x/y`), both on `ws_status`.

## Approach: three layers, each fixing what the one below can't

| Layer | Sensor | When | Fixes |
|---|---|---|---|
| 1. Heading hold | IMU `heading` | during and after every move and turn | yaw error from turns; the sideways drift a yaw error causes during a drive |
| 2. Absolute-target moves | odometry | every move | undershoot/overshoot, and **stops errors accumulating** across moves |
| 3. Camera anchor | grid pluses | at rest, after a move | odometry drift itself; re-zeroes the pose to the true square center |

The key idea is in layer 2. Right now every move targets "75 mm further than wherever I am". Instead the server should keep each robot's **expected pose** (center of its game square, in mm) and aim every move at the *absolute* center of the destination square. A 2 mm miss on move 1 is then corrected on move 2, not carried forward. The camera (layer 3) re-zeroes odometry when it can see the pluses, so odometry never has to be trusted for long.

## Phases

### Phase 0 — Measure first (no behavior change)

There is no error budget in the repo: no data on how far off a robot ends after a move or a turn, or which kind of error dominates. Building correction without it is guesswork.

1. **Per-command log**: for every move and turn, write one JSONL line with the command, pre/post `robot_x`, `robot_y`, `heading`, `rotation`, and elapsed ms. Server-side only, off the move's path (same pattern as `SaveBattery`).
2. **Scripted test run** per robot, from a standalone console tool (`MRR.Tools.MoveTest`, modeled on `MRR.Tools.FirmwareCompare/AimTestClient.cs`). No existing endpoint reads live robot status or sends raw commands, and the questions below are about firmware, not the game, so the tool runs with the game host stopped and touches no game code. N × each of forward 1, forward 3, back 1, strafe 1, turn ±90, U-turn, then a 16-move loop that should return to the start. Record the hand-measured final error (mm and degrees) next to the log. The experiment table is in [ROBOT_MOVEMENT_HANDOFF.md](ROBOT_MOVEMENT_HANDOFF.md).
3. **Speed sweep**: repeat forward 1 at 200 / 120 / 80 mm/s. Full speed is the likeliest cause of overshoot and yaw wobble, and slowing down is the cheapest fix if the time cost is acceptable.
4. **Close the open questions below** with short experiments.

**Output:** a table of error per move type per robot, and which of yaw, distance or turn error dominates. Phase 1–3 priorities follow from it.

### Phase 1 — Heading hold (layer 1)

**Built 2026-11-28, not yet played:** `RobotConnection.TurnAndWaitAsync` reads the IMU heading before each turn and
sends `turn_for` (nominal turn + gap to the heading the robot should have), via `PlanHeadingTurn` (tests in
`MRR.Tests/HeadingTurnTests.cs`). The reference is taken at the robot's first turn on a connection and re-taken
whenever the gap is over 10° (taken to mean the robot was moved by hand). This replaces items 1–3 below: Phase 0
showed `final_heading` is ignored (#1) and `turn_to` can't refine sub-2° errors (turn_to row), while absolute
`turn_for` stops build-up at no extra time (abs-turn row). Not done: correcting heading after drives (they add
≤1.4° each; the next turn takes it out), and a reference tied to the board instead of the first turn.

1. Keep a **target heading** per robot: its game facing × 90 + a per-robot zero offset captured once, when the robot is placed on its start square.
2. After each `turn_for`, read `heading`. If the error is more than about 2°, send `turn_to` (the correction in [aim-navigation.md](../.claude/agents/aim-navigation.md) §5). One 1° yaw error on a 3-square drive is about 4 mm sideways, and turn error otherwise carries into every later move.
3. Give `drive_for` a real `final_heading` instead of 0. `0` means "don't correct", so a target of exactly 0° needs a workaround; settle it in Phase 0.

**Done when:** over the 16-move loop, heading error at the end is within 3° (a proposed target; confirm it).

### Phase 2 — Absolute-target moves (layer 2)

**Tried 2026-11-28 and taken back out of the game.** `MovePlanner.PlanMove` (in `MRR.Contracts`, still there with
tests) aimed every move at the destination square's center, bending the drive angle to take out sideways error. On
AIM-07's 16-move loop (`MoveTest abs-loop`, speed 120, turn rate 180) odometry said it ended 1.0 mm right and
0.4 mm short, but photos showed it **~15–25 mm right, on the edge of the square** (estimated from a photo). The
plain loop at exact angles (`MoveTest loop`, same speeds) ended on the mark, with odometry saying 2.4 mm right,
2.0 mm short. Likely cause: drives at in-between angles (2.3°, 177°, 88.3° …) move by wheel slip, which odometry
does not see, so the correction chased readings that were wrong. One run each. During the abs-loop, moves also
overshot by +1 rising to +5 mm (battery 66%). `MoveAndWaitAsync` is back to the committed version (75 mm per square,
`set_pose` per move); turns still use Phase 1 via `MovePlanner.PlanTurn`.

**Next candidate, not yet run on a robot:** `MovePlanner.PlanMoveAlong`: correct only along the move, always at the
exact 0/90/180/270 angle, at 76.2 mm per square; sideways gaps wait for a move along that axis. Test with
`MoveTest along-loop` and a photo before it goes into the game. **First runs 2026-11-28, AIM-07, 4 loops (battery
63→61%):** odometry put the end 1.4–7.3 mm behind the start (the last move along that axis overshoots and nothing
after it corrects that axis), within 3.5 mm sideways, heading within 1.2°. Moves overshot 1.4–2.8 mm on average
per loop (max 5.1) by odometry, more than the 0.3 mm in #7. No tape measurements were typed. **Photos from behind** (after runs 2, 3, 4, plus one of
the centered start before run 3) show the robot visibly off the start disc sideways each time, roughly 10–20 mm
by eye, and not always the same way: left after run 2, right after run 3, left after run 4. Odometry reported
0.1 mm, 1.9 mm left and 3.5 mm left, so it missed these sideways errors even at exact drive angles. `PlanMoveAlong`
never changes sideways motion, so this is probably the robot's own sideways error (heading wobble while driving,
the center shifting in turns), not the correction. A fair comparison needs repeated plain `loop` runs; the one
plain run so far ended on the mark. **Not put into the game.** Lesson: **odometry is not trustworthy enough to
correct a few mm sideways**; that is the camera's job (Phase 3).

1. Fix the odometry frame, which `preHeading = 0` currently papers over (see unknown 2).
2. Track expected pose per robot. Set the `drive_for` distance to the *remaining* distance to the destination square's center, not `squares × 75`. Drop the "1 mm short" hack once the stop is accurate.
3. After the stop, if the residual is more than about 3 mm and less than about 30 mm, send one short corrective `drive_for` in the robot's frame. Anything larger is logged and left alone, since it probably means a push or a stall.
4. **Moves over several squares:** try splitting into one-square legs with a status check between them (uses only commands already proven on the board). Keep it only if Phase 0 shows long moves drift more than short ones.

### Phase 3 — Camera anchor in the game path (layer 3)

**Replaced 2026-11-29 by "Correction once per phase" (below): the seams, not the two corners, and once per
phase, not after every move.** The first version (2026-11-28) gave the two-corner detector a local dark threshold
and a perspective check (`IsPlausible`, still used by manual alignment) and added `AlignAfterMoves`, a bounded
alignment after every game move. The game review showed that detector can read only 9% of game positions, at
1–2 s of camera time per check, so `AlignAfterMoves` was removed before it was ever switched on. The list below is
the original plan, kept for the record.

Only after Phases 1–2, since they decide how much is left for the camera to fix.

1. Call a **bounded** `AlignAsync` (at most 2 iterations) at the end of a move, when the robot is facing a front line it can see. Skip for reverse moves and whenever `!Found`; that is already non-fatal.
2. **Sanity bound:** ignore a correction larger than about 25 mm or 10°. A false detection must never yank a robot across the square.
3. On a successful alignment, `set_pose` to the square center, which resets odometry drift.
4. Measure the added time per move on the Pi 4 *before* switching it on for games. Offer a GM setting to turn it off.
5. Prerequisites already in [todo.md](../install/todo.md): re-measure `TargetPlusHeightNorm` from a hand-centered robot, tune `LateralScaleMm` / `ForwardScaleMm`, and settle `ws_img` streaming. Per-robot camera offsets may be needed.

### Phase 4 — True in-motion control (only if Phases 1–3 leave a gap)

Stream `drive_with_vector` (`x`, `t`, `r`) at 10–20 Hz with a small controller: `r` from heading error, `x` from cross-track error, `t` ramping down to the target. This is the only way to correct *during* a drive, and it is the riskiest: the vector units are undocumented here, `SendCommandAsync` serializes every command behind `_cmdLock` (and the LED effects and flash loop share it), and a dropped link mid-drive could leave the robot driving. Don't start it until Phase 0 shows the remaining error is mid-leg slip that one-square legs don't catch. It would need a watchdog that sends `drive` speed 0 in a `finally`, a hard time limit, and effects paused during the move.

## What could not be verified (answer in Phase 0)

1. **Is `final_heading` absolute, and relative to what?** The docs say "absolute heading, 0 = don't correct". Does the robot actually hold or correct it?
2. **Which way do `robot_x` / `robot_y` point after the robot turns?** They look like a fixed world frame set by `set_pose` and the IMU zero, not the robot's current facing. If so, the `set_pose(-newX, -newY)` target in `MoveAndWaitAsync` is only right while heading is 0, which would explain the "ignore heading" comment. Does `set_pose` take a heading? The documented fields are only `x`, `y`.
3. **How accurate is odometry** over one square and over a 16-move loop (wheel slip on this surface)?
4. **Does a heading zero survive** `imu_calibrate` at connect (done in `ConnectAsync`) if the robot is later moved by hand onto its start square? This decides how the per-robot zero offset is captured.
5. **`turn_rate = 200`** is above the 180 deg/s maximum in [aim-robot-api.md](../.claude/agents/aim-robot-api.md). Is it clamped silently? The same file calls speed "mm/s" while `GridAlignmentAgent` calls its `NudgeSpeed = 50` "percent"; one of them is wrong.
6. **Round-trip times:** `CommandTiming` already records ack and status times for the GM Timing panel. Read them from a real game before choosing any control-loop rate.
7. **Does the robot stop by itself** if commands stop arriving mid-drive? Required before Phase 4.
8. **Housekeeping:** [grid_alignment_agent.md](../tools/ai_agent/grid_alignment_agent.md) and [todo.md](../install/todo.md) say the correction loop "has never moved a robot", but the same doc records measured AIM-04 and AIM-07 correction runs from 2026-11-01. Reconcile before relying on either.

## Phase 0 results

Measured with `MRR.Tools.MoveTest` on the board. Logs in `~/images/movetest/` on the Pi. One robot and one run each
so far: treat these as first readings, not error rates.

| # | Date, robot | Result |
|---|---|---|
| 3 | 2026-11-28, AIM-07 | **`set_pose` does not take a heading.** `heading`, `rotation` and `theta` fields are all acked `complete` and silently ignored (heading stayed 0.0). A per-robot heading zero must be an offset kept by the server. |
| 2 | 2026-11-28, AIM-07 | **`robot_x/y` are a fixed world frame**, not robot-relative: `+y` = the facing at `set_pose`, `+x` = its right. Forward 75 mm after turning 0/90/180/270 read `y +76`, `x +82`, `y −77`, `x −79`. So `MoveAndWaitAsync`'s target math is only right at heading 0 (unknown 2). Same run: odometry read 74–82 mm per 75 mm command (sideways-facing legs 79–82, forward/back legs 74–77, but #7 shows forward legs at speed 200 also reach 82, so this is probably speed-200 scatter, not a direction effect; not yet checked against tape); turns ended within ~1.5° (90→89.6, 180→181.5, 270→271.2); turns shift the robot's center up to ~5 mm in odometry; ≤1.5 mm sideways and ≤1.4° heading change per drive. After 16 commands (out-and-back pairs plus turns) the heading read −0.6° and the robot was back on its start mark by eye. Times: 0.73–0.82 s per square; 1.1 / 1.6 / 2.2 s for 90 / 180 / 270° turns, with ~300 ms ping to the robot. |

| 6 | 2026-11-28, AIM-07, 5 reps (10 turns per rate) | `turn_for` ±90, overshoot past 90° by IMU heading (mean ± sd, range) and time: rate 100 → **1.6 ± 0.6°** (0.9–2.8), 1.51 s; rate 180 → **0.5 ± 0.35°** (0.0–1.0), 1.17 s; rate 200 (the game's) → **0.8 ± 0.4°** (0.2–1.2), 1.17 s. **Turns overshoot, never undershoot** (one of 30 was 0.0°), and the same in both directions, so right turns in a row add up (4 × 0.8° ≈ 3°). **The turn speed is very likely capped at 180:** 180 and 200 take the same time to within 4 ms on average (but see AIM-04 below: 200 still overshoots more than 180). Slower turns are *less* accurate. Odometry moved ≤1.3 mm per turn. A 1-rep run just before gave the same picture. These are IMU readings; whether the IMU's 90° is a true 90° is not checked. |
| 1 | 2026-11-28, AIM-07, `turn_speed` 0 (as the game sends) | **`final_heading` did nothing.** Robot twisted ~22° by hand, then `drive_for` 150 mm: with `final_heading` 0 it ended at 21.7°, with 90 at 22.3° (did not turn), with 23 at 22.4°. Heading held within 0.7° through each drive by itself. Each drive went 155 mm along 22.4° in the world frame, so `drive_for` angle 0 is "the way the robot faces" and odometry stays world-frame (confirms #2). Re-run with `turn_speed` 45, speed 120, robot twisted ~31°: **still no effect**. `final_heading` 0 → 31.4°, 90 → 31.6°, 33 → 31.4°, and no spin during the drive either. So **`final_heading` (and `turn_speed`) appear to be ignored by this firmware**; Phase 1 must correct heading with a separate `turn_to` (or `turn_for`) after turns. Same run, speed 120: 150 mm drives went 151.8 mm, vs 155 at 200 (fits #7). |
| turn_to | 2026-11-28, AIM-07 (battery 73%), 16 × `turn_for` ±90 at rate 180, each followed by `turn_to` the exact target at rate 45 | **`turn_to` does not refine a sub-2° error.** It has a dead band of about 0.5°: at errors ≤0.51° it did nothing (≈85 ms). At 0.52–1.6° it always moved, but by a roughly fixed 1–2.7° whatever the error, usually overshooting to the other side (e.g. +1.1 → −1.4, −0.6 → +1.9). Mean \|error\| was 0.58° after the turns and 0.64° after the corrections; on the turns it actually moved, 0.94° → 1.06°. Each correction that moves costs ~0.3 s. What does work: it took the short way across 0°/360°, and because each correction targets an absolute heading, error did **not** build up over 4 right turns in a row (stayed within ±1.9°). Untested alternatives: `turn_to` at a much lower rate, or making each `turn_for` angle = target − current heading (absolute turns at no extra command). |
| abs-turn | 2026-11-28, AIM-07 (battery 72%), 16 turns at rate 180 | Each `turn_for` angle = target − current IMU heading, to 0.1° (sent 88.2 … 91.5). Fractional angles were acked and the turns tracked them (e.g. −88.2 → −87.7, −87.7 → −87.6), but whether the firmware rounds to whole degrees can't be told at this noise level. Final error vs target: mean \|error\| **0.72°**, max 2.1°, **no build-up** over 4 turns in a row, and no extra command or time. That is about the same as `turn_to` (0.64°, max 1.9°) without its ~0.3 s. Per-turn scatter was larger than in #6 (±1°, some undershoots, mean overshoot only 0.36°), possibly the lower battery or chance. **Takeaway: either method stops heading error accumulating; neither gets a single turn better than about ±1–2°.** Absolute `turn_for` is the cheaper Phase 1 design. |
| 5 | 2026-11-28, AIM-07 | **The heading zero survives being moved by hand, including being lifted.** After `imu_calibrate` (0.0): slid by hand ~90° clockwise → 91.0 (within hand accuracy); lifted, turned back and set down → 0.1, about 35 s after calibrating. Odometry moved ≤0.5 mm through all of it, so **odometry does not follow hand moves**: `set_pose` is still needed after a robot is placed. Consequence for Phase 1: calibrate once at connect as now, and capture each robot's zero offset (IMU heading − game facing × 90) when it is on its start square, e.g. at Verify positions (state 3). |
| 6 | 2026-11-28, AIM-04, 5 reps | rate 100 → **0.2 ± 0.4°** (−0.4 to 0.7), 1.36 s; 180 → **0.35 ± 0.5°** (−0.5 to 0.9), 1.11 s; 200 → **0.7 ± 0.3°** (0.4 to 1.2), 1.10 s. Same both directions; odometry moved ≤0.9 mm per turn. **Across both robots:** rate 200 overshoots ~0.75° on both, with no undershoot. 180 overshoots less on both (0.5 and 0.35°) for the same time, so **the 200 is not simply ignored** (a pure cap at 180 would give the same overshoot); switching the game to 180 looks like a free improvement. Rate 100 differs by robot (AIM-07 1.6°, AIM-04 0.2°), so slow turns are not a reliable fix. |

| 7 | 2026-11-28, AIM-07, 10 drives per speed | `drive_for` 75 mm, alternating forward/back, odometry distance (mean ± sd, range) and time: speed 200 (the game's) → **78.3 ± 2.1 mm** (75.5–82.1), 0.79 s; 120 → **75.5 ± 1.2** (73.5–77.2), 0.94 s; 80 → **75.2 ± 0.8** (73.8–76.4), 1.22 s. **At 200 the robot overshoots ~3 mm with the most scatter; at 120 both mostly go away for +0.15 s per square.** No forward/back difference at any speed. Sideways drift ≤1.7 mm and heading change ≤1.3° per drive at every speed, so speed doesn't affect yaw. Odometry only: if the wheels slip, real overshoot is larger than this, so confirm with tape (`odometry --speed 200` vs `--speed 120`) before changing the game. |
| 7 | 2026-11-28, AIM-04 (battery 100%; AIM-07 was 83%), 10 drives per speed | speed 200 → **76.3 ± 1.9 mm** (73.8–79.7), 0.76 s; 120 → **75.3 ± 1.1** (74.2–76.9), 0.93 s; 80 → **75.2 ± 0.7** (73.8–76.2), 1.21 s. **At 200 the two robots differ** (overshoot 1.3 vs 3.3 mm, scatter about the same); **at 120 and 80 they match** to 0.2 mm. So a slower speed would also make robots behave alike, without per-robot distance constants. AIM-04 drifted less sideways (≤0.6 mm) than AIM-07 (≤1.7 mm); heading change ≤1.0° per drive. |

**Applied 2026-11-28 (owner's decision, before a tape check):** the game's `drive_speed` is now 120 (was 200) and
`turn_rate` 180 (was 200), in `RobotConnection.MoveAsync` and `TurnAsync`. If the tape check later shows the odometry
misleads, revisit both.

## Game review, 2026-11-28 (24 turns, 6 robots)

The first game with drive speed 120, turn rate 180 and Phase 1 heading hold; camera alignment was off. `PhaseFrames`
saved one frame per robot at the end of every phase: 700 frames in `/home/mrr/images/phase/` (20 missing: all six
robots at T15 P3, T16 P3 and T17 P4, plus 2 single frames; cause unknown). The server log is gone: the Pi rebooted
afterwards and Raspberry Pi OS keeps the journal in RAM only
(`/usr/lib/systemd/journald.conf.d/40-rpi-volatile-storage.conf`, `Storage=volatile`; no syslog daemon). The
analysis used scratch scripts that are not in the repo, so the numbers below are the record.

**What the camera can see in a real game** (all 700 frames):

| | Frames |
|---|---|
| Two-corner detector (`FindPluses` + `IsPlausible`) usable | 61 (9%) |
| Seam prototype, heading **and** sideways trustworthy (both seams of the robot's column found, implied camera height 38–53 mm) | 324 (46%) |
| Seam prototype, vanishing point with seams on both sides but camera height off (heading probably right, sideways not; not validated) | 222 (32%) |
| No vanishing point, or seams on one side only: mostly another robot or the rail right in front, a dark frame, or off the board | 154 (22%) |

The corners fail because the board is busy (gears, conveyors, flags and pits print dark shapes where the detector
looks), another robot is often one square ahead, and robots on the edge face the rail. The tile seams are still
visible in most frames: the tiles are separate pieces with dark gaps. The seam prototype finds the thin dark lines
running away from the robot (a Hough transform), fits their vanishing point (heading, same scale as
`GridAlignmentAgent`), and takes sideways position from the slopes of the two seams bounding the robot's column:
`s = -38.1 (b_L + b_R) / (b_R - b_L)` mm. On the 61 frames both methods could read, the headings agreed within 0.05°
(median) and 0.4° (90%).

**Where the robots ended up** (seam prototype, 313 frames after dropping runs where a robot did not move, such as
Trundlebot set aside off the board in turn 23):

| | Median | 90% within | Worst |
|---|---|---|---|
| Heading | 1.2° | 3.1° | 4.8° |
| Sideways | 4.1 mm | 12.4 mm | 29 mm |
| Forward/back (two-corner detector only, 61 frames, against the uncalibrated `TargetPlusHeightNorm`) | 3.7 mm | 8.8 mm | 11.9 mm |

- No growth within a turn (phases 1–5 alike) and little over the game: sideways 90% figure ~10–12 mm in every
  quarter of the game; heading median 0.9° in turns 1–6, 1.7° in turns 19–24.
- 14% of end-of-phase positions were more than 10 mm off sideways, 3% more than a quarter square (19 mm). The three
  largest that were checked by eye (Hulk T14 P3 +29 mm, Twitch T06 P1 −24 mm, Spinbot T18 P3 −20 mm) look real.
- Trundlebot read −2.4°, −1.4°, −2.7° and −1.8° in the four quarters of the game, while the other robots averaged
  near 0: a fixed offset, from its camera mount or its start placement. It needs a per-robot calibration with a
  hand-squared robot.
- The seam geometry implies a camera height of ~47 mm and gives about 1.4× the millimetres of the corner method's
  `LateralScaleMm` = 95 (median of 31 frames). That scale was measured from commanded 2–4 mm nudges, which probably
  overshoot (as `turn_to`'s small steps do), so its mm readings are low even if its commands work.
- Picture cost: within a phase the last robot's frame was saved a median 1.3 s (at most 2.3 s) after the first; a
  phase took ~20 s.
- Forward/back from the cross seams did not work in the prototype (it picked print stripes and the board's far
  edge); not usable yet.

**How to navigate, from this game:**

1. Keep drive speed 120, turn rate 180 and Phase 1: heading stayed within ~3° all game, with no build-up.
2. Don't switch on **Align** after every move: the two-corner detector can act on ~9% of positions, and each check
   costs 1–2 s of camera time.
3. Correct sideways **once per phase**, from the picture `PhaseFrames` already takes while every robot is stopped:
   nudge only robots more than ~8 mm off with a trustworthy measurement, straight sideways (90°/270°), all robots in
   parallel. This targets the 14% that end more than 10 mm off.
4. Port the seam method to C# in place of the two-corner detector, with these frames as a regression set. Its
   vanishing point can also re-anchor the Phase 1 heading to the board once each robot's camera offset is calibrated.
5. Leave forward/back to distance control until a cross-seam measurement works.

Items 3 and 4 were built on 2026-11-29: see "Correction once per phase" below.

## Correction once per phase (built 2026-11-29; played with Align on 2026-12-06)

Built from the game review's recommendations 3 and 4. **Off by default:** GM menu **Align**,
`GET /api/settings/phase-correction?enabled=true`, or `GridAlignment:PhaseCorrection` in `appsettings.json`.

- **Measuring: `SeamDetector`** (`MRR/SeamDetector.cs`): C# port of the review's seam prototype, plus two fixes
  found while porting. The prototype's readings were fragile: under ±1 gray level of noise, 37 of its 324 trusted
  readings lost trust and 51 of the rest moved more than 2 mm (14 by more than 5). Each line is now refitted to its
  own seam pixels, and the frame is analyzed twice with the 2×2 averaging grid shifted by one pixel; it is trusted
  only if both agree within 2.5 mm and 0.5°. Then 1 of 242 readings moved more than 2 mm under noise, none by 5;
  275 of 700 game frames are trusted. The port matches that prototype on 273 of its 275 trusted frames, within
  0.08° and 0.9 mm. About 0.2 s per frame on the Pi. In a by-eye check of 24 trusted frames the two-corner method
  couldn't read, 1 was wrong (another robot directly ahead, with the rail), 2 were doubtful and judged right on
  closer look.
- **When:** `PhaseFrames` takes one frame per connected robot with every robot stopped: for the end of phase N−1
  during phase N's "Run Phase" prompt (so players don't wait), finished before phase N's first move; for the turn's
  last phase in the background while players program, finished before the next turn's first move. At most ~7 s.
- **What: `PhaseCorrection.PlanFor`** (`MRR/Devices/PhaseCorrection.cs`): nothing unless the reading is trusted, the
  robot is on the board and no robot stands in the square it faces. Then, after subtracting the robot's camera
  offset: sideways under 8 mm, left alone (80% of game positions); 8–20 mm, one straight sideways nudge of 80% of
  the reading at speed 50, stopped after 2 s at most (20%); over 20 mm, logged and left for the GM (2%, where a
  misread would do the most harm). A calibrated robot also gets its heading-hold reference set to the heading the
  board says it should have: no motion now, its next turn takes the error out.
- **Calibration: `CameraCalibration`** (`MRR/Devices/CameraCalibration.cs`): place a robot by hand squarely in the
  middle of a plain tile, press **Calibrate** on `align.html` (`GET /api/robot/calibrate/{robotId}`): three frames,
  at least two trusted and agreeing, averaged, refused if more than 6° or 15 mm off. Stored by hostname in
  `/home/mrr/images/camera-calibration.json` (outside the deployed app); `GET /api/robot/calibration` lists them.
  Without a calibration, sideways is still corrected (camera mounts read within ~2 mm of each other in the game) but
  heading is not, since a turned camera mount would steer the robot crooked.
- **Record:** every robot, every phase: a line in `/home/mrr/images/phase/phase-log.csv` (reading, offset, plan,
  what was done) and a `[phase fix]` line in the server log; the frame itself while `CapturePhaseFrames` is on.
- **Look** on `align.html` now shows the seam reading, the camera offset and what the correction would do, with the
  seams drawn in cyan on the image.
- **Tests:** `SeamDetectorTests` (11 game frames in `MRR.Tests/TestData/seams/`), `PhaseCorrectionTests`,
  `CameraCalibrationTests`.

### Second game, 2026-11-29 (17 turns, Align off)

All six cameras were calibrated, but **Align stayed off**, so nothing was corrected: every log line says
"measured only". It is a second baseline, and a test of everything except the nudges.

- **A bug, fixed after the game:** `PhaseFrames` took each robot's position and status from `DataService.AllPlayers`,
  which since the ALLPLAYERS removal holds only connections (every position −1,−1, every status Unknown). So
  "another robot directly ahead" was never true (0 of 540) and "on the board" always was: with Align on, a robot
  set aside off the board would have been nudged. Positions and status now come from
  `DataService.GetPlayerStatesFromDB()`, read once per phase; a robot without a row counts as off the board. Same
  fix in the Look preview. The deployed build of 2026-11-29 09:54 still has the bug: **redeploy before turning
  Align on.**
- **Players never waited for the pictures:** in all 67 phases with a "Run Phase" prompt, the frames were done before
  the tap, a median 9.6 s before. Capture took 1.7 s median per phase (90% within 2.5 s, max 3.4 s); the slowest
  camera sets it (four robots answer in ~0.5 s, two often take ~1.6 s). No analysis errors.
- **Main game (after the last calibrations, 504 readings), trusted 49%:**

  | | Median | 90% within | Worst |
  |---|---|---|---|
  | Sideways, calibrated | 5.0 mm | 14.0 mm | 28 mm |
  | Heading, raw | 1.4° | 2.7° | 4.3° |
  | Heading, calibrated | 0.7° | 2.2° | 3.6° |

  Sideways is the same as the first game and does not grow over the game (90% figure 13, 16, 11 mm by thirds). The
  correction would have acted on 24% of readings (8–20 mm) and left 3% (over 20 mm) for the GM. Hammerbot (on base
  AIM-12598D18) averaged −1.9° and +6 mm calibrated all game: a steady bias of that robot.
- **Calibration repeatability:** the same placement gives the same numbers, but re-placing by hand moved them:
  Twitch, Twonky, Spinbot, Hammerbot's base within 0.5° (sideways 1.4–5.1 mm); Smashbot 1.4° and 6.9 mm over five
  placements; Hulk 2.6° over two. A heading offset that is 2° wrong would steer that robot 2° crooked every turn, so
  calibrate each robot twice from fresh placements and keep it only if the two agree within ~0.5°.

### Third game, 2026-12-06 (12 turns, Align on from turn 3 phase 4)

**Played on the 2026-11-29 09:54 build, without the on-board/robot-ahead fix** (committed in `9f5cf7f`, not
deployed). All 29 nudged frames were checked by eye: none was off the board; one had another robot directly ahead
(Hulk T10 P4, nudged 8 mm), which the fixed build would have skipped.

- **What it did:** 29 sideways nudges of 6–15 mm on all six robots and 134 heading-reference updates; none stopped at
  the time limit or started too late. Players never waited: all 39 phases with a prompt were done before the tap
  (median 0.6 s per phase without a nudge, 1.2 s with one, max 2.3 s).
- **Sideways, overall: hardly changed** (trusted readings, calibrated, taken before each phase's own nudge):

  | | Median | 90% within | 8 mm or more | Heading, 90% within |
  |---|---|---|---|---|
  | Game 2, no correction | 5.0 mm | 14.0 mm | 28% | 2.2° |
  | This game before Align (T1–T3P3) | 4.6 mm | 11.9 mm | 33% | 3.3° |
  | This game, Align on | 5.0 mm | 13.4 mm | 25% | 2.0° |
  | ... turns 6–12 | 4.7 mm | 12.9 mm | 22% | 1.6° |

- **Why: most sideways error is new each phase.** Without correction, a robot's sideways reading correlates only
  0.24 (game 2) to 0.31 (this game before Align) with its reading one phase later; turns also swap forward/back
  error (never corrected) into sideways error. Correcting the last phase's error can only remove the part that
  carries over.
- **The nudged robots did end closer:** after an 8–20 mm reading, the next phase's reading was under 8 mm in 73% of
  22 nudged cases against 62% of 39 cases in game 2 without correction (median next reading 5.1 vs 6.2 mm). Small
  samples: suggestive, not proven. Hulk read left three phases running despite nudges (−12.8, −16.9, −12.1 mm), and
  Smashbot swung +13 → −14 mm across two nudges with a robot alongside both times.
- **Heading looks better** with the board reference: 90% within 1.6–2.0° against 2.2–3.3° without.

**Not known yet:** whether the nudges move what they are asked (no frame is taken after a nudge, only at the end of
the next phase, after that phase's moves). Deploy the fixed build before the next game.

### Forward/back and a check after each nudge (built 2026-12-06, not deployed, not run on a robot)

Built after the third game, because most sideways error is new each phase and turns move uncorrected forward/back
error into sideways error. **Uncommitted** at the time of writing; analysis scripts in
[tools/movement_review/](../tools/movement_review/README.md).

- **What the camera can see:** pairs of cross seams one square apart give each camera's focal length with no lens
  constant: 405–413 px at 640×480 on all six cameras. With the camera ~46 mm up, the bottom of the frame is ~48 mm
  ahead, so **the robot's own front edge is never in view**: the first cross seam it sees is the far edge of the
  square ahead, a median 103 mm away (80% of frames 96–114 mm, per camera 101–105 mm). The two-corner detector's
  "front corners" are that same seam (it matched within 4.4 px on 90% of 206 frames both read; 1 px ≈ 0.6 mm).
- **Measuring: `SeamAnalysis.AheadMm` / `CrossSeamY`** (`SeamDetector.WithCrossSeam`): on trusted readings only,
  rows inside the robot's column (between its two column seams, 12% inset) where a thin flat dark line runs across
  at least 55% of the width (tilts ±0.06 tried); the strong row nearest where a seam 105 mm ahead would be, within
  35%, gives `AheadMm = 408 × camera height / (row − horizon)`. Prototype: found on 725 of 736 trusted frames. The C#
  port differs from the prototype by a median 1.3 mm (90% within 3.3 mm), but by more than 3 mm on 106 of 725
  frames: **not yet looked into.**
- **Correcting: `PhaseCorrection`** now also plans `ForwardNudgeMm` (positive = forward) from `AheadMm` minus the
  robot's calibrated `AheadMm`, with the sideways rules (under 8 mm none, 8–20 mm 80% of it, over 20 left for the
  GM). **Only for robots calibrated since this change** (`CameraCalibration.Offset.AheadMm`; older calibration
  files load without it, and then forward is not corrected). `PhaseFrames` drives sideways first, then forward/back,
  each straight (`RobotConnection.NudgeAsync`), each only if it can start by 4.0 s / 4.5 s.
- **Checking:** after a nudge that stopped by itself, one more frame (started by 4.8 s, 1.5 s camera limit, so it
  ends inside the 7 s wait) is logged as its own `phase-log.csv` line, "check after nudge: sideways b -> a mm, moved
  m mm (asked n); ahead ...". This shows how far nudges really move.
- **Log:** `phase-log.csv` gained `ahead_mm`, `offset_ahead_mm`, `forward_nudge_mm`; the first write with the new
  columns renames an older file to `phase-log-until-<time>.csv`.
- **Look / Calibrate** on `align.html` show the cross-seam distance and the calibrated forward reference; Look's
  image draws the cross seam in magenta. Calibrate keeps the forward reference only if at least two frames found the
  cross seam within 3 mm of each other.
- **Tests:** forward cases added to `PhaseCorrectionTests` and `CameraCalibrationTests` (41 pass in the seam,
  correction and calibration classes); the full suite was not re-run after the last change.

## Decisions for the owner (defaults in bold)

- **Time budget per move.** How many extra seconds per register are acceptable for correction? Default: measure in Phase 0, then decide. `CommandProcess` gives up on a command after 10 s.
- **Camera in games:** **on by default with a GM off-switch**, or only on demand?
- **Per-robot calibration** (mm per square, heading zero, camera offset): **start with global constants**; add per-robot values (appsettings by hostname, or a `RobotBases` column through the `mrr-database` agent) only if Phase 0 shows robots differ.
- **Accuracy target.** The numbers in this plan (3°, 3 mm, 25 mm) are proposals, not requirements.

## Files this will touch

`MRR/Devices/RobotConnection.cs` (move/turn methods, the log), `MRR/Players.cs` (expected pose / target heading), `MRR/GridAlignmentAgent.cs` (bounded call, sanity bound), a new `MRR.Tools.MoveTest` project (Phase 0), and tests in `MRR.Tests/`. No database changes in Phases 0–3 unless per-robot calibration is chosen.
