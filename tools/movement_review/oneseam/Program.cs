// Scratch (BOARD_AWARE_ALIGNMENT_DESIGN.md, "One-seam test"): for each frame path on stdin, the game's
// SeamDetector.Analyze result, plus every line the detector found in each of its two samplings and which of
// them pass through the vanishing point. The detector's steps are private, so they are called by reflection;
// MRR is not changed. Output: one CSV line per frame, in input order. Lines are "slope:a:votes:inlier" joined
// with ';' (x = a + slope * (y - 159.5) in the 320x240 half frame; slope = dx/dy, the ratio SideMm uses).
// The last three columns are the game's belt reading (SeamDetector.Analyze with belt: true) for every frame,
// belt ahead or not ("Belt reading"); then the same reading over the square beyond (beyond: true, 2026-12-30).
// --time N: instead, the mean time of Analyze without and with the belt reading over the first N frames, one thread.
using MRR; using System.Globalization; using System.Reflection;
var inv = CultureInfo.InvariantCulture;
var t = typeof(SeamDetector);
MethodInfo M(string name) => t.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
    ?? throw new MissingMethodException(name);
var fullLuma = M("FullLuma"); var half = M("Half"); var thin = M("ThinDarkSteep"); var pixels = M("Pixels");
var hough = M("HoughSteep"); var peaks = M("Peaks"); var refine = M("Refine"); var fit = M("FitVanishingPoint");
string F(double? v, string f = "F4") => v is double d ? d.ToString(f, inv) : "";

string Sampling(int[] luma, int offset)
{
    var gray = (float[])half.Invoke(null, [luma, offset])!;
    var mask = (bool[])thin.Invoke(null, [gray])!;
    var (xs, ys) = ((int[], int[]))pixels.Invoke(null, [mask])!;
    var acc = hough.Invoke(null, [xs, ys])!;
    var pk = peaks.Invoke(null, [acc])!;
    var lines = (List<(double Slope, double A, int Votes)>)refine.Invoke(null, [xs, ys, pk])!;
    var vp = ((double Vx, double Vy, List<double> Slopes)?)fit.Invoke(null, [lines]);
    var inl = vp?.Slopes ?? [];
    string ls = string.Join(";", lines.Select(l => $"{l.Slope.ToString("F4", inv)}:{l.A.ToString("F2", inv)}:{l.Votes}:{(inl.Contains(l.Slope) ? 1 : 0)}"));
    return string.Join(",", F(vp?.Vx, "F2"), F(vp?.Vy, "F2"), ls);
}

var paths = new List<string>(); string? line;
while ((line = Console.In.ReadLine()) != null) if (line.Trim() != "") paths.Add(line.Trim());
if (args.Length == 2 && args[0] == "--time")
{
    var frames = paths.Take(int.Parse(args[1])).Select(File.ReadAllBytes).ToList();
    foreach (bool belt in new[] { false, true, false, true })
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var f in frames) SeamDetector.Analyze(f, belt);
        Console.WriteLine($"belt {belt}: {sw.Elapsed.TotalMilliseconds / frames.Count:F0} ms a frame ({frames.Count} frames)");
    }
    return;
}
var outLines = new string[paths.Count]; int done = 0;
Parallel.For(0, paths.Count, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i =>
{
    try
    {
        var bytes = File.ReadAllBytes(paths[i]);
        var a = SeamDetector.Analyze(bytes, belt: true, beyond: true);
        var luma = (int[])fullLuma.Invoke(null, [bytes])!;
        outLines[i] = string.Join(",", Path.GetFileName(paths[i]), a.Trusted ? "1" : "0", "\"" + a.Verdict.Replace("\"", "'") + "\"",
            F(a.LeftSlope), F(a.RightSlope), F(a.CameraHeightMm, "F2"), F(a.SideMm, "F2"), F(a.HasVanishingPoint ? a.YawDeg : null, "F2"),
            F(a.VanishingX), F(a.VanishingY), F(a.AheadMm, "F1"), Sampling(luma, 0), Sampling(luma, 1),
            F(a.BeltSideMm, "F2"), "\"" + (a.BeltVerdict ?? "") + "\"", F(a.BeltCentre, "F3"),
            F(a.FarSideMm, "F2"), "\"" + (a.FarVerdict ?? "") + "\"");
    }
    catch (Exception ex) { outLines[i] = $"{Path.GetFileName(paths[i])},error,\"{ex.Message.Replace("\"", "'")}\""; }
    int n = Interlocked.Increment(ref done);
    if (n % 200 == 0) Console.Error.WriteLine($"{n}/{paths.Count}");
});
Console.WriteLine("file,trusted,verdict,left_slope,right_slope,height_mm,side_mm,yaw_deg,vx,vy,ahead_mm,vx0,vy0,lines0,vx1,vy1,lines1,belt_side_mm,belt_verdict,belt_centre,far_side_mm,far_verdict");
foreach (var o in outLines) Console.WriteLine(o);
