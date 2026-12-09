using System.Text.Json;
using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// The settings migration gate: a schema-1 file upgrades step by step
/// and keeps its values, a file from a newer build is refused and
/// quarantined whole, and unknown fields ride through a load/save
/// round trip instead of being dropped.
/// </summary>
public class SettingsMigrationTests
{
    // ──────────────────────── the gate itself ────────────────────────

    [Fact]
    public void CurrentSchemaFile_PassesThroughUnchanged()
    {
        var json = """{ "schemaVersion": 2, "closeToTray": false }""";
        var result = SettingsMigrations.Upgrade(json);
        Assert.True(result.Success);
        Assert.Equal(2, result.FromVersion);
        Assert.Contains("closeToTray", result.UpgradedJson);
    }

    [Fact]
    public void MissingVersion_CountsAsSchema1_AndUpgrades()
    {
        var result = SettingsMigrations.Upgrade("""{ "closeToTray": false }""");
        Assert.True(result.Success);
        Assert.Equal(1, result.FromVersion);
        using var doc = JsonDocument.Parse(result.UpgradedJson);
        Assert.Equal(2, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.False(doc.RootElement.GetProperty("closeToTray").GetBoolean());
    }

    [Fact]
    public void Schema1File_MarksTheFirstRunCompleted_ForAnExistingUser()
    {
        var result = SettingsMigrations.Upgrade("""{ "schemaVersion": 1 }""");
        Assert.True(result.Success);
        using var doc = JsonDocument.Parse(result.UpgradedJson);
        Assert.True(doc.RootElement.GetProperty("firstRunCompleted").GetBoolean());
    }

    [Fact]
    public void Schema1File_MovesTheLegacyLastUrlIntoTheProfileMap()
    {
        var result = SettingsMigrations.Upgrade(
            """{ "schemaVersion": 1, "lastUrl": "https://arena.ai/chat/legacy" }""");
        Assert.True(result.Success);
        using var doc = JsonDocument.Parse(result.UpgradedJson);
        Assert.False(doc.RootElement.TryGetProperty("lastUrl", out _));
        Assert.Equal("https://arena.ai/chat/legacy",
            doc.RootElement.GetProperty("lastUrlByProfile").GetProperty(Profiles.DefaultId).GetString());
    }

    [Fact]
    public void NewerSchema_IsRefused_AsNewer()
    {
        var result = SettingsMigrations.Upgrade("""{ "schemaVersion": 99, "closeToTray": false }""");
        Assert.False(result.Success);
        Assert.Equal(SettingsMigrationProblem.NewerVersion, result.Problem);
        Assert.Equal(99, result.FromVersion);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 0 }""")]
    [InlineData("""{ "schemaVersion": "two" }""")]
    [InlineData("""[1,2,3]""")]
    [InlineData("""{ broken""")]
    public void UntrustedDocuments_AreRefused_AsInvalid(string json)
    {
        var result = SettingsMigrations.Upgrade(json);
        Assert.False(result.Success);
        Assert.Equal(SettingsMigrationProblem.Invalid, result.Problem);
    }

    [Fact]
    public void UnknownFields_RideThroughTheGate()
    {
        var result = SettingsMigrations.Upgrade(
            """{ "schemaVersion": 1, "futureThing": { "nested": [1, 2] } }""");
        Assert.True(result.Success);
        using var doc = JsonDocument.Parse(result.UpgradedJson);
        Assert.Equal(2, doc.RootElement.GetProperty("futureThing").GetProperty("nested").GetArrayLength());
    }

    // ──────────────────────── the store ────────────────────────

    [Fact]
    public void Load_Schema1File_UpgradesWritesBackAndKeepsTheBackup()
    {
        var dir = Directory.CreateTempSubdirectory("arenadesktop-tests");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var original = """{ "schemaVersion": 1, "closeToTray": false, "zoomFactor": 1.25 }""";
            File.WriteAllText(path, original);

            var loaded = SettingsStore.Load(path, out var warning);

            Assert.Null(warning);
            Assert.Equal(2, loaded.SchemaVersion);
            Assert.False(loaded.CloseToTray);
            Assert.Equal(1.25, loaded.ZoomFactor);
            Assert.True(loaded.FirstRunCompleted);
            // The pre-migration file stays on disk, byte for byte.
            Assert.Equal(original, File.ReadAllText(SettingsStore.BackupPath(path, 1)));
            // The file on disk is the upgraded one now.
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(2, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Load_NewerFile_QuarantinesItWholeAndLoadsDefaults()
    {
        var dir = Directory.CreateTempSubdirectory("arenadesktop-tests");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var original = """{ "schemaVersion": 99, "closeToTray": false, "futureThing": 7 }""";
            File.WriteAllText(path, original);

            var loaded = SettingsStore.Load(path, out var warning);

            Assert.NotNull(warning);
            Assert.Equal(1280, loaded.WindowWidth);
            Assert.True(loaded.CloseToTray);
            // The newer file is gone from the settings path (so no later
            // save can overwrite it) and kept whole beside it.
            Assert.False(File.Exists(path));
            var kept = Assert.Single(Directory.GetFiles(dir.FullName, "settings.json.newer-*"));
            Assert.Equal(original, File.ReadAllText(kept));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Load_UnknownFieldsSurviveALoadSaveRoundTrip()
    {
        var dir = Directory.CreateTempSubdirectory("arenadesktop-tests");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(path, """{ "schemaVersion": 2, "futureThing": "keep-me", "windowWidth": 1500 }""");

            var loaded = SettingsStore.Load(path);
            SettingsStore.Save(path, loaded);

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal("keep-me", doc.RootElement.GetProperty("futureThing").GetString());
            Assert.Equal(1500, doc.RootElement.GetProperty("windowWidth").GetInt32());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void TryImport_NewerFile_IsRefused()
    {
        Assert.False(SettingsStore.TryImport("""{ "schemaVersion": 99 }""", out var settings, out var error));
        Assert.Null(settings);
        Assert.NotNull(error);
    }

    [Fact]
    public void TryImport_Schema1File_Upgrades()
    {
        Assert.True(SettingsStore.TryImport(
            """{ "schemaVersion": 1, "closeToTray": false }""", out var settings, out var error), error);
        Assert.NotNull(settings);
        Assert.Equal(2, settings.SchemaVersion);
        Assert.False(settings.CloseToTray);
        Assert.True(settings.FirstRunCompleted);
    }
}
