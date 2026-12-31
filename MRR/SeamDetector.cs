// Heading and sideways position from the tile seams in one camera frame (ROBOT_MOVEMENT_DESIGN.md,
// "Game review" and "Correction once per phase"). The board's tiles are separate printed pieces with
// dark gaps between them, and those seams stay visible on gear, conveyor and flag tiles, where
// GridAlignmentAgent's two-corner detector cannot read the frame: of the 700 end-of-phase frames
// from the 2026-11-28 game it read 61, this trusts 275. Port of the scratch prototype used for that
// review (with its line refinement and self-check); MRR.Tests/SeamDetectorTests.cs pins it to the
// prototype's results on real game frames.
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace MRR;

/// <summary>
/// One frame's seams. The seams running away from the robot are straight dark lines that meet at a
/// vanishing point: its offset from the image center is the robot's heading error, and the slopes
/// (dx/dy) of the two seams bounding the robot's own column give its sideways position. For a floor
/// line X mm to the side of a camera h mm above the floor, the slope is X / h, whatever the lens.
/// </summary>
public record SeamAnalysis
{
    public static readonly SeamAnalysis None = new();

    public bool HasVanishingPoint { get; init; }
    /// <summary>Normalized 0..1 (fraction of width / height), -1 without one.</summary>
    public double VanishingX { get; init; } = -1;
    public double VanishingY { get; init; } = -1;
    public int Lines { get; init; }
    /// <summary>Slopes dx/dy of the robot's column seams: left negative, right positive.</summary>
    public double? LeftSlope { get; init; }
    public double? RightSlope { get; init; }

    /// <summary>
    /// Both readings usable: a vanishing point, a seam on each side, a believable camera height (when
    /// one "seam" is really a conveyor stripe, a wall or a robot's outline, the implied height comes
    /// out wrong), and the same answer from two samplings of the frame.
    /// </summary>
    public bool Trusted { get; init; }
    public string Verdict { get; init; } = "no vanishing point";

    /// <summary>
    /// Degrees to turn clockwise to face along the seams; positive = the robot is turned left. Same
    /// scale as GridAlignmentAgent's vanishing point (0.029 of the frame width per degree).
    /// </summary>
    public double YawDeg => HasVanishingPoint ? (VanishingX - 0.5) / SeamDetector.VanishingShiftPerDeg : 0;

    /// <summary>Camera height implied by the two column seams; 45-47 mm on every AIM.</summary>
    public double? CameraHeightMm => LeftSlope is double l && RightSlope is double r && r > l
        ? SeamDetector.SquareMm / (r - l) : null;

    /// <summary>The robot's offset from the middle of its column, mm; positive = right of center.</summary>
    public double? SideMm => LeftSlope is double l && RightSlope is double r && r > l
        ? -SeamDetector.SquareMm / 2 * (l + r) / (r - l) : null;

    /// <summary>
    /// Row (0..1) of the first cross seam the camera sees inside the robot's column, null if none.
    /// The camera can't see the floor closer than about 48 mm, so this is the far edge of the square
    /// ahead, not the robot's own front edge.
    /// </summary>
    public double? CrossSeamY { get; init; }

    /// <summary>
    /// Distance from the camera to that cross seam, mm (about 103 when a robot is where it usually
    /// is). Larger = the robot is further back. Only on trusted readings.
    /// </summary>
    public double? AheadMm { get; init; }

    /// <summary>
    /// Sideways from the belt reading (SeamDetector.Analyze with belt: true, for a belt in the square ahead):
    /// mm from the middle of the column, positive = right of center, like SideMm. Null when not asked for or
    /// not read; BeltVerdict says which.
    /// </summary>
    public double? BeltSideMm { get; init; }

    /// <summary>How BeltSideMm was read ("pair", "left seam", "right seam") or why it wasn't; null when not asked for.</summary>
    public string? BeltVerdict { get; init; }

    /// <summary>
    /// The guard's measure: brightness of the middle of the column the belt reading puts the robot in, as a share
    /// of the floor's light level (a belt's black band reads about 0.4, a plain tile about 0.94). Null when not read.
    /// </summary>
    public double? BeltCentre { get; init; }

    /// <summary>
    /// Sideways from the belt reading over the square beyond (SeamDetector.Analyze with beyond: true): for a belt
    /// across the view, whose black band hides the column seams of the square ahead, the seams carry on into the
    /// square beyond. Same sign as SideMm. Null when not asked for or not read; FarVerdict says which.
    /// </summary>
    public double? FarSideMm { get; init; }

