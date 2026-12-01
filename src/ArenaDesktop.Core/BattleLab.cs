using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArenaDesktop.Core;

/// <summary>
/// One reusable Battle prompt (ArenaDesktop v0.2.0, Battle Lab). The
/// body may carry <c>[blank]</c> placeholders (see
/// <see cref="PromptBlanks"/>) that are filled in at copy time — the
/// stored body always keeps the placeholders.
/// </summary>
public sealed class BattlePrompt
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Body { get; set; } = "";
}

/// <summary>
/// What a prompt must be before it is saved (hardening pack).
///
/// The editor saves on every keystroke of the name box, so there is
/// always a moment where the name is empty — while the user is
/// retyping it, for instance. Writing that through left a prompt with
/// no name in the library list, the run queue and the journal, all of
/// which label rows by it. The journal also records the name at run
/// time, so a blank one would have been recorded permanently.
///
/// The rule is deliberately small: a blank name falls back to a
/// readable placeholder rather than blocking the save, because blocking
/// would mean the box could never be cleared to retype it.
/// </summary>
public static class PromptNaming
{
    /// <summary>One phrase so every surface agrees which prompt is unnamed.</summary>
    public const string Untitled = "Untitled prompt";

    /// <summary>The name to store: trimmed text, or <see cref="Untitled"/> when blank.</summary>
    public static string Normalize(string? name) =>
        string.IsNullOrWhiteSpace(name) ? Untitled : name.Trim();

    /// <summary>True when this prompt still carries the fallback name.</summary>
    public static bool IsUntitled(BattlePrompt prompt) =>
        string.Equals(Normalize(prompt.Name), Untitled, StringComparison.Ordinal);

    /// <summary>
    /// The library's existing labels plus the fallback: a fresh prompt
    /// should not silently take the name of one already saved. Returns
    /// the first free "Untitled prompt", "Untitled prompt 2", … so two
    /// new prompts are always distinguishable in the list.
    /// </summary>
    public static string NextUntitled(IEnumerable<BattlePrompt> existing)
    {
        var taken = new HashSet<string>(
            (existing ?? Enumerable.Empty<BattlePrompt>()).Select(p => Normalize(p?.Name)),
            StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(Untitled))
            return Untitled;
        for (var n = 2; n < 10_000; n++)
        {
            var candidate = $"{Untitled} {n}";
            if (!taken.Contains(candidate))
                return candidate;
        }
        return $"{Untitled} {Guid.NewGuid():N}";
    }
}

/// <summary>Who won a recorded Battle (ArenaDesktop v0.2.0, Battle Lab).</summary>
public enum BattleOutcome
{
    AWins,
    BWins,
    Tie,
}

/// <summary>The plain words for an outcome — the journal chips and tests share these.</summary>
public static class BattleOutcomeText
{
    public static string Label(BattleOutcome outcome) => outcome switch
    {
        BattleOutcome.AWins => "A won",
        BattleOutcome.BWins => "B won",
        _ => "Tie",
    };
}

/// <summary>
/// One journal entry (ArenaDesktop v0.2.0, Battle Lab). The prompt
/// NAME is snapshotted at log time, so renaming or deleting the
/// prompt later never rewrites history. Entries are recorded by hand:
/// the app never reads anything back from the Arena page.
/// </summary>
public sealed class BattleJournalEntry
{
    public string Id { get; set; } = "";
    public DateTimeOffset RecordedUtc { get; set; }
    public string PromptName { get; set; } = "";
    public BattleOutcome Outcome { get; set; } = BattleOutcome.Tie;
    public string Note { get; set; } = "";

    /// <summary>
    /// The Arena mode the battle ran in (an <see cref="ArenaModes"/>
    /// registry id), declared by hand in the log dialog — the app
    /// cannot see the page, so the mode is recorded the same way the
    /// winner is. Empty on entries logged before modes were
    /// recorded; those appear only in an unfiltered journal view.
    /// </summary>
    public string ModeId { get; set; } = "";
}

/// <summary>How far back the journal view reaches. The scoreboard and the export always describe the same filtered set.</summary>
public enum BattleJournalDateRange
{
    AllTime,
    Last7Days,
    Last30Days,
}

/// <summary>The date-range cutoffs, kept in Core so the window and the tests share one definition of "last 7 days".</summary>
public static class BattleJournalDateRanges
{
    /// <summary>Entries recorded at or after the cutoff are in range; <see cref="BattleJournalDateRange.AllTime"/> has no cutoff (null).</summary>
    public static DateTimeOffset? Cutoff(BattleJournalDateRange range, DateTimeOffset now) => range switch
    {
        BattleJournalDateRange.Last7Days => now.AddDays(-7),
        BattleJournalDateRange.Last30Days => now.AddDays(-30),
        _ => null,
    };
}

/// <summary>
/// The journal scoreboard (ArenaDesktop v0.3.0): how many battles
/// were recorded and how they split between A, B and ties. Computed
/// over whatever set of entries the caller passes — the window
/// tallies the currently filtered view, so the line always describes
/// exactly what is on screen.
/// </summary>
public sealed record BattleJournalTally(int Total, int AWins, int BWins, int Ties)
{
    public static BattleJournalTally Of(IEnumerable<BattleJournalEntry> entries)
    {
        var total = 0;
        var aWins = 0;
        var bWins = 0;
        var ties = 0;
        foreach (var entry in entries)
        {
            total++;
            switch (entry.Outcome)
            {
                case BattleOutcome.AWins: aWins++; break;
                case BattleOutcome.BWins: bWins++; break;
                default: ties++; break;
            }
        }
        return new BattleJournalTally(total, aWins, bWins, ties);
    }

