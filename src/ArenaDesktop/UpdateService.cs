using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ArenaDesktop.Core;

namespace ArenaDesktop;


/// <summary>
/// The check outcome. Since v0.13.0 (S9 #81/#88) an Available outcome
/// carries the full selected release — assets included — so the update
/// window can download the right-arch installer without a second call.
/// </summary>
public sealed record UpdateOutcome(
    UpdateOutcomeKind Kind, string? Tag = null, string? Url = null, GitHubRelease? Release = null);

/// <summary>How an in-app update download ended (v0.13.0, S9 #81).</summary>
public enum UpdateDownloadOutcome
{
    /// <summary>Downloaded and hash-verified against the maintainer-signed authorization; still checked at launch.</summary>
    Verified,

    /// <summary>No configured pin or no valid authorization for this release asset.</summary>
    TrustUnavailable,

    /// <summary>The downloaded bytes do not match the published hash: the file was deleted, never launched.</summary>
    HashMismatch,

    /// <summary>The release has no installer for this PC's architecture.</summary>
    NoInstallerForArch,

    /// <summary>Network/IO failure mid-download; the partial file was deleted.</summary>
    Failed,
}

public sealed record UpdateDownloadResult(
    UpdateDownloadOutcome Outcome, VerifiedUpdate? Installer = null, string? Message = null);

// Constructed only after authenticating the authorization and downloading the
// exact file. Download success alone never grants later launch permission.
public sealed class VerifiedUpdate
{
    internal VerifiedUpdate(string path, SignedUpdateAuthorization authorization, byte[] manifest, byte[] signature)
    {
        Path = path;
        Authorization = authorization;
        Manifest = manifest;
        Signature = signature;
    }

    public string Path { get; }
    internal SignedUpdateAuthorization Authorization { get; }
    internal byte[] Manifest { get; }
    internal byte[] Signature { get; }

    public FileStream? OpenForLaunch() =>
        SignedUpdateAuthorization.OpenMatchingInstaller(Path, Authorization.Sha256);
}