    /// <summary>How FarSideMm was read ("pair", "left seam", "right seam") or why it wasn't; null when not asked for.</summary>
    public string? FarVerdict { get; init; }
}

public static class SeamDetector
{
    public const double SquareMm = 76.2;

    // Vanishing-point shift per degree of turn, as a fraction of the frame width: the magnitude of
    // GridAlignmentAgent.VanishingShiftPerTurnDeg (-0.029, measured on AIM-07 2026-11-01).
    public const double VanishingShiftPerDeg = 0.029;

    // Believable camera heights. Every robot in the 2026-11-28 game read 45-47 mm (median); this band
    // (1/0.026 .. 1/0.019 mm) kept 56-66% of each robot's two-seam frames and dropped the misreads.
    public const double MinCameraHeightMm = 1 / 0.026, MaxCameraHeightMm = 1 / 0.019;

    // Self-check: the frame is analyzed twice, its 2x2 averaging grid shifted by one pixel the second
    // time, and trusted only if the two agree this closely. Without it, +/-1 gray level of noise moved
    // 51 of 287 trusted readings by more than 2 mm (14 by more than 5); with it, 1 of 242 by more than
    // 2 mm and none by 5 (prototype on the 700 game frames). Disagreeing frames just aren't trusted.
    public const double MaxSelfCheckSideMm = 2.5, MaxSelfCheckYawDeg = 0.5;

    // Forward position (2026-12-06, prototype on all 1618 game frames). Every AIM camera's focal length
    // came out 405-413 px at 640x480 (from pairs of cross seams one square apart, which need no lens
    // constant). It was found on 725 of 736 trusted frames and matched the two-corner detector's
    // corners within 4.4 px on 90% of the 206 frames both read (0.6 mm per px).
    // The seam is looked for within half a square of AheadNominalMm (2026-12-08; was within 35% of the
    // pixel offset, 78-161 mm). The old window cut off at 78 mm: a robot ~25 mm too far forward read the
    // seam a square further, ~150 mm (10 such readings in the 2026-12-08 evening game, all left for the GM).
    // Seams are a square apart, so only one is in the window, but printed tiles beyond it add lines too:
    // a belt's tick row and black band, 20-35 mm past the seam. Taking the line nearest AheadNominalMm
    // then read a robot 10-19 mm too far forward as 8-16 mm too far back, and the nudge pushed it further
    // (4 times on 2026-12-19, T13 P1/P3/P5 and T17 P3; the seam scored 0.99-1.0, the belt line
    // 0.59-0.96). So the strong line (CrossStrongScore) nearest the camera marks the seam: on a plain tile
    // there is nothing nearer. Lines more than DoubleLineMm from it are dropped, and of the rest the one
    // nearest AheadNominalMm is taken, as before: a seam often shows as two lines 2-4 mm apart, and
    // taking the nearer one instead moved 54 readings by 2-4 mm. With no strong line nothing changes. On
    // the 623 trusted board-16 frames the board check passed (2026-12-12 to 12-19), this changed 9
    // readings, all belt print taken before, by 16-53 mm. It can be wrong when the square ahead isn't the
    // plain one the board says (a robot a square off): a belt's lines are nearer than its seam.
    public const double FocalPx = 408, AheadNominalMm = 105, AheadWindowMm = SquareMm / 2;
    private const double CrossMinScore = 0.55, CrossStrongScore = 0.9, DoubleLineMm = 6, CrossInset = 0.12;

    // Everything below is tuned at half the camera's 640x480: a 320x240 frame.
    private const int W = 320, H = 240;
    private const int Top = 79;                     // (int)(0.33 * H): the floor is searched from here down
    private const double YMid = (Top + H) / 2.0;    // lines are x = a + b (y - YMid)
    private const int BoxRadius = 8;                // a pixel is dark below DarkFraction of its 17x17 mean
    private const double DarkFraction = 0.80;
    private const double SlopeMin = -2.6, SlopeStep = 0.02;
    private const int SlopeCount = 261;             // -2.6 .. 2.6
    private const int AMin = -500, AMax = W + 500;
    private const int MinVotes = 22, MaxLines = 14, SuppressSlopes = 4, SuppressA = 5;
    private const double MinPairSlopeGap = 0.15;
    private const double MinVanishingY = 0.08 * H, MaxVanishingY = 0.32 * H;
    private const double ColumnSlopeMin = 0.2;      // seams nearer vertical than this are not the column's

