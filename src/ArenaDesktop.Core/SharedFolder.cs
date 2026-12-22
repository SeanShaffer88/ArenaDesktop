using System.Text;
using System.Text.Json;

namespace ArenaDesktop.Core;

/// <summary>One entry in a shared-folder listing: a file or a subfolder, named by its path relative to the shared root.</summary>
public sealed record SharedFolderEntry(
    string Name,
    string RelativePath,
    bool IsDirectory,
    long? SizeBytes,
    string Type);

/// <summary>The outcome of a shared-folder list: the entries (possibly truncated at the cap) or a plain-language error.</summary>
public sealed record SharedListResult(
    bool Ok,
    string? Error,
    string RelativePath,
    IReadOnlyList<SharedFolderEntry> Entries,
    bool Truncated);

/// <summary>The outcome of a shared-folder read: the file's text and byte count, or a plain-language error.</summary>
public sealed record SharedReadResult(
    bool Ok,
    string? Error,
    string RelativePath,
    string? Text,
    long Bytes);

/// <summary>
/// The scoped shared-folder service (2026-12-01 — the one documented
/// exception to the no-bridge rule, see DECISIONS.md and SECURITY.md).
/// It exposes exactly ONE user-picked folder, read-only, to the Arena
/// page through <see cref="SharedFolderBridge"/>: list its entries and
/// read its text files. Every path a caller names is canonicalized
/// and must stay inside the root — traversal, absolute paths and
/// symlink/reparse escapes are refused, reads are capped, binary
/// files are refused rather than dumped, and every call (served or
/// refused) is written to the audit log through the callback the
/// shell supplies. Pure file logic, no WebView2 dependency, so the
/// whole surface is unit-tested here.
/// </summary>
public sealed class SharedFolderService
{
    /// <summary>Most entries one list call returns (recursive listings stop here and say so).</summary>
    public const int MaxEntries = 1000;

    /// <summary>Largest file a read call returns: 256 KB. Bigger files are refused, not truncated — a silent cut would hand the model a partial file presented as whole.</summary>
    public const int MaxReadBytes = 256 * 1024;

    private readonly string? _root;
    private readonly Action<string, string>? _audit;

    /// <param name="rootPath">The user-picked folder, or null/blank when nothing is shared.</param>
    /// <param name="audit">Audit sink (kind, detail) — the shell passes the app's audit log; tests pass a recorder.</param>
    public SharedFolderService(string? rootPath, Action<string, string>? audit = null)
    {
        _audit = audit;
        _root = string.IsNullOrWhiteSpace(rootPath)
            ? null
            : CanonicalRoot(rootPath.Trim());
    }

    /// <summary>The canonical shared root, or null when no folder is picked.</summary>
    public string? Root => _root;

    /// <summary>True only when a folder is picked AND it still exists on disk.</summary>
    public bool IsAvailable => _root is not null && Directory.Exists(_root);

