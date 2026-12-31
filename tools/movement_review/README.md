# Movement review scripts

Analysis scripts behind ROBOT_MOVEMENT_DESIGN.md ("Game review", "Correction once per phase"), kept so the work can
be resumed. Scratch quality: they read the end-of-phase frames in `/home/mrr/images/phase/` and write CSV/JSON next to
themselves. Nothing in the game uses them.

| File | What |
|---|---|
| `seams/` | C# console: `MRR.SeamDetector` on the frame paths given on stdin; one CSV line each (file, vanishing point x/y, column seam slopes, trusted, sideways mm, ahead mm, cross-seam row). `ls /home/mrr/images/phase/T*.jpg \| grep -v _check \| dotnet run --project seams > all.csv` (about 10 min for 1600 frames on the Pi) |
| `pluses/` | C# console: the two-corner detector (`FindPluses` + `IsPlausible`) the same way; used to validate the cross seam |
| `oneseam/` | C# console: `SeamDetector.Analyze` on the frame paths given on stdin, plus every line each of its two samplings found and which pass through the vanishing point (the detector's private steps, by reflection; MRR unchanged). `dotnet build -c Release oneseam`, then `python3 -I -c "import csv,glob; [print('/home/mrr/images/phase/'+r['frame']) for f in sorted(glob.glob('/home/mrr/images/phase/phase-log*.csv')) for r in csv.DictReader(open(f)) if 'sq_ahead' in r]" \| dotnet oneseam/bin/Release/net9.0/oneseam.dll > oneseam.csv` (3 threads; about 4 min for 3900 frames on the Pi). Then come the game's own belt reading (`SeamDetector.Analyze(..., belt: true)`, three columns) and, since 2026-12-30, its reading over the square beyond (`beyond: true`, `far_side_mm,far_verdict`) for every frame; `--time N` times Analyze without and with it on the first N frames instead |
| `one_seam.py` | The one-seam test (BOARD_AWARE_ALIGNMENT_DESIGN.md, "One-seam test"): sideways from one seam, or from the pair one square apart, with each robot's camera height fixed; scored against the two-seam reading and against nudge checks. `python3 -I one_seam.py oneseam.csv` |
| `belt_proto.py` | The belt prototype (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Belt prototype"): sideways when a belt is ahead, from the lines with light margins on both sides, with the camera height fixed and a dark-column-middle guard. Scored against the two-seam reading (plain squares), an independent fit of the belt art's profile (`MRR.Config/wwwroot/images/element10/20_top.png`), the next picture and nudge checks. Needs numpy. `python3 -I belt_proto.py oneseam.csv [--draw N]` (about 2 min for 3900 frames) |
| `across_proto.py` | The across prototype (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Across prototype"): the belt reading over the rows of the square beyond (110-175 mm), for belts running across the view; uses the saved `board-{id}-{time}.json` layouts to know which sides of that square are readable. Scored against the two-seam reading, the in-game belt reading, the next picture, and frames by eye (`--draw N`, to the scratchpad). Needs numpy and Pillow. `python3 -I across_proto.py oneseam.csv [--draw N]` (about 40 s for 4,800 frames) |
| `tile_check.py` | The tile check (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Tile check"): does the square ahead in each picture look like the tile the board says? Warps the part of the square ahead the camera sees to a top-down patch and scores it against every tile on the board (real-tile photos, `MRR.Config/wwwroot/images/real`), then compares its dark share with the run's own pictures of the same tile, the useful part. Needs numpy and Pillow. `python3 -I tile_check.py oneseam.csv FROM TO [--draw N]` (FROM/TO `'YYYY-MM-DD HH:MM'`; about 10 min for 1,260 frames on the Pi) |
| `game_review.py` | A game's movement numbers from the phase and move logs: `python3 -I game_review.py "LABEL=2026-12-20 18:52..2026-12-20 20:10"` |
| `cross.py` | Python prototype of the forward measurement: cross seams inside the robot's column, between its two column seams |
| `study.py` | Runs `cross.py` on the trusted frames in `seams/all.csv`; each camera's focal length from pairs of cross seams one square apart |
| `single.py` | Forward distance from one cross seam with that focal length; checks it against `pluses/pluses.csv` |

Paths inside the scripts are relative to a scratch folder layout (`../seams/all.csv`, `../pluses/pluses.csv`): run
them from a copy of this folder with `seams/` and `pluses/` beside the Python files' folder, or edit the paths. The
first prototypes (`lattice.py`, `lattice2.py`: heading and sideways from the seams, line refinement, self-check) were
lost when the Pi rebooted; `MRR/SeamDetector.cs` is their port and the reference now.