    // Belt reading (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Belt prototype" and "Belt reading"; port of
    // tools/movement_review/belt_proto.py). A belt's print puts lines through the vanishing point too, about
    // 15 mm apart, so the column seams can't be told from them by position. What differs is beside them: a seam
    // has the tiles' light margins on both sides (a belt's side edges are light grey from 1.8 to 9.1 mm in from
    // the seam), a print line has the green rollers or the black band on at least one side. So the lines light
    // BeltMarginMm either side, over the rows of the square ahead, are the seams; sideways is read from a pair
    // of them a square apart, or one alone, with the camera height fixed. Offline, on 7 games: within 1.6 mm at
    // p90 of an independent fit of the belt art's profile (420 frames), and on 47% of belt pictures.
    // Every robot's daily median camera height was 45.4-46.7 mm (sd 0.7-1.0) over those games.
    public const double BeltCameraHeightMm = 46.2;
    private const double BeltMarginMm = 4.5;        // middle of a belt's light margin
    private const double BeltNearMm = 50, BeltFarMm = 100;   // the square ahead's rows (nothing is seen nearer than ~48 mm)
    private const double BeltLight = 0.75;          // light = at least this share of the floor's light level,
    private const double BeltLightPercentile = 0.95; // which is this percentile of those rows
    private const double BeltHeightToleranceMm = 3; // a pair: the height its spacing implies, within this
    // Guard: every belt tile has its black band through the middle, so the middle +-BeltCentreMm of the column
    // read must be dark. Light means the camera looks down a plain column: the robot is over half a square out,
    // or not where the game thinks, and the seams are the wrong column's. Belt columns read a median of 0.38
    // (p99 0.79), plain ones 0.94 (p5 0.87). In 7 games 2 of 244 sideways nudges came from such frames.
    private const double BeltCentreMm = 15;
    public const double BeltCentreDark = 0.75;
    // The square beyond (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Across prototype", tools/movement_review/across_proto.py):
    // its near seam is ~104 mm from the camera, its far one ~180. Offline, the reading over these rows agreed with
    // the two-seam reading within 1.3 mm at p90 on plain squares, and 1.6 mm (both sides of the square beyond
    // readable) / 2.6 mm (one side) on belt pictures the detector trusted. No column-middle guard: the square
    // beyond is often another belt (dark middle) or a plain tile (light), both as they should be.
    private const double BeyondNearMm = 110, BeyondFarMm = 175;

    /// <param name="belt">Also read sideways the belt way (BeltSideMm): for a belt in the square ahead.</param>
    /// <param name="beyond">Also read sideways the belt way over the square beyond (FarSideMm): for a belt
    /// whose band hides the seams of the square ahead.</param>
    public static SeamAnalysis Analyze(byte[] imageData, bool belt = false, bool beyond = false)
    {
        try
        {
            var luma = FullLuma(imageData);
            var g0 = Half(luma, 0);
            var (a, la) = AnalyzeHalf(g0);
            (SeamAnalysis Analysis, Sampling? Lines)? second = null;
            SeamAnalysis result;
            if (!a.Trusted) result = a;
            else
            {
                second = AnalyzeHalf(Half(luma, 1));
                var b = second.Value.Analysis;
                result = TwoSamplings(a, b, luma);
            }
            if (!belt && !beyond) return result;
            second ??= AnalyzeHalf(Half(luma, 1));
            if (belt) result = WithBelt(result, g0, la, second.Value.Lines);
            if (beyond) result = WithFar(result, g0, la, second.Value.Lines);
            return result;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[seams] analysis error: {ex.Message}");
            return SeamAnalysis.None;
        }
    }

    // Both samplings trusted and agreeing: their average, with the cross seam; otherwise the first, not trusted.
    private static SeamAnalysis TwoSamplings(SeamAnalysis a, SeamAnalysis b, int[] luma)
    {
        if (!b.Trusted) return a with { Trusted = false, Verdict = $"unstable (second sampling: {b.Verdict})" };
        double dSide = Math.Abs(a.SideMm!.Value - b.SideMm!.Value), dYaw = Math.Abs(a.YawDeg - b.YawDeg);
        if (dSide > MaxSelfCheckSideMm || dYaw > MaxSelfCheckYawDeg)
            return a with { Trusted = false, Verdict = $"unstable (the two samplings differ by {dSide:F1} mm, {dYaw:F1}°)" };
        var both = a with
        {
            VanishingX = (a.VanishingX + b.VanishingX) / 2,
            VanishingY = (a.VanishingY + b.VanishingY) / 2,
            LeftSlope = (a.LeftSlope + b.LeftSlope) / 2,
            RightSlope = (a.RightSlope + b.RightSlope) / 2,
        };
        return WithCrossSeam(both, luma);
    }