    /// <summary>The scoreboard as one line: "12 battles · A won 5 · B won 4 · Ties 3".</summary>
    public string ScoreboardLine =>
        $"{Total} {(Total == 1 ? "battle" : "battles")} · A won {AWins} · B won {BWins} · Ties {Ties}";
}

/// <summary>Everything Battle Lab keeps: the prompt library, the run queue (prompt ids, in order), and the results journal (newest first).</summary>
public sealed class BattleLabData
{
    public List<BattlePrompt> Prompts { get; set; } = new();
    public List<string> Queue { get; set; } = new();
    public List<BattleJournalEntry> Journal { get; set; } = new();
}

/// <summary>One prompt's record across the whole journal (v0.14.0) — see <see cref="BattleJournalMarkdown.RankByPrompt"/>.</summary>
public sealed record BattlePromptStanding(string PromptName, int Total, int AWins, int BWins, int Ties);

/// <summary>
/// The <c>[blank]</c> placeholders in a prompt body (ArenaDesktop
/// v0.2.0, Battle Lab). A blank is square brackets around a short
/// label: <c>[topic]</c>. Extraction is ordered and de-duplicated
/// (case-insensitively; the first spelling wins). Filling replaces
/// every occurrence of a named blank; a blank with no supplied value
/// is left exactly as written, so a half-filled prompt is still
/// readable instead of silently losing its placeholders.
/// </summary>
public static class PromptBlanks
{
    private static readonly Regex BlankPattern = new(
        @"\[(?<name>[^\[\]\r\n]{1,60})\]",
        RegexOptions.Compiled);

    public static IReadOnlyList<string> Extract(string? body)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(body))
            return found;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in BlankPattern.Matches(body))
        {
            var name = NamePart(match.Groups["name"].Value);
            if (name.Length == 0)
                continue;
            if (seen.Add(name))
                found.Add(name);
        }
        return found;
    }

    /// <summary>
    /// The defaults a prompt carries (v0.14.0): <c>[tone=neutral]</c> names a
    /// blank "tone" whose default is "neutral". First spelling wins, like
    /// <see cref="Extract"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Defaults(string? body)
    {
        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(body))
            return defaults;
        foreach (Match match in BlankPattern.Matches(body))
        {
            var name = NamePart(match.Groups["name"].Value);
            var fallback = DefaultPart(match.Groups["name"].Value);
            if (name.Length == 0 || fallback.Length == 0)
                continue;
            defaults.TryAdd(name, fallback);
        }
        return defaults;
    }

    /// <summary>The blank's name: everything before the first <c>=</c>, trimmed.</summary>
    private static string NamePart(string raw)
    {
        var text = (raw ?? "").Trim();
        var separator = text.IndexOf('=');
        return (separator < 0 ? text : text[..separator]).Trim();
    }

    /// <summary>The default after the first <c>=</c>, trimmed, or empty when there is none.</summary>
    private static string DefaultPart(string raw)
    {
        var text = raw ?? "";
        var separator = text.IndexOf('=');
        return separator < 0 ? "" : text[(separator + 1)..].Trim();
    }

    /// <summary>
    /// The blanks this fill would LEAVE empty (hardening pack). A field the
    /// user skipped keeps its <c>[placeholder]</c> in the copied text — the
    /// window says so, but only in general terms, and by the time the text
    /// is on the clipboard nobody re-reads the dialog. Naming them lets the
    /// caller report exactly what is still unfilled.
    /// </summary>
    public static IReadOnlyList<string> Unfilled(string? body, IReadOnlyDictionary<string, string> values)
    {
        var blanks = Extract(body);
        if (blanks.Count == 0)
            return Array.Empty<string>();
        // A key with a blank value is not a fill: the field would show
        // empty, Fill would leave the placeholder, and reporting it as
        // filled here would contradict the copied text.
        var filled = new HashSet<string>(
            (values ?? new Dictionary<string, string>())
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
                .Select(pair => pair.Key.Trim()),
            StringComparer.OrdinalIgnoreCase);
        // v0.14.0: a blank with a default is filled by its own default when the
        // user supplies nothing, so it is not reported as left behind.
        var defaulted = Defaults(body);
        return blanks
            .Where(b => !filled.Contains(b) && !defaulted.ContainsKey(b))
            .ToList();
    }

    /// <summary>
    /// The one-line summary of a fill: "2 blanks left as they were: topic,
    /// tone", or empty when everything was filled.
    /// </summary>
    public static string UnfilledSummary(string? body, IReadOnlyDictionary<string, string> values)
    {
        var left = Unfilled(body, values);
        if (left.Count == 0)
            return "";
        var label = string.Join(", ", left.Select(b => $"[{b}]"));
        return left.Count == 1
            ? $"1 blank left as it was: {label}"
            : $"{left.Count} blanks left as they were: {label}";
    }

    public static string Fill(string? body, IReadOnlyDictionary<string, string> values)
    {
        // v0.14.0: no early return for an empty value set — a blank can carry
        // its own default, so "[tone=neutral]" must be filled even when the user
        // supplied nothing at all. A body with no blanks still comes back
        // unchanged (the replace simply matches nothing).
        if (string.IsNullOrEmpty(body))
            return body ?? "";
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values ?? new Dictionary<string, string>())
        {
            // A whitespace-only value is not a fill: the field showed empty,
            // and substituting "   " would silently delete the placeholder
            // instead of leaving it for the user to notice.
            if (!string.IsNullOrWhiteSpace(pair.Value))
                lookup[pair.Key.Trim()] = pair.Value;
        }
        return BlankPattern.Replace(body, match =>
        {
            var name = NamePart(match.Groups["name"].Value);
            if (name.Length == 0)
                return match.Value;
            if (lookup.TryGetValue(name, out var value))
                return value;
            // v0.14.0: [tone=neutral] is a blank with a default — an answer the
            // prompt's author already gave. The user's own value still wins;
            // the default only speaks when nobody else did.
            return DefaultPart(match.Groups["name"].Value) is { Length: > 0 } fallback
                ? fallback
                : match.Value;
        });
    }
}

