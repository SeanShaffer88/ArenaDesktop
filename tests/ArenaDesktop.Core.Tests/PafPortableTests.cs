using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// The PortableApps.com package layout + portable notify-only updates.
/// Paths are built from segments (rooted at the filesystem root) so the
/// pure path math runs identically on Linux and Windows.
/// </summary>
public sealed class PafPortableTests
{
    private static string Root(params string[] parts) =>
        Path.Combine(new[] { Path.DirectorySeparatorChar.ToString() }.Concat(parts).ToArray());

    private static string PackageExeDir => Root("ArenaDesktopPortable", "App", "ArenaDesktop");
    private static string PackageDataDir => Root("ArenaDesktopPortable", "Data");

    // ─────────────────── PAF layout resolution ───────────────────

    [Fact]
    public void PafLayout_DataFolderAtPackageRoot_IsDetected()
    {
        Assert.True(SettingsLocation.IsPortableAppsLayout(
            PackageExeDir, packageDataDirExists: true, packageLauncherExists: false));
        // Root-relative inputs resolve to the current drive on Windows, so compare fully qualified.
        Assert.Equal(Path.GetFullPath(PackageDataDir), SettingsLocation.PortableAppsDataDir(PackageExeDir));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void PafLayout_ActualBaseDirectoryWithTrailingSeparator_UsesPackageRoot(bool dataExists, bool launcherExists)
    {
        var actualBaseDirectory = Path.GetFullPath(PackageExeDir) + Path.DirectorySeparatorChar;
        Assert.Equal(Path.GetFullPath(PackageDataDir), SettingsLocation.PortableAppsDataDir(actualBaseDirectory));
        Assert.Equal(dataExists || launcherExists,
            SettingsLocation.IsPortableAppsLayout(actualBaseDirectory, dataExists, launcherExists));
        Assert.Null(SettingsLocation.PortableAppsDataDir(Path.GetPathRoot(actualBaseDirectory)!));
    }

    [Fact]
    public void PafLayout_LauncherAtPackageRoot_IsDetected()
    {
        Assert.True(SettingsLocation.IsPortableAppsLayout(
            PackageExeDir, packageDataDirExists: false, packageLauncherExists: true));
    }

    [Fact]
    public void PafLayout_NoPackageEvidence_IsNotDetected()
    {
        Assert.False(SettingsLocation.IsPortableAppsLayout(
            PackageExeDir, packageDataDirExists: false, packageLauncherExists: false));
    }

    [Fact]
    public void PafLayout_ExeOutsideAnAppFolder_IsNotDetected()
    {
        var exeDir = Root("SomeFolder", "ArenaDesktop");
        Assert.Null(SettingsLocation.PortableAppsDataDir(exeDir));
        Assert.False(SettingsLocation.IsPortableAppsLayout(
            exeDir, packageDataDirExists: true, packageLauncherExists: true));
    }

    [Fact]
    public void PafLayout_AppFolderAtFilesystemRoot_HasNoPackage()
    {
        // <root>\App\<app>: the "package root" would be the drive root
        // itself, which is never a package folder.
        var exeDir = Root("App", "ArenaDesktop");
        Assert.Null(SettingsLocation.PortableAppsDataDir(exeDir));
    }

    [Fact]
    public void PafLocation_IsPortableWithThePackageDataRoot()
    {
        var location = SettingsLocation.Portable(PackageDataDir);
        Assert.True(location.IsPortable);
        Assert.Equal(PackageDataDir, location.RootDir);
        Assert.Equal(Path.Combine(PackageDataDir, "settings.json"), location.SettingsPath);
    }

    [Fact]
    public void PafLocation_WebViewProfilesFollowTheDataRoot()
    {
        // Slice A's rule, on the PAF root: profiles live under the data
        // root the package preserves, never under App (which upgrades
        // replace) and never in %LOCALAPPDATA%.
        var location = SettingsLocation.Portable(PackageDataDir);
        Assert.Equal(
            Path.Combine(PackageDataDir, "WebView2"),
            location.WebViewProfileDir(Root("Users", "U", "AppData", "Local"), Profiles.DefaultId));
        Assert.Equal(
            Path.Combine(PackageDataDir, "WebView2-work"),
            location.WebViewProfileDir(Root("Users", "U", "AppData", "Local"), "work"));
    }

    [Fact]
    public void NonPafLayouts_ResolveExactlyAsBefore()
    {
        // Plain folder, no marker: installed.
        var installed = SettingsLocation.Resolve(
            Root("Stick", "ArenaDesktop"), Root("Roaming", "ArenaDesktop"), markerExists: false);
        Assert.False(installed.IsPortable);
        Assert.Equal(Root("Roaming", "ArenaDesktop"), installed.RootDir);

        // portable.txt folder: data beside the exe, unchanged.
        var marker = SettingsLocation.Resolve(
            Root("Stick", "ArenaDesktop"), Root("Roaming", "ArenaDesktop"), markerExists: true);
        Assert.True(marker.IsPortable);
        Assert.Equal(Path.Combine(Root("Stick", "ArenaDesktop"), "data"), marker.RootDir);
    }

    // ─────────────────── portable package asset naming ───────────────────

    [Theory]
    [InlineData("0.24.0")]
    [InlineData("v0.24.0")]
    public void PafAssetName_MatchesTheReleaseContract(string version)
    {
        Assert.Equal("ArenaDesktopPortable_0.24.0.paf.exe", UpdateAssets.PafAssetName(version));
    }

    [Fact]
    public void PickPafInstaller_FindsThePackageAsset()
    {
        var release = new GitHubRelease("v0.24.0", false, "https://example.invalid/release",
            new[]
            {
                new ReleaseAsset("ArenaDesktop-Setup-v0.24.0-x64.exe", "https://example.invalid/setup", 10),
                new ReleaseAsset("ArenaDesktopPortable_0.24.0.paf.exe", "https://example.invalid/paf", 20),
                new ReleaseAsset("SHA256SUMS.txt", "https://example.invalid/sums", 1),
            });
        var asset = UpdateAssets.PickPafInstaller(release);
        Assert.NotNull(asset);
        Assert.Equal("https://example.invalid/paf", asset!.DownloadUrl);
    }

    [Fact]
    public void PickPafInstaller_OlderReleaseWithoutThePackage_ReturnsNull()
    {
        var release = new GitHubRelease("v0.23.0", false, "https://example.invalid/release",
            new[]
            {
                new ReleaseAsset("ArenaDesktop-Setup-v0.23.0-x64.exe", "https://example.invalid/setup", 10),
                new ReleaseAsset("ArenaDesktop-v0.23.0-windows-x64.zip", "https://example.invalid/zip", 20),
            });
        Assert.Null(UpdateAssets.PickPafInstaller(release));
    }

    // ─────────────────── notify-only decision ───────────────────

    [Fact]
    public void PortablePolicy_NeverAllowsTheSetupInstallerForPortableCopies()
    {
        Assert.False(PortableUpdatePolicy.SetupInstallerAllowed(isPortable: true));
        Assert.True(PortableUpdatePolicy.SetupInstallerAllowed(isPortable: false));
    }

    [Fact]
    public void PortableOffer_PrefersThePackageDownload()
    {
        var release = new GitHubRelease("v0.24.0", false, "https://example.invalid/release",
            new[] { new ReleaseAsset("ArenaDesktopPortable_0.24.0.paf.exe", "https://example.invalid/paf", 20) });
        var offer = PortableUpdateOffer.Create(release);
        Assert.NotNull(offer);
        Assert.Equal("0.24.0", offer!.Version);
        Assert.Equal("https://example.invalid/paf", offer.DownloadUrl);
        Assert.True(offer.IsPackageDownload);
    }

    [Fact]
    public void PortableOffer_FallsBackToTheReleasePageForOlderReleases()
    {
        var release = new GitHubRelease("v0.23.0", false, "https://example.invalid/release",
            Array.Empty<ReleaseAsset>());
        var offer = PortableUpdateOffer.Create(release);
        Assert.NotNull(offer);
        Assert.Equal("https://example.invalid/release", offer!.DownloadUrl);
        Assert.False(offer.IsPackageDownload);
    }

    [Fact]
    public void PortableOffer_UnversionedTag_ReturnsNull()
    {
        var release = new GitHubRelease("nightly", false, "https://example.invalid/release",
            Array.Empty<ReleaseAsset>());
        Assert.Null(PortableUpdateOffer.Create(release));
    }

    // ─────────────────── PAF-only preflight (2026-12-08 rule) ───────────────────

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(
            Path.GetDirectoryName(typeof(PafPortableTests).Assembly.Location)!);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ArenaDesktop.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "src", "ArenaDesktop")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate the repo root from the test assembly.");
    }

    [Fact]
    public void Preflight_ReleaseWorkflowShipsThePafAndNoPortableZip()
    {
        var yml = File.ReadAllText(Path.Combine(RepoRoot(), ".github", "workflows", "release.yml"));
        Assert.Contains(UpdateAssets.PafAssetName("$version"), yml);
        Assert.DoesNotContain("windows-x64.zip", yml);
    }

    [Fact]
    public void Preflight_RehearsalProvesThePackagerBeforeTheTag()
    {
        // AppWrap v1.3.0 field notes (DevTools
        // portableapps/docs/22-appwrap-portable-launcher-lessons.md
        // section 10): static packaging tests cannot prove the official
        // installer accepts the tree, and three v0.24.0 release runs
        // failed on the tag job before each cause was visible. The
        // rehearsal workflow runs the same build/installer/package
        // steps as release.yml from a button press — but it must NEVER
        // publish: no release environment gate, no tag, no release
        // object, no release-creation command. The built candidates
        // land as workflow artifacts instead.
        var root = RepoRoot();
        var rehearsal = File.ReadAllText(Path.Combine(root, ".github", "workflows", "paf-rehearsal.yml"));
        Assert.Contains("workflow_dispatch:", rehearsal);
        Assert.Contains("build-paf.ps1", rehearsal);
        Assert.Contains("makensis", rehearsal);
        Assert.Contains("upload-artifact", rehearsal);
        Assert.DoesNotContain("gh release", rehearsal);
        Assert.DoesNotContain("environment:", rehearsal);
        Assert.DoesNotContain("on:\n  push:", rehearsal);
        // The release contract is the opposite of AppWrap's (same doc,
        // section 11 — do not "fix" it): release.yml refuses to run
        // when a release object already exists for the tag, so a tag
        // must be created with no release object behind it.
        var release = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        Assert.Contains("Release $tag already exists", release);
    }

    [Fact]
    public void Preflight_PackageTreeHasPalCleanupAndIconMatching()
    {
        var root = RepoRoot();
        var appInfo = File.ReadAllText(Path.Combine(root, "packaging", "paf", "App", "AppInfo", "appinfo.ini"));
        // Installer + launcher icons match the app icon: the installer
        // extracts its icon from the payload exe named here, and the
        // launcher is generated from appicon.ico (arena.ico, copied by
        // build-paf.ps1 — the file the test checks below is the same
        // icon at 128x128 for the Platform menu).
        Assert.Contains(@"ExtractIcon=App\ArenaDesktop\ArenaDesktop.exe", appInfo);
        var launcher = File.ReadAllText(Path.Combine(root, "packaging", "paf", "App", "AppInfo", "Launcher", "ArenaDesktopPortable.ini"));
        Assert.Contains("[RegistryCleanupForce]", launcher);
        Assert.Contains(@"HKCU\Software\Classes\arenadesktop", launcher);
        Assert.Contains("[RegistryValueBackupDelete]", launcher);
        Assert.Contains(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ArenaDesktop", launcher);
        var installerIni = File.ReadAllText(Path.Combine(root, "packaging", "paf", "App", "AppInfo", "installer.ini"));
        Assert.Contains("RemoveDataDirectory=false", installerIni);
        Assert.Contains("RemoveAppDirectory=true", installerIni);
    }

    [Fact]
    public void Preflight_BannerIsTheCustom328x628BitmapThroughTheInstallerSlot()
    {
        // The Installer wizard DELETES any bitmap placed in the tree, so
        // the custom banner lives at assets/paf-installer-banner.bmp and
        // build-paf.ps1 wires it into the wizard's own App\installer
        // slot in the extracted builder package. The tree must carry no
        // installer.bmp — keeping one would be a lie the wizard strips.
        var root = RepoRoot();
        Assert.False(File.Exists(Path.Combine(root, "packaging", "paf", "App", "AppInfo", "installer.bmp")));
        var path = Path.Combine(root, "assets", "paf-installer-banner.bmp");
        var bytes = File.ReadAllBytes(path);
        // BMP header: "BM", 40-byte BITMAPINFOHEADER, width at offset
        // 18, height at 22, bits-per-pixel at 28, compression at 30.
        Assert.True(bytes.Length > 54);
        Assert.Equal((byte)'B', bytes[0]);
        Assert.Equal((byte)'M', bytes[1]);
        Assert.Equal(40, BitConverter.ToInt32(bytes, 14));
        Assert.Equal(328, BitConverter.ToInt32(bytes, 18));
        Assert.Equal(628, BitConverter.ToInt32(bytes, 22));
        Assert.Equal((short)24, BitConverter.ToInt16(bytes, 28));
        Assert.Equal(0, BitConverter.ToInt32(bytes, 30));
    }

    [Fact]
    public void Preflight_LauncherIsGeneratedInCiNotCommitted()
    {
        // The v0.24.0 release blocker: build-paf.ps1 required a
        // committed packaging/paf/ArenaDesktopPortable.exe that nobody
        // generated. The launcher is now generated in CI by the pinned
        // Launcher 2.2.9 generator; no launcher exe may be committed.
        var root = RepoRoot();
        Assert.False(File.Exists(Path.Combine(root, "packaging", "paf", "ArenaDesktopPortable.exe")));
        var script = File.ReadAllText(Path.Combine(root, "packaging", "build-paf.ps1"));
        Assert.Contains("portableapps_launcher", script);
        Assert.Contains("PortableApps.comLauncherGenerator.exe", script);
        Assert.DoesNotContain("packaging/paf/ArenaDesktopPortable.exe is missing", script);
        var pins = File.ReadAllText(Path.Combine(root, "packaging", "portableapps.json"));
        Assert.Contains("PortableApps.comLauncher_2.2.9.paf.exe", pins);
        Assert.Contains("7bc93e47b885d5e953fa2082a2e65169ae98128026ac4d747f774a23bd01345b", pins);
    }

    [Fact]
    public void Preflight_PinnedLauncherOmitsUnsupportedOrUnverifiedOptionalLaunchKeys()
    {
        // PAL 2.2.9 native launch rejects MinOS=10, RunAsAdmin=false and SupportsUNC=true.
        // Defaults do not elevate and warn for unverified UNC paths.
        var path = Path.Combine(RepoRoot(), "packaging", "paf", "App", "AppInfo", "Launcher", "ArenaDesktopPortable.ini");
        Assert.DoesNotContain(File.ReadLines(path), line =>
            new[] { "MinOS", "RunAsAdmin", "SupportsUNC" }.Contains(
                line.Split('=', 2)[0].Trim(), StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Preflight_InstallerUnattendedContract_TreePiecesAreStaged()
    {
        // The second v0.24.0 release failure (run 48007880390): the
        // PortableApps.com Installer hit the 600 s timeout because the
        // staged tree was missing pieces it requires for an unattended
        // build — it stops at an interactive prompt instead of
        // exiting, and on a headless runner that waits forever. The
        // contract (CrimsonInstall src/paf.rs, corroborated by
        // DevTools portableapps/checklists/package-checklist.md,
        // which also wants Type=PortableApps.comFormat and the
        // 16/32/75/128/256 icon set) is: help.html at the tree root,
        // appicon.ico + appicon_16.png + appicon_32.png in
        // App\AppInfo, and appinfo.ini carrying the [Format] type,
        // AppID, versions and a Start target that exists. The script
        // now stages the missing pieces from arena.ico + the release
        // metadata (16/32 required, 256 for the Platform menu; 75 has
        // no frame in arena.ico and is not installer-required) and
        // verifies the whole contract before the builder runs, so a
        // gap fails fast naming itself instead of timing out. Since
        // the shared-tooling adoption the builder run itself lives in
        // the shared DevTools build (fetched at the pinned commit in
        // packaging/portableapps.json); the wrapper passes it the
        // same 900 s cap (-BuildTimeoutSec 900, MuseDesktop parity —
        // the builder's own work takes ~2 min for a comparable
        // payload, so a timeout means a prompt, not slow compression).
        var root = RepoRoot();
        var appInfo = File.ReadAllText(Path.Combine(root, "packaging", "paf", "App", "AppInfo", "appinfo.ini"));
        Assert.Contains("Type=PortableApps.comFormat", appInfo);
        var script = File.ReadAllText(Path.Combine(root, "packaging", "build-paf.ps1"));
        Assert.Contains("help.html", script);
        Assert.Contains("appicon_16.png", script);
        Assert.Contains("appicon_32.png", script);
        Assert.Contains("appicon_256.png", script);
        Assert.Contains("verify the unattended contract", script);
        Assert.Contains("-BuildTimeoutSec 900", script);
        // The third v0.24.0 release failure (run 48012845337):
        // Get-PngSize shifted [byte] values, and PowerShell shifts a
        // byte in its own 8-bit width ([byte]1 -shl 8 is 0), so the
        // 256px frame read 0x0 and the staging check threw. The bytes
        // must be cast to [int] before shifting; a 16/32px frame
        // never trips it (only its last byte is nonzero, and it is
        // never shifted). Reproduced in PowerShell 7 before the fix.
        Assert.Contains("[int]$bytes[16] -shl 24", script);
        // arena.ico must actually carry PNG frames at 16, 32 and 256
        // px — the script takes them out of the icon verbatim. ICO
        // directory: count at offset 4; per entry the width byte,
        // size at +8, data offset at +12; PNG magic at the data offset.
        var ico = File.ReadAllBytes(Path.Combine(root, "src", "ArenaDesktop", "arena.ico"));
        var count = BitConverter.ToUInt16(ico, 4);
        var pngWidths = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            var off = 6 + (i * 16);
            var width = ico[off] == 0 ? 256 : ico[off];
            var size = BitConverter.ToInt32(ico, off + 8);
            var dataOff = BitConverter.ToInt32(ico, off + 12);
            if (size > 8 && dataOff + size <= ico.Length
                && ico[dataOff] == 0x89 && ico[dataOff + 1] == (byte)'P'
                && ico[dataOff + 2] == (byte)'N' && ico[dataOff + 3] == (byte)'G')
                pngWidths.Add(width);
        }
        Assert.Contains(16, pngWidths);
        Assert.Contains(32, pngWidths);
        Assert.Contains(256, pngWidths);
    }

    [Fact]
    public void Preflight_PafBuildIsTheSharedDevToolsBuildAtAPinnedCommit()
    {
        // The shared-tooling adoption (DevTools
        // portableapps/docs/24): the wizard run, the release-mode
        // preflight and the read-back check live in ONE shared build
        // script that every project fetches at a pinned DevTools
        // commit — the failure study traced the repeat PAF release
        // failures to per-project hand-written copies of this build,
        // no two alike, each fix landing in one copy only.
        // packaging/build-paf.ps1 is the thin wrapper now: it stages
        // the tree, fetches the shared tools held to their recorded
        // hashes, and calls the shared build. It must not grow its
        // own wizard run again.
        var root = RepoRoot();
        var script = File.ReadAllText(Path.Combine(root, "packaging", "build-paf.ps1"));
        Assert.Contains("devtools_paf_tools", script);
        Assert.Contains("check-package.py", script);
        var pins = File.ReadAllText(Path.Combine(root, "packaging", "portableapps.json"));
        Assert.Contains("34ad1cc4a76d6bfb50ed1f525cd0e71ba8383ec6", pins);
        Assert.Contains("d3ee1653022f2072254ef6477a0ed9427295780bd8ad3bb08720529722de78a9", pins);
    }

    [Fact]
    public void Preflight_AppIcon128IsTheAppIconAt128x128()
    {
        var path = Path.Combine(RepoRoot(), "packaging", "paf", "App", "AppInfo", "appicon_128.png");
        var bytes = File.ReadAllBytes(path);
        // PNG signature, then IHDR width/height (big-endian, offsets 16/20).
        Assert.True(bytes.Length > 24);
        Assert.Equal(0x89, bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
        Assert.Equal((byte)'N', bytes[2]);
        Assert.Equal((byte)'G', bytes[3]);
        var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        Assert.Equal(128, width);
        Assert.Equal(128, height);
    }
}
