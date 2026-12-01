using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// The Downloads window's file-deletion policy (2026-12-01 architecture
/// audit): the identity/failure bookkeeping moved from the window into
/// Core's <see cref="DownloadFileDeletion"/>, so these tests pin it
/// headlessly with a fake delete delegate — no disk involved.
/// </summary>
public class DownloadDeletionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    // The file name is a parameter, not Path.GetFileName(path): the
    // records describe Windows paths, and this suite also runs on
    // non-Windows hosts whose separator rules differ.
    private static DownloadRecord Rec(string path, int minutesAgo, string? name = null) => new()
    {
        FileName = name ?? path[(path.LastIndexOf('\\') + 1)..],
        FullPath = path,
        SizeBytes = 1024,
        CompletedUtc = T0.AddMinutes(-minutesAgo),
    };

    [Fact]
    public void AllDeletesSucceed_EverythingSelectedIsCleared()
    {
        var a = Rec(@"C:\Downloads\a.zip", 5);
        var b = Rec(@"C:\Downloads\b.zip", 3);
        var attempted = new List<string>();

        var outcome = DownloadFileDeletion.DeleteFiles([a, b], [a, b],
            r => { attempted.Add(r.FullPath); return null; });

        Assert.Equal([a.FullPath, b.FullPath], attempted);
        Assert.Equal([a, b], outcome.Cleared);
        Assert.Empty(outcome.Failed);
    }

    [Fact]
    public void AFailureKeepsOnlyItsOwnEntry_AndReportsTheError()
    {
        var a = Rec(@"C:\Downloads\a.zip", 5);
        var b = Rec(@"C:\Downloads\b.zip", 3);

        var outcome = DownloadFileDeletion.DeleteFiles([a, b], [a, b],
            r => r == b ? "the file is in use" : null);

        Assert.Equal([a], outcome.Cleared);
        var failure = Assert.Single(outcome.Failed);
        Assert.Same(b, failure.Record);
        Assert.Equal("the file is in use", failure.Error);
    }

    [Fact]
    public void SameNameDifferentFolders_FailureMatchesByIdentityNotName()
    {
        // Two downloads of the same file name into different folders are
        // two ordinary records: failing to delete one must not clear
        // the other's entry, and vice versa.
        var first = Rec(@"C:\One\report.pdf", 9);
        var second = Rec(@"C:\Two\report.pdf", 4);
        Assert.Equal(first.FileName, second.FileName);

        var outcome = DownloadFileDeletion.DeleteFiles([first, second], [first, second],
            r => r.FullPath.StartsWith(@"C:\One", StringComparison.Ordinal) ? "locked" : null);

        Assert.Equal([second], outcome.Cleared);
        Assert.Same(first, Assert.Single(outcome.Failed).Record);
    }

    [Fact]
    public void SamePathDifferentTimes_AreDifferentRecords()
    {
        // The same file downloaded twice: identity includes the
        // completion time, so a failure on the newer record does not
        // keep the older one's entry.
        var older = Rec(@"C:\Downloads\a.zip", 30);
        var newer = Rec(@"C:\Downloads\a.zip", 2);
        Assert.NotEqual(DownloadFileDeletion.KeyOf(older), DownloadFileDeletion.KeyOf(newer));

        var outcome = DownloadFileDeletion.DeleteFiles([older, newer], [older, newer],
            r => r == newer ? "locked" : null);

        Assert.Equal([older], outcome.Cleared);
        Assert.Same(newer, Assert.Single(outcome.Failed).Record);
    }

    [Fact]
    public void AMissingFileIsNeverAttempted_ButItsEntryIsCleared()
    {
        var present = Rec(@"C:\Downloads\here.zip", 5);
        var missing = Rec(@"C:\Downloads\gone.zip", 8);
        var attempted = new List<string>();

        var outcome = DownloadFileDeletion.DeleteFiles([present, missing], [present],
            r => { attempted.Add(r.FullPath); return null; });

        Assert.Equal([present.FullPath], attempted);
        Assert.Equal([present, missing], outcome.Cleared);
        Assert.Empty(outcome.Failed);
    }

    [Fact]
    public void NothingPresent_NothingAttempted_AllCleared()
    {
        var a = Rec(@"C:\Downloads\a.zip", 5);

        var outcome = DownloadFileDeletion.DeleteFiles([a], [],
            _ => throw new InvalidOperationException("must not be called"));

        Assert.Equal([a], outcome.Cleared);
        Assert.Empty(outcome.Failed);
    }
}
