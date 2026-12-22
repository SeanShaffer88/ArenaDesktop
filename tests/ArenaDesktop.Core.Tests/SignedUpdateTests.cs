using System.Security.Cryptography;
using System.Text;
using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

public sealed class SignedUpdateTests
{
    private const string Tag = "v2.3.4";
    private const string Asset = "ArenaDesktop-Setup-v2.3.4-x64.exe";
    private const string AlternateTag = "v2.3.4-preview1";

    private static byte[] Manifest(string tag = Tag, string filename = Asset, string? hash = null) =>
        Encoding.ASCII.GetBytes($"ArenaDesktop installer authorization v1\n{tag}\n{filename}\n{hash ?? new string('a', 64)}\n");

    private static byte[] Sign(ECDsa key, byte[] body) =>
        key.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    [Fact]
    public void OnlyPinnedPublicKeyAuthorizesExactAssetAndTag()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var unrelated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var manifest = Manifest();
        var signature = Sign(key, manifest);
        Assert.True(SignedUpdateAuthorization.TryVerify(manifest, signature, publicPem,
            Asset, "x64", Tag, out var verified));
        Assert.Equal(Tag, verified!.ReleaseTag);
        Assert.Equal(new string('a', 64), verified.Sha256);
        Assert.False(SignedUpdateAuthorization.TryVerify(manifest, signature, null,
            Asset, "x64", Tag, out _));
        Assert.False(SignedUpdateAuthorization.TryVerify(manifest, signature, key.ExportECPrivateKeyPem(),
            Asset, "x64", Tag, out _));
        Assert.False(SignedUpdateAuthorization.TryVerify(manifest, signature, unrelated.ExportSubjectPublicKeyInfoPem(),
            Asset, "x64", Tag, out _));
        Assert.False(SignedUpdateAuthorization.TryVerify(manifest, signature, publicPem,
            Asset, "x64", AlternateTag, out _));
        Assert.False(SignedUpdateAuthorization.TryVerify(manifest, signature, publicPem,
            Asset, "arm64", Tag, out _));
        Assert.False(SignedUpdateAuthorization.TryVerify(Manifest(hash: new string('c', 64)), signature, publicPem,
            Asset, "x64", Tag, out _));
    }

    [Fact]
    public void MalformedAndOversizeAuthorizationCannotGrantLaunch()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportSubjectPublicKeyInfoPem();
        var crlf = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Manifest()).Replace("\n", "\r\n"));
        foreach (var body in new[] { crlf, Manifest(filename: "../" + Asset), Manifest(hash: new string('g', 64)),
                     Manifest()[..^1], Manifest().Concat(new byte[513]).ToArray() })
        {
            Assert.False(SignedUpdateAuthorization.TryVerify(body, Sign(key, body), pem,
                Asset, "x64", Tag, out _));
        }
        Assert.False(SignedUpdateAuthorization.TryVerify(Manifest(), new byte[65], pem,
            Asset, "x64", Tag, out _));
    }

    [Fact]
    public void RightBeforeLaunchOnlyUnchangedBytesCanGetAReadOnlyHandle()
    {
        using var temp = new TemporaryDirectory();
        var file = Path.Combine(temp.Path, Asset);
        var bytes = "synthetic inert installer bytes"u8.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        File.WriteAllBytes(file, bytes);
        using (var held = SignedUpdateAuthorization.OpenMatchingInstaller(file, hash))
        {
            Assert.NotNull(held);
            Assert.False(held!.CanWrite);
            if (OperatingSystem.IsWindows())
                Assert.ThrowsAny<IOException>(() => File.WriteAllText(file, "changed"));
        }
        File.WriteAllText(file, "changed");
        Assert.Null(SignedUpdateAuthorization.OpenMatchingInstaller(file, hash));
        Assert.Null(SignedUpdateAuthorization.OpenMatchingInstaller(file + ".missing", hash));
    }
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("arena-trust-test-").FullName;
        public void Dispose()
        {
            foreach (var file in Directory.GetFiles(Path))
                File.Delete(file);
            Directory.Delete(Path);
        }
    }
}