    /// <summary>
    /// The root as containment is judged against: absolute, with any
    /// link in its own path resolved, so a root reached through a
    /// symlink cannot make an outside path look "inside". A root that
    /// does not exist (yet) canonicalizes by full path only.
    /// </summary>
    private static string CanonicalRoot(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            if (Directory.Exists(full))
            {
                var target = new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                    full = Path.GetFullPath(target.FullName);
            }
        }
        catch (Exception) { /* resolution is best-effort; the per-path checks still apply */ }
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>
    /// Resolve a caller-named relative path to a real path inside the
    /// root, or refuse it. Refusals: blank-root service, absolute or
    /// rooted input, anything whose canonical form lands outside the
    /// root, and any path whose final target — after following
    /// symlinks/reparse points — lands outside the root.
    /// </summary>
    public bool TryResolve(string? relativePath, out string fullPath, out string error)
    {
        fullPath = "";
        error = "";
        if (_root is null)
        {
            error = "No folder is shared. Turn on folder sharing in Settings and pick a folder first.";
            return false;
        }
        var rel = (relativePath ?? "").Trim().Replace('\\', '/');
        if (rel is "." or "./")
            rel = "";
        if (rel.StartsWith('/') || Path.IsPathRooted(rel) || rel.Contains(':'))
        {
            error = "Only paths inside the shared folder can be used — give a relative path like \"notes/todo.txt\".";
            return false;
        }
        string combined;
        try
        {
            combined = Path.GetFullPath(rel.Length == 0
                ? _root
                : Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception)
        {
            error = "That path could not be understood.";
            return false;
        }
        if (!IsInsideRoot(combined))
        {
            error = "That path is outside the shared folder, so it can't be reached.";
            return false;
        }
        // Symlink/reparse escape: a link inside the folder may point
        // outside it. Follow the final target of the deepest existing
        // ancestor (the target itself may not exist — a missing file
        // is a plain "not found" from the caller, not an escape).
        var probe = combined;
        while (!File.Exists(probe) && !Directory.Exists(probe))
        {
            var parent = Path.GetDirectoryName(probe);
            if (parent is null || parent == probe)
                break;
            probe = parent;
        }
        try
        {
            string? final = null;
            if (File.Exists(probe))
                final = new FileInfo(probe).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
            else if (Directory.Exists(probe))
                final = new DirectoryInfo(probe).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
            if (final is not null)
            {
                var finalFull = Path.GetFullPath(final);
                // Rebuild the unresolved remainder (the part of the
                // requested path below the probed ancestor) on top of
                // the resolved target before judging containment.
                var remainder = probe.Length < combined.Length
                    ? combined[(probe.Length)..]
                    : "";
                var resolved = Path.GetFullPath(finalFull + remainder);
                if (!IsInsideRoot(resolved))
                {
                    error = "That path leads outside the shared folder through a link, so it can't be reached.";
                    return false;
                }
                fullPath = resolved;
                return true;
            }
        }
        catch (Exception)
        {
            error = "That path could not be checked safely, so it was refused.";
            return false;
        }
        fullPath = combined;
        return true;
    }

    private bool IsInsideRoot(string fullPath)
    {
        if (_root is null)
            return false;
        if (string.Equals(fullPath, _root, StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = _root + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The audit-log relative form of a resolved path (never an absolute path — the root itself stays private).</summary>
    private string RelativeOf(string fullPath) =>
        _root is not null && fullPath.Length > _root.Length
            ? fullPath[(_root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/')
            : "";

    /// <summary>List one folder level, or the whole tree (recursive, capped) when asked.</summary>
    public SharedListResult List(string? relativePath, bool recursive = false)
    {
        var shown = NormalizeShown(relativePath);
        if (!TryResolve(relativePath, out var full, out var error))
        {
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"list {shown}: {error}");
            return new SharedListResult(false, error, shown, [], false);
        }
        if (!Directory.Exists(full))
        {
            var notFolder = File.Exists(full)
                ? "That is a file, not a folder — read it instead."
                : "That folder doesn't exist inside the shared folder.";
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"list {shown}: {notFolder}");
            return new SharedListResult(false, notFolder, shown, [], false);
        }
        var entries = new List<SharedFolderEntry>();
        var truncated = false;
        try
        {
            if (recursive)
                CollectRecursive(full, entries, ref truncated);
            else
                CollectLevel(full, entries, ref truncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"list {shown}: {ex.Message}");
            return new SharedListResult(false, "That folder couldn't be listed.", shown, [], false);
        }
        _audit?.Invoke(AuditLog.SharedFolderListed,
            $"{(recursive ? "list (recursive) " : "list ")}{shown} — {entries.Count} entries{(truncated ? ", capped" : "")}");
        return new SharedListResult(true, null, shown, entries, truncated);
    }

    private void CollectLevel(string dir, List<SharedFolderEntry> entries, ref bool truncated)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (entries.Count >= MaxEntries)
            {
                truncated = true;
                return;
            }
            entries.Add(Describe(path));
        }
        // Folders first, then files, each alphabetical — the order a
        // person scanning the list would expect.
        entries.Sort(CompareEntries);
    }

    private void CollectRecursive(string dir, List<SharedFolderEntry> entries, ref bool truncated)
    {
        CollectLevel(dir, entries, ref truncated);
        // Snapshot the subfolders of THIS level before recursing —
        // CollectLevel sorted the shared list, so walk a copy.
        var subfolders = entries
            .Where(e => e.IsDirectory && IsDirectChild(e, dir))
            .Select(e => Path.Combine(dir, e.Name))
            .ToList();
        foreach (var sub in subfolders)
        {
            if (truncated)
                return;
            // A subfolder that is itself a link out of the root is
            // never walked into: resolving it fails containment and
            // its entries are simply absent from the listing.
            if (!TryResolve(RelativeOf(sub), out var resolved, out _) || !Directory.Exists(resolved))
                continue;
            CollectRecursive(resolved, entries, ref truncated);
        }
    }

    private bool IsDirectChild(SharedFolderEntry entry, string dir) =>
        string.Equals(Path.GetDirectoryName(Path.Combine(_root!, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar))), dir, StringComparison.OrdinalIgnoreCase);

    private static int CompareEntries(SharedFolderEntry a, SharedFolderEntry b)
    {
        var byKind = b.IsDirectory.CompareTo(a.IsDirectory);
        return byKind != 0 ? byKind : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }

    private SharedFolderEntry Describe(string fullPath)
    {
        var isDir = Directory.Exists(fullPath);
        long? size = null;
        string type;
        if (isDir)
        {
            type = "folder";
        }
        else
        {
            try { size = new FileInfo(fullPath).Length; } catch (Exception) { size = null; }
            var ext = Path.GetExtension(fullPath);
            type = string.IsNullOrEmpty(ext) ? "file" : ext[1..].ToLowerInvariant();
        }
        return new SharedFolderEntry(
            Path.GetFileName(fullPath),
            RelativeOf(fullPath),
            isDir,
            size,
            type);
    }

    /// <summary>Read one text file, capped and binary-checked.</summary>
    public SharedReadResult ReadText(string? relativePath)
    {
        var shown = NormalizeShown(relativePath);
        if (!TryResolve(relativePath, out var full, out var error))
        {
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"read {shown}: {error}");
            return new SharedReadResult(false, error, shown, null, 0);
        }
        if (Directory.Exists(full))
        {
            const string isFolder = "That is a folder, not a file — list it instead.";
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"read {shown}: {isFolder}");
            return new SharedReadResult(false, isFolder, shown, null, 0);
        }
        if (!File.Exists(full))
        {
            const string missing = "That file doesn't exist inside the shared folder.";
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"read {shown}: {missing}");
            return new SharedReadResult(false, missing, shown, null, 0);
        }
        byte[] bytes;
        try
        {
            var info = new FileInfo(full);
            if (info.Length > MaxReadBytes)
            {
                var tooBig = $"That file is {info.Length} bytes — larger than the {MaxReadBytes} byte limit for shared reading.";
                _audit?.Invoke(AuditLog.SharedFolderDenied, $"read {shown}: {tooBig}");
                return new SharedReadResult(false, tooBig, shown, null, 0);
            }
            bytes = File.ReadAllBytes(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"read {shown}: {ex.Message}");
            return new SharedReadResult(false, "That file couldn't be read.", shown, null, 0);
        }
        if (!TryDecodeText(bytes, out var text))
        {
            const string binary = "That file looks like binary data, not text, so it wasn't sent.";
            _audit?.Invoke(AuditLog.SharedFolderDenied, $"read {shown}: {binary}");
            return new SharedReadResult(false, binary, shown, null, 0);
        }
        _audit?.Invoke(AuditLog.SharedFolderRead, $"read {shown} — {bytes.Length} bytes");
        return new SharedReadResult(true, null, shown, text, bytes.Length);
    }

    /// <summary>
    /// Text means: a UTF-16 BOM (either order), or valid UTF-8 with
    /// no NUL bytes. Anything else is treated as binary and refused —
    /// sending mojibake or raw bytes to the page helps nobody.
    /// </summary>
    private static bool TryDecodeText(byte[] bytes, out string text)
    {
        text = "";
        try
        {
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
                return true;
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
                return true;
            }
            if (bytes.Contains((byte)0))
                return false;
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes, offset, bytes.Length - offset);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = "";
            return false;
        }
    }

    private static string NormalizeShown(string? relativePath)
    {
        var rel = (relativePath ?? "").Trim().Replace('\\', '/').Trim('/');
        return rel.Length == 0 ? "(shared folder root)" : rel;
    }
}

