using MRR.Devices;

namespace MRR.Tests;

/// <summary>CameraCalibration: turning calibration frames into an offset, and the JSON file.</summary>
public class CameraCalibrationTests
{
    private static SeamAnalysis Reading(double yawDeg, double sideMm, bool trusted = true) => new()
    {
        HasVanishingPoint = true,
        VanishingX = 0.5 + yawDeg * SeamDetector.VanishingShiftPerDeg,
        VanishingY = 0.2,
        LeftSlope = -(SeamDetector.SquareMm / 2 + sideMm) / 46,
        RightSlope = (SeamDetector.SquareMm / 2 - sideMm) / 46,
        Trusted = trusted,
        Verdict = trusted ? "trusted" : "seams on one side only",
    };

    [Fact]
    public void AgreeingFrames_AreAveraged()
    {
        var (offset, _) = CameraCalibration.FromReadings([Reading(-2.2, 1.0), Reading(-2.4, 1.6), Reading(-2.3, 1.3)], DateTime.Now);
        Assert.NotNull(offset);
        Assert.Equal(-2.3, offset!.YawDeg, 2);
        Assert.Equal(1.3, offset.SideMm, 1);
        Assert.Equal(3, offset.Frames);
    }

    [Fact]
    public void FewerThanTwoTrustedFrames_IsRefused()
    {
        var (offset, reason) = CameraCalibration.FromReadings([Reading(0, 0), Reading(0, 0, false), SeamAnalysis.None], DateTime.Now);
        Assert.Null(offset);
        Assert.Contains("only 1 of 3", reason);
    }

    [Fact]
    public void DisagreeingFrames_AreRefused()
    {
        Assert.Null(CameraCalibration.FromReadings([Reading(0, 0), Reading(0, 3)], DateTime.Now).Offset);
        Assert.Null(CameraCalibration.FromReadings([Reading(0, 0), Reading(1, 0)], DateTime.Now).Offset);
    }

    [Fact]
    public void ARobotPlacedFarOff_IsRefused()
    {
        Assert.Null(CameraCalibration.FromReadings([Reading(0, 20), Reading(0, 20)], DateTime.Now).Offset);
        Assert.Null(CameraCalibration.FromReadings([Reading(8, 0), Reading(8, 0)], DateTime.Now).Offset);
    }

    [Fact]
    public void Offsets_SurviveAReload()
    {
        var saved = CameraCalibration.FilePath;
        var path = Path.Combine(Path.GetTempPath(), $"mrr-camera-calibration-{Guid.NewGuid():N}.json");
        try
        {
            CameraCalibration.FilePath = path;
            CameraCalibration.Load();
            CameraCalibration.Set("AIM-TEST", new CameraCalibration.Offset(-2.25, 1.5, 3, new DateTime(2026, 11, 29)));
            CameraCalibration.Load();
            var offset = CameraCalibration.Get("aim-test");   // hostnames compare without case
            Assert.NotNull(offset);
            Assert.Equal(-2.25, offset!.YawDeg);
            Assert.Equal(1.5, offset.SideMm);
        }
        finally
        {
            CameraCalibration.FilePath = saved;
            CameraCalibration.Load();
            File.Delete(path);
        }
    }
}
