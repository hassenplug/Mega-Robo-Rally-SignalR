# Board editor "Extend belt" mode — handoff

Written for: the next developer or Claude session picking up the board editor.

## Status 2026-12-11

**Built and committed (`52f2280`, "new board editor"); browser-tested against a stubbed API (52 checks pass); not yet
tried in the real editor against the real database, and no board has been saved with it.**

The request: in the board editor, a mode (with an off toggle) that extends the current conveyor belt, regular or express,
to each clicked square; adds turns to the previous belt square when the direction changes; and puts the correct merging
belt where two belts come together.

All code is in [MRR.Config/wwwroot/board-editor.html](../MRR.Config/wwwroot/board-editor.html), section
`// ── Extend belt ──`. No server, database, or API change. Nothing else was touched.

## How it behaves

Top bar: a **Regular belt / Express belt** selector, an **Extend belt** toggle button, an **End belt** button (shown while
a belt is in progress) and a message line.

| Action | Result |
|---|---|
| Click a blank square (mode on, no belt in progress) | Starts a belt of the selected kind, pointing Up |
| Click an existing belt | Continues it; the selector switches to that belt's kind. Extending changes its direction if you click another way |
| Click a square in line with the end | Fills every square between, all pointing that way |
| Click a square not in line | L-shaped route: straight on first if the target is ahead of the belt's heading, otherwise turn first |
| Direction changes | The tile you leave becomes a CW or CCW turn (type +1 / +2), pointing at the new square |
| Path reaches an existing belt | Merge tile there (left / right / both sides / all); the belt then ends |
| A belt already points at a square you place | That square merges it in automatically |
| Backspace or Ctrl+Z | Undo one click (per mode session; history is dropped when the mode is turned off or a board loads) |
| Esc | Ends the current belt; Esc again leaves the mode |
| Palette tile or "Number in order" | Leaves belt mode; starting belt mode stops numbering |

Refused with the grid left unchanged: a path through a non-blank, non-belt tile (pit, flag, wall tile, water belt, ...), and
reversing over the belt's own previous square ("a belt flowing into this one").

## The model (read this before changing anything)

A belt tile's `rotation` is its **output direction**. Its **type is derived from the neighbours**, relative to that
direction (`beltInputs` → `beltTypeFor`):

| Feeders into the tile | Regular | Express |
|---|---|---|
| none, or behind only | 10 | 20 |
| right only | 11 turn CW | 21 |
| left only | 12 turn CCW | 22 |
| behind + left | 13 merge left | 23 |
| behind + right | 14 merge right | 24 |
| left + right (nothing behind) | 15 merge both sides | 25 |
| all three | 16 merge all | 26 |

So extending, bending and merging are one operation: point the end tile at the clicked square (`beltPoint`), then
re-derive the type of every tile whose feeders changed — the end tile, and the old and new target squares
(`beltRefresh`). A new tile is placed straight and refreshed the same way. Do not add per-case special handling; if a
case looks wrong, fix `beltInputs`/`beltTypeFor`.

Details that are easy to get wrong:
- Directions are 1 Up, 2 Right, 3 Down, 4 Left; **y grows downward**. `dirRight(d) = d%4+1`, `dirLeft(d) = (d+2)%4+1`,
  `dirBack(d) = (d+1)%4+1`. A neighbour in direction `dir` feeds a tile when its rotation is `dirBack(dir)`.
- Turn semantics were checked against the tile images: `element11` (CW) has its tail on the right of the arrow, `element13`
  (merge left) a tail on the left plus one behind. Merge left/right include "behind" (see the header of
  [install/add_merge_belt_types.sql](../install/add_merge_belt_types.sql)); both-sides excludes it.
- A retyped tile's belt actions (Move 12, Rotate 13, OptionalRotate 26) are replaced from the palette template
  (`squareTypes[...].actions`); Move/OptionalRotate parameters are set to the tile's rotation, as the server does on load
  (`BoardAction.ActionIncludesRotation`). Any other action on the tile (walls, ...) is kept.
- Each click runs in `beltTransaction`: every touched cell is snapshotted first, restored on any error, and the snapshot is
  the undo entry. Mutations must call `beltTouch(x, y)` before changing a cell.
- Water belts (56–58) count as feeders but are never retyped (`feedsAsBelt` vs `beltKindOfType`).
- The merge types 13–16 / 23–26 must exist in the palette (BoardID 0 templates). On a database that predates them, a click
  that needs one fails with a message naming `add_merge_belt_types.sql`.
- `belt` is `null` when the mode is off; `belt.end` is the current end or `null`. Elements `beltMsg`/`beltKind`/`btnBelt`/
  `btnEndBelt` are in the top bar; the end square gets CSS class `belt-end` via `fillCell`.

## Hooks into existing code

`onCellDown` (routes to `beltClick`), `onCellUp` (ignores clicks in belt mode), `selectPaletteType`, `toggleNumbering`,
the global `keydown` handler, `loadBoard` (`stopBeltMode(false)`), and `fillCell` (outline class).
`applySizeChange` rebuilds the grid without touching belt state; `beltClick` and `undoBelt` guard against a stale end square.

## Verification

[tools/board_editor_test/make_belt_test.py](../tools/board_editor_test/make_belt_test.py) builds a self-contained test page
with a stubbed API (8×8 board with a pit at (5,0), real belt templates from the seed SQL) and drives the editor with
synthetic mouse and key events. Last run 2026-12-11: 52 checks passed (start, straight runs, CW/CCW turns, undo,
merge right / all / both sides, express turns, continuing an express belt, L routes, blocked paths rolling back, wall
actions kept, mode interactions). Run it like the numbering test in
[tools/board_editor_test/README.md](../tools/board_editor_test/README.md), with one change:

```
python tools/board_editor_test/make_belt_test.py MRR.Config/wwwroot/board-editor.html "$TEMP/belt_test.html"
```

**Edge only returns `--dump-dom` output when started with PowerShell `Start-Process -RedirectStandardOutput <file> -Wait
-NoNewWindow`** (plus `--user-data-dir=<fresh temp dir>`); from Git Bash the output is empty. Read the `PASS`/`FAIL` lines
from `<pre id="result">`. The README does not mention the belt test yet.

## Open / not done

- **Try it in the real editor** on a real board and save: check the saved rows in `BoardItems` / `BoardItemActions` and
  load the board in a game. The stubbed test cannot catch a mismatch with the real `PUT /api/boardeditor/{id}`.
- **Sanity-check the turn directions on a physical or simulated robot**: the CW/CCW naming was matched to the tile
  images and to `MergeRotation` in [MRR.Rules/CreateCommands.cs](../MRR.Rules/CreateCommands.cs), not run through a game.
- Belt kind: new tiles take the selector's value; the end tile keeps its own kind when retyped. Changing the selector
  mid-belt therefore switches kind on purpose (the join tile keeps the old kind). Say so if you would rather it follow the
  belt automatically.
- After a merge the belt ends. Continuing from the merge tile means clicking it, which re-points it (and so can orphan
  its old target) — there is no confirmation.
- Extending can re-point a tile that already has a belt ahead of it; the old target is refreshed, but there is no warning.
- Undo history is per mode session and is not tied to the editor's dirty state: undoing everything still leaves the board
  marked "Unsaved changes".
- No docs elsewhere mention the mode; [CLAUDE.md](../CLAUDE.md) does not list the board editor's modes.
