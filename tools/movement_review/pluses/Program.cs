// Scratch: two-corner detection (FindPluses + IsPlausible) for the files listed on stdin.
using MRR; using System.Globalization;
var inv = CultureInfo.InvariantCulture;
string? line;
while ((line = Console.In.ReadLine()) != null)
{
    var r = GridAlignmentAgent.FindPluses(File.ReadAllBytes(line));
    bool ok = r.Found && GridAlignmentAgent.IsPlausible(r);
    Console.WriteLine(string.Join(",", Path.GetFileName(line), ok ? "1" : "0", r.LeftPlusY.ToString("F4", inv), r.RightPlusY.ToString("F4", inv), r.MidY.ToString("F4", inv), r.VanishingY.ToString("F4", inv)));
}
