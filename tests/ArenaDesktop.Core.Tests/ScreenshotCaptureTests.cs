using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// The --capture-screenshots flag and the plan it runs: the flag is a
/// CI-only door (a normal launch never carries it), its folder value
/// follows the same rules as --profile's value, and the plan's file
/// names are the ones the README links — a rename must fail here,
/// not on the published page.
/// </summary>
public class ScreenshotCaptureTests
{
    [Fact]
    public void CommandLine_CaptureScreenshots_TakesTheNextArgumentAsTheFolder()
    {
        var options = CommandLine.Parse(new[] { "--capture-screenshots", @"C:\shots" });
        Assert.Equal(@"C:\shots", options.CaptureScreenshotsFolder);
        Assert.Empty(options.Unknown);
    }

    [Fact]
    public void CommandLine_CaptureScreenshots_TakesTheEqualsForm()
    {
        var options = CommandLine.Parse(new[] { "--capture-screenshots=D:\\out dir" });
        Assert.Equal(@"D:\out dir", options.CaptureScreenshotsFolder);
    }

    [Fact]
    public void CommandLine_CaptureScreenshots_ValuelessFlagCapturesNothing()
    {
        // Like --profile with no value: the flag alone is not an
        // error and must not swallow the next flag as a folder.
        var options = CommandLine.Parse(new[] { "--capture-screenshots", "--settings" });
        Assert.Null(options.CaptureScreenshotsFolder);
        Assert.True(options.OpenSettings);

        var bare = CommandLine.Parse(new[] { "--capture-screenshots" });
        Assert.Null(bare.CaptureScreenshotsFolder);
    }

    [Fact]
    public void CommandLine_NoCaptureFlagMeansNoCapture()
    {
        var options = CommandLine.Parse(Array.Empty<string>());
        Assert.Null(options.CaptureScreenshotsFolder);
    }

    [Fact]
    public void CapturePlan_VisitsTheFiveReadmeSurfacesInOrder()
    {
        var steps = ScreenshotCapturePlan.Steps;
        Assert.Equal(
            new[] { "main-window", "battle-lab", "command-palette", "settings", "diagnostics" },
            steps.Select(s => s.Surface).ToArray());
        Assert.Equal(
            new[] { "main-window.png", "battle-lab.png", "command-palette.png", "settings.png", "diagnostics.png" },
            steps.Select(s => s.FileName).ToArray());
        // One file per surface, and every file is a PNG.
        Assert.Equal(steps.Count, steps.Select(s => s.FileName).Distinct().Count());
        Assert.All(steps, s => Assert.EndsWith(".png", s.FileName));
    }

    [Fact]
    public void UsageText_DocumentsTheCaptureFlag()
    {
        Assert.Contains("--capture-screenshots", CommandLineUsage.Text("1.0.0"));
    }
}
