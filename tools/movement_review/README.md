# Movement review scripts

Analysis scripts behind ROBOT_MOVEMENT_DESIGN.md ("Game review", "Correction once per phase"), kept so the work can
be resumed. Scratch quality: they read the end-of-phase frames in `/home/mrr/images/phase/` and write CSV/JSON next to
themselves. Nothing in the game uses them.

| File | What |
|---|---|
| `seams/` | C# console: `MRR.SeamDetector` on the frame paths given on stdin; one CSV line each (file, vanishing point x/y, column seam slopes, trusted, sideways mm, ahead mm, cross-seam row). `ls /home/mrr/images/phase/T*.jpg \| grep -v _check \| dotnet run --project seams > all.csv` (about 10 min for 1600 frames on the Pi) |
| `pluses/` | C# console: the two-corner detector (`FindPluses` + `IsPlausible`) the same way; used to validate the cross seam |
| `cross.py` | Python prototype of the forward measurement: cross seams inside the robot's column, between its two column seams |
| `study.py` | Runs `cross.py` on the trusted frames in `seams/all.csv`; each camera's focal length from pairs of cross seams one square apart |
| `single.py` | Forward distance from one cross seam with that focal length; checks it against `pluses/pluses.csv` |

Paths inside the scripts are relative to a scratch folder layout (`../seams/all.csv`, `../pluses/pluses.csv`): run
them from a copy of this folder with `seams/` and `pluses/` beside the Python files' folder, or edit the paths. The
first prototypes (`lattice.py`, `lattice2.py`: heading and sideways from the seams, line refinement, self-check) were
lost when the Pi rebooted; `MRR/SeamDetector.cs` is their port and the reference now.