    /// <summary>One sampling's vanishing point (320x240 pixels) and the lines through it (in vote order).</summary>
    private sealed record Sampling(double Vx, double Vy, List<(double Slope, int Votes)> Lines);

    // The belt reading from both samplings (each must read, and agree within MaxSelfCheckSideMm), then the guard.
    // Both use the first sampling's image, as the prototype did.
    private static SeamAnalysis WithBelt(SeamAnalysis a, float[] g0, Sampling? s0, Sampling? s1)
    {
        if (s0 == null || s1 == null) return a with { BeltVerdict = "no vanishing point" };
        var (v0, m0) = BeltSide(g0, s0, BeltNearMm, BeltFarMm);
        var (v1, m1) = BeltSide(g0, s1, BeltNearMm, BeltFarMm);
        if (v0 is not double x0) return a with { BeltVerdict = m0 };
        if (v1 is not double x1) return a with { BeltVerdict = m1 };
        if (Math.Abs(x0 - x1) > MaxSelfCheckSideMm) return a with { BeltVerdict = "samplings disagree" };
        double side = (x0 + x1) / 2;
        string method = m0 == m1 ? m0 : m0 == "pair" || m1 == "pair" ? "pair" : m0;
        double? centre = CentreShare(g0, (s0.Vx + s1.Vx) / 2, (s0.Vy + s1.Vy) / 2, side);
        if (centre >= BeltCentreDark)
            return a with { BeltVerdict = $"column middle is light ({side:+0.0;-0.0} mm read; not the belt the board shows)", BeltCentre = centre };
        return a with { BeltSideMm = side, BeltVerdict = method, BeltCentre = centre };
    }

    // The belt reading over the square beyond: as WithBelt, without the guard.
    private static SeamAnalysis WithFar(SeamAnalysis a, float[] g0, Sampling? s0, Sampling? s1)
    {
        if (s0 == null || s1 == null) return a with { FarVerdict = "no vanishing point" };
        var (v0, m0) = BeltSide(g0, s0, BeyondNearMm, BeyondFarMm);
        var (v1, m1) = BeltSide(g0, s1, BeyondNearMm, BeyondFarMm);
        if (v0 is not double x0) return a with { FarVerdict = m0 };
        if (v1 is not double x1) return a with { FarVerdict = m1 };
        if (Math.Abs(x0 - x1) > MaxSelfCheckSideMm) return a with { FarVerdict = "samplings disagree" };
        string method = m0 == m1 ? m0 : m0 == "pair" || m1 == "pair" ? "pair" : m0;
        return a with { FarSideMm = (x0 + x1) / 2, FarVerdict = method };
    }

    // The rows from `near` to `far` mm from the camera in the 320x240 frame, for a vanishing point at row vy.
    private static (int First, int Last) BeltRows(double vy, double near = BeltNearMm, double far = BeltFarMm)
    {
        double h = BeltCameraHeightMm, f = FocalPx / 2;
        return (Math.Max(Top, (int)(vy + f * h / far)), Math.Min(H - 1, (int)(vy + f * h / near)));
    }

    // The floor's light level: BeltLightPercentile of every other pixel in those rows.
    private static double LightLevel(float[] g, int y0, int y1)
    {
        var band = new List<float>();
        for (int y = y0; y <= y1; y++)
            for (int x = 0; x < W; x += 2) band.Add(g[y * W + x]);
        band.Sort();
        return band[(int)(BeltLightPercentile * (band.Count - 1))];
    }

