using System.IO;
using System.Windows;
using System.Windows.Media;
using ArenaDesktop.Core;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Clipboard = System.Windows.Clipboard;
using MessageBox = System.Windows.MessageBox;

namespace ArenaDesktop;

/// <summary>
/// The field pass (v0.2.0): nine guided checks that prove
/// ArenaDesktop on this PC — layouts, Battle Lab, mode jumps, a
/// battle + journal entry, downloads, the tray + hotkey, the app
/// lock, profile switching, and the update check. Every check is a
/// shell check the user performs by hand; the window only records
/// their verdicts and notes, saved as they go by
/// <see cref="FieldPassSession"/> (there is no Save button). "Open
/// feature" buttons dispatch the main window's existing open
/// commands; nothing here ever injects into or reads from the Arena
/// page, and "Copy summary" renders the pass from Core as plain
/// markdown for a bug report.
/// </summary>
public partial class FieldPassWindow : Window
{
    private static readonly Brush PassedBrush = new SolidColorBrush(Color.FromRgb(0x63, 0xB3, 0x7A));
    private static readonly Brush ProblemBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x4B, 0x4B));
    private static readonly Brush SkippedBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
    private static readonly Brush TodoBrush = new SolidColorBrush(Color.FromRgb(0x6E, 0x6E, 0x6E));
    private static readonly Brush CurrentBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x1A, 0x1A));

    private readonly DiagnosticLog _log;
    private readonly FieldPassSession _session;
    private readonly Action<FieldPassTarget> _openTarget;
    private readonly string _appVersion;

    private bool _populating;
    private int _currentIndex;

    /// <summary>One step-list row: its marker, colour, and current-step highlight.</summary>
    public sealed class StepRow
    {
        public required FieldPassStep Step { get; init; }
        public required int Number { get; init; }
        public required string Marker { get; init; }
        public required Brush MarkerBrush { get; init; }
        public required bool IsCurrent { get; init; }
        public string Label => $"{Number}. {Strings.Core($"fieldpass.step.{Step.Id}.title")}";
        public Brush RowBackground => IsCurrent ? CurrentBrush : System.Windows.Media.Brushes.Transparent;
        public Thickness RowBorderThickness => IsCurrent ? new Thickness(1) : new Thickness(0);
    }

    public FieldPassWindow(DiagnosticLog log, Action<FieldPassTarget> openTarget, string appVersion)
    {
        _log = log;
        _openTarget = openTarget;
        _appVersion = appVersion;
        _session = FieldPassSession.Open(AppPaths.FieldPassPath);
        // Resume where the last pass left off (the first unmarked
        // check); a finished pass reopens on its last check.
        _currentIndex = Math.Min(_session.FirstUnfinishedIndex, FieldPassCatalog.Steps.Count - 1);
        InitializeComponent();
        Closed += OnWindowClosed;
        RefreshAll(selectCurrent: true);
    }

    private FieldPassStep CurrentStep => FieldPassCatalog.Steps[_currentIndex];

    // ─────────────────────────── rendering ───────────────────────────

    private void RefreshAll(bool selectCurrent)
    {
        RefreshSteps();
        ShowStep();
        if (selectCurrent)
        {
            _populating = true;
            StepList.SelectedIndex = _currentIndex;
            _populating = false;
        }
    }

    private void RefreshSteps()
    {
        var rows = new List<StepRow>();
        for (var i = 0; i < FieldPassCatalog.Steps.Count; i++)
        {
            var step = FieldPassCatalog.Steps[i];
            var verdict = _session.VerdictFor(step.Id);
            rows.Add(new StepRow
            {
                Step = step,
                Number = i + 1,
                IsCurrent = i == _currentIndex,
                Marker = verdict switch
                {
                    FieldPassVerdict.Pass => "✓",
                    FieldPassVerdict.Problem => "!",
                    FieldPassVerdict.Skipped => "–",
                    _ => "○",
                },
                MarkerBrush = verdict switch
                {
                    FieldPassVerdict.Pass => PassedBrush,
                    FieldPassVerdict.Problem => ProblemBrush,
                    FieldPassVerdict.Skipped => SkippedBrush,
                    _ => TodoBrush,
                },
            });
        }
        _populating = true;
        StepList.ItemsSource = rows;
        StepList.SelectedIndex = _currentIndex;
        _populating = false;

        var counts = _session.Counts;
        ProgressBar.Maximum = FieldPassCatalog.Steps.Count;
        ProgressBar.Value = counts.Done;
        CountsText.Text = Strings.Format("FieldPass_Counts", counts.Done, counts.Remaining);
        ProgressText.Text = FieldPassSummary.ProgressText(_session, _currentIndex + 1);
    }

    private void ShowStep()
    {
        var step = CurrentStep;
        var record = _session.RecordFor(step.Id);
        StepTitle.Text = Strings.Format("FieldPass_CheckTitle", _currentIndex + 1, Strings.Core($"fieldpass.step.{step.Id}.title"));
        InstructionsText.Text = Strings.Core($"fieldpass.step.{step.Id}.instructions");
        SuccessText.Text = Strings.Core($"fieldpass.step.{step.Id}.success");
        if (step.Target == FieldPassTarget.None)
        {
            OpenFeatureButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            OpenFeatureButton.Visibility = Visibility.Visible;
            OpenFeatureButton.Content = Strings.Core(step.Target switch { FieldPassTarget.Settings => "fieldpass.target.settings", FieldPassTarget.BattleLab => "fieldpass.target.battlelab", FieldPassTarget.Downloads => "fieldpass.target.downloads", _ => "fieldpass.target.settings" });
        }
        _populating = true;
        NoteText.Text = record?.Note ?? "";
        _populating = false;
        VerdictText.Text = record is null || record.Verdict == FieldPassVerdict.None
            ? Strings.Get("Not_marked_yet_you_can_change")
            : record.RecordedUtc is { } when
                ? Strings.Format("FieldPass_MarkedAsWhen", VerdictLabel(record.Verdict), when.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
                : Strings.Format("FieldPass_MarkedAs", VerdictLabel(record.Verdict));
    }

    /// <summary>Keep a typed note when leaving a step — notes save as you go, verdict or not.</summary>
    private void FlushNote()
    {
        try { _session.SetNote(CurrentStep.Id, NoteText.Text); }
        catch (Exception ex) { _log.Warn($"Field pass note save failed: {ex.Message}"); }
    }

    // ─────────────────────────── events ───────────────────────────

    private void OnStepSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_populating || StepList.SelectedItem is not StepRow row)
            return;
        FlushNote();
        _currentIndex = row.Number - 1;
        RefreshSteps();
        ShowStep();
    }

    private void OnOpenFeature(object sender, RoutedEventArgs e)
    {
        if (CurrentStep.Target != FieldPassTarget.None)
            _openTarget(CurrentStep.Target);
    }

    private void OnPass(object sender, RoutedEventArgs e) => Mark(FieldPassVerdict.Pass);

    private void OnProblem(object sender, RoutedEventArgs e) => Mark(FieldPassVerdict.Problem);

    private void OnSkip(object sender, RoutedEventArgs e) => Mark(FieldPassVerdict.Skipped);

    private void Mark(FieldPassVerdict verdict)
    {
        try { _session.SetVerdict(CurrentStep.Id, verdict, NoteText.Text); }
        catch (Exception ex)
        {
            _log.Warn($"Field pass save failed: {ex.Message}");
            StatusText.Text = Strings.Get("Couldn_t_save_that_mark_see");
            return;
        }
        // Advance to the next unmarked check; when none is left after
        // this one, the list simply stays put and shows the new mark.
        var next = _session.FirstUnfinishedIndex;
        if (next >= FieldPassCatalog.Steps.Count)
            next = _currentIndex;
        _currentIndex = next;
        RefreshAll(selectCurrent: true);
        StatusText.Text = "";
    }

    private void OnCopySummary(object sender, RoutedEventArgs e)
    {
        FlushNote();
        try
        {
            Clipboard.SetText(FieldPassSummary.Render(_session, _appVersion, DateTimeOffset.Now));
            StatusText.Text = Strings.Get("Summary_copied_paste_it_into_a");
        }
        catch
        {
            StatusText.Text = Strings.Get("Couldn_t_copy_the_clipboard_is");
        }
    }

    /// <summary>
    /// Save the pass as a file (v0.14.0): Markdown for a person, JSON for a
    /// tool. The dialog's filter decides which, and the extension follows it so
    /// the file opens in the right app afterwards.
    /// </summary>
    private void OnExportSummary(object sender, RoutedEventArgs e)
    {
        FlushNote();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Strings.Get("Export_the_field_pass"),
            FileName = $"arenadesktop-field-pass-{DateTime.Now:yyyyMMdd}.md",
            Filter = "Markdown (*.md)|*.md|JSON (*.json)|*.json",
            DefaultExt = ".md",
            InitialDirectory = AppPaths.RootDir,
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var json = dialog.FilterIndex == 2 || dialog.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            var contents = json
                ? FieldPassSummary.ToJson(_session, _appVersion, DateTimeOffset.Now)
                : FieldPassSummary.Render(_session, _appVersion, DateTimeOffset.Now);
            File.WriteAllText(dialog.FileName, contents);
            StatusText.Text = $"Report saved: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Couldn't save the report ({ex.GetType().Name}) — try another folder.";
        }
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                Strings.Get("Start_the_field_pass_over_Every"),
                Strings.Get("Start_over"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        _session.Reset();
        _currentIndex = 0;
        RefreshAll(selectCurrent: true);
        StatusText.Text = Strings.Get("Fresh_pass_nothing_is_marked");
    }

    private void OnWindowClosed(object? sender, EventArgs e) => FlushNote();

    private static string VerdictLabel(FieldPassVerdict verdict) => Strings.Core(verdict switch
    {
        FieldPassVerdict.Pass => "fieldpass.verdict.pass",
        FieldPassVerdict.Problem => "fieldpass.verdict.problem",
        FieldPassVerdict.Skipped => "fieldpass.verdict.skipped",
        _ => "fieldpass.verdict.none",
    }).ToLowerInvariant();
}
