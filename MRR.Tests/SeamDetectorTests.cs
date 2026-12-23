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

    // A belt running across the square beyond the one ahead (2026-12-19). Its tick row and black band are
    // lines too, 20-35 mm past the seam. Taking the line nearest 105 mm read these robots 12-19 mm too far
    // forward as 8-16 mm too far back (120.1, 120.0, 112.2), and they were nudged further forward. The seam
    // is the strong line nearest the camera, or the other line of its double line. Checked by eye, and by the
    // column's width at that row.
    [Theory]
    [InlineData("T13_P1_Twitch_AIM-427D7018_195345_425.jpg", 86.6)]
    [InlineData("T13_P5_Hulk_X90_AIM-3A8A8B18_195513_981.jpg", 85.3)]
    [InlineData("T17_P3_Spinbot_AIM-1AA57518_200820_725.jpg", 91.5)]
    public void CrossSeam_BeltBeyond_IsTheStrongLineNearestTheCamera(string file, double aheadMm)
    {
        var a = SeamDetector.Analyze(Frame(file));

        Assert.True(a.Trusted, a.Verdict);
        Assert.Equal(aheadMm, a.AheadMm!.Value, 1.0);
    }

    // The belt reading (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Belt reading"), on frames facing a belt. The
    // expected values are the prototype's (tools/movement_review/belt_proto.py, camera height 46.2 mm), which
    // this port matched on 3,878 of 3,885 frames (the rest sit on a 0.75 threshold), within 0.01 mm at p99.
    // These five have the top 100 rows (the room above the board's rail) blanked; the detector never looks
    // there, and their readings didn't change. Pair, left and right seam checked by eye. On none of them does
    // the detector trust the two seams nearest the middle: it takes belt print for a seam.
    [Theory]
    [InlineData("T13_P3_Spinbot_AIM-1A5E7918_131524_711.jpg", 3.23, "pair")]         // centred on the belt; an independent fit of the belt print reads +4.0
    [InlineData("T03_P4_Spinbot_AIM-1AA57518_213940_301.jpg", -19.50, "left seam")]  // the right seam is off the frame; the fit reads -21.0
    [InlineData("T15_P2_Spinbot_AIM-1AA57518_200151_187.jpg", 5.25, "right seam")]  // belt beside on the left: its seam is dark on that side
    public void Belt_ReadsSidewaysFromTheSeamsWithLightMargins(string file, double sideMm, string verdict)
    {
        var a = SeamDetector.Analyze(Frame(file), belt: true);

        Assert.False(a.Trusted);
        Assert.Equal(verdict, a.BeltVerdict);
        Assert.Equal(sideMm, a.BeltSideMm!.Value, 0.3);
        Assert.InRange(a.BeltCentre!.Value, 0.2, 0.5);   // the black band down the middle
    }

    // The board put a belt ahead, but the camera looks down a plain column (by eye): the robot was ~62 mm off its
    // square. The two seams read are the plain column's (+15.5 mm), and the game nudged it 14 mm the wrong way.
    [Fact]
    public void Belt_Guard_LightColumnMiddle_NoReading()
    {
        var a = SeamDetector.Analyze(Frame("T03_P5_Trundlebot_AIM-427D7018_213957_931.jpg"), belt: true);

        Assert.True(a.Trusted);                     // the two-seam reading is fine, for the wrong column
        Assert.Null(a.BeltSideMm);
        Assert.StartsWith("column middle is light", a.BeltVerdict);
        Assert.True(a.BeltCentre >= SeamDetector.BeltCentreDark);
    }

    // A fast belt running across the view right in front: no lines with light floor on both sides.
    [Fact]
    public void Belt_AcrossTheView_NoReading()
    {
        var a = SeamDetector.Analyze(Frame("T09_P3_Spinbot_AIM-1AA57518_194222_353.jpg"), belt: true);

        Assert.Null(a.BeltSideMm);
        Assert.Equal("no seam light on both sides", a.BeltVerdict);
    }

    // Asking for the belt reading changes nothing else; without asking, there is none.
    [Theory]
    [InlineData("T05_P4_Twitch_AIM-328D8418_153957_129.jpg")]   // trusted, plain tile
    [InlineData("T13_P3_Spinbot_AIM-1A5E7918_131524_711.jpg")]  // not trusted, belt
    public void Belt_OnlyAddsTheBeltFields(string file)
    {
        var plain = SeamDetector.Analyze(Frame(file));
        var belt = SeamDetector.Analyze(Frame(file), belt: true);

        Assert.Null(plain.BeltVerdict);
        Assert.Null(plain.BeltSideMm);
        Assert.NotNull(belt.BeltVerdict);
        Assert.Equal(plain, belt with { BeltSideMm = null, BeltVerdict = null, BeltCentre = null });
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