    // One sampling: (sideways mm, method) from the lines light on both sides over the rows `near`-`far` mm from
    // the camera, or (null, why).
    private static (double? Side, string Method) BeltSide(float[] g, Sampling s, double near, double far)
    {
        double h = BeltCameraHeightMm, ownMax = SquareMm / BeltCameraHeightMm, d = BeltMarginMm / h;
        var (y0, y1) = BeltRows(s.Vy, near, far);
        int rows = y1 - y0 + 1;
        // Lines of the robot's own column (|X| < a square), each classified by the floor beside it.
        var own = s.Lines.Where(l => Math.Abs(l.Slope) > ColumnSlopeMin && Math.Abs(l.Slope) < ownMax).ToList();
        var kind = new Dictionary<double, string>();
        if (rows < 8) foreach (var l in own) kind[l.Slope] = "not";
        else
        {
            double light = BeltLight * LightLevel(g, y0, y1);
            // Mean brightness along the line through the vanishing point with slope b, or null when under
            // half its rows are in the frame.
            double? Beside(double b)
            {
                double sum = 0; int n = 0;
                for (int y = y0; y <= y1; y++)
                {
                    double x = s.Vx + b * (y - s.Vy);
                    if (x < 0 || x > W - 1) continue;
                    sum += g[y * W + (int)Math.Round(x)]; n++;
                }
                return n >= rows / 2 ? sum / n : null;
            }
            foreach (var (b, _) in own)
            {
                double?[] sides = [Beside(b - d), Beside(b + d)];
                var known = sides.Where(v => v != null).Select(v => v!.Value).ToList();
                kind[b] = known.Count == 0 || known.Any(v => v < light) ? "not" : known.Count == 2 ? "seam" : "half";
            }
        }
        var lefts = own.Where(l => l.Slope < 0 && kind[l.Slope] != "not").ToList();
        var rights = own.Where(l => l.Slope > 0 && kind[l.Slope] != "not").ToList();

        // A pair a square apart with at least one confirmed seam: most confirmed seams, then most votes.
        (int Seams, int Votes, double L, double R)? best = null;
        foreach (var l in lefts)
            foreach (var r in rights)
            {
                bool lSeam = kind[l.Slope] == "seam", rSeam = kind[r.Slope] == "seam";
                if (!lSeam && !rSeam || Math.Abs(SquareMm / (r.Slope - l.Slope) - h) > BeltHeightToleranceMm) continue;
                var c = ((lSeam ? 1 : 0) + (rSeam ? 1 : 0), l.Votes + r.Votes, l.Slope, r.Slope);
                if (best is not { } bb || c.CompareTo(bb) > 0) best = c;
            }
        if (best is { } p) return (-h * (p.L + p.R) / 2, "pair");

        var sl = lefts.Where(l => kind[l.Slope] == "seam").ToList();
        var sr = rights.Where(r => kind[r.Slope] == "seam").ToList();
        if (sl.Count > 0 && sr.Count > 0) return (null, "seams that are not a square apart");
        // The first with the most votes (the lines are in vote order).
        if (sl.Count > 0) return (-SquareMm / 2 - h * sl.First(l => l.Votes == sl.Max(x => x.Votes)).Slope, "left seam");
        if (sr.Count > 0) return (SquareMm / 2 - h * sr.First(r => r.Votes == sr.Max(x => x.Votes)).Slope, "right seam");
        return (null, "no seam light on both sides");
    }

    // The guard's measure: mean brightness of the middle +-BeltCentreMm of the column the reading puts the robot
    // in (lines every 1.5 mm), as a share of the floor's light level; null when under half of it is in the frame.
    private static double? CentreShare(float[] g, double vx, double vy, double side)
    {
        var (y0, y1) = BeltRows(vy);
        int rows = y1 - y0 + 1;
        if (rows < 8) return null;
        double h = BeltCameraHeightMm, total = 0;
        int lines = 0, missing = 0;
        for (int i = 0; i <= 20; i++)
        {
            double b = (-side - BeltCentreMm + 1.5 * i) / h, sum = 0;
            int n = 0;
            for (int y = y0; y <= y1; y++)
            {
                double x = Math.Round(vx + b * (y - vy));
                if (x < 0 || x > W - 1) continue;
                sum += g[y * W + (int)x]; n++;
            }
            if (n >= rows / 2) { total += sum / n; lines++; } else missing++;
        }
        return missing > 21 / 2.0 ? null : total / lines / LightLevel(g, y0, y1);
    }

