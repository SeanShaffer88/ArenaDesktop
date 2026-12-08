using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArenaDesktop.Core;

// ──────────────────────── release channels (S9 #88) ────────────────────────

/// <summary>
/// Which GitHub releases the update checker may offer (v0.13.0, S9 #88).
/// Stable is the default and the safe answer for anything unrecognized:
/// a stable user must NEVER be offered a pre-release.
/// </summary>
public enum UpdateChannel
{
    /// <summary>Stable releases only (GitHub's /latest semantics).</summary>
    Stable,

    /// <summary>Stable releases plus pre-releases, for users who opted in with the warning shown.</summary>
    IncludePrereleases,
}

/// <summary>The user-facing name of a release channel (v0.14.0, S10 #89/#94 — Diagnostics and About read the same words Settings shows).</summary>
public static class UpdateChannelText
{
    public static string Label(UpdateChannel channel) => channel switch
    {
        UpdateChannel.IncludePrereleases => "Stable + pre-releases",
        _ => "Stable",
    };
}

/// <summary>How often the automatic (non-manual) update check runs (v0.13.0, S9 #83).</summary>
public enum UpdateCheckFrequency
{
    /// <summary>Once per launch — the behavior the app has always had.</summary>
    EveryLaunch,

    /// <summary>At most once a day.</summary>
    Daily,

    /// <summary>At most once a week.</summary>
    Weekly,

    /// <summary>Never automatically; the ⋯ menu's manual check always works.</summary>
    ManualOnly,
}

/// <summary>How long an update reminder is snoozed (v0.13.0, S9 #83).</summary>
public enum UpdateSnooze
{
    /// <summary>Remind me tomorrow (+1 day).</summary>
    Tomorrow,

    /// <summary>Remind me next week (+7 days).</summary>
    NextWeek,
}

/// <summary>One downloadable asset of a GitHub release (name + browser download URL + size).</summary>
public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

/// <summary>
/// One GitHub release as the update checker needs it (v0.13.0, S9 #88):
/// tag, pre-release flag, page URL, and its assets. Parsed from the
/// releases LIST endpoint (the check can no longer use /latest, which
/// structurally hides pre-releases from the opt-in channel). Since
/// v0.3.0 the release also carries its notes (the GitHub release body,
/// markdown) — the list payload already includes it, so the update
/// window can show what changed without a second call. The body is
/// public release text; it is never logged.
/// </summary>
public sealed record GitHubRelease(
    string Tag,
    bool IsPrerelease,
    string PageUrl,
    IReadOnlyList<ReleaseAsset> Assets,
    string Notes = "")
{
    /// <summary>The release's assets by exact name (ordinal — asset names are exact).</summary>
    public ReleaseAsset? FindAsset(string name) =>
        Assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));
}

/// <summary>
/// Parsing GitHub's releases list and picking the release a given
/// channel may offer (v0.13.0, S9 #81/#83/#88). Pure logic; the HTTP
/// calls live in the shell's UpdateService.
/// </summary>
public static class ReleaseSelection
{
    /// <summary>The releases LIST endpoint — unlike /latest it includes pre-releases, which the channel filter then governs.</summary>
    public const string ReleasesApiUrl =
        "https://api.github.com/repos/SeanShaffer88/ArenaDesktop/releases?per_page=20";

