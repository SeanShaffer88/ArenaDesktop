using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// The launch self-measurement: one record per launch, built from the
/// startup timings, the memory reading taken at the same moment, and
/// the open tab count. The record feeds run.log and the Diagnostics
/// report, and it is the raw material for the PERFORMANCE.md baseline
/// — so what it must never do is invent a value for a piece the shell
/// could not read.
/// </summary>
public class LaunchMeasurementTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static StartupTimings Timings(long? firstNavigationMs) => new()
    {
        StartedUtc = T0,
        WindowShownMs = 120,
        WebViewReadyMs = 900,
        FirstNavigationMs = firstNavigationMs,
    };

    private static MemorySnapshot Memory() => new(T0.AddSeconds(2), 50_000_000, 320_000_000, 3);

    [Fact]
    public void FromTimings_CarriesTheFirstPageTimeAndTabCount()
    {
        var record = LaunchMeasurement.FromTimings(Timings(2041), Memory(), openTabCount: 3);
        Assert.Equal(2041, record.FirstNavigationMs);
        Assert.Equal(3, record.OpenTabCount);
        Assert.NotNull(record.Memory);
    }

    [Fact]
    public void FromTimings_StampsTheMemoryReadingTime()
    {
        // The memory reading is taken at the capture moment, so its
        // stamp is the record's; with no reading, the launch start is
        // the only honest stamp left.
        Assert.Equal(T0.AddSeconds(2),
            LaunchMeasurement.FromTimings(Timings(2041), Memory(), 1).CapturedUtc);
        Assert.Equal(T0,
            LaunchMeasurement.FromTimings(Timings(2041), null, 1).CapturedUtc);
    }

    [Fact]
    public void FromTimings_ClampsANegativeTabCountToZero()
    {
        var record = LaunchMeasurement.FromTimings(Timings(2041), Memory(), openTabCount: -2);
        Assert.Equal(0, record.OpenTabCount);
        Assert.Contains("0 tabs open", record.Describe());
    }

    [Fact]
    public void Describe_NamesAllThreeFacts()
    {
        var text = LaunchMeasurement.FromTimings(Timings(2041), Memory(), openTabCount: 3).Describe();
        Assert.Contains("first page 2041 ms", text);
        Assert.Contains("WebView2", text);
        Assert.Contains("3 tabs open", text);
    }

    [Fact]
    public void Describe_UsesTheSingularForOneTab()
    {
        var text = LaunchMeasurement.FromTimings(Timings(2041), Memory(), openTabCount: 1).Describe();
        Assert.Contains("1 tab open", text);
        Assert.DoesNotContain("1 tabs open", text);
    }

    [Fact]
    public void Describe_StaysHonestWhenPiecesAreMissing()
    {
        // No first-page time and no memory reading: the line says so
        // for each, instead of printing a zero that looks measured.
        var text = LaunchMeasurement.FromTimings(Timings(null), null, openTabCount: 1).Describe();
        Assert.Contains("first page —", text);
        Assert.Contains("memory not available", text);
    }

    [Fact]
    public void DiagnosticsReport_ShowsTheLaunchRecordWhenCollected()
    {
        var report = DiagnosticsReport.Compose(new DiagnosticsData
        {
            AppVersion = "0.25.0",
            SettingsPath = "settings.json",
            LogPath = "arenadesktop.log",
            ProfileDir = "profile",
            Launch = LaunchMeasurement.FromTimings(Timings(2041), Memory(), openTabCount: 2),
        });
        Assert.Contains("Launch measurement", report);
        Assert.Contains("first page 2041 ms", report);
        Assert.Contains("2 tabs open", report);
    }

    [Fact]
    public void DiagnosticsReport_OmitsTheLaunchSectionWhenNotCollected()
    {
        var report = DiagnosticsReport.Compose(new DiagnosticsData
        {
            AppVersion = "0.25.0",
            SettingsPath = "settings.json",
            LogPath = "arenadesktop.log",
            ProfileDir = "profile",
        });
        Assert.DoesNotContain("Launch measurement", report);
    }
}
