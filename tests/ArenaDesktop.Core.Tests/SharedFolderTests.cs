using System.Text.Json;
using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// The scoped shared-folder bridge (2026-12-01): one picked folder,
/// read-only, origin-locked. The safety rules live in Core, so they
/// are pinned here: path escapes (traversal, absolute, symlink),
/// the size and entry caps, binary refusal, audit entries for served
/// AND refused calls, the JSON protocol round-trip, the origin rule,
/// and the disabled state answering nothing.
/// </summary>
public class SharedFolderTests : IDisposable
{
    private readonly string _root;
    private readonly string _outside;
    private readonly List<(string Kind, string Detail)> _audit = new();

    public SharedFolderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ad-shared-" + Guid.NewGuid().ToString("N"));
        _outside = Path.Combine(Path.GetTempPath(), "ad-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "notes"));
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_root, "a.txt"), "hello arena");
        File.WriteAllText(Path.Combine(_root, "notes", "todo.md"), "# todo\n- one thing");
        File.WriteAllBytes(Path.Combine(_root, "blob.bin"), new byte[] { 0x50, 0x4B, 0x00, 0x01, 0x02 });
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "not yours");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
        try { Directory.Delete(_outside, recursive: true); } catch { }
    }

    private SharedFolderService Service(string? root = null) =>
        new(root ?? _root, (kind, detail) => _audit.Add((kind, detail)));

    // ──────────────────────── listing ────────────────────────

    [Fact]
    public void List_Root_ShowsFilesAndFolders_WithSizesAndTypes()
    {
        var result = Service().List("");
        Assert.True(result.Ok, result.Error);
        Assert.False(result.Truncated);
        var a = result.Entries.Single(e => e.Name == "a.txt");
        Assert.False(a.IsDirectory);
        Assert.Equal("txt", a.Type);
        Assert.True(a.SizeBytes == 11);
        Assert.Equal("a.txt", a.RelativePath);
        var notes = result.Entries.Single(e => e.Name == "notes");
        Assert.True(notes.IsDirectory);
        Assert.Equal("folder", notes.Type);
        // Folders sort before files.
        var ordered = result.Entries.ToList();
        Assert.True(ordered.IndexOf(notes) < ordered.IndexOf(a));
    }

    [Fact]
    public void List_Subfolder_AndRecursive()
    {
        var sub = Service().List("notes");
        Assert.True(sub.Ok, sub.Error);
        Assert.Equal("notes/todo.md", Assert.Single(sub.Entries).RelativePath);

        var all = Service().List("", recursive: true);
        Assert.True(all.Ok, all.Error);
        Assert.Contains(all.Entries, e => e.RelativePath == "notes/todo.md");
        Assert.Contains(all.Entries, e => e.RelativePath == "a.txt");
    }

    [Fact]
    public void List_MissingFolder_AndFileAsFolder_ArePlainErrors()
    {
        Assert.False(Service().List("nope").Ok);
        var fileResult = Service().List("a.txt");
        Assert.False(fileResult.Ok);
        Assert.Contains("file", fileResult.Error);
    }

    [Fact]
    public void List_Recursive_StopsAtTheEntryCap_AndSaysSo()
    {
        var many = Path.Combine(_root, "many");
        Directory.CreateDirectory(many);
        for (var i = 0; i < SharedFolderService.MaxEntries + 5; i++)
            File.WriteAllText(Path.Combine(many, $"f{i:D4}.txt"), "x");
        var result = Service().List("", recursive: true);
        Assert.True(result.Ok, result.Error);
        Assert.True(result.Truncated);
        Assert.Equal(SharedFolderService.MaxEntries, result.Entries.Count);
    }

    // ──────────────────────── path safety ────────────────────────

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("notes/../../secret.txt")]
    [InlineData("..")]
    [InlineData("notes/../../../etc/passwd")]
    public void Escapes_ByTraversal_AreRefused(string path)
    {
        var read = Service().ReadText(path);
        Assert.False(read.Ok);
        var list = Service().List(path);
        Assert.False(list.Ok);
    }

    [Fact]
    public void Escapes_ByAbsolutePath_AreRefused()
    {
        var absolute = Path.Combine(_outside, "secret.txt");
        Assert.False(Service().ReadText(absolute).Ok);
        Assert.False(Service().ReadText("/etc/passwd").Ok);
        Assert.False(Service().ReadText("C:\\Windows\\win.ini").Ok);
    }

    [Fact]
    public void Escape_BySymlink_IsRefused()
    {
        var link = Path.Combine(_root, "escape.txt");
        try
        {
            File.CreateSymbolicLink(link, Path.Combine(_outside, "secret.txt"));
        }
        catch (Exception)
        {
            return; // platform won't create links here — nothing to prove
        }
        var read = Service().ReadText("escape.txt");
        Assert.False(read.Ok);
        Assert.Contains("link", read.Error);
    }

    [Fact]
    public void Symlink_InsideTheRoot_StillWorks()
    {
        var link = Path.Combine(_root, "alias.txt");
        try
        {
            File.CreateSymbolicLink(link, Path.Combine(_root, "a.txt"));
        }
        catch (Exception)
        {
            return;
        }
        var read = Service().ReadText("alias.txt");
        Assert.True(read.Ok, read.Error);
        Assert.Equal("hello arena", read.Text);
    }

    [Fact]
    public void TryResolve_RootItself_AndNested_AreInside()
    {
        var service = Service();
        Assert.True(service.TryResolve("", out var rootPath, out _));
        Assert.Equal(_root, rootPath);
        Assert.True(service.TryResolve("notes/todo.md", out var nested, out _));
        Assert.EndsWith(Path.Combine("notes", "todo.md"), nested);
    }

    // ──────────────────────── reading ────────────────────────

    [Fact]
    public void Read_TextFile_ReturnsTextAndBytes()
    {
        var read = Service().ReadText("notes/todo.md");
        Assert.True(read.Ok, read.Error);
        Assert.Contains("todo", read.Text);
        Assert.Equal(new FileInfo(Path.Combine(_root, "notes", "todo.md")).Length, read.Bytes);
    }

    [Fact]
    public void Read_BinaryFile_IsRefused_NotDumped()
    {
        var read = Service().ReadText("blob.bin");
        Assert.False(read.Ok);
        Assert.Contains("binary", read.Error);
        Assert.Null(read.Text);
    }

    [Fact]
    public void Read_OversizedFile_IsRefused()
    {
        File.WriteAllText(Path.Combine(_root, "big.txt"),
            new string('x', SharedFolderService.MaxReadBytes + 1));
        var read = Service().ReadText("big.txt");
        Assert.False(read.Ok);
        Assert.Contains("limit", read.Error);
    }

    [Fact]
    public void Read_FolderAndMissing_ArePlainErrors()
    {
        Assert.False(Service().ReadText("notes").Ok);
        Assert.False(Service().ReadText("ghost.txt").Ok);
    }

    [Fact]
    public void Read_Utf16WithBom_Decodes()
    {
        var path = Path.Combine(_root, "utf16.txt");
        File.WriteAllText(path, "héllo", System.Text.Encoding.Unicode);
        var read = Service().ReadText("utf16.txt");
        Assert.True(read.Ok, read.Error);
        Assert.Equal("héllo", read.Text);
    }

    // ──────────────────────── audit ────────────────────────

    [Fact]
    public void EveryCall_IsAudited_ServedAndRefused()
    {
        var service = Service();
        service.List("");
        service.ReadText("a.txt");
        service.ReadText("../secret.txt");
        Assert.Contains(_audit, a => a.Kind == AuditLog.SharedFolderListed);
        var read = Assert.Single(_audit, a => a.Kind == AuditLog.SharedFolderRead);
        Assert.Contains("a.txt", read.Detail);
        Assert.Contains("11 bytes", read.Detail);
        Assert.Contains(_audit, a => a.Kind == AuditLog.SharedFolderDenied);
        // The audit never carries an absolute path (the root stays private).
        Assert.All(_audit, a => Assert.DoesNotContain(_root, a.Detail));
    }

    // ──────────────────────── protocol ────────────────────────

    private static JsonElement RoundTrip(SharedFolderService service, string request)
    {
        var response = SharedFolderBridge.Handle(service, request);
        return JsonDocument.Parse(response).RootElement.Clone();
    }

    [Fact]
    public void Protocol_ListAndRead_RoundTrip()
    {
        var list = RoundTrip(Service(),
            """{"bridge":"arenaDesktopFiles","id":"1","op":"list","path":""}""");
        Assert.True(list.GetProperty("ok").GetBoolean());
        Assert.Equal("1", list.GetProperty("id").GetString());
        Assert.Contains(list.GetProperty("result").GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("name").GetString() == "a.txt");

        var read = RoundTrip(Service(),
            """{"bridge":"arenaDesktopFiles","id":"2","op":"read","path":"a.txt"}""");
        Assert.True(read.GetProperty("ok").GetBoolean());
        Assert.Equal("hello arena", read.GetProperty("result").GetProperty("text").GetString());
    }

    [Fact]
    public void Protocol_Errors_AreStructured_NeverThrown()
    {
        var unknown = RoundTrip(Service(),
            """{"bridge":"arenaDesktopFiles","id":"3","op":"delete","path":"a.txt"}""");
        Assert.False(unknown.GetProperty("ok").GetBoolean());

        var garbage = RoundTrip(Service(), "not json at all");
        Assert.False(garbage.GetProperty("ok").GetBoolean());

        var escape = RoundTrip(Service(),
            """{"bridge":"arenaDesktopFiles","id":"4","op":"read","path":"../secret.txt"}""");
        Assert.False(escape.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(escape.GetProperty("error").GetString()));
    }

    [Fact]
    public void Protocol_IgnoresForeignMessages()
    {
        Assert.Null(SharedFolderBridge.ParseRequest("""{"hello":"world"}"""));
        Assert.Null(SharedFolderBridge.ParseRequest(null));
        Assert.Null(SharedFolderBridge.ParseRequest(""));
        // A string-posted request still parses (the shell unwraps it).
        var parsed = SharedFolderBridge.ParseRequest(
            "\"{\\\"bridge\\\":\\\"arenaDesktopFiles\\\",\\\"id\\\":\\\"9\\\",\\\"op\\\":\\\"list\\\",\\\"path\\\":\\\"\\\"}\"");
        Assert.NotNull(parsed);
        Assert.Equal("list", parsed.Op);
    }

    [Fact]
    public void Protocol_RejectsLargeFieldsAndNestedStringWrappers()
    {
        static string Request(string id, string path) =>
            JsonSerializer.Serialize(new { bridge = "arenaDesktopFiles", id, op = "read", path });
        var request = Request(new string('i', SharedFolderBridge.MaxIdChars),
            new string('p', SharedFolderBridge.MaxPathChars));
        Assert.NotNull(SharedFolderBridge.ParseRequest(request));
        Assert.NotNull(SharedFolderBridge.ParseRequest(JsonSerializer.Serialize(request)));
        Assert.Null(SharedFolderBridge.ParseRequest(JsonSerializer.Serialize(JsonSerializer.Serialize(request))));
        Assert.Null(SharedFolderBridge.ParseRequest(Request(new string('i', SharedFolderBridge.MaxIdChars + 1), "")));
        Assert.Null(SharedFolderBridge.ParseRequest(Request("1", new string('p', SharedFolderBridge.MaxPathChars + 1))));
        Assert.Null(SharedFolderBridge.ParseRequest(request + new string(' ', SharedFolderBridge.MaxRequestChars)));
        Assert.Null(SharedFolderBridge.ParseRequest("""{"bridge":1,"op":"list"}"""));
    }

    [Fact]
    public void Protocol_DisabledService_AnswersNothingButErrors()
    {
        var noRoot = new SharedFolderService(null);
        Assert.False(noRoot.IsAvailable);
        var response = RoundTrip(noRoot,
            """{"bridge":"arenaDesktopFiles","id":"5","op":"list","path":""}""");
        Assert.False(response.GetProperty("ok").GetBoolean());

        var gone = new SharedFolderService(Path.Combine(_root, "deleted-folder"));
        Assert.False(gone.IsAvailable);
    }

    // ──────────────────────── origin + script ────────────────────────

    [Theory]
    [InlineData("https://arena.ai/", true)]
    [InlineData("https://arena.ai/text/direct", true)]
    [InlineData("https://ARENA.AI/agent", true)]
    [InlineData("https://arena.ai:443/agent", true)]
    [InlineData("https://arena.ai:8443/agent", false)]
    [InlineData("https://user@arena.ai/agent", false)]
    [InlineData("http://arena.ai/", false)]
    [InlineData("https://sub.arena.ai/", false)]
    [InlineData("https://arena.ai.evil.com/", false)]
    [InlineData("https://lmarena.ai/", false)]
    [InlineData("https://accounts.google.com/", false)]
    [InlineData(null, false)]
    [InlineData("not a url", false)]
    public void Origin_MustBeExactlyArena(string? source, bool expected) =>
        Assert.Equal(expected, SharedFolderBridge.IsArenaOrigin(source));

    [Fact]
    public void InjectionScript_IsOriginLocked_AndDefinesTheApi()
    {
        var script = SharedFolderBridge.InjectionScript;
        Assert.Contains("location.origin !== \"https://arena.ai\"", script);
        Assert.Contains("window.ArenaDesktopFiles", script);
        Assert.Contains("chrome.webview.postMessage", script);
        // Read-only by construction: the API offers no write/delete
        // operation (the pending-request map's own .delete is internal).
        Assert.DoesNotContain("\"write\"", script);
        Assert.DoesNotContain("\"delete\"", script);
        Assert.Contains("list: (path", script);
        Assert.Contains("read: (path", script);
    }

    // ──────────────────────── settings + template ────────────────────────

    [Fact]
    public void Settings_DefaultOff_SanitizeTrims_CloneKeeps()
    {
        var fresh = new AppSettings();
        Assert.False(fresh.SharedFolderEnabled);
        Assert.Null(fresh.SharedFolderPath);
        Assert.False(SharedFolderBridge.IsEnabled(fresh));

        var settings = new AppSettings
        {
            SharedFolderEnabled = true,
            SharedFolderPath = "  " + _root + "  ",
        }.Sanitized();
        Assert.Equal(_root, settings.SharedFolderPath);
        Assert.True(SharedFolderBridge.IsEnabled(settings));

        var clone = settings.Clone();
        Assert.True(clone.SharedFolderEnabled);
        Assert.Equal(_root, clone.SharedFolderPath);

        var blank = new AppSettings { SharedFolderEnabled = true, SharedFolderPath = "   " }.Sanitized();
        Assert.Null(blank.SharedFolderPath);
        Assert.False(SharedFolderBridge.IsEnabled(blank));
    }

    [Fact]
    public void Template_IsSeeded_AndExplainsTheApi()
    {
        var seeded = BattleLabStore.CreateSeeded();
        var template = Assert.Single(seeded.Prompts, p => p.Id == SharedFolderPrompt.TemplateId);
        Assert.Equal("Use my shared folder", template.Name);
        Assert.Contains("window.ArenaDesktopFiles.list", template.Body);
        Assert.Contains("window.ArenaDesktopFiles.read", template.Body);
        Assert.Contains("relative path", template.Body);
    }
}
