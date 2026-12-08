namespace ArenaDesktop.Core;

/// <summary>
/// One launch's self-measurement: the time from process start to the
/// first completed navigation, the working set at that same moment
/// (the app plus its WebView2 processes, as a <see cref="MemorySnapshot"/>),
/// and how many tabs were open. The shell captures it exactly once per
/// launch, at first navigation; the record is the raw material for the
/// PERFORMANCE.md baseline, so it holds only what a real run measured
/// — nothing here is estimated, and a piece the shell could not read
/// stays absent rather than carrying a plausible-looking zero.
/// </summary>
public sealed record LaunchMeasurement(
    DateTimeOffset CapturedUtc,
    long? FirstNavigationMs,
    MemorySnapshot? Memory,
    int OpenTabCount)
{
    /// <summary>
    /// Build the record from the launch's pieces. The capture time is
    /// the memory reading's own stamp when there is one (the two are
    /// taken back to back), else the launch's start. A negative tab
    /// count is garbage and reads as zero, the same clamp
    /// <see cref="MemoryReadout"/> applies to byte counts.
    /// </summary>
    public static LaunchMeasurement FromTimings(
        StartupTimings timings, MemorySnapshot? memory, int openTabCount) =>
        new(
            memory?.AtUtc ?? timings.StartedUtc,
            timings.FirstNavigationMs,
            memory,
            Math.Max(0, openTabCount));

    /// <summary>One line for run.log and the Diagnostics report: the three facts, in the order a reader asks for them.</summary>
    public string Describe()
    {
        var page = FirstNavigationMs is { } ms ? $"first page {ms} ms" : "first page —";
        var memory = Memory is { } snapshot ? $"memory {snapshot.Describe()}" : "memory not available";
        var tabs = OpenTabCount == 1 ? "1 tab open" : $"{OpenTabCount} tabs open";
        return $"{page} · {memory} · {tabs}";
    }
}
