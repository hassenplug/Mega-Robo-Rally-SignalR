// Scratch: seam readings (with vanishing point and slopes) for the files listed on stdin.
using MRR; using System.Globalization;
var inv = CultureInfo.InvariantCulture;
string? line;
while ((line = Console.In.ReadLine()) != null)
{
    var a = SeamDetector.Analyze(File.ReadAllBytes(line));
    Console.WriteLine(string.Join(",", Path.GetFileName(line), a.VanishingX.ToString("F4", inv), a.VanishingY.ToString("F4", inv),
        (a.LeftSlope ?? 0).ToString("F4", inv), (a.RightSlope ?? 0).ToString("F4", inv), a.Trusted ? "1" : "0", (a.SideMm ?? 0).ToString("F1", inv), a.AheadMm is double z ? z.ToString("F1", inv) : "", a.CrossSeamY is double cy ? cy.ToString("F4", inv) : ""));
}
