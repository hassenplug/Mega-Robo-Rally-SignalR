# Board-aware alignment: plan

**Status: plan only (2026-12-11). Nothing built.** Follows [ROBOT_MOVEMENT_DESIGN.md](ROBOT_MOVEMENT_DESIGN.md)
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

### 2. Quick win: don't trust readings across belts and pits

This can ship right after step 1 and doesn't depend on the rest.

- For each tile type and side, work out from the tile pictures whether its edge is light or dark. That is
  the average brightness in a band along each edge, so new tile types are covered without a hand-written
  table.
- A seam can be read only where at least one side of it is light.
- Use a reading only if the seams it came from are readable: the cross seam at the far edge of the
  square ahead for forward, and the column seams for sideways.

**Check offline on the step 1 games:** how many readings this drops, and whether it drops the known
misreads.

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