    // The cross seam inside the robot's column (full resolution): rows where a thin, flat dark line
    // runs across most of the column between the two column seams (tilts up to +-0.06 tried). Of those
    // within half a square of AheadNominalMm, the strong one nearest the camera is taken; with none strong,
    // the one nearest AheadNominalMm.
    private static SeamAnalysis WithCrossSeam(SeamAnalysis a, int[] luma)
    {
        int fw = 2 * W, fh = 2 * H;
        double vx = a.VanishingX * fw, vy = a.VanishingY * fh, bl = a.LeftSlope!.Value, br = a.RightSlope!.Value;
        double focalH = FocalPx * a.CameraHeightMm!.Value;          // row offset below the horizon = focalH / Z

        var flat = ThinDarkFlat(luma, fw, fh);
        var score = new double[fh];
        for (int y = (int)vy + 12; y < fh; y++)
        {
            if (y < 0) continue;
            double xl = vx + bl * (y - vy), xr = vx + br * (y - vy);
            int x0 = Math.Max(0, (int)Math.Ceiling(xl + CrossInset * (xr - xl)));
            int x1 = Math.Min(fw - 1, (int)Math.Floor(xr - CrossInset * (xr - xl)));
            if (x1 - x0 < 30) continue;
            double xc = (x0 + x1) / 2.0;
            for (int ti = -12; ti <= 12; ti++)
            {
                double t = ti * 0.005;
                int hits = 0, n = 0;
                for (int x = x0; x <= x1; x++)
                {
                    int yy = (int)Math.Round(y + t * (x - xc));
                    if (yy < 0 || yy >= fh) continue;
                    n++;
                    if (flat[yy * fw + x]) hits++;
                }
                if (n > 0) score[y] = Math.Max(score[y], (double)hits / n);
            }
        }

        // Rows that score, 6 px apart at least (strongest first), within the window. The strong one nearest
        // the camera (lowest in the frame) marks the seam: lines more than DoubleLineMm from it are print.
        // Of the rest, the one nearest AheadNominalMm, as before: a seam often shows as two lines 2-4 mm apart.
        var peaks = new List<int>();
        foreach (int y in Enumerable.Range(0, fh).Where(y => score[y] >= CrossMinScore).OrderByDescending(y => score[y]))
            if (peaks.All(p => Math.Abs(p - y) > 6)) peaks.Add(y);
        double Mm(int y) => focalH / (y - vy);
        var inWindow = peaks.Where(y => y > vy && Math.Abs(Mm(y) - AheadNominalMm) <= AheadWindowMm).ToList();
        int? nearestStrong = inWindow.Where(y => score[y] >= CrossStrongScore).Select(y => (int?)y).Max();
        var seam = nearestStrong is int s ? inWindow.Where(y => Math.Abs(Mm(y) - Mm(s)) <= DoubleLineMm) : inWindow;
        int? best = seam.OrderBy(y => Math.Abs(Mm(y) - AheadNominalMm)).Select(y => (int?)y).FirstOrDefault();
        return best is int row ? a with { CrossSeamY = (double)row / fh, AheadMm = Mm(row) } : a;
    }

    // Full resolution: dark against the 33x33 mean around it, with lighter floor 2-10 px above and
    // below; marks rows +-1 so a slightly tilted seam still scores.
    private static bool[] ThinDarkFlat(int[] luma, int fw, int fh)
    {
        int r = 16, k = 2 * r + 1, pw = fw + 2 * r, ph = fh + 2 * r, sw = pw + 1;
        var sum = new double[sw * (ph + 1)];
        for (int y = 0; y < ph; y++)
        {
            int sy = Math.Clamp(y - r, 0, fh - 1);
            double rowSum = 0;
            for (int x = 0; x < pw; x++)
            {
                rowSum += luma[sy * fw + Math.Clamp(x - r, 0, fw - 1)];
                sum[(y + 1) * sw + x + 1] = sum[y * sw + x + 1] + rowSum;
            }
        }
        var dark = new bool[fw * fh];
        for (int y = 0; y < fh; y++)
            for (int x = 0; x < fw; x++)
            {
                double mean = (sum[(y + k) * sw + x + k] - sum[y * sw + x + k] - sum[(y + k) * sw + x] + sum[y * sw + x]) / (k * k);
                dark[y * fw + x] = luma[y * fw + x] < DarkFraction * mean;
            }
        var flat = new bool[fw * fh];
        for (int y = 0; y < fh; y++)
            for (int x = 0; x < fw; x++)
            {
                int i = y * fw + x;
                if (!dark[i]) continue;
                for (int d = 2; d <= 10; d++)
                    if (y - d >= 0 && y + d < fh && !dark[i - d * fw] && !dark[i + d * fw]) { flat[i] = true; break; }
            }
        var grown = (bool[])flat.Clone();
        for (int i = fw; i < fw * fh - fw; i++)
            if (flat[i - fw] || flat[i + fw]) grown[i] = true;
        return grown;
    }

    // One sampling: seam pixels, the strongest lines, their vanishing point, the column's seams. Also the
    // vanishing point and the lines through it, for the belt reading.
    private static (SeamAnalysis Analysis, Sampling? Lines) AnalyzeHalf(float[] gray)
    {
        var mask = ThinDarkSteep(gray);
        var (xs, ys) = Pixels(mask);
        var lines = Refine(xs, ys, Peaks(HoughSteep(xs, ys)));
        var vp = FitVanishingPoint(lines);
        if (vp == null) return (SeamAnalysis.None, null);
        var (vx, vy, slopes) = vp.Value;
        var sampling = new Sampling(vx, vy, lines.Where(l => slopes.Contains(l.Slope)).Select(l => (l.Slope, l.Votes)).ToList());

        double? left = null, right = null;
        foreach (var b in slopes)
        {
            if (b < -ColumnSlopeMin && (left == null || b > left)) left = b;
            if (b > ColumnSlopeMin && (right == null || b < right)) right = b;
        }
        var analysis = new SeamAnalysis
        {
            HasVanishingPoint = true, VanishingX = vx / W, VanishingY = vy / H, Lines = slopes.Count,
            LeftSlope = left, RightSlope = right,
        };
        string verdict = analysis.CameraHeightMm is not double h ? "seams on one side only"
            : h >= MinCameraHeightMm && h <= MaxCameraHeightMm ? "trusted"
            : $"camera height {h:F0} mm (a seam was something else)";
        return (analysis with { Trusted = verdict == "trusted", Verdict = verdict }, sampling);
    }