/// <summary>
/// GitHub Releases over one quiet HttpClient. Any failure (offline,
/// rate limit, odd payload) is a log line and an outcome — never an
/// exception — because the app is offline-first and updates are a
/// courtesy. Since v0.13.0 (S9 #88) the check reads the releases LIST
/// (not /latest) and lets Core's channel filter decide what may be
/// offered; asset URLs are used but never logged (asset NAMES are).
/// </summary>
public static class UpdateService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>This process's architecture token for asset names ("x64" / "arm64").</summary>
    public static string ArchToken =>
        UpdateAssets.ArchToken(RuntimeInformation.ProcessArchitecture.ToString());

    public static async Task<UpdateOutcome> CheckAsync(
        Version current, UpdateChannel channel, DiagnosticLog log)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseSelection.ReleasesApiUrl);
            request.Headers.UserAgent.ParseAdd($"ArenaDesktop/{current.ToString(3)}");
            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                log.Warn($"Update check: HTTP {(int)response.StatusCode}");
                return new UpdateOutcome(UpdateOutcomeKind.Unreachable);
            }
            var json = await response.Content.ReadAsStringAsync();
            var releases = ReleaseSelection.ParseReleasesJson(json);
            if (releases.Count == 0)
                return new UpdateOutcome(UpdateOutcomeKind.BadData);
            var selected = ReleaseSelection.SelectNewest(releases, current, channel);
            if (selected is not null)
            {
                log.Info($"Update available: {selected.Tag} (running {current.ToString(3)}, channel {channel})");
                return new UpdateOutcome(UpdateOutcomeKind.Available, selected.Tag, selected.PageUrl, selected);
            }
            var newestTag = releases[0].Tag;
            log.Info($"Update check: up to date (newest release {newestTag}, channel {channel})");
            return new UpdateOutcome(UpdateOutcomeKind.UpToDate, newestTag);
        }
        catch (Exception ex)
        {
            log.Warn($"Update check failed: {ex.Message}");
            return new UpdateOutcome(UpdateOutcomeKind.Failed);
        }
    }

    /// <summary>
    /// Download only after authenticating the selected release's signed installer
    /// authorization with the compiled-in trust anchor. SHA256SUMS does not grant
    /// permission to install. Use an inert, uniquely named partial file.
    /// </summary>
    public static async Task<UpdateDownloadResult> DownloadAndVerifyAsync(
        GitHubRelease release, string updatesDir, DiagnosticLog log,
        IProgress<string> progress, CancellationToken cancellation = default)
    {
        var installer = UpdateAssets.PickInstaller(release, ArchToken);
        if (installer is null)
        {
            log.Warn($"Update download: release {release.Tag} has no installer for {ArchToken}");
            return new UpdateDownloadResult(UpdateDownloadOutcome.NoInstallerForArch,
                Message: Strings.CoreFormat("update.noinstaller", release.Tag, ArchToken));
        }
        var key = PinnedUpdateKey.Value;
        var manifestAsset = release.FindAsset(SignedUpdateAuthorization.ManifestAsset);
        var signatureAsset = release.FindAsset(SignedUpdateAuthorization.SignatureAsset);
        if (key is null || manifestAsset is null || signatureAsset is null ||
            !IsCanonicalReleaseDownload(release, manifestAsset) ||
            !IsCanonicalReleaseDownload(release, signatureAsset) ||
            !IsCanonicalReleaseDownload(release, installer))
            return RefuseTrust(log);

        string? partialPath = null;
        var userCancellation = cancellation;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        budget.CancelAfter(TimeSpan.FromMinutes(30));
        cancellation = budget.Token;
        try
        {
            var manifest = await DownloadMetadataAsync(
                manifestAsset, SignedUpdateAuthorization.MaxManifestBytes, cancellation);
            var signature = await DownloadMetadataAsync(
                signatureAsset, SignedUpdateAuthorization.SignatureBytes, cancellation);
            if (!SignedUpdateAuthorization.TryVerify(manifest, signature, key, installer.Name, ArchToken,
                    release.Tag, out var authorization) || authorization is null)
                return RefuseTrust(log);

            Directory.CreateDirectory(updatesDir);
            var finalPath = Path.Combine(updatesDir, installer.Name);
            partialPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".partial";
            var sampler = new DownloadRateSampler();
            using (var request = NewRequest(installer.DownloadUrl))
            using (var response = await DownloadHttp.SendAsync(
                       request, HttpCompletionOption.ResponseHeadersRead, cancellation))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? installer.Size;
                await using var source = await response.Content.ReadAsStreamAsync(cancellation);
                await using var file = new FileStream(
                    partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellation)) > 0)
                {
                    received += read;
                    if (received > SignedUpdateAuthorization.MaxInstallerBytes)
                        throw new IOException("Installer exceeds allowed size.");
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellation);
                    progress.Report(UpdateDownloadStatus.Format(
                        received, total > 0 ? total : null,
                        sampler.Sample(received, DateTimeOffset.UtcNow)));
                }
            }

            string actual;
            await using (var verifyStream = File.OpenRead(partialPath))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, cancellation));
            if (!SumsFile.HashesMatch(authorization.Sha256, actual))
            {
                TryDelete(partialPath);
                log.Error($"Update download: SHA-256 mismatch for {installer.Name} — file deleted, never launched");
                return new UpdateDownloadResult(UpdateDownloadOutcome.HashMismatch,
                    Message: Strings.Core("update.hashmismatch"));
            }
            File.Move(partialPath, finalPath, overwrite: true);
            log.Info($"Update downloaded: {installer.Name} matches maintainer-signed authorization");
            return new UpdateDownloadResult(UpdateDownloadOutcome.Verified,
                new VerifiedUpdate(finalPath, authorization, manifest, signature));
        }
        catch (OperationCanceledException)
        {
            TryDelete(partialPath);
            log.Info(userCancellation.IsCancellationRequested
                ? "Update download cancelled by the user" : "Update download timed out");
            return new UpdateDownloadResult(UpdateDownloadOutcome.Failed,
                Message: Strings.Core(userCancellation.IsCancellationRequested ? "update.cancelled" : "update.failed"));
        }
        catch (Exception ex)
        {
            TryDelete(partialPath);
            log.Warn($"Update download failed ({ex.GetType().Name})");
            return new UpdateDownloadResult(UpdateDownloadOutcome.Failed,
                Message: Strings.Core("update.failed"));
        }
    }

    /// <summary>
    /// The rollback rotation (S9 #84), run right before a verified new
    /// installer launches: the previously kept "current" installer
    /// becomes the rollback (previous slot), and the new installer is
    /// copied into the current slot for the NEXT rotation. Records the
    /// change in settings via the Core plan; file moves are best-effort
    /// (a failed rotation never blocks the install the user approved).
    /// </summary>
    public static void PrepareRollback(
        AppSettings settings, string updatesDir, string newVersion,
        VerifiedUpdate installer, DiagnosticLog log)
    {
        try
        {
            var currentDir = Path.Combine(updatesDir, InstallerKeep.CurrentSlot);
            var previousDir = Path.Combine(updatesDir, InstallerKeep.PreviousSlot);
            Directory.CreateDirectory(currentDir);
            Directory.CreateDirectory(previousDir);

            var (rotate, newPrevious) = InstallerKeep.PlanRotation(
                settings.KeptInstaller?.Version, settings.KeptInstaller?.FileName,
                newVersion, DateTimeOffset.UtcNow);
            if (rotate && newPrevious is not null && settings.KeptInstaller is not null)
            {
                var from = Path.Combine(currentDir, settings.KeptInstaller.FileName);
                using var previous = OpenKeptInstallerForLaunch(from, newPrevious.Version);
                if (previous is not null)
                {
                    var to = Path.Combine(previousDir, newPrevious.FileName);
                    File.Copy(from, to, overwrite: true);
                    File.Copy(from + ".authorization", to + ".authorization", overwrite: true);
                    File.Copy(from + ".signature", to + ".signature", overwrite: true);
                    settings.PreviousInstaller = newPrevious;
                    log.Info($"Rollback kept: authenticated installer for {newPrevious.Version}");
                }
            }

            var newName = installer.Authorization.InstallerName;
            var keptPath = Path.Combine(currentDir, newName);
            File.Copy(installer.Path, keptPath, overwrite: true);
            File.WriteAllBytes(keptPath + ".authorization", installer.Manifest);
            File.WriteAllBytes(keptPath + ".signature", installer.Signature);
            settings.KeptInstaller = new PreviousInstallerInfo
            {
                Version = newVersion,
                FileName = newName,
                KeptUtc = DateTimeOffset.UtcNow,
            };
        }
        catch (Exception ex)
        {
            log.Warn($"Rollback preparation failed (install continues): {ex.GetType().Name}");
        }
    }

    private static readonly Lazy<string?> PinnedUpdateKey = new(() =>
    {
        using var stream = typeof(UpdateService).Assembly.GetManifestResourceStream(
            "ArenaDesktop.UpdateMaintainerPublicKey.pem");
        if (stream is null || stream.Length is 0 or > 1024)
            return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static bool HasUpdateTrustAnchor => PinnedUpdateKey.Value is not null;

    public static bool HasKeptAuthorization(string path) =>
        HasUpdateTrustAnchor && File.Exists(path + ".authorization") && File.Exists(path + ".signature");

    public static FileStream? OpenKeptInstallerForLaunch(string path, string version)
    {
        if (!HasKeptAuthorization(path))
            return null;
        try
        {
            using var manifest = File.OpenRead(path + ".authorization");
            using var signature = File.OpenRead(path + ".signature");
            var manifestBytes = ReadSmallFile(manifest, SignedUpdateAuthorization.MaxManifestBytes);
            var signatureBytes = ReadSmallFile(signature, SignedUpdateAuthorization.SignatureBytes);
            if (!SignedUpdateAuthorization.TryVerify(manifestBytes, signatureBytes, PinnedUpdateKey.Value,
                    Path.GetFileName(path), ArchToken, null, out var authorization) || authorization is null ||
                !string.Equals(UpdateInfo.ParseTag(authorization.ReleaseTag)?.ToString(3), version,
                    StringComparison.Ordinal))
                return null;
            return SignedUpdateAuthorization.OpenMatchingInstaller(path, authorization.Sha256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[] ReadSmallFile(FileStream stream, int max)
    {
        var buffer = new byte[max + 1];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return read > max ? [] : buffer[..read];
    }

    private static bool IsCanonicalReleaseDownload(GitHubRelease release, ReleaseAsset asset) =>
        string.Equals(asset.DownloadUrl,
            $"https://github.com/SeanShaffer88/ArenaDesktop/releases/download/{Uri.EscapeDataString(release.Tag)}/{Uri.EscapeDataString(asset.Name)}",
            StringComparison.Ordinal);

    private static UpdateDownloadResult RefuseTrust(DiagnosticLog log)
    {
        log.Warn("Update download refused: no matching maintainer-signed authorization");
        return new UpdateDownloadResult(UpdateDownloadOutcome.TrustUnavailable,
            Message: Strings.Core("update.trustunavailable"));
    }

    private static async Task<byte[]> DownloadMetadataAsync(
        ReleaseAsset asset, int maxBytes, CancellationToken cancellation)
    {
        using var request = NewRequest(asset.DownloadUrl);
        using var response = await DownloadHttp.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes)
            return [];
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        var buffer = new byte[maxBytes + 1];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length,
            throwOnEndOfStream: false, cancellation);
        return read > maxBytes ? [] : buffer[..read];
    }

    private static HttpRequestMessage NewRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ArenaDesktop");
        return request;
    }

    private static void TryDelete(string? path)
    {
        try { if (path is not null && File.Exists(path)) File.Delete(path); }
        catch { /* a leftover partial is inert: it is never launched and unique partial names are never reused */ }
    }
}