    /// <summary>
    /// Parse a releases-list JSON body. Tolerant by design (the caller
    /// treats any failure as "no update info"): unparseable bodies and
    /// entries without a tag drop out; missing asset fields degrade to
    /// empty values rather than failing the whole list.
    /// </summary>
    public static IReadOnlyList<GitHubRelease> ParseReleasesJson(string json)
    {
        var result = new List<GitHubRelease>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return result;
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                var tag = GetString(entry, "tag_name");
                if (string.IsNullOrWhiteSpace(tag))
                    continue;
                var assets = new List<ReleaseAsset>();
                if (entry.TryGetProperty("assets", out var assetsEl)
                    && assetsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assetsEl.EnumerateArray())
                    {
                        var name = GetString(a, "name");
                        var url = GetString(a, "browser_download_url");
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                            continue;
                        var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var v) ? v : 0;
                        assets.Add(new ReleaseAsset(name, url, size));
                    }
                }
                result.Add(new GitHubRelease(
                    tag,
                    entry.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True,
                    GetString(entry, "html_url") ?? "",
                    assets,
                    GetString(entry, "body") ?? ""));
            }
        }
        catch
        {
            // Any malformed body reads as "no releases" — never an error.
        }
        return result;
    }

    private static string? GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    /// <summary>
    /// The release to offer this user, or null when nothing on their
    /// channel is newer. Rules (all pinned by tests):
    /// - a candidate's base version must beat the running version —
    ///   updates only, never a downgrade;
    /// - Stable channel: only non-prerelease releases without a tag
    ///   suffix (belt-and-braces — the flag and the suffix must agree);
    /// - Pre-release channel: stable beats a pre-release at the SAME
    ///   base version, and a running pre-release is offered its own
    ///   base version's stable release (moving back to stable is not a
    ///   downgrade);
    /// - drafts never appear in the API response for this repo's
    ///   unauthenticated calls, and unparseable tags are skipped.
    /// </summary>
    public static GitHubRelease? SelectNewest(
        IEnumerable<GitHubRelease> releases, Version current,
        UpdateChannel channel, bool currentIsPrerelease = false)
    {
        var cur = Base(current);
        GitHubRelease? best = null;
        var bestBase = cur;
        var bestIsPre = false;
        foreach (var release in releases)
        {
            var parsed = UpdateInfo.ParseTag(release.Tag);
            if (parsed is null)
                continue;
            var isPre = release.IsPrerelease || UpdateInfo.HasSuffix(release.Tag);
            if (channel == UpdateChannel.Stable && isPre)
                continue;
            var baseVersion = Base(parsed);
            // The same-base stable release for a running pre-release is
            // an offer (channel switch-back), not a downgrade.
            var sameBaseStableForPreUser =
                currentIsPrerelease && !isPre && baseVersion == cur;
            if (baseVersion < cur || (baseVersion == cur && !sameBaseStableForPreUser))
                continue;
            if (best is null
                || baseVersion > bestBase
                || (baseVersion == bestBase && bestIsPre && !isPre))
            {
                best = release;
                bestBase = baseVersion;
                bestIsPre = isPre;
            }
        }
        return best;
    }

    private static Version Base(Version v) =>
        new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
}

/// <summary>
/// When the automatic update check may run (v0.13.0, S9 #83): the master
/// switch, the frequency since the last check, and the snooze all gate
/// it. A manual check bypasses this entirely — the user asked, so it
/// runs (subject only to the master switch living in the menu itself).
/// </summary>
public static class UpdateSchedule
{
    public static bool ShouldAutoCheck(
        DateTimeOffset now, bool updatesEnabled, UpdateCheckFrequency frequency,
        DateTimeOffset? lastCheckUtc, DateTimeOffset? snoozedUntilUtc)
    {
        if (!updatesEnabled)
            return false;
        if (snoozedUntilUtc is { } until && now < until)
            return false;
        return frequency switch
        {
            UpdateCheckFrequency.ManualOnly => false,
            UpdateCheckFrequency.Daily => lastCheckUtc is null || now - lastCheckUtc.Value >= TimeSpan.FromDays(1),
            UpdateCheckFrequency.Weekly => lastCheckUtc is null || now - lastCheckUtc.Value >= TimeSpan.FromDays(7),
            _ => true, // EveryLaunch (and anything undefined sanitized earlier)
        };
    }

    /// <summary>When a snooze choice made at <paramref name="now"/> expires.</summary>
    public static DateTimeOffset SnoozeUntil(DateTimeOffset now, UpdateSnooze choice) =>
        now + (choice == UpdateSnooze.NextWeek ? TimeSpan.FromDays(7) : TimeSpan.FromDays(1));

    /// <summary>"Snoozed until Tue, Oct 28" for the Settings note and the update window.</summary>
    public static string DescribeSnooze(DateTimeOffset until) =>
        "Update reminders are snoozed until " + until.LocalDateTime.ToString("ddd, MMM d", CultureInfo.CurrentCulture) + ".";
}

// ──────────────────────── SHA256SUMS verification (S9 #81) ────────────────────────

