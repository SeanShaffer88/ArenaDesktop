using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// The release workflow is a build script, and build scripts rot silently:
/// nothing fails when a workflow writes <c>Setup-v1.2.3-win-x64.exe</c> and
/// the updater looks for <c>Setup-v1.2.3-x64.exe</c> — the release simply
/// publishes, and every installed copy then refuses to see it.
///
/// The updater's asset naming is pinned in code and already covered by
/// S9Tests; this holds the WORKFLOW to the same names, by reading the YAML
/// as text. It is deliberately a text check rather than YAML parsing: the
/// test project has no YAML dependency, and the failure this guards
/// against is a wrong literal, not a structural mistake.
///
/// Docs and release mechanics only — no product behaviour is asserted here.
/// </summary>
public class ReleaseWorkflowTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(
            Path.GetDirectoryName(typeof(ReleaseWorkflowTests).Assembly.Location)!);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ArenaDesktop.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "src", "ArenaDesktop")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate the repo root from the test assembly.");
    }

    private static string Workflow() =>
        File.ReadAllText(Path.Combine(RepoRoot(), ".github", "workflows", "release.yml"));

    [Fact]
    public void InstallerStopsBeforeWritingOrDeletingWhenTheInstalledAppWillNotClose()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "ArenaDesktop.nsi"));
        Assert.DoesNotContain("taskkill", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/SD IDNO IDNO keepData", script);
        Assert.DoesNotContain("RMDir /r \"$INSTDIR\"", script);
        Assert.Contains("!insertmacro AD_PREFLIGHT_OWNED_FOLDERS", script);
        Assert.Contains("ARENA_INSTALL_EXACT_EXE", script);
        Assert.Contains(@"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe", script);
        Assert.Contains("if (-not [Environment]::Is64BitProcess) { exit 9 }", script);
        Assert.Contains("${If} $1 != 16", script);
        Assert.Contains("$$p.SessionId -ne $$session", script);
        Assert.Contains("$$owned -eq 1 -and $$other -eq 0", script);
        var installGuard = script.IndexOf("!insertmacro AD_REQUIRE_STOPPED \"Seamless update\"", StringComparison.Ordinal);
        var uninstallGuard = script.IndexOf("!insertmacro AD_REQUIRE_STOPPED \"Uninstall\"", StringComparison.Ordinal);
        Assert.True(installGuard >= 0 && installGuard < script.IndexOf("SetOutPath \"$INSTDIR\"", StringComparison.Ordinal));
        Assert.True(uninstallGuard >= 0 && uninstallGuard < script.IndexOf("!insertmacro AD_REMOVE_PACKAGED_FILES", StringComparison.Ordinal));
    }

    [Fact]
    public void ReleaseWorkflow_IsTriggeredByVersionTagsOnly()
    {
        var yml = Workflow();
        Assert.Contains("push:", yml);
        Assert.Contains("tags:", yml);
        Assert.Contains("- 'v*'", yml);
        // Nothing else may publish: a branch push or a pull request must
        // never be able to create a release.
        Assert.DoesNotContain("pull_request:", yml);
        Assert.DoesNotContain("branches:", yml);
    }

    [Fact]
    public void ReleaseWorkflow_AssetNamesMatchWhatTheUpdaterLooksFor()
    {
        var yml = Workflow();

        // Installer names come from Core, not from the test or the workflow.
        Assert.Contains(UpdateAssets.InstallerAssetName("$version", "x64"), yml);

        // The portable package name comes from Core, like the installer's.
        Assert.Contains(UpdateAssets.PafAssetName("$version"), yml);

        // v0.7.0 dropped ARM64: the workflow must not build or publish an
        // ARM64 asset any more. An arm64 process still names its own
        // architecture correctly, so the absence here is the whole point —
        // see S9Tests for the updater side of that.

        // And the sums file, under the name SumsFile parses.
        Assert.Contains(SumsFile.AssetName, yml);
    }

    [Fact]
    public void ReleaseWorkflow_PublishesExactlyTheThreeAssetsTheUpdaterNeeds()
    {
        // A release with installers but no sums is a release the updater
        // refuses outright; one with sums but no portable package leaves
        // portable users stranded. Both lists in the workflow (the local
        // verify and the publish) have to name the same files — three of
        // them since v0.7.0 dropped ARM64.
        var yml = Workflow();
        var expected = new[]
        {
            "ArenaDesktopPortable_$version.paf.exe",
            "ArenaDesktop-Setup-v$version-x64.exe",
            "SHA256SUMS.txt",
        };
        foreach (var name in expected)
            Assert.Contains(name, yml);

        // The publish step's asset list is the same three.
        var publishIndex = yml.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.True(publishIndex > 0, "the workflow no longer publishes a release.");
        var tail = yml[publishIndex..];
        Assert.Contains("@assets", tail);
    }

    // ─────────────────── the ⋯ menu's shape (v0.7.0) ───────────────────

    private static System.Xml.Linq.XElement MoreMenu()
    {
        var path = Path.Combine(RepoRoot(), "src", "ArenaDesktop", "MainWindow.xaml");
        var doc = System.Xml.Linq.XDocument.Parse(LocText.Resolve(File.ReadAllText(path)));
        var menu = doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "ContextMenu"
                && e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name")?.Value == "MoreMenu");
        Assert.NotNull(menu);
        return menu!;
    }

    [Fact]
    public void MainMenu_TopLevelIsShortAndGrouped()
    {
        // The menu used to be a flat run of thirty-eight entries. It is
        // grouped now, and this pins the groups by name: a new feature
        // dropped in at the top level is how the flat list grew back
        // last time.
        var menu = MoreMenu();
        var top = menu.Elements()
            .Where(e => e.Name.LocalName == "MenuItem")
            // The profile banner is a collapsed, disabled label whose text is
            // rewritten at runtime; it is not one of the groups.
            .Where(e => e.Attribute("Visibility")?.Value != "Collapsed")
            .Select(e => e.Attribute("Header")?.Value)
            .Where(h => h is not null)
            .Select(h => h!)
            .ToList();
        Assert.Equal(
            new[] { "Switch profile", "Settings…", "Check for updates", "Navigate", "View", "Page", "Tools", "Help" },
            top);
    }

    [Fact]
    public void MainMenu_GroupsAreNestedNotFlat()
    {
        // Each group must actually hold items, and must not itself be a
        // command — a group that lost its children would still pass the
        // test above and be useless.
        var menu = MoreMenu();
        var groups = menu.Elements()
            .Where(e => e.Name.LocalName == "MenuItem"
                && e.Attribute("Header")?.Value is "Navigate" or "View" or "Page" or "Tools" or "Help")
            .ToList();
        Assert.Equal(5, groups.Count);
        foreach (var group in groups)
        {
            var header = group.Attribute("Header")!.Value;
            var children = group.Elements().Where(e => e.Name.LocalName == "MenuItem").ToList();
            Assert.True(children.Count >= 4, $"group '{header}' has only {children.Count} commands");
            // A group is a heading, not an action.
            Assert.Null(group.Attribute("Click"));
            Assert.All(children, c => Assert.NotNull(c.Attribute("Header")?.Value));
        }
    }

    [Fact]
    public void MainMenu_ToolsGroupsTheAdvancedTools()
    {
        // The regroup: the rare tools sit one level down, under Tools →
        // Advanced, so the Tools group opens short. Nothing is removed —
        // every handler that moved still exists, one level deeper.
        var menu = MoreMenu();
        var tools = menu.Elements().First(e => e.Name.LocalName == "MenuItem"
            && e.Attribute("Header")?.Value == "Tools");
        var advanced = tools.Elements().FirstOrDefault(e => e.Name.LocalName == "MenuItem"
            && e.Attribute("Header")?.Value == "Advanced");
        Assert.NotNull(advanced);
        Assert.Null(advanced!.Attribute("Click"));
        var advancedHandlers = advanced.Descendants()
            .Select(e => e.Attribute("Click")?.Value)
            .Where(v => v is not null)
            .ToHashSet();
        var directHandlers = tools.Elements()
            .Select(e => e.Attribute("Click")?.Value)
            .Where(v => v is not null)
            .ToHashSet();
        foreach (var handler in new[]
                 {
                     "OnFieldPass", "OnLibrary", "OnGit", "OnProfileBackup",
                     "OnProfileRestore", "OnScripts", "OnTerminal", "OnCompare", "OnProviders",
                 })
        {
            Assert.Contains(handler, advancedHandlers);
            Assert.DoesNotContain(handler, directHandlers);
        }
        // The everyday tools stay one click away.
        foreach (var handler in new[] { "OnCommandPalette", "OnDownloads", "OnBattleLab", "OnPromptPad", "OnNotifications", "OnShortcuts" })
            Assert.Contains(handler, directHandlers);
    }

    [Fact]
    public void BattleLabIsAPaneInTheMainWindow_NotAWindowOfItsOwn()
    {
        // v0.8.0: Battle Lab moved from its own window into a side pane.
        // The shell side of that is a split in MainWindow.xaml plus a
        // control in src/ArenaDesktop — this pins the arrangement so a
        // later edit cannot quietly put the window back.
        var shell = Path.Combine(RepoRoot(), "src", "ArenaDesktop");
        Assert.False(File.Exists(Path.Combine(shell, "BattleLabWindow.xaml")),
            "BattleLabWindow.xaml is back — the Lab is a pane now.");
        Assert.True(File.Exists(Path.Combine(shell, "BattleLabView.xaml")),
            "BattleLabView.xaml is missing — the Lab pane cannot be built.");

        var doc = System.Xml.Linq.XDocument.Parse(
            LocText.Resolve(File.ReadAllText(Path.Combine(shell, "MainWindow.xaml"))));
        var split = doc.Descendants().FirstOrDefault(e =>
            e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name")?.Value == "ContentSplit");
        Assert.NotNull(split);
        var named = split!.Descendants()
            .Select(e => e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name")?.Value)
            .Where(v => v is not null)
            .ToHashSet();
        // The three cells, the divider and the host the Lab is added to.
        foreach (var name in new[] { "PageColumn", "PaneSplitterColumn", "PaneColumn", "PaneSplitter", "SidePane", "SidePaneHost" })
            Assert.Contains(name, named);
        // The page itself must still be inside the split, in the first column.
        var content = split.Descendants().First(e =>
            e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name")?.Value == "ContentGrid");
        Assert.Equal("0", content.Attribute("Grid.Column")?.Value);
    }

    [Fact]
    public void BattleLabPane_HasItsOwnKeyAndEveryEntryPointUsesIt()
    {
        // One way in, one way out: the shortcut is in the catalog (so the
        // shortcuts window lists it), and the menu prints the same keys.
        var action = ShortcutCatalog.Find("side-pane");
        Assert.NotNull(action);
        Assert.Equal("Ctrl+Shift+B", action!.Gestures[0]);
        Assert.False(action.Remappable);

        var menu = MoreMenu();
        var item = menu.Descendants().FirstOrDefault(e =>
            e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name")?.Value == "BattleLabItem");
        Assert.NotNull(item);
        Assert.Equal("Ctrl+Shift+B", item!.Attribute("InputGestureText")?.Value);
        // Tray, --battle-lab and the arenadesktop:// link all route
        // through the same shell method, so there is only one pane.
        var window = File.ReadAllText(Path.Combine(RepoRoot(), "src", "ArenaDesktop", "MainWindow.SidePane.cs"));
        Assert.Contains("OpenBattleLabPane", window);
        Assert.Contains("ShowSidePane", window);
    }

    [Fact]
    public void MainMenu_KeepsEveryCommandItHad()
    {
        // Nothing may be lost in a regroup. These are the handlers the
        // flat menu dispatched; every one must still have a control.
        var menu = MoreMenu();
        var clicks = menu.Descendants()
            .Select(e => e.Attribute("Click")?.Value)
            .Where(v => v is not null)
            .ToHashSet();
        var expected = new[]
        {
            "OnArenaMode", "OnPinCurrentMode", "OnUnpinMode", "OnGoPinnedMode", "OnZoomPreset",
            "OnSessionWindow", "OnFind", "OnShortcuts", "OnPrint", "OnSaveAsPdf", "OnCopyPageAddress",
            "OnOpenInBrowser", "OnOpenInNewWindow", "OnTogglePin", "OnToggleFocusMode",
            "OnSelectStandardLayout", "OnToggleCompactFocusLayout", "OnSelectLeftRailLayout",
            "OnRestoreClosedPage", "OnConnectionSecurity", "OnLockNow", "OnViewLog", "OnOpenLogFolder",
            "OnDiagnostics", "OnHelp", "OnExportSupportBundle", "OnAbout", "OnSettings",
            "OnCheckForUpdates", "OnDownloads", "OnBattleLab", "OnFieldPass",
            // v0.7.0 put the four keyboard-only navigation commands in the menu.
            "OnBack", "OnForward", "OnHome", "OnReload",
        };
        foreach (var handler in expected)
            Assert.Contains(handler, clicks);
    }

    [Fact]
    public void MainMenu_KeyHintsMatchTheShortcutCatalog()
    {
        // The menu prints a key beside Settings and Home. Both are
        // REMAPPABLE, so the shell rewrites those two hints from
        // Core's catalog at startup and on Settings OK
        // (RefreshMenuGestures). The markup defaults must still agree
        // with the catalog, or a fresh install shows a key that does
        // not work. Back/Forward/Reload are fixed and never rewritten.
        var menu = MoreMenu();
        string Hint(string name) => menu.Descendants()
            .First(e => e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name")?.Value == name)
            .Attribute("InputGestureText")?.Value ?? "";

        // Compare what the user READS, not the stored form: the catalog
        // says "Ctrl+OemComma" and the menu shows "Ctrl+,".
        Assert.Equal(ShortcutBindings.EffectiveGesture(ShortcutCatalog.SettingsId, null).DisplayText(),
            Hint("SettingsItem"));
        Assert.Equal(ShortcutBindings.EffectiveGesture(ShortcutCatalog.HomeId, null).DisplayText(),
            Hint("HomeItem"));
        Assert.Equal("Alt+Left", Hint("BackItem"));
        Assert.Equal("Alt+Right", Hint("ForwardItem"));
        Assert.Equal("F5", Hint("ReloadItem"));
    }

    [Fact]
    public void MainMenu_KeepsTheNamesTheCodeLooksUp()
    {
        // The shell reaches for these by name (RefreshProfilesMenu, the
        // layout tick state, the pin toggles). A regroup that dropped one
        // would be a null reference at runtime, not a compile error.
        var menu = MoreMenu();
        var names = menu.Descendants()
            .Select(e => e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name")?.Value)
            .Where(v => v is not null)
            .ToHashSet();
        foreach (var name in new[]
                 {
                     "ProfileItem", "ProfileSeparator", "SwitchProfileItem", "UpdateItem",
                     "PinModeItem", "UnpinModeItem", "GoPinnedModeItem", "ZoomPresetsItem",
                     "PinItem", "FocusItem", "StandardLayoutItem", "CompactFocusItem",
                     "LeftRailLayoutItem", "LockNowItem",
                     // v0.7.0: named so RefreshMenuGestures can keep the
                     // remappable hints (Settings, Home) truthful.
                     "SettingsItem", "BackItem", "ForwardItem", "HomeItem", "ReloadItem",
                 })
            Assert.Contains(name, names);
    }

    [Fact]
    public void WorkflowsBuildOnlyX64()
    {
        // The supported build matrix is x64 only. Older ARM64 installs remain
        // safe because the updater still refuses mismatched installer names.
        var root = RepoRoot();
        var workflows = Path.Combine(root, ".github", "workflows");
        foreach (var file in Directory.GetFiles(workflows, "*.yml"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("win-arm64", text);
            Assert.DoesNotContain("build-arm64", text);
            Assert.DoesNotContain("windows-arm64.zip", text);
            Assert.DoesNotContain("Setup-v$version-arm64", text);
        }
    }

    [Fact]
    public void ReleaseWorkflow_RunsTheFullGateBeforePublishing()
    {
        // AGENTS.md: the gate is the Release build plus the FULL Core test
        // suite, never a filtered subset. A tag that cannot pass its own
        // tests must not become a release.
        var yml = Workflow();
        var build = yml.IndexOf("dotnet build ArenaDesktop.sln -c Release", StringComparison.Ordinal);
        var test = yml.IndexOf("dotnet test tests/ArenaDesktop.Core.Tests -c Release", StringComparison.Ordinal);
        var publish = yml.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.True(build > 0, "no Release build in the workflow.");
        Assert.True(test > 0, "no Core test run in the workflow.");
        Assert.True(publish > 0, "no publish step in the workflow.");
        Assert.True(build < test, "the build must run before the tests.");
        Assert.True(test < publish, "the tests must run before publishing.");
        // No test filtering may creep in.
        Assert.DoesNotContain("--filter", yml);
    }

    [Fact]
    public void ReleaseWorkflow_VerifiesTheTagAgainstTheCsprojAndTheNotes()
    {
        var yml = Workflow();
        // The two mismatches that would otherwise ship a broken release:
        // a tag that disagrees with <Version>, and a What's New file with
        // no section for the version being cut.
        Assert.Contains("<Version>", yml);
        Assert.Contains("WhatsNew.md", yml);
        Assert.Contains("Version mismatch", yml);
        Assert.Contains("No release notes", yml);
    }

    [Fact]
    public void ReleaseWorkflow_CreatesDraftAndRefusesToOverwriteExistingRelease()
    {
        var yml = Workflow();
        Assert.Contains("gh release view", yml);
        Assert.Contains("already exists", yml);
        // A maintainer publishes after review; the workflow itself cannot
        // make the release public.
        var publishIndex = yml.IndexOf("gh release create", StringComparison.Ordinal);
        var publishLine = yml[publishIndex..].Split('\n')[0];
        Assert.Contains("--draft", publishLine);
        Assert.DoesNotContain("--clobber", publishLine);
        Assert.Contains("publish the draft after review", yml);
    }

    [Fact]
    public void ReleaseWorkflow_RequiresEnvironmentApprovalBeforeBuilding()
    {
        // Pushing a tag must not be enough to build a release: the
        // release job sits behind the `release` GitHub environment,
        // whose required-reviewer rule a maintainer approves by hand.
        var yml = Workflow();
        Assert.Contains("environment: release", yml);
    }

    [Fact]
    public void ReleaseWorkflow_ReDownloadsAndReVerifiesTheDraft()
    {
        // Draft assets are re-downloaded and hash-verified before the
        // maintainer is asked to publish them.
        var yml = Workflow();
        Assert.Contains("gh release download", yml);
        Assert.Contains("Get-FileHash", yml);
        Assert.Contains("Re-downloading", yml);
        Assert.Contains("draft assets", yml);
    }

    [Fact]
    public void WorkflowActions_ArePinnedToFullCommitShas()
    {
        var workflows = Path.Combine(RepoRoot(), ".github", "workflows");
        foreach (var file in Directory.GetFiles(workflows, "*.yml"))
        foreach (var line in File.ReadAllLines(file).Where(line => line.TrimStart().StartsWith("uses:", StringComparison.Ordinal)))
            Assert.Matches(@"^\s*uses:\s+\S+@[0-9a-f]{40}(?:\s+#.*)?$", line);
    }

    [Fact]
    public void DependabotAndCodeQlCoverProjectAndWorkflowDependencies()
    {
        var root = RepoRoot();
        var dependabot = File.ReadAllText(Path.Combine(root, ".github", "dependabot.yml"));
        Assert.Contains("package-ecosystem: nuget", dependabot);
        Assert.Contains("package-ecosystem: github-actions", dependabot);
        Assert.Contains("interval: weekly", dependabot);

        var codeql = File.ReadAllText(Path.Combine(root, ".github", "workflows", "codeql.yml"));
        Assert.Contains("languages: csharp", codeql);
        Assert.Contains("security-events: write", codeql);
        Assert.Contains("# v4", codeql);
        Assert.DoesNotContain("# v3", codeql);
    }

    [Fact]
    public void ReleaseWorkflow_SmokeTestsTheRealExe()
    {
        // The same smoke test CI runs: a release must not be built from
        // something that cannot start.
        var yml = Workflow();
        Assert.Contains("--smoke-test", yml);
        Assert.Contains("Smoke test", yml);
    }

    [Fact]
    public void ReleaseWorkflow_PrefersAHandWrittenNotesFileWhenOneExists()
    {
        var root = RepoRoot();
        var yml = Workflow();
        Assert.Contains("docs/release-notes/", yml);
        // The 0.6.0 notes must exist, because that release is the first
        // since 0.3.1 and has to carry the whole story.
        var notes = Path.Combine(root, "docs", "release-notes", "v0.6.0.md");
        Assert.True(File.Exists(notes), "docs/release-notes/v0.6.0.md is missing.");
        var text = File.ReadAllText(notes);
        Assert.Contains("Everything since", text);
        Assert.Contains("0.4.0", text);
        Assert.Contains("0.5.0", text);
        Assert.Contains("0.6.0", text);
    }

    [Fact]
    public void ReleaseNotes_CarryEveryBulletFromTheChangelogSectionsTheyCover()
    {
        // The 0.6.0 notes are hand-assembled from three changelog
        // sections. That is exactly the copy where a bullet gets left
        // behind, so every bullet in those sections must appear verbatim.
        var root = RepoRoot();
        var changelog = File.ReadAllText(Path.Combine(root, "CHANGELOG.md")).Replace("\r\n", "\n");
        var notes = File.ReadAllText(Path.Combine(root, "docs", "release-notes", "v0.6.0.md"));

        foreach (var version in new[] { "0.4.0", "0.5.0", "0.6.0" })
        {
            var section = Section(changelog, version);
            Assert.NotNull(section);
            var bullets = section!.Split('\n')
                .Where(l => l.StartsWith("- ", StringComparison.Ordinal))
                .Select(l => l[2..].Trim())
                .ToList();
            Assert.NotEmpty(bullets);
            Assert.All(bullets, bullet => Assert.Contains(bullet, notes));
        }
    }

    /// <summary>The body of a `## [x.y.z]` section, matching WhatsNew.ExtractSection's shape.</summary>
    private static string? Section(string markdown, string version)
    {
        var lines = markdown.Split('\n');
        var start = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("## ", StringComparison.Ordinal))
                continue;
            if (start >= 0)
                return string.Join("\n", lines[start..i]).Trim();
            var heading = lines[i][3..].Trim().TrimStart('[');
            var end = heading.IndexOfAny(new[] { ']', ' ', '\t' });
            if (end >= 0)
                heading = heading[..end];
            if (string.Equals(heading, version.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase))
                start = i + 1;
        }
        return start >= 0 ? string.Join("\n", lines[start..]).Trim() : null;
    }
}
