using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// Phase 5: the session log (run.log) and its one redactor.
///
/// Two promises pinned headlessly:
///  1. The redactor (Core's RedactionAudit — the same one the log
///     viewer's share-time check uses) masks every credential shape
///     the spec names: key=value assignments, Authorization headers
///     (Bearer and Basic), bare scheme credentials, secret URL
///     parameters, and JSON credential fields — while leaving
///     ordinary log text untouched.
///  2. Nothing unredacted reaches disk: both DiagnosticLog (which
///     arenadesktop.log and run.log are written through) and
///     SessionLog redact before writing.
/// </summary>
public class SessionLogTests
{
    [Theory]
    [InlineData("api_key=sk-live-1234567890", "api_key = [redacted]")]
    [InlineData("the password: hunter2 was used", "the password = [redacted] was used")]
    [InlineData("Authorization: Bearer abc.def.ghi123", "Authorization: Bearer [redacted]")]
    [InlineData("Authorization: Basic dXNlcjpwYXNzd29yZA==", "Authorization: Basic [redacted]")]
    [InlineData("Authorization: abcdef1234567890", "Authorization: [redacted]")]
    [InlineData("sent with Bearer abcdef12345678 attached", "sent with Bearer [redacted] attached")]
    [InlineData("""{"api_key": "sk-123456", "user": "sam"}""", """{"api_key": "[redacted]", "user": "sam"}""")]
    [InlineData("""{"password": "hunter2"}""", """{"password": "[redacted]"}""")]
    public void Redact_MasksCredentialShapes(string input, string expected) =>
        Assert.Equal(expected, RedactionAudit.Redact(input));

    [Fact]
    public void Redact_StripsSecretUrlParameters()
    {
        var redacted = RedactionAudit.Redact(
            "GET https://arena.ai/callback?token=supersecret&next=/home failed");
        Assert.DoesNotContain("supersecret", redacted);
        Assert.DoesNotContain("token=", redacted);
        Assert.Contains("https://arena.ai/callback", redacted);
    }

    [Fact]
    public void Redact_LeavesOrdinaryLinesUntouched()
    {
        const string line = "Mode jump to battle; download finished in 3 s; settings saved.";
        Assert.Equal(line, RedactionAudit.Redact(line));
    }

    [Fact]
    public void Scan_FlagsTheNewCredentialShapes()
    {
        var findings = RedactionAudit.Scan(
            "Authorization: Bearer abcdef123456\n{\"token\": \"xyz\"}\nplain line");
        Assert.Contains(findings, f => f.Category == RedactionAudit.CredentialCategory && f.LineNumber == 1);
        Assert.Contains(findings, f => f.Category == RedactionAudit.CredentialCategory && f.LineNumber == 2);
        Assert.DoesNotContain(findings, f => f.LineNumber == 3);
    }

    [Fact]
    public void DiagnosticLog_RedactsBeforeWriting()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ArenaDesktop-RunLog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "run.log");
            var log = new DiagnosticLog(path);
            log.Info("startup with api_key=sk-should-not-survive and Authorization: Bearer abcdef123456");
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("sk-should-not-survive", text);
            Assert.DoesNotContain("abcdef123456", text);
            Assert.Contains("[redacted]", text);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SessionLog_RecordsKindsAndRedactsDetails()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ArenaDesktop-RunLog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "run.log");
            SessionLog.Record(path, "session-start");
            SessionLog.Record(path, "mode-jump", "battle");
            SessionLog.Record(path, "error", "failed with token=do-not-store-me");
            var text = File.ReadAllText(path);
            Assert.Contains("[session-start]", text);
            Assert.Contains("[mode-jump] battle", text);
            Assert.DoesNotContain("do-not-store-me", text);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