/// <summary>
/// The release's SHA256SUMS.txt (v0.13.0, S9 #81): sha256sum-format
/// lines, "&lt;64 hex&gt;  &lt;file name&gt;". The updater refuses to
/// run an installer whose hash is not listed or does not match — the
/// sums file is what turns "downloaded from GitHub" into "the exact
/// bytes the release published".
/// </summary>
public static class SumsFile
{
    /// <summary>The asset name our releases publish the sums under.</summary>
    public const string AssetName = "SHA256SUMS.txt";

    /// <summary>Parse sums text into name → lowercase hex hash. Junk lines are skipped.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length < 67)
                continue;
            var hash = line[..64];
            if (!IsSha256Hex(hash))
                continue;
            var rest = line[64..].TrimStart(' ', '\t', '*');
            if (rest.Length == 0 || rest.Contains(' ') || rest.Contains('\t'))
                continue; // a file name with spaces isn't an asset we ship; junk line
            map[rest] = hash.ToLowerInvariant();
        }
        return map;
    }

    /// <summary>The expected hash for an asset name, or null when the sums don't list it.</summary>
    public static string? ExpectedHash(string sumsText, string assetName) =>
        Parse(sumsText).TryGetValue(assetName, out var hash) ? hash : null;

    /// <summary>Exact hash comparison (either case accepted on input; content compared normalized).</summary>
    public static bool HashesMatch(string? expectedHex, string? actualHex)
    {
        if (!IsSha256Hex(expectedHex) || !IsSha256Hex(actualHex))
            return false;
        return string.Equals(expectedHex, actualHex, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True for exactly 64 hex characters.</summary>
    public static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

// ──────────────────────── installer assets + rollback (S9 #81/#84) ────────────────────────

/// <summary>
/// Installer asset naming + the updater's kept-installer bookkeeping
/// (v0.13.0, S9 #81/#84). Asset names are the release contract:
/// <c>ArenaDesktop-Setup-v&lt;version&gt;-&lt;arch&gt;.exe</c>.
/// </summary>
public static class UpdateAssets
{
    /// <summary>The process architecture token used in asset names ("x64" / "arm64"); other values pass through lowercased.</summary>
    public static string ArchToken(string processArchitecture) =>
        processArchitecture.Trim().ToLowerInvariant() switch
        {
            "x64" => "x64",
            "arm64" => "arm64",
            var other => other,
        };

    /// <summary>The installer asset name for a version ("0.13.0" or "v0.13.0") and architecture token.</summary>
    public static string InstallerAssetName(string version, string archToken)
    {
        var v = version.Trim().TrimStart('v', 'V');
        return $"ArenaDesktop-Setup-v{v}-{archToken}.exe";
    }

    /// <summary>The installer asset for this architecture in a release, or null when the release doesn't carry one.</summary>
    public static ReleaseAsset? PickInstaller(GitHubRelease release, string archToken)
    {
        var tagVersion = UpdateInfo.ParseTag(release.Tag);
        if (tagVersion is null)
            return null;
        return release.FindAsset(InstallerAssetName(tagVersion.ToString(3), archToken));
    }

    /// <summary>True when a file name is an installer asset for the given architecture token (the rollback offer checks this — a kept installer from another architecture must never be offered).</summary>
    public static bool IsInstallerForArch(string? fileName, string archToken) =>
        fileName is not null
        && fileName.EndsWith($"-{archToken}.exe", StringComparison.OrdinalIgnoreCase)
        && fileName.StartsWith("ArenaDesktop-Setup-v", StringComparison.OrdinalIgnoreCase);

    /// <summary>The PortableApps.com package asset name for a version ("0.24.0" or "v0.24.0"): <c>ArenaDesktopPortable_&lt;version&gt;.paf.exe</c>. The portable package replaced the portable zip; the release workflow publishes exactly this name and this helper is the one place it is built.</summary>
    public static string PafAssetName(string version)
    {
        var v = version.Trim().TrimStart('v', 'V');
        return $"ArenaDesktopPortable_{v}.paf.exe";
    }

    /// <summary>The PortableApps.com package asset in a release, or null when the release doesn't carry one (releases before the package existed shipped a zip instead).</summary>
    public static ReleaseAsset? PickPafInstaller(GitHubRelease release)
    {
        var tagVersion = UpdateInfo.ParseTag(release.Tag);
        if (tagVersion is null)
            return null;
        return release.FindAsset(PafAssetName(tagVersion.ToString(3)));
    }
}

/// <summary>
/// Portable copies check for updates but never install them: the in-app
/// updater downloads and runs the Setup installer, which would install
/// over — and scatter files outside — a portable folder. So a portable
/// copy's check is notify-only: the normal release machinery finds the
/// newer release (same schedule, snooze, and channel rules as installed
/// copies), and the user is prompted to open the release's portable
/// package download in the browser. Running that .paf.exe over the
/// existing portable folder is the update — the PortableApps.com
/// Installer keeps the Data folder, so settings and sign-ins survive
/// it. The rules live here so the tests can pin them without the shell.
/// </summary>
public static class PortableUpdatePolicy
{
    /// <summary>
    /// True when this copy may download and run the Setup installer:
    /// installed copies only. This is the one hard line of portable
    /// updates — checks and prompts are fine, the installer is not.
    /// </summary>
    public static bool SetupInstallerAllowed(bool isPortable) => !isPortable;
}

/// <summary>
/// What a portable copy offers when a newer release exists: the
/// release's portable package asset when it carries one (a direct
/// download), or the release page when it doesn't (releases from before
/// the portable package existed) — the prompt is honest either way, and
/// the version offered is the release's own.
/// </summary>
public sealed record PortableUpdateOffer(string Version, string DownloadUrl, bool IsPackageDownload)
{
    /// <summary>Build the offer for a selected release, or null when its tag carries no version.</summary>
    public static PortableUpdateOffer? Create(GitHubRelease release)
    {
        var tagVersion = UpdateInfo.ParseTag(release.Tag);
        if (tagVersion is null)
            return null;
        var version = tagVersion.ToString(3);
        var asset = UpdateAssets.PickPafInstaller(release);
        return asset is not null
            ? new PortableUpdateOffer(version, asset.DownloadUrl, IsPackageDownload: true)
            : new PortableUpdateOffer(version, release.PageUrl, IsPackageDownload: false);
    }
}

/// <summary>
/// The rollback record kept in settings (v0.13.0, S9 #84): which
/// installer's file the updater kept as the "previous version", and
/// when. The file itself lives in the updates folder's previous slot —
/// see <see cref="InstallerKeep"/>.
/// </summary>
public sealed record PreviousInstallerInfo
{
    /// <summary>The version the kept installer installs, tag form ("0.12.0").</summary>
    public string Version { get; set; } = "";

    /// <summary>The kept installer's file name inside the updates folder's previous slot.</summary>
    public string FileName { get; set; } = "";

    /// <summary>When the updater kept it.</summary>
    public DateTimeOffset KeptUtc { get; set; }

    /// <summary>A record is usable only with a real version and file name; anything else sanitizes away.</summary>
    public bool IsWellFormed =>
        UpdateInfo.ParseTag(Version) is not null
        && !string.IsNullOrWhiteSpace(FileName)
        && Path.GetFileName(FileName) == FileName;
}

/// <summary>
/// Which kept installer, if any, may be offered as a rollback
/// (v0.13.0, S9 #84). Honest coverage: a rollback exists only when the
/// updater itself kept an installer — versions installed from the
/// website or a zip before the updater existed have nothing to roll
/// back TO from inside the app. The file must still exist and match
/// this PC's architecture.
/// </summary>
public static class RollbackOffer
{
    /// <summary>The full path to launch for a rollback, or null when none may be offered.</summary>
    public static string? UsableInstallerPath(
        PreviousInstallerInfo? record, string updatesDir, string archToken,
        Func<string, bool> fileExists)
    {
        if (record is null || !record.IsWellFormed)
            return null;
        if (!UpdateAssets.IsInstallerForArch(record.FileName, archToken))
            return null;
        var path = Path.Combine(updatesDir, InstallerKeep.PreviousSlot, record.FileName);
        return fileExists(path) ? path : null;
    }

    /// <summary>The Diagnostics/About line for an offered rollback.</summary>
    public static string Describe(PreviousInstallerInfo record) =>
        $"Reinstall previous version ({record.Version})";
}

/// <summary>
/// The updater's two installer slots under the updates folder
/// (v0.13.0, S9 #84): <c>current</c> holds the installer of the newest
/// version the in-app updater downloaded (so the NEXT update can make
/// it the rollback), and <c>previous</c> holds the one rollback target.
/// Exactly one of each — an update rotates current → previous and the
/// old previous is replaced, never accumulated.
/// </summary>
public static class InstallerKeep
{
    public const string CurrentSlot = "current";
    public const string PreviousSlot = "previous";

    /// <summary>
    /// Decide the rotation when a verified <paramref name="newVersion"/>
    /// installer is about to be launched: the kept current installer of
    /// a DIFFERENT version becomes the rollback; the new installer
    /// becomes the kept current. Reinstalling the same version rotates
    /// nothing.
    /// </summary>
    public static (bool RotateCurrentToPrevious, PreviousInstallerInfo? NewPrevious) PlanRotation(
        string? keptCurrentVersion, string? keptCurrentFileName,
        string newVersion, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(keptCurrentVersion)
            || string.IsNullOrWhiteSpace(keptCurrentFileName)
            || UpdateInfo.ParseTag(keptCurrentVersion) is null
            || string.Equals(keptCurrentVersion, newVersion, StringComparison.OrdinalIgnoreCase))
            return (false, null);
        var previous = new PreviousInstallerInfo
        {
            Version = keptCurrentVersion,
            FileName = keptCurrentFileName,
            KeptUtc = now,
        };
        return previous.IsWellFormed ? (true, previous) : (false, null);
    }
}

// ──────────────────────── update download status (S9 #81) ────────────────────────

/// <summary>
/// The in-app update download's progress line (v0.13.0, S9 #81) —
/// percent + ETA in the house style (DownloadText), built from the
/// same EWMA sampler page downloads use. Indeterminate when the
/// server gives no total.
/// </summary>
public static class UpdateDownloadStatus
{
    public static string Format(long bytesReceived, long? totalBytes, double speedBytesPerSecond)
    {
        if (totalBytes is { } total && total > 0)
        {
            var pct = (int)Math.Clamp(bytesReceived * 100L / total, 0, 100);
            var line = $"Downloading update — {pct}% ({DownloadText.FormatBytes(bytesReceived)} of {DownloadText.FormatBytes(total)})";
            if (speedBytesPerSecond > 0)
            {
                line += $" · {DownloadText.FormatSpeed(speedBytesPerSecond)}";
                var remaining = total - bytesReceived;
                if (remaining > 0)
                    line += $", about {DownloadText.FormatEta(TimeSpan.FromSeconds(remaining / speedBytesPerSecond))} left";
            }
            return line;
        }
        return $"Downloading update — {DownloadText.FormatBytes(bytesReceived)} received";
    }
}

// ──────────────────────── What's New (S9 #82) ────────────────────────

/// <summary>What the What's New check decides at launch (v0.13.0, S9 #82).</summary>
public enum WhatsNewDecision
{
    /// <summary>Show the running version's notes.</summary>
    Show,

    /// <summary>Fresh install: record the version, show nothing — there is no "new" yet for this user.</summary>
    RecordOnly,

    /// <summary>Already seen (or the user turned What's New off): nothing to do.</summary>
    Skip,
}

/// <summary>
/// What's New (v0.13.0, S9 #82): extract one version's section from
/// changelog-shaped markdown, and decide whether a launch shows it.
/// The shell ships the text as a WhatsNew.md content file beside the
/// exe, regenerated from CHANGELOG.md at release time (a test pins
/// the two together so the copy can't silently drift).
/// </summary>
public static class WhatsNew
{
    /// <summary>
    /// Decide from the persisted last-seen version: nothing recorded =
    /// fresh install (record only); a different version recorded =
    /// this launch is the first on a new version (show); the same =
    /// seen. The opt-out wins over everything.
    /// </summary>
    public static WhatsNewDecision Decide(string? lastSeenVersion, string currentVersion, bool showEnabled)
    {
        if (!showEnabled)
            return WhatsNewDecision.Skip;
        if (string.IsNullOrWhiteSpace(lastSeenVersion))
            return WhatsNewDecision.RecordOnly;
        return string.Equals(lastSeenVersion.Trim(), currentVersion.Trim(), StringComparison.OrdinalIgnoreCase)
            ? WhatsNewDecision.Skip
            : WhatsNewDecision.Show;
    }

    /// <summary>
    /// The markdown body of the <c>## [x.y.z]</c> section for
    /// <paramref name="version"/> ("0.13.0" or "v0.13.0"), or null when
    /// the document has no such section. The heading line itself is
    /// not part of the body.
    /// </summary>
    public static string? ExtractSection(string markdown, string version)
    {
        var wanted = version.Trim().TrimStart('v', 'V');
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var start = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("## ", StringComparison.Ordinal))
                continue;
            if (start >= 0)
                return JoinBody(lines, start, i);
            var heading = lines[i][3..].Trim();
            // Heading shapes in the wild: "[0.13.0] — Unreleased",
            // "[0.13.0] — 2026-11-01", "0.13.0". Compare the bracketed
            // or leading token only.
            var token = heading.TrimStart('[');
            var end = token.IndexOfAny(new[] { ']', ' ', '\t' });
            if (end >= 0)
                token = token[..end];
            if (string.Equals(token, wanted, StringComparison.OrdinalIgnoreCase))
                start = i + 1;
        }
        return start >= 0 ? JoinBody(lines, start, lines.Length) : null;
    }

    private static string? JoinBody(string[] lines, int from, int to)
    {
        var body = string.Join("\n", lines[from..to]).Trim();
        return body.Length == 0 ? null : body;
    }
}