/// <summary>
/// Battle Lab's JSON store (ArenaDesktop v0.2.0): one file beside the
/// settings, written with the same atomic tmp-then-move pattern as
/// the settings and download history. A missing file is a first run
/// and loads the sample library; a corrupt file is preserved next to
/// the original as <c>.corrupt-*</c> (the SettingsStore contract)
/// and loads empty — the samples are NOT resurrected over the top of
/// a library the user once had.
/// </summary>
public static class BattleLabStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static BattleLabData Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return CreateSeeded();
            var data = JsonSerializer.Deserialize<BattleLabData>(File.ReadAllText(path), Options)
                       ?? new BattleLabData();
            return Sanitized(data);
        }
        catch (Exception)
        {
            // Best effort only — returning an empty library is the
            // contract, but the unreadable file is preserved beside it
            // (CorruptFile) so a library the user cared about is still
            // on disk to recover from.
            CorruptFile.Preserve(path, DateTimeOffset.Now);
            return new BattleLabData();
        }
    }

    public static void Save(string path, BattleLabData data) =>
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(Sanitized(data), Options));

    /// <summary>Drop anything a hand-edited file shouldn't be able to smuggle in: null rows, id-less prompts, queue ids naming no prompt, duplicate queue entries are kept (running a prompt twice is legitimate) but order is untouched.</summary>
    public static BattleLabData Sanitized(BattleLabData data)
    {
        data.Prompts ??= new List<BattlePrompt>();
        data.Prompts.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Id));
        foreach (var prompt in data.Prompts)
        {
            // Hardening pack: a blank or whitespace-only name (from a
            // hand-edited file, or written before the editor normalized
            // it) becomes the readable fallback so every list that labels
            // a row by name still shows something.
            prompt.Name = PromptNaming.Normalize(prompt.Name);
            prompt.Category ??= "";
            prompt.Body ??= "";
        }
        var ids = new HashSet<string>(data.Prompts.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        data.Queue ??= new List<string>();
        data.Queue.RemoveAll(id => string.IsNullOrWhiteSpace(id) || !ids.Contains(id));
        data.Journal ??= new List<BattleJournalEntry>();
        data.Journal.RemoveAll(e => e is null || string.IsNullOrWhiteSpace(e.PromptName));
        foreach (var entry in data.Journal)
        {
            entry.Note ??= "";
            // A recorded mode must name a registered mode (canonical
            // id) or read as unrecorded — a hand-edited file can't
            // invent a mode the filter would never offer.
            entry.ModeId = ArenaModes.TryGet(entry.ModeId, out var entryMode) ? entryMode.Id : "";
        }
        data.Journal = data.Journal.OrderByDescending(e => e.RecordedUtc).ToList();
        return data;
    }

    /// <summary>The first-run sample library: five prompts the user can edit or delete like any other.</summary>
    public static BattleLabData CreateSeeded() => new()
    {
        Prompts = new List<BattlePrompt>
        {
            new()
            {
                Id = "code-review-gauntlet",
                Name = "Code review gauntlet",
                Category = "Coding",
                Body = "Review a code change as a strict senior engineer. The change is written in [language] and touches [area]. "
                     + "List every problem you find — correctness first, then readability, then performance — ranked by severity, "
                     + "and finish with how you would fix the worst one.",
            },
            new()
            {
                Id = "math-word-problem-set",
                Name = "Math word-problem set",
                Category = "Reasoning",
                Body = "Write a word problem about [topic] at [difficulty] difficulty that needs two steps to solve. "
                     + "Make the numbers awkward on purpose — no round answers. Then solve it yourself, showing each step, "
                     + "and check the answer a second way.",
            },
            new()
            {
                Id = "story-opener-duel",
                Name = "Story opener duel",
                Category = "Writing",
                Body = "Write the opening paragraph of a [genre] story set in [setting]. The first sentence must contain a sound. "
                     + "End the paragraph on a question the reader needs answered.",
            },
            new()
            {
                Id = SharedFolderPrompt.TemplateId,
                Name = SharedFolderPrompt.TemplateName,
                Category = SharedFolderPrompt.TemplateCategory,
                Body = SharedFolderPrompt.Body,
            },
            new()
            {
                Id = "explain-it-simply",
                Name = "Explain it simply",
                Category = "Everyday",
                Body = "Explain [concept] to a smart ten-year-old. Use one everyday analogy, no jargon, and finish with a "
                     + "one-sentence summary the child could repeat to someone else.",
            },
        },
        Queue = new List<string>(),
        Journal = new List<BattleJournalEntry>(),
    };
}