    // Luma (ITU-R 601, as PIL's "L" mode the prototype used) of the full 640x480 frame.
    private static int[] FullLuma(byte[] imageData)
    {
        using var img = Image.Load<Rgb24>(imageData);
        if (img.Width != 2 * W || img.Height != 2 * H) img.Mutate(x => x.Resize(2 * W, 2 * H));
        int fw = 2 * W;
        var luma = new int[fw * 2 * H];
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < 2 * H; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < fw; x++)
                {
                    var p = row[x];
                    luma[y * fw + x] = (p.R * 19595 + p.G * 38470 + p.B * 7471 + 0x8000) >> 16;
                }
            }
        });
        return luma;
    }

    // 2x2 averages starting `offset` pixels in; past the last whole block the last one is repeated.
    private static float[] Half(int[] luma, int offset)
    {
        int fw = 2 * W, blocksY = (2 * H - offset) / 2, blocksX = (2 * W - offset) / 2;
        var g = new float[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (offset + 2 * Math.Min(y, blocksY - 1)) * fw + offset + 2 * Math.Min(x, blocksX - 1);
                g[y * W + x] = (float)Math.Round((luma[i] + luma[i + 1] + luma[i + fw] + luma[i + fw + 1]) / 4.0);
            }
        return g;
    }

    // Mean over the (2r+1)^2 window around each pixel, with the frame's edge pixels repeated outward.
    private static double[] BoxMean(float[] g)
    {
        int r = BoxRadius, k = 2 * r + 1, pw = W + 2 * r, ph = H + 2 * r, sw = pw + 1;
        var sum = new double[sw * (ph + 1)];
        for (int y = 0; y < ph; y++)
        {
            int sy = Math.Clamp(y - r, 0, H - 1);
            double rowSum = 0;
            for (int x = 0; x < pw; x++)
            {
                rowSum += g[sy * W + Math.Clamp(x - r, 0, W - 1)];
                sum[(y + 1) * sw + x + 1] = sum[y * sw + x + 1] + rowSum;
            }
        }
        var mean = new double[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                mean[y * W + x] = (sum[(y + k) * sw + x + k] - sum[y * sw + x + k]
                                 - sum[(y + k) * sw + x] + sum[y * sw + x]) / (k * k);
        return mean;
    }

    // Dark pixels with lighter floor 2-5 px to both the left and the right: thin, steep dark lines
    // (the seams running away from the robot), not wide black areas such as conveyor belts.
    private static bool[] ThinDarkSteep(float[] g)
    {
        var mean = BoxMean(g);
        var dark = new bool[W * H];
        for (int i = 0; i < dark.Length; i++) dark[i] = g[i] < DarkFraction * mean[i];
        var ridge = new bool[W * H];
        for (int y = Top; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                if (!dark[i]) continue;
                for (int d = 2; d <= 5; d++)
                    if (x - d >= 0 && x + d < W && !dark[i - d] && !dark[i + d]) { ridge[i] = true; break; }
            }
        return ridge;
    }

    private static (int[] Xs, int[] Ys) Pixels(bool[] mask)
    {
        var xs = new List<int>();
        var ys = new List<int>();
        for (int y = Top; y < H; y++)
            for (int x = 0; x < W; x++)
                if (mask[y * W + x]) { xs.Add(x); ys.Add(y); }
        return (xs.ToArray(), ys.ToArray());
    }

    // Slopes as numpy's arange made them for the prototype: start + i * ((start + step) - start).
    private static double Slope(int i) => SlopeMin + i * ((SlopeMin + SlopeStep) - SlopeMin);

    // Votes for lines x = a + b (y - YMid), slopes b in [-2.6, 2.6], intercepts a in [AMin, AMax).
    private static int[,] HoughSteep(int[] xs, int[] ys)
    {
        var acc = new int[SlopeCount, AMax - AMin];
        var dy = new double[ys.Length];
        for (int n = 0; n < ys.Length; n++) dy[n] = ys[n] - YMid;
        for (int i = 0; i < SlopeCount; i++)
        {
            double b = Slope(i);
            for (int n = 0; n < xs.Length; n++)
            {
                int a = (int)Math.Round(xs[n] - b * dy[n]) - AMin;
                if (a >= 0 && a < AMax - AMin) acc[i, a]++;
            }
        }
        return acc;
    }

    // The strongest lines, each suppressing its neighborhood in the vote table.
    private static List<(double Slope, int A, int Votes)> Peaks(int[,] acc)
    {
        var lines = new List<(double, int, int)>();
        int ns = acc.GetLength(0), na = acc.GetLength(1);
        for (int n = 0; n < MaxLines; n++)
        {
            int bi = 0, bj = 0, bv = -1;
            for (int i = 0; i < ns; i++)
                for (int j = 0; j < na; j++)
                    if (acc[i, j] > bv) { bv = acc[i, j]; bi = i; bj = j; }
            if (bv < MinVotes) break;
            lines.Add((Slope(bi), bj + AMin, bv));
            for (int i = Math.Max(0, bi - SuppressSlopes); i <= Math.Min(ns - 1, bi + SuppressSlopes); i++)
                for (int j = Math.Max(0, bj - SuppressA); j <= Math.Min(na - 1, bj + SuppressA); j++)
                    acc[i, j] = 0;
        }
        return lines;
    }

    // Each line re-fitted by least squares to its own seam pixels (within 2.5 px, then 1.5 px), so its
    // slope is not stuck on the 0.02 vote grid.
    private static List<(double Slope, double A, int Votes)> Refine(int[] xs, int[] ys, List<(double Slope, int A, int Votes)> peaks)
    {
        var lines = new List<(double, double, int)>();
        foreach (var (slope, intercept, votes) in peaks)
        {
            double b = slope, a = intercept;
            foreach (double tol in new[] { 2.5, 1.5 })
            {
                int n = 0;
                double sy = 0, sx = 0, syy = 0, sxy = 0;
                for (int k = 0; k < xs.Length; k++)
                {
                    double dy = ys[k] - YMid;
                    if (Math.Abs(xs[k] - (a + b * dy)) > tol) continue;
                    n++; sy += dy; sx += xs[k]; syy += dy * dy; sxy += dy * xs[k];
                }
                if (n < 10) break;
                double det = n * syy - sy * sy;
                if (Math.Abs(det) < 1e-9) break;
                b = (n * sxy - sy * sx) / det;
                a = (sx - b * sy) / n;
            }
            lines.Add((b, a, votes));
        }
        return lines;
    }

    // Lines through one point (vx, vy) satisfy a = vx + b (YMid - vy): a straight line in (b, a).
    // Every pair of lines proposes one (at a plausible horizon height); the proposal whose inliers
    // have the most votes wins, refined by least squares weighted by votes.
    private static (double Vx, double Vy, List<double> Slopes)? FitVanishingPoint(List<(double Slope, double A, int Votes)> lines)
    {
        int n = lines.Count;
        if (n < 2) return null;
        bool[]? best = null;
        double bestScore = 0;
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double bi = lines[i].Slope, bj = lines[j].Slope;
                if (Math.Abs(bi - bj) < MinPairSlopeGap) continue;
                double c1 = (lines[i].A - lines[j].A) / (bi - bj);
                double c0 = lines[i].A - c1 * bi;
                double vy = YMid - c1;
                if (vy < MinVanishingY || vy > MaxVanishingY) continue;
                var inliers = new bool[n];
                double score = 0;
                for (int k = 0; k < n; k++)
                    if (Math.Abs(lines[k].A - (c0 + c1 * lines[k].Slope)) < 3.0 + 1.5 * Math.Abs(lines[k].Slope))
                    {
                        inliers[k] = true;
                        score += lines[k].Votes;
                    }
                if (best == null || score > bestScore) { best = inliers; bestScore = score; }
            }
        if (best == null || best.Count(x => x) < 2) return null;

        double sw = 0, sb = 0, sa = 0, sbb = 0, sba = 0;
        var slopes = new List<double>();
        for (int k = 0; k < n; k++)
        {
            if (!best[k]) continue;
            double w = lines[k].Votes, b = lines[k].Slope, a = lines[k].A;
            sw += w; sb += w * b; sa += w * a; sbb += w * b * b; sba += w * b * a;
            slopes.Add(b);
        }
        double det = sw * sbb - sb * sb;
        if (Math.Abs(det) < 1e-9) return null;
        double slope = (sw * sba - sb * sa) / det;
        return ((sa - slope * sb) / sw, YMid - slope, slopes);
    }
}
