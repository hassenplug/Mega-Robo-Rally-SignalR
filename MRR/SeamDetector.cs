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
    // The seam taken is the one nearest AheadNominalMm, in mm, within half a square of it (2026-12-08;
    // was within 35% of the pixel offset, 78-161 mm). Seams are a square apart, so only one can
    // qualify. The old window cut off at 78 mm: a robot ~25 mm too far forward read the seam a square
    // further, ~150 mm (10 such readings in the 2026-12-08 evening game, all left for the GM).
    public const double FocalPx = 408, AheadNominalMm = 105, AheadWindowMm = SquareMm / 2;
    private const double CrossMinScore = 0.55, CrossInset = 0.12;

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

    public static SeamAnalysis Analyze(byte[] imageData)
    {
        try
        {
            var luma = FullLuma(imageData);
            var a = AnalyzeHalf(Half(luma, 0));
            if (!a.Trusted) return a;
            var b = AnalyzeHalf(Half(luma, 1));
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
        catch (Exception ex)
        {
            Console.WriteLine($"[seams] analysis error: {ex.Message}");
            return SeamAnalysis.None;
        }
    }

    // The cross seam inside the robot's column (full resolution): rows where a thin, flat dark line
    // runs across most of the column between the two column seams (tilts up to +-0.06 tried), the
    // strongest first; the one nearest AheadNominalMm ahead (in mm, within half a square) is taken.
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

        // Strong rows, 6 px apart at least, then the one nearest AheadNominalMm (in mm) within the window.
        var peaks = new List<int>();
        foreach (int y in Enumerable.Range(0, fh).Where(y => score[y] >= CrossMinScore).OrderByDescending(y => score[y]))
            if (peaks.All(p => Math.Abs(p - y) > 6)) peaks.Add(y);
        int? best = null;
        double bestErr = double.MaxValue;
        foreach (int y in peaks)
        {
            if (y <= vy) continue;
            double err = Math.Abs(focalH / (y - vy) - AheadNominalMm);
            if (err > AheadWindowMm || err >= bestErr) continue;
            best = y; bestErr = err;
        }
        return best is int row ? a with { CrossSeamY = (double)row / fh, AheadMm = focalH / (row - vy) } : a;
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

    // One sampling: seam pixels, the strongest lines, their vanishing point, the column's seams.
    private static SeamAnalysis AnalyzeHalf(float[] gray)
    {
        var mask = ThinDarkSteep(gray);
        var (xs, ys) = Pixels(mask);
        var lines = Refine(xs, ys, Peaks(HoughSteep(xs, ys)));
        var vp = FitVanishingPoint(lines);
        if (vp == null) return SeamAnalysis.None;
        var (vx, vy, slopes) = vp.Value;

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
        return analysis with { Trusted = verdict == "trusted", Verdict = verdict };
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
