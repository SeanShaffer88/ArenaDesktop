namespace ArenaDesktop.Core;

/// <summary>One surface the README screenshot capture visits: a stable surface key and the file its PNG lands in.</summary>
public sealed record ScreenshotCaptureStep(string Surface, string FileName);

/// <summary>
/// The README screenshot capture plan (the <c>--capture-screenshots</c>
/// flag): the surfaces the capture mode photographs, in the order it
/// visits them, and the file each one lands in under
/// <c>docs/screenshots</c>. The names match the capture list in
/// docs/screenshots/CAPTURE.md where that list already names the shot.
/// Kept in Core so a test pins the plan — the README links these
/// files, and a rename must break a test, not a page. Every capture
/// is the real app on a real Windows run; there is no drawn or
/// mocked substitute for any step.
/// </summary>
public static class ScreenshotCapturePlan
{
    public static IReadOnlyList<ScreenshotCaptureStep> Steps { get; } = new[]
    {
        new ScreenshotCaptureStep("main-window", "main-window.png"),
        new ScreenshotCaptureStep("battle-lab", "battle-lab.png"),
        new ScreenshotCaptureStep("command-palette", "command-palette.png"),
        new ScreenshotCaptureStep("settings", "settings.png"),
        new ScreenshotCaptureStep("diagnostics", "diagnostics.png"),
    };
}
