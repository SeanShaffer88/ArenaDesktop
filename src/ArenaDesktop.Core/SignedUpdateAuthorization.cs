using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ArenaDesktop.Core;

/// <summary>An exact installer fingerprint authenticated by an independently pinned maintainer key.</summary>
public sealed record SignedUpdateAuthorization(string ReleaseTag, string InstallerName, string Sha256)
{
    public const string ManifestAsset = "ARENA-UPDATE-v1.txt";
    public const string SignatureAsset = "ARENA-UPDATE-v1.sig";
    public const int MaxManifestBytes = 512;
    public const int SignatureBytes = 64;
    public const long MaxInstallerBytes = 512L * 1024 * 1024;
    private const string Header = "ArenaDesktop installer authorization v1";
    private static readonly Regex TagPattern = new(
        @"\Av[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}(?:-[A-Za-z0-9][A-Za-z0-9.-]{0,62})?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex HashPattern = new(@"\A[0-9a-f]{64}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool TryVerify(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature,
        string? pinnedPublicKeyPem, string expectedInstaller, string arch, string? expectedTag,
        out SignedUpdateAuthorization? authorization)
    {
        authorization = null;
        if (string.IsNullOrWhiteSpace(pinnedPublicKeyPem) || signature.Length != SignatureBytes ||
            manifest.Length is 0 or > MaxManifestBytes || arch is not ("x64" or "arm64"))
            return false;
        foreach (var b in manifest)
            if (b != (byte)'\n' && (b < 32 || b > 126))
                return false;
        // Signed bytes are ASCII, strictly LF-terminated, with one entry and no
        // ignored fields. Never normalize, parse a prefix, or fetch a key.
        var lines = Encoding.ASCII.GetString(manifest).Split('\n');
        if (lines.Length != 5 || lines[0] != Header || lines[4].Length != 0 ||
            !TagPattern.IsMatch(lines[1]) || !HashPattern.IsMatch(lines[3]) ||
            (expectedTag is not null && !string.Equals(lines[1], expectedTag, StringComparison.Ordinal)))
            return false;
        var version = UpdateInfo.ParseTag(lines[1]);
        if (version is null || !string.Equals(
                lines[2], UpdateAssets.InstallerAssetName(version.ToString(3), arch),
                StringComparison.Ordinal) || !string.Equals(lines[2], expectedInstaller, StringComparison.Ordinal))
            return false;
        try
        {
            var pem = pinnedPublicKeyPem.AsSpan().Trim();
            if (pem.Length > 1024 || !PemEncoding.TryFind(pem, out var fields) ||
                !pem[fields.Label].SequenceEqual("PUBLIC KEY") ||
                fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length))
                return false;
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            if (!string.Equals(key.ExportParameters(false).Curve.Oid.Value, "1.2.840.10045.3.1.7",
                    StringComparison.Ordinal) ||
                !key.VerifyData(manifest, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return false;
            authorization = new SignedUpdateAuthorization(lines[1], lines[2], lines[3]);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// Read-only handle denies shared write and delete while the caller launches
    /// the file. Caller owns the handle. This is not a hostile same-user sandbox.
    /// </summary>
    public static FileStream? OpenMatchingInstaller(string path, string sha256)
    {
        if (!HashPattern.IsMatch(sha256))
            return null;
        FileStream? file = null;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length <= 0 || file.Length > MaxInstallerBytes ||
                !SumsFile.HashesMatch(sha256, Convert.ToHexString(SHA256.HashData(file))))
                return null;
            var verified = file;
            file = null;
            return verified;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        finally
        {
            file?.Dispose();
        }
    }
}

