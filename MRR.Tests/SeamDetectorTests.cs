namespace MRR.Tests;

/// <summary>
/// SeamDetector on real end-of-phase frames from the 2026-11-28 game (MRR.Tests/TestData/seams, copied
/// from /home/mrr/images/phase). The expected values are the scratch prototype's (Python, PIL), which
/// this port matched on all 700 game frames: same trust decision on 273 of 275 prototype-trusted
/// frames, heading within 0.08 degrees and sideways within 0.9 mm (2026-11-29). The frames were
/// checked by eye only for the cases noted.
/// </summary>
public class SeamDetectorTests
{
    private static byte[] Frame(string file) => File.ReadAllBytes(FindTestData(file));

    [Theory]
    [InlineData("T05_P4_Twitch_AIM-328D8418_153957_129.jpg", -2.09, -3.63)]   // plain tile; the two-corner detector reads it too (heading -1.9)
    [InlineData("T05_P2_Hulk_X90_AIM-3A8A8B18_153913_164.jpg", -0.83, -0.44)] // gear tile: the two-corner detector can't read it
    [InlineData("T05_P1_Hulk_X90_AIM-3A8A8B18_153852_631.jpg", -0.40, -4.90)] // flag tile
    [InlineData("T06_P1_Twitch_AIM-328D8418_154442_483.jpg", 1.01, -14.69)]   // well left of center (by eye): PhaseCorrection would nudge
    [InlineData("T14_P3_Hulk_X90_AIM-3A8A8B18_162244_584.jpg", -2.43, 26.17)] // well right (by eye): more than PhaseCorrection acts on
    public void TrustedFrames_ReadHeadingAndSideways(string file, double yawDeg, double sideMm)
    {
        var a = SeamDetector.Analyze(Frame(file));

        Assert.True(a.Trusted, a.Verdict);
        Assert.Equal(yawDeg, a.YawDeg, 0.15);
        Assert.Equal(sideMm, a.SideMm!.Value, 1.0);
        Assert.InRange(a.CameraHeightMm!.Value, 43, 48);
    }

    [Theory]
    [InlineData("T05_P1_Spinbot_AIM-427D7018_153852_564.jpg", "unstable")]                  // the two samplings disagree
    [InlineData("T05_P3_Trundlebot_AIM-12598D18_153936_251.jpg", "camera height")]         // conveyor stripes taken for seams
    [InlineData("T05_P2_Trundlebot_AIM-12598D18_153913_063.jpg", "seams on one side only")] // another robot right in front
    [InlineData("T05_P5_Twonky_AIM-426E8118_154011_394.jpg", "no vanishing point")]        // facing the rail up close
    [InlineData("T22_P1_Smashbot_AIM-1AA57518_170454_590.jpg", "no vanishing point")]      // dark
    [InlineData("T23_P1_Trundlebot_AIM-12598D18_170755_281.jpg", "camera height")]         // set aside off the board (by eye)
    public void UnusableFrames_AreNotTrusted(string file, string verdict)
    {
        var a = SeamDetector.Analyze(Frame(file));

        Assert.False(a.Trusted);
        Assert.StartsWith(verdict, a.Verdict);
    }

    // Forward distance to the cross seam (2026-12-08 evening game). The first two robots were ~25 mm too far
    // forward; the old window (78-161 mm) missed their seam and read the next one, a square further
    // (152.6 and 153.5). The third read the edge of a printed conveyor (121.0) instead of the seam just
    // below it. Checked by eye.
    [Theory]
    [InlineData("T04_P1_Twitch_AIM-1AA57518_204317_804.jpg", 79.0)]
    [InlineData("T15_P1_Hulk_X90_AIM-3A8A8B18_211754_551.jpg", 76.9)]
    [InlineData("T16_P5_Spinbot_AIM-426E8118_205210_579.jpg", 89.4)]
    public void CrossSeam_IsTheOneWithinHalfASquare(string file, double aheadMm)
    {
        var a = SeamDetector.Analyze(Frame(file));

        Assert.True(a.Trusted, a.Verdict);
        Assert.Equal(aheadMm, a.AheadMm!.Value, 1.0);
    }

    [Fact]
    public void NotAnImage_NoReading()
    {
        var a = SeamDetector.Analyze([1, 2, 3]);
        Assert.False(a.HasVanishingPoint);
        Assert.False(a.Trusted);
    }

    // A floor line X mm to the side of a camera h mm up has image slope X / h. A robot 10 mm right of
    // its column's center, camera 46 mm up: seams at X = -48.1 and +28.1.
    [Fact]
    public void SideAndCameraHeight_FollowFromTheSlopes()
    {
        var a = new SeamAnalysis { HasVanishingPoint = true, VanishingX = 0.5, VanishingY = 0.2,
                                   LeftSlope = -48.1 / 46, RightSlope = 28.1 / 46 };
        Assert.Equal(10.0, a.SideMm!.Value, 6);
        Assert.Equal(46.0, a.CameraHeightMm!.Value, 6);
        Assert.Equal(0.0, a.YawDeg, 6);
    }

    private static string FindTestData(string fileName)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "MRR.Tests", "TestData", "seams", fileName);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"MRR.Tests/TestData/seams/{fileName} not found above the test output directory.");
    }
}