// ──────────────────── update-window release notes (v0.3.0) ────────────────────

/// <summary>
/// Turns a GitHub release body (markdown) into the plain text the
/// update window shows before the user decides (v0.3.0): headings
/// become plain lines, bold/italic markers and inline-code backticks
/// are removed, links collapse to their text, list bullets become a
/// simple "•", and the result is capped so a long release can't push
/// the buttons off the window — the tail says the full notes live on
/// the release page. Malformed markdown never throws: the worst case
/// is a few stray markers in otherwise readable text, and an empty
/// body formats to an empty string (the window then shows no notes
/// area at all).
/// </summary>
public static class ReleaseNotesFormatter
{
    /// <summary>The most text the update window shows; longer notes are cut cleanly and end with <see cref="MoreTail"/>.</summary>
    public const int MaxLength = 2000;

    /// <summary>The closing line of a truncated summary, pointing at the full notes.</summary>
    public const string MoreTail = "…and more in the full notes on the release page.";

    private static readonly Regex HtmlComment = new(@"<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex HtmlTag = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex ImageOrLink = new(@"!?\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex RefLink = new(@"\[([^\]]+)\]\[[^\]]*\]", RegexOptions.Compiled);
    private static readonly Regex Bold = new(@"\*\*([^*]+)\*\*|__([^_]+)__", RegexOptions.Compiled);
    private static readonly Regex Italic = new(@"\*([^*]+)\*|(?<![\w])_([^_]+)_(?![\w])", RegexOptions.Compiled);
    private static readonly Regex Strike = new(@"~~([^~]+)~~", RegexOptions.Compiled);
    private static readonly Regex InlineCode = new(@"`([^`]+)`", RegexOptions.Compiled);
    private static readonly Regex Heading = new(@"^#{1,6}\s+", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"^\s*[-*+]\s+", RegexOptions.Compiled);
    private static readonly Regex Rule = new(@"^\s*([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);

    /// <summary>The window-ready summary of a release body; "" when there is nothing to show.</summary>
    public static string Format(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return "";
        try
        {
            var text = HtmlComment.Replace(markdown.Replace("\r\n", "\n").Replace('\r', '\n'), "");
            var sb = new StringBuilder();
            var blankPending = false;
            foreach (var rawLine in text.Split('\n'))
            {
                var line = FormatLine(rawLine);
                if (line is null)
                    continue; // a horizontal rule — dropped
                if (line.Length == 0)
                {
                    // Remember a blank line; it is emitted only when
                    // real content follows, and never twice in a row.
                    blankPending = sb.Length > 0;
                    continue;
                }
                if (blankPending)
                    sb.Append('\n');
                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append(line);
                blankPending = false;
            }
            return Cap(sb.ToString());
        }
        catch
        {
            // Formatting is a courtesy on top of the update offer —
            // any surprise reads as "no notes", never as an error.
            return "";
        }
    }

    /// <summary>One display line, or null for a line that should disappear entirely.</summary>
    private static string? FormatLine(string rawLine)
    {
        var line = rawLine.TrimEnd();
        if (Rule.IsMatch(line))
            return null;
        line = Heading.Replace(line, "");
        // Blockquote markers: "> text" reads as just the text.
        var trimmed = line.TrimStart();
        while (trimmed.StartsWith('>'))
        {
            trimmed = trimmed[1..].TrimStart();
            line = trimmed;
        }
        if (Bullet.IsMatch(line))
            line = "• " + Bullet.Replace(line, "").TrimStart();
        line = ImageOrLink.Replace(line, "$1");
        line = RefLink.Replace(line, "$1");
        line = Bold.Replace(line, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        line = Italic.Replace(line, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        line = Strike.Replace(line, "$1");
        line = InlineCode.Replace(line, "$1");
        line = HtmlTag.Replace(line, "");
        return line.Trim();
    }

    /// <summary>Cut at the last line (or word) boundary that leaves room for the tail.</summary>
    private static string Cap(string text)
    {
        if (text.Length <= MaxLength)
            return text;
        var budget = MaxLength - MoreTail.Length - 2; // room for "\n\n" + tail
        var cut = text.LastIndexOf('\n', Math.Min(budget, text.Length - 1));
        if (cut < MaxLength / 2)
            cut = text.LastIndexOf(' ', Math.Min(budget, text.Length - 1));
        if (cut <= 0)
            cut = budget;
        return text[..cut].TrimEnd() + "\n\n" + MoreTail;
    }
}

// ───────────────────────── update-check failure copy (enhancement pack) ─────────────────────────

/// <summary>How an update check ended (moved to Core by the enhancement pack so its failure copy is testable).</summary>
public enum UpdateOutcomeKind
{
    Available,
    UpToDate,
    Unreachable,
    BadData,
    Failed,
}

/// <summary>
/// The words a failed manual update check uses (enhancement pack): what
/// kind of failure it was and the one thing to try next, so the status
/// bar and the update window say something more useful than "couldn't
/// check". Never invents a cause it doesn't have — <see
/// cref="UpdateOutcomeKind.Failed"/> is the honest catch-all.
/// </summary>
public static class UpdateFailureText
{
    /// <summary>One short sentence naming the failure.</summary>
    public static string Explain(UpdateOutcomeKind kind) => kind switch
    {
        UpdateOutcomeKind.Unreachable => "The update check couldn't reach GitHub.",
        UpdateOutcomeKind.BadData => "GitHub answered, but the release list didn't look right.",
        UpdateOutcomeKind.Available => "An update is available.",
        UpdateOutcomeKind.UpToDate => "You're already up to date.",
        _ => "The update check didn't finish.",
    };

    /// <summary>The one thing to try next — a step, never a promise.</summary>
    public static string NextStep(UpdateOutcomeKind kind) => kind switch
    {
        UpdateOutcomeKind.Unreachable => "Check your connection, then try again — ArenaDesktop keeps working offline.",
        UpdateOutcomeKind.BadData => "Try again in a few minutes; if it keeps happening, the release may be mid-publish.",
        UpdateOutcomeKind.Available => "Open the update from the ⋯ menu.",
        UpdateOutcomeKind.UpToDate => "Nothing to do — you're on the newest version.",
        _ => "Try again later; the app works normally until then.",
    };

    /// <summary>Explain + next step in one line, for the update window.</summary>
    public static string Line(UpdateOutcomeKind kind) => $"{Explain(kind)} {NextStep(kind)}";

    /// <summary>The status-bar line for a manual check that ended badly (short: one sentence plus the step).</summary>
    public static string StatusLine(UpdateOutcomeKind kind) => Line(kind);
}