/// <summary>One bridge request from the page: an id, an operation ("list" or "read"), and a relative path.</summary>
public sealed record SharedFolderRequest(string Id, string Op, string Path, bool Recursive);

/// <summary>
/// The shared-folder bridge protocol (Core, pure): the JSON shapes
/// the page script and the shell exchange, the origin rule both
/// layers enforce, and the injected script itself. Requests are
/// <c>{bridge, id, op, path}</c>; responses are
/// <c>{bridge, id, ok, result|error}</c>. No WebView2 types here —
/// the shell's host (<c>SharedFolderBridgeHost</c>) only moves the
/// strings and checks the message source against
/// <see cref="IsArenaOrigin"/> before calling <see cref="Handle"/>.
/// </summary>
public static class SharedFolderBridge
{
    /// <summary>Marker every request and response carries, so the page listener can ignore unrelated messages.</summary>
    public const string Marker = "arenaDesktopFiles";

    /// <summary>The only origin the bridge serves: exactly https://arena.ai — not subdomains, not the sign-in hosts.</summary>
    public const string ArenaOrigin = "https://arena.ai";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>The bridge exists only when the user turned sharing on AND picked a folder (the service also checks it exists, per call).</summary>
    public static bool IsEnabled(AppSettings settings) =>
        settings.SharedFolderEnabled && !string.IsNullOrWhiteSpace(settings.SharedFolderPath);