/// <summary>
/// The working Battle Lab library (ArenaDesktop v0.2.0): the data
/// plus every operation the window offers, persisting after each
/// change when opened from a file (autosave — there is no Save
/// button anywhere in Battle Lab). Open it with
/// <see cref="Open(string)"/>; construct it directly over a
/// <see cref="BattleLabData"/> for tests, where nothing is written.
/// </summary>
public sealed class BattleLabLibrary
{
    /// <summary>
    /// The library size cap the merge operations respect (ArenaDesktop
    /// v0.3.0): duplicating and importing stop here, so a paste of a
    /// huge export file can't grow the library without bound.
    /// </summary>
    public const int MaxPrompts = 200;

    private readonly string? _path;

    public BattleLabLibrary(BattleLabData data, string? path = null)
    {
        Data = BattleLabStore.Sanitized(data);
        _path = path;
    }

    public BattleLabData Data { get; }

    /// <summary>
    /// Load from disk and bind autosave. A first run's samples are
    /// written out immediately, so "seeded" is a one-time event:
    /// deleting every sample afterwards sticks.
    /// </summary>
    public static BattleLabLibrary Open(string path)
    {
        var existed = File.Exists(path);
        var library = new BattleLabLibrary(BattleLabStore.Load(path), path);
        if (!existed)
            library.Persist();
        return library;
    }

    private void Persist()
    {
        if (_path is not null)
            BattleLabStore.Save(_path, Data);
    }

    // ─────────────────────────── library ───────────────────────────

    public IReadOnlyList<BattlePrompt> Prompts => Data.Prompts;

    public BattlePrompt? FindPrompt(string? id) =>
        id is null ? null : Data.Prompts.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public BattlePrompt AddPrompt(string name, string category, string body)
    {
        var prompt = new BattlePrompt
        {
            Id = UniqueId(name),
            Name = name,
            Category = category,
            Body = body,
        };
        Data.Prompts.Add(prompt);
        Persist();
        return prompt;
    }

    public bool UpdatePrompt(string id, string name, string category, string body)
    {
        var prompt = FindPrompt(id);
        if (prompt is null)
            return false;
        prompt.Name = name;
        prompt.Category = category;
        prompt.Body = body;
        Persist();
        return true;
    }

    /// <summary>
    /// Copy a prompt (ArenaDesktop v0.3.0): same category and body,
    /// a new id, and the name "X copy" — or "X copy 2", "X copy 3", …
    /// when that name is already taken. Returns null when the prompt
    /// doesn't exist or the library is at <see cref="MaxPrompts"/>.
    /// </summary>
    public BattlePrompt? DuplicatePrompt(string id)
    {
        var original = FindPrompt(id);
        if (original is null || Data.Prompts.Count >= MaxPrompts)
            return null;
        var name = CopyNameFor(original.Name);
        var copy = new BattlePrompt
        {
            Id = UniqueId(name),
            Name = name,
            Category = original.Category,
            Body = original.Body,
        };
        Data.Prompts.Add(copy);
        Persist();
        return copy;
    }

