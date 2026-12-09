using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArenaDesktop.Core;

/// <summary>Why a settings document could not be brought to the current schema.</summary>
public enum SettingsMigrationProblem
{
    None,
    /// <summary>The document is not valid JSON, is not a JSON object, or carries an unsupported version.</summary>
    Invalid,
    /// <summary>The document was written by a newer build than this one.</summary>
    NewerVersion,
}

/// <summary>The outcome of running a raw settings document through <see cref="SettingsMigrations"/>.</summary>
public sealed record SettingsMigrationResult(
    bool Success,
    string UpgradedJson,
    int FromVersion,
    SettingsMigrationProblem Problem,
    string? Error);

/// <summary>
/// Upward migrations for the settings file. The file carries its schema
/// version in <c>schemaVersion</c>; before the settings are read, the raw
/// JSON passes through here. A document older than the current schema is
/// rewritten step by step (schema N → N+1 → …) so a renamed or moved
/// setting keeps its value instead of silently resetting. A document
/// from a NEWER build is refused: this build must never load it, drop
/// the fields it does not know, and overwrite the file on the next save.
/// The caller quarantines a refused file whole. A file with no version
/// predates versioning and counts as schema 1. Steps work on the raw
/// JSON object, so fields this build does not know ride through a
/// migration untouched.
/// </summary>
public static class SettingsMigrations
{
    /// <summary>The schema this build writes. The first breaking settings change bumps it and adds its step in the same change.</summary>
    public const int CurrentSchema = 2;

    /// <summary>
    /// One step per from-version: rewrites a schema-N document into
    /// schema N+1. A step returns the same object it was given, changed.
    /// </summary>
    private static readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> Steps =
        new Dictionary<int, Func<JsonObject, JsonObject>>
        {
            [1] = ToVersion2,
        };

    /// <summary>
    /// Read the schema version a document carries (1 when it carries
    /// none). Returns false when the text is not a JSON object or the
    /// version is not a plain integer.
    /// </summary>
    public static bool TryReadVersion(string json, out int version)
    {
        version = 1;
        if (ParseObject(json) is not { } obj)
            return false;
        var node = FindVersionNode(obj);
        if (node is null)
            return true;
        if (node is JsonValue value && value.TryGetValue<int>(out var found))
        {
            version = found;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Bring <paramref name="json"/> up to <see cref="CurrentSchema"/>.
    /// On failure the result names the problem: an invalid document, or
    /// a document from a newer build. The input text is never changed;
    /// a failed upgrade leaves the caller's file exactly as it was.
    /// </summary>
    public static SettingsMigrationResult Upgrade(string json)
    {
        var obj = ParseObject(json);
        if (obj is null)
            return new SettingsMigrationResult(false, json, 1, SettingsMigrationProblem.Invalid,
                "settings are not valid JSON or the root is not a JSON object");
        if (!TryReadVersion(json, out var version))
            return new SettingsMigrationResult(false, json, 1, SettingsMigrationProblem.Invalid,
                "settings schema version is not a plain number");
        if (version < 1)
            return new SettingsMigrationResult(false, json, version, SettingsMigrationProblem.Invalid,
                $"settings schema version {version} is not supported");
        if (version > CurrentSchema)
            return new SettingsMigrationResult(false, json, version, SettingsMigrationProblem.NewerVersion,
                $"settings schema version {version} is newer than this build supports ({CurrentSchema})");

        var fromVersion = version;
        while (version < CurrentSchema)
        {
            if (!Steps.TryGetValue(version, out var step))
                return new SettingsMigrationResult(false, json, fromVersion, SettingsMigrationProblem.Invalid,
                    $"no migration step exists from settings schema {version} to {version + 1}");
            obj = step(obj);
            version++;
            SetVersion(obj, version);
        }
        return new SettingsMigrationResult(true, obj.ToJsonString(), fromVersion, SettingsMigrationProblem.None, null);
    }

    /// <summary>Convenience wrapper over <see cref="Upgrade"/> for callers that only need the text or the error.</summary>
    public static bool TryUpgrade(string json, out string upgraded, out int fromVersion, out string? error)
    {
        var result = Upgrade(json);
        upgraded = result.UpgradedJson;
        fromVersion = result.FromVersion;
        error = result.Error;
        return result.Success;
    }

    // Schema 1 → 2 (v0.9.0, S5 #50): the first-run wizard arrived. A
    // schema-1 file belongs to an existing user, so the wizard counts
    // as completed for them — the shell used to patch this one case by
    // hand after load; the step owns it now. The step also folds the
    // pre-v0.3.1 shared last page (lastUrl) into the per-profile map,
    // the same move Sanitized() makes, so the value lands in its new
    // home in the file itself, not only in memory.
    private static JsonObject ToVersion2(JsonObject obj)
    {
        if (obj["firstRunCompleted"] is not JsonValue done || !done.TryGetValue<bool>(out var completed) || !completed)
            obj["firstRunCompleted"] = true;

        if (obj["lastUrl"] is JsonValue lastUrl && lastUrl.TryGetValue<string>(out var url) && url is not null)
        {
            var byProfile = obj["lastUrlByProfile"] as JsonObject ?? new JsonObject();
            if (byProfile[Profiles.DefaultId] is null)
                byProfile[Profiles.DefaultId] = url;
            obj["lastUrlByProfile"] = byProfile;
            obj.Remove("lastUrl");
        }
        return obj;
    }

    private static JsonObject? ParseObject(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static JsonNode? FindVersionNode(JsonObject obj)
    {
        if (obj.TryGetPropertyValue("schemaVersion", out var node))
            return node;
        if (obj.TryGetPropertyValue("SchemaVersion", out node))
            return node;
        return null;
    }

    private static void SetVersion(JsonObject obj, int version)
    {
        obj.Remove("SchemaVersion");
        obj["schemaVersion"] = version;
    }
}