    /// <summary>
    /// True when a WebMessageReceived source is exactly the Arena
    /// origin: https scheme, host arena.ai, nothing else. The script
    /// checks <c>location.origin</c> the same way before defining the
    /// API; this native check is the one that decides, because page
    /// script can lie and the source cannot.
    /// </summary>
    public static bool IsArenaOrigin(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;
        return Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && uri.Scheme == "https"
            && uri.Host.Equals("arena.ai", StringComparison.OrdinalIgnoreCase)
            && uri.IsDefaultPort
            && uri.UserInfo.Length == 0;
    }

    /// <summary>Parse one request; null when the message is not a bridge request at all (the shell then ignores it).</summary>
    public const int MaxRequestChars = 16_384;
    public const int MaxIdChars = 128;
    public const int MaxPathChars = 1_024;

    public static SharedFolderRequest? ParseRequest(string? json) => ParseRequest(json, true);

    private static SharedFolderRequest? ParseRequest(string? json, bool unwrapString)
    {
        if (json is null || json.Length > MaxRequestChars || string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            // A page that posts a string instead of an object arrives
            // as a JSON string literal — unwrap one level.
            if (root.ValueKind == JsonValueKind.String)
                return unwrapString ? ParseRequest(root.GetString(), false) : null;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (!root.TryGetProperty("bridge", out var marker) || marker.ValueKind != JsonValueKind.String || marker.GetString() != Marker)
                return null;
            var id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString() ?? ""
                : "";
            var op = root.TryGetProperty("op", out var opEl) && opEl.ValueKind == JsonValueKind.String
                ? opEl.GetString() ?? ""
                : "";
            var path = root.TryGetProperty("path", out var pathEl) && pathEl.ValueKind == JsonValueKind.String
                ? pathEl.GetString() ?? ""
                : "";
            if (id.Length > MaxIdChars || path.Length > MaxPathChars || op.Length > 32)
                return null;
            op = op.Trim().ToLowerInvariant();
            var recursive = root.TryGetProperty("recursive", out var recEl) && recEl.ValueKind == JsonValueKind.True;
            if (op is not ("list" or "read"))
                return new SharedFolderRequest(id, "", path, recursive);
            return new SharedFolderRequest(id, op, path, recursive);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Answer one request message against the service and return the response JSON. Never throws.</summary>
    public static string Handle(SharedFolderService service, string? json) =>
        HandleParsed(service, ParseRequest(json));

    public static string HandleParsed(SharedFolderService service, SharedFolderRequest? request)
    {
        if (request is null)
            return ErrorJson("", "That message wasn't a shared-folder request.");
        if (!service.IsAvailable)
            return ErrorJson(request.Id, "Folder sharing is off, or the shared folder no longer exists.");
        try
        {
            switch (request.Op)
            {
                case "list":
                {
                    var result = service.List(request.Path, request.Recursive);
                    if (!result.Ok)
                        return ErrorJson(request.Id, result.Error!);
                    return JsonSerializer.Serialize(new
                    {
                        bridge = Marker,
                        id = request.Id,
                        ok = true,
                        result = new
                        {
                            path = result.RelativePath,
                            truncated = result.Truncated,
                            entries = result.Entries.Select(e => new
                            {
                                name = e.Name,
                                path = e.RelativePath,
                                type = e.Type,
                                isDirectory = e.IsDirectory,
                                size = e.SizeBytes,
                            }),
                        },
                    }, JsonOptions);
                }
                case "read":
                {
                    var result = service.ReadText(request.Path);
                    if (!result.Ok)
                        return ErrorJson(request.Id, result.Error!);
                    return JsonSerializer.Serialize(new
                    {
                        bridge = Marker,
                        id = request.Id,
                        ok = true,
                        result = new
                        {
                            path = result.RelativePath,
                            bytes = result.Bytes,
                            text = result.Text,
                        },
                    }, JsonOptions);
                }
                default:
                    return ErrorJson(request.Id, "Unknown operation — use \"list\" or \"read\".");
            }
        }
        catch (Exception)
        {
            return ErrorJson(request.Id, "Something went wrong answering that request.");
        }
    }

    private static string ErrorJson(string id, string error) =>
        JsonSerializer.Serialize(new { bridge = Marker, id, ok = false, error }, JsonOptions);

    /// <summary>
    /// The script injected into Arena pages when sharing is on. It
    /// does nothing unless the page's origin is exactly
    /// https://arena.ai (the native side checks the message source
    /// the same way before answering), then defines
    /// <c>window.ArenaDesktopFiles</c> with promise-based
    /// <c>list(path)</c> / <c>read(path)</c> over
    /// <c>chrome.webview.postMessage</c>, matched by request id.
    /// </summary>
    public const string InjectionScript = """
        (() => {
          if (location.origin !== "https://arena.ai") return;
          if (!window.chrome || !window.chrome.webview) return;
          if (window.ArenaDesktopFiles) return;
          const pending = new Map();
          let nextId = 0;
          window.chrome.webview.addEventListener("message", (event) => {
            const data = event.data;
            if (!data || data.bridge !== "arenaDesktopFiles" || typeof data.id !== "string") return;
            const entry = pending.get(data.id);
            if (!entry) return;
            pending.delete(data.id);
            if (data.ok) entry.resolve(data.result);
            else entry.reject(new Error(data.error || "The shared folder could not answer."));
          });
          function call(op, path, recursive) {
            if (path != null && (typeof path !== "string" || path.length > 1024)) {
              return Promise.reject(new Error("Use a relative path of at most 1024 characters."));
            }
            return new Promise((resolve, reject) => {
              const id = "sf" + (++nextId) + "-" + Date.now();
              pending.set(id, { resolve, reject });
              setTimeout(() => {
                if (pending.delete(id)) reject(new Error("Timed out waiting for ArenaDesktop."));
              }, 30000);
              window.chrome.webview.postMessage({
                bridge: "arenaDesktopFiles", id: id, op: op,
                path: path || "", recursive: !!recursive
              });
            });
          }
          window.ArenaDesktopFiles = {
            list: (path, recursive) => call("list", path, recursive),
            read: (path) => call("read", path, false)
          };
        })();
        """;
}

/// <summary>
/// The paste-in prompt that tells an Arena chat how the shared
/// folder works. It lives in Core so the Battle Lab seed library and
/// the tests share one text. It is honest about the mechanism: the
/// model can use the API only if the page gives it a way to run it,
/// so the fallback — asking the user for files by relative path —
/// is part of the template, not an afterthought.
/// </summary>
public static class SharedFolderPrompt
{
    /// <summary>The Battle Lab library name of the template.</summary>
    public const string TemplateName = "Use my shared folder";

    /// <summary>The template's library id.</summary>
    public const string TemplateId = "use-my-shared-folder";

    /// <summary>The template's category in the library.</summary>
    public const string TemplateCategory = "Local files";

    /// <summary>The template text, pasted into an Arena chat by the user.</summary>
    public const string Body =
        "I'm using ArenaDesktop, which can share one folder from my computer with this page, read-only. " +
        "While sharing is on, any script on this page can list this folder and read its text files. " +
        "I should share a dedicated folder containing only intended copies, not passwords, keys, .env files, or private documents. " +
        "If you can run JavaScript in this page, use this API:\n\n" +
        "- await window.ArenaDesktopFiles.list(\"\") — list the shared folder. Give a subfolder's relative path to list inside it, or pass true as a second argument for the whole tree.\n" +
        "- await window.ArenaDesktopFiles.read(\"relative/path.txt\") — read a text file (up to 256 KB; binary files are refused).\n\n" +
        "Start by listing the folder, then read the files you need by their relative paths. Paths must stay inside the shared folder — anything outside it is refused, and every list and read is logged on my computer.\n\n" +
        "If you can't run JavaScript here, just tell me which files you want by relative path and I'll paste their contents in.";
}