    /// <summary>"X copy", or "X copy 2", "X copy 3", … — the first name in the series no prompt already has. Shared by Duplicate and by import's keep-both strategy, so a kept import is named exactly like a duplicate.</summary>
    private string CopyNameFor(string baseName)
    {
        var copyBase = $"{baseName} copy";
        var name = copyBase;
        var suffix = 2;
        while (Data.Prompts.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{copyBase} {suffix++}";
        return name;
    }

    /// <summary>Delete a prompt and any queue entries naming it. Journal entries keep their name snapshots and are untouched.</summary>
    public bool DeletePrompt(string id)
    {
        var removed = Data.Prompts.RemoveAll(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!removed)
            return false;
        Data.Queue.RemoveAll(q => q.Equals(id, StringComparison.OrdinalIgnoreCase));
        Persist();
        return true;
    }

    /// <summary>Search name, category and body (case-insensitive). A blank query returns the whole library, in library order.</summary>
    public IReadOnlyList<BattlePrompt> SearchPrompts(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Data.Prompts.ToList();
        var term = query.Trim();
        return Data.Prompts.Where(p =>
            p.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || p.Category.Contains(term, StringComparison.OrdinalIgnoreCase)
            || p.Body.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Every category in use, A–Z (blank categories read as "General").</summary>
    public IReadOnlyList<string> Categories() => Data.Prompts
        .Select(p => string.IsNullOrWhiteSpace(p.Category) ? "General" : p.Category.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
        .ToList();

    private string UniqueId(string name, string? alsoTaken = null)
    {
        var slug = new string((name ?? "").Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        slug = string.Join('-', slug.Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length == 0)
            slug = "prompt";
        var candidate = slug;
        var suffix = 2;
        while (FindPrompt(candidate) is not null
               || (alsoTaken is not null && candidate.Equals(alsoTaken, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{slug}-{suffix++}";
        return candidate;
    }

    // ─────────────────────────── run queue ───────────────────────────

    /// <summary>The queue resolved to prompts, in run order. Ids naming a deleted prompt are already gone (the store sanitizes them away).</summary>
    public IReadOnlyList<BattlePrompt> QueuePrompts =>
        Data.Queue.Select(id => FindPrompt(id)).Where(p => p is not null).Cast<BattlePrompt>().ToList();

    /// <summary>The next prompt to run, or null when the queue is empty.</summary>
    public BattlePrompt? NextUp => QueuePrompts.FirstOrDefault();

    public bool Enqueue(string promptId)
    {
        if (FindPrompt(promptId) is null)
            return false;
        Data.Queue.Add(FindPrompt(promptId)!.Id);
        Persist();
        return true;
    }

    /// <summary>
    /// Line up a whole category (ArenaDesktop v0.3.0): every prompt
    /// in the category, in library order, that is not already queued
    /// (a prompt queued twice by hand stays twice — only the prompts
    /// missing entirely are added). A blank category reads as
    /// "General", like everywhere else in Battle Lab. Returns how
    /// many prompts were added.
    /// </summary>
    public int EnqueueCategory(string? category)
    {
        var wanted = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim();
        var queued = new HashSet<string>(Data.Queue, StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var prompt in Data.Prompts)
        {
            var own = string.IsNullOrWhiteSpace(prompt.Category) ? "General" : prompt.Category.Trim();
            if (!string.Equals(own, wanted, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!queued.Add(prompt.Id))
                continue;
            Data.Queue.Add(prompt.Id);
            added++;
        }
        if (added > 0)
            Persist();
        return added;
    }

    public bool RemoveFromQueueAt(int index)
    {
        if (index < 0 || index >= Data.Queue.Count)
            return false;
        Data.Queue.RemoveAt(index);
        Persist();
        return true;
    }

    /// <summary>
    /// Move one queue entry; <paramref name="delta"/> is -1 (up) or +1
    /// (down). Moving past either end is a no-op that returns false.
    /// The move itself is <see cref="RunQueue.Move"/> — one rule shared
    /// with the window and its tests (the move has always been a swap
    /// with a one-place step, which is what that helper does for ±1).
    /// </summary>
    public bool MoveInQueue(int index, int delta)
    {
        if (delta is not (-1 or 1) || !RunQueue.Move(Data.Queue, index, delta))
            return false;
        Persist();
        return true;
    }

    public void ClearQueue()
    {
        if (Data.Queue.Count == 0)
            return;
        Data.Queue.Clear();
        Persist();
    }

    // ─────────────────────────── journal ───────────────────────────

    /// <summary>
    /// Journal entries, newest first. A non-blank name filter matches
    /// the recorded prompt name (contains, case-insensitive); a mode
    /// filter matches only entries that recorded that mode (entries
    /// logged before modes were recorded appear unfiltered only);
    /// the date range keeps entries at or after its cutoff, measured
    /// from <paramref name="now"/> (the current time when not given —
    /// a parameter so tests can pin "today").
    /// </summary>
    public IReadOnlyList<BattleJournalEntry> JournalEntries(
        string? promptNameFilter = null,
        string? modeId = null,
        BattleJournalDateRange range = BattleJournalDateRange.AllTime,
        DateTimeOffset? now = null)
    {
        IEnumerable<BattleJournalEntry> query = Data.Journal;
        if (!string.IsNullOrWhiteSpace(promptNameFilter))
        {
            var term = promptNameFilter.Trim();
            query = query.Where(e => e.PromptName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        if (ArenaModes.TryGet(modeId, out var mode))
            query = query.Where(e => e.ModeId.Equals(mode.Id, StringComparison.OrdinalIgnoreCase));
        if (BattleJournalDateRanges.Cutoff(range, now ?? DateTimeOffset.UtcNow) is { } cutoff)
            query = query.Where(e => e.RecordedUtc >= cutoff);
        return query.OrderByDescending(e => e.RecordedUtc).ToList();
    }

    public BattleJournalEntry AddJournalEntry(string promptName, BattleOutcome outcome, string note, DateTimeOffset? recordedUtc = null, string? modeId = null)
    {
        var entry = new BattleJournalEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            RecordedUtc = recordedUtc ?? DateTimeOffset.UtcNow,
            PromptName = promptName?.Trim() ?? "",
            Outcome = outcome,
            Note = note?.Trim() ?? "",
            // An unrecognized mode id records as "not recorded",
            // never as a mode the registry doesn't know.
            ModeId = ArenaModes.TryGet(modeId, out var mode) ? mode.Id : "",
        };
        Data.Journal.Insert(0, entry);
        Data.Journal = Data.Journal.OrderByDescending(e => e.RecordedUtc).ToList();
        Persist();
        return entry;
    }

    public bool DeleteJournalEntry(string id)
    {
        var removed = Data.Journal.RemoveAll(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed)
            Persist();
        return removed;
    }

    /// <summary>The scoreboard over the journal, or over the filtered view (name, mode and/or date range) when filters are given.</summary>
    public BattleJournalTally Tally(
        string? promptNameFilter = null,
        string? modeId = null,
        BattleJournalDateRange range = BattleJournalDateRange.AllTime,
        DateTimeOffset? now = null) =>
        BattleJournalTally.Of(JournalEntries(promptNameFilter, modeId, range, now));

    // ────────────────────── library transfer ──────────────────────

    /// <summary>The whole prompt library as a portable JSON document (see <see cref="BattleLabTransfer"/>). Queue and journal stay behind — they are this PC's run state, not the library.</summary>
    public string ExportPromptsJson() => BattleLabTransfer.ExportJson(Data.Prompts);

    /// <summary>
    /// Merge a library export into this library (ArenaDesktop
    /// v0.3.0). Incoming prompts are sanitized, given NEW ids (the
    /// file's ids never enter this library), and skipped when one
    /// with the same name (case-insensitive) and the same body is
    /// already here, or when the library reaches
    /// <see cref="MaxPrompts"/>. A malformed file imports nothing
    /// and reports <see cref="BattleLabImportResult.Ok"/> = false.
    /// This is the long-standing merge; the strategy overload below
    /// is what the import flow offers.
    /// </summary>
    public BattleLabImportResult ImportPrompts(string? json)
    {
        if (!BattleLabTransfer.TryRead(json, out var incoming))
            return new BattleLabImportResult(false, 0, 0);
        var added = 0;
        var skipped = 0;
        foreach (var candidate in incoming)
        {
            var isDuplicate = Data.Prompts.Any(p =>
                string.Equals(p.Name.Trim(), candidate.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Body, candidate.Body, StringComparison.Ordinal));
            if (isDuplicate || Data.Prompts.Count >= MaxPrompts)
            {
                skipped++;
                continue;
            }
            AddImported(candidate, candidate.Name);
            added++;
        }
        if (added > 0)
            Persist();
        return new BattleLabImportResult(true, added, skipped);
    }

    /// <summary>
    /// Merge a library export, resolving TITLE clashes (an incoming
    /// prompt whose name matches an existing prompt's, case-insensitive)
    /// by one user-chosen <see cref="BattleLabImportStrategy"/>
    /// applied to the whole import. A prompt whose name AND body both
    /// match an existing one is the same prompt, not a clash: it is
    /// skipped under every strategy. Fresh titles are added (subject
    /// to <see cref="MaxPrompts"/>); Replace never grows the library,
    /// so it still works at the cap. Incoming prompts are considered
    /// in file order against the live library, so two clashing titles
    /// inside one file resolve against each other's results too.
    /// </summary>
    public BattleLabImportResult ImportPrompts(string? json, BattleLabImportStrategy strategy)
    {
        if (!BattleLabTransfer.TryRead(json, out var incoming))
            return new BattleLabImportResult(false, 0, 0);
        var added = 0;
        var skipped = 0;
        var replaced = 0;
        foreach (var candidate in incoming)
        {
            var clash = Data.Prompts.FirstOrDefault(p =>
                string.Equals(p.Name.Trim(), candidate.Name, StringComparison.OrdinalIgnoreCase));
            if (clash is not null && string.Equals(clash.Body, candidate.Body, StringComparison.Ordinal))
            {
                skipped++;
                continue;
            }
            if (clash is null)
            {
                if (Data.Prompts.Count >= MaxPrompts)
                {
                    skipped++;
                    continue;
                }
                AddImported(candidate, candidate.Name);
                added++;
                continue;
            }
            switch (strategy)
            {
                case BattleLabImportStrategy.Replace:
                    // The existing prompt keeps its id (and any
                    // queue entries naming it); the incoming category
                    // and body take over. The name is the clash key
                    // itself, so it stays as the user already has it.
                    clash.Category = candidate.Category;
                    clash.Body = candidate.Body;
                    replaced++;
                    break;
                case BattleLabImportStrategy.KeepBoth:
                    if (Data.Prompts.Count >= MaxPrompts)
                    {
                        skipped++;
                        break;
                    }
                    AddImported(candidate, CopyNameFor(candidate.Name));
                    added++;
                    break;
                default: // Skip
                    skipped++;
                    break;
            }
        }
        if (added > 0 || replaced > 0)
            Persist();
        return new BattleLabImportResult(true, added, skipped, replaced);
    }

    private void AddImported(BattlePrompt candidate, string name)
    {
        Data.Prompts.Add(new BattlePrompt
        {
            // alsoTaken: the id recorded in the file — an imported
            // prompt always lands under a fresh id of its own.
            Id = UniqueId(name, candidate.Id),
            Name = name,
            Category = candidate.Category,
            Body = candidate.Body,
        });
    }
}

/// <summary>How a library import resolves a title clash — one choice, asked once, applied to the whole import.</summary>
public enum BattleLabImportStrategy
{
    /// <summary>Leave the existing prompt untouched; the incoming one is skipped.</summary>
    Skip,

    /// <summary>The incoming prompt's category and body take over the existing prompt, which keeps its id.</summary>
    Replace,

    /// <summary>Keep the existing prompt and add the incoming one under a "… copy" name, like Duplicate names it.</summary>
    KeepBoth,
}

/// <summary>The outcome of a library import: whether the file read at all, and how its prompts split between added, skipped (exact duplicates, strategy-skips, or the size cap) and replaced (the Replace strategy).</summary>
public sealed record BattleLabImportResult(bool Ok, int Added, int Skipped, int Replaced = 0);

/// <summary>
/// The portable Battle Lab library format (ArenaDesktop v0.3.0):
/// only the prompts travel, as
/// <c>{ "format": "arenadesktop-battle-lab", "version": 1, "prompts": [ … ] }</c>.
/// The format marker and version are checked on read, so a settings
/// export or a random JSON file is refused rather than half-merged.
/// Rows are cleaned the way the store cleans: names and categories
/// trimmed, null text read as empty, and a row with no usable name
/// dropped.
/// </summary>
public static class BattleLabTransfer
{
    public const string FormatMarker = "arenadesktop-battle-lab";
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed class TransferFile
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        // Null when the file has no prompts array at all — that is a
        // malformed file, not an empty library.
        public List<TransferPrompt>? Prompts { get; set; }
    }

    private sealed class TransferPrompt
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public string Body { get; set; } = "";
    }

    public static string ExportJson(IEnumerable<BattlePrompt> prompts)
    {
        var file = new TransferFile
        {
            Format = FormatMarker,
            Version = FormatVersion,
            Prompts = prompts.Select(p => new TransferPrompt
            {
                Id = p.Id,
                Name = p.Name,
                Category = p.Category,
                Body = p.Body,
            }).ToList(),
        };
        return JsonSerializer.Serialize(file, Options);
    }

    /// <summary>Parse a library export. False — with an empty list — when the text is not a Battle Lab library file at all.</summary>
    public static bool TryRead(string? json, out IReadOnlyList<BattlePrompt> prompts)
    {
        prompts = Array.Empty<BattlePrompt>();
        if (string.IsNullOrWhiteSpace(json))
            return false;
        TransferFile? file;
        try
        {
            file = JsonSerializer.Deserialize<TransferFile>(json, Options);
        }
        catch (Exception)
        {
            return false;
        }
        if (file is null
            || !string.Equals(file.Format, FormatMarker, StringComparison.Ordinal)
            || file.Version != FormatVersion
            || file.Prompts is null)
            return false;
        var cleaned = new List<BattlePrompt>();
        foreach (var row in file.Prompts!)
        {
            if (row is null)
                continue;
            var name = (row.Name ?? "").Trim();
            if (name.Length == 0)
                continue;
            cleaned.Add(new BattlePrompt
            {
                Id = (row.Id ?? "").Trim(),
                Name = name,
                Category = (row.Category ?? "").Trim(),
                Body = row.Body ?? "",
            });
        }
        prompts = cleaned;
        return true;
    }
}

/// <summary>
/// The journal as a Markdown document (ArenaDesktop v0.3.0): the
/// scoreboard line, then one table row per entry in the order given
/// (the window passes its currently filtered, newest-first view).
/// Pipes and newlines in names and notes are flattened so a note can
/// never break the table.
/// </summary>
public static class BattleJournalMarkdown
{
    public static string RenderJournalMarkdown(IEnumerable<BattleJournalEntry> entries, BattleJournalTally tally)
    {
        var list = entries as IReadOnlyList<BattleJournalEntry> ?? entries.ToList();
        var lines = new List<string>
        {
            "# Battle Lab journal",
            "",
            tally.ScoreboardLine,
            "",
        };
        if (list.Count == 0)
        {
            lines.Add("No battles recorded.");
        }
        else
        {
            lines.Add("| Date | Prompt | Result | Note |");
            lines.Add("| --- | --- | --- | --- |");
            foreach (var entry in list)
            {
                var date = entry.RecordedUtc.ToLocalTime().ToString("yyyy-MM-dd");
                lines.Add($"| {date} | {Cell(entry.PromptName)} | {BattleOutcomeText.Label(entry.Outcome)} | {Cell(entry.Note)} |");
            }
            // v0.14.0: the cross-prompt view, only once there is more than one
            // prompt to compare — on a single-prompt journal the tally above
            // already says everything this table would.
            if (RankByPrompt(list).Count > 1)
            {
                lines.Add("");
                lines.Add(RenderLeaderboard(list));
            }
        }
        return string.Join("\n", lines).TrimEnd() + "\n";
    }

    /// <summary>
    /// The cross-prompt leaderboard (v0.14.0): which prompts have actually been
    /// winning, rather than one prompt's tally. Ranks by wins, then by record,
    /// then by name so the order is stable; a prompt with no decided battles is
    /// listed last with "no wins recorded" instead of a fake percentage.
    /// </summary>
    public static IReadOnlyList<BattlePromptStanding> RankByPrompt(IEnumerable<BattleJournalEntry> entries)
    {
        var standings = entries
            .GroupBy(e => (e.PromptName ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0)
            .Select(g =>
            {
                var tally = BattleJournalTally.Of(g);
                return new BattlePromptStanding(g.Key, tally.Total, tally.AWins, tally.BWins, tally.Ties);
            })
            .OrderByDescending(s => s.AWins + s.BWins)
            .ThenByDescending(s => s.Total)
            .ThenBy(s => s.PromptName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return standings;
    }

    /// <summary>The leaderboard as a markdown table, for "Copy journal" (v0.14.0). Empty when nothing is recorded.</summary>
    public static string RenderLeaderboard(IEnumerable<BattleJournalEntry> entries)
    {
        var standings = RankByPrompt(entries);
        if (standings.Count == 0)
            return "";
        var lines = new List<string>
        {
            "## Which prompts win",
            "",
            "| Prompt | Battles | A won | B won | Ties |",
            "| --- | --- | --- | --- | --- |",
        };
        foreach (var s in standings)
            lines.Add($"| {Cell(s.PromptName)} | {s.Total} | {s.AWins} | {s.BWins} | {s.Ties} |");
        lines.Add("");
        lines.Add("A and B are the two sides of each recorded battle; the app never reads the Arena page, so these results are the ones you entered by hand.");
        return string.Join("\n", lines);
    }

    private static string Cell(string? text) =>
        (text ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim();
}

/// <summary>
/// Running a saved prompt from outside the pane (v0.14.0): the head of the run
/// queue, or a prompt the palette named with <c>saved &lt;text&gt;</c>. The rule is
/// in Core so the status line, the copy and the blanks refusal are testable;
/// the shell supplies the clipboard and the page.
/// </summary>
public sealed record QueueRun(BattlePrompt Prompt, string Text, bool Ready, string Status);

/// <summary>See <see cref="QueueRun"/>.</summary>
public static class BattleQueueRunner
{
    /// <summary>
    /// The next prompt in the queue, or null when it is empty. The status line
    /// carries "1 of N" and the reminder that logging a result retires it.
    /// </summary>
    public static QueueRun? Next(BattleLabLibrary library)
    {
        if (library is null || library.NextUp is not { } prompt)
            return null;
        var prompts = library.QueuePrompts;
        var index = prompts.ToList().FindIndex(p => string.Equals(p.Id, prompt.Id, StringComparison.OrdinalIgnoreCase));
        var count = prompts.Count;
        return For(prompt, index < 0
            ? " — paste it into the Battle page."
            : $" ({index + 1} of {count}) — paste it into the Battle page; logging its result in Battle Lab takes it off the queue.");
    }

    /// <summary>
    /// One prompt, ready to copy. <c>Ready</c> is false when the prompt still
    /// has blanks with no default — those are the one thing the app will not
    /// guess at, and the status line names them so the answer is "open Battle
    /// Lab and fill them", not "nothing happened".
    /// </summary>
    public static QueueRun For(BattlePrompt prompt, string suffix)
    {
        var noValues = new Dictionary<string, string>();
        var text = PromptBlanks.Fill(prompt.Body, noValues);
        var left = PromptBlanks.Unfilled(prompt.Body, noValues);
        if (left.Count > 0)
        {
            var names = string.Join(", ", left.Select(b => $"[{b}]"));
            return new QueueRun(prompt, text, Ready: false,
                $"“{Name(prompt.Name)}” has blanks to fill first ({names}) — open Battle Lab to run it.");
        }
        return new QueueRun(prompt, text, Ready: true, $"Copied “{Name(prompt.Name)}”{suffix}");
    }

    /// <summary>A name short enough for the status bar — the prompt keeps its own name on disk.</summary>
    private static string Name(string? name) =>
        (name ?? "").Length <= 60 ? (name ?? "") : name![..59] + "…";
}

/// <summary>How a <c>prompt</c> query landed: nothing, exactly one, or a shortlist.</summary>
public enum PromptPickKind
{
    /// <summary>No saved prompt matches.</summary>
    None,

    /// <summary>One prompt — copy it.</summary>
    One,

    /// <summary>Several prompts tie at the best rank — filter Battle Lab to them.</summary>
    Many,
}

/// <summary>See <see cref="PromptPickKind"/>.</summary>
public sealed record PromptPickResult(PromptPickKind Kind, BattlePrompt? Prompt,
    IReadOnlyList<BattlePrompt> Matches, string Status);

/// <summary>
/// The palette's <c>saved &lt;text&gt;</c> verb (v0.14.0): which saved prompt did
/// you mean?
///
/// Ranking is deliberate and stated, because a search that silently prefers
/// one prompt over another is how you copy the wrong thing: a name that
/// matches exactly, then a name that starts with the words, then a name that
/// contains them, then a category with that name, then a body that mentions
/// them. The first rank that finds anything wins; ties inside a rank are a
/// shortlist rather than a guess.
/// </summary>
public static class PromptPicker
{
    /// <summary>How many matches the shortlist names before it stops counting.</summary>
    public const int ShortlistCap = 5;

    public static PromptPickResult Find(BattleLabLibrary? library, string? query)
    {
        var text = (query ?? "").Trim();
        if (library is null || text.Length == 0)
            return new PromptPickResult(PromptPickKind.None, null, Array.Empty<BattlePrompt>(), NoMatch(text));

        var prompts = library.SearchPrompts(null);   // whole library, library order
        var ranks = new Func<BattlePrompt, bool>[]
        {
            p => string.Equals(p.Name.Trim(), text, StringComparison.OrdinalIgnoreCase),
            p => p.Name.Trim().StartsWith(text, StringComparison.OrdinalIgnoreCase),
            p => p.Name.Contains(text, StringComparison.OrdinalIgnoreCase),
            p => string.Equals((p.Category ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase),
            p => p.Body.Contains(text, StringComparison.OrdinalIgnoreCase),
        };
        foreach (var rank in ranks)
        {
            var hits = prompts.Where(rank)
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (hits.Count == 0)
                continue;
            if (hits.Count == 1)
                return new PromptPickResult(PromptPickKind.One, hits[0], hits,
                    $"Copied “{Shorten(hits[0].Name)}” — paste it into the Battle page.");
            return new PromptPickResult(PromptPickKind.Many, null, hits,
                $"{hits.Count} saved {(hits.Count == 1 ? "prompt matches" : "prompts match")} “{Shorten(text)}” — Battle Lab is filtered to them.");
        }
        return new PromptPickResult(PromptPickKind.None, null, Array.Empty<BattlePrompt>(), NoMatch(text));
    }

    private static string NoMatch(string text) => text.Length == 0
        ? "Type a few words of the prompt's name after “prompt”."
        : $"No saved prompt matches “{Shorten(text)}” — open Battle Lab (⋯ → Tools) to see the library, or save one from the prompt pad.";

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..39] + "…";
}
