using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace PsbbnManager;

public partial class ImportWindow : Window
{
    private readonly PsbbnDrive _drive;
    private readonly List<string> _paths;
    private List<ImportItem> _items = [];
    private CancellationTokenSource? _cancel;
    private bool _running;

    /// <summary>True when at least one game reached the drive.</summary>
    public bool CopiedAny { get; private set; }

    public ImportWindow(PsbbnDrive drive, List<string> paths)
    {
        InitializeComponent();
        Win32.DarkTitleBar(this);
        _drive = drive;
        _paths = paths;
        Headline.Text = L.T("Spiele werden geprüft …", "Checking the games …");
        Bar.IsIndeterminate = true;
        Loaded += async (_, _) => await PlanAsync();
    }

    private List<ImportItem> Ready => _items.Where(i => i.Status == ImportStatus.Waiting).ToList();

    private async Task PlanAsync()
    {
        try
        {
            _items = await Task.Run(() => Importer.Plan(_drive, _paths));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _items = [new ImportItem { Title = e.Message, Status = ImportStatus.Failed }];
        }

        Items.ItemsSource = _items;
        Bar.IsIndeterminate = false;

        var ready = Ready;
        long bytes = ready.Sum(i => i.SizeBytes);
        long free = new DriveInfo(Path.GetPathRoot(_drive.Root)!).AvailableFreeSpace;
        int skipped = _items.Count - ready.Count;

        Headline.Text = ready.Count switch
        {
            0 => L.T("Nichts zu kopieren", "Nothing to copy"),
            1 => L.T("1 Spiel hinzufügen", "Add 1 game"),
            _ => L.T($"{ready.Count} Spiele hinzufügen", $"Add {ready.Count} games"),
        };

        string summary = L.T($"{L.Size(bytes)} werden kopiert, {L.Size(free)} sind frei.", $"{L.Size(bytes)} to copy, {L.Size(free)} free.");
        if (skipped > 0)
            summary += skipped == 1
                ? L.T(" 1 Eintrag wird übersprungen.", " 1 entry will be skipped.")
                : L.T($" {skipped} Einträge werden übersprungen.", $" {skipped} entries will be skipped.");
        Summary.Text = summary;

        if (bytes > free - 64L * 1024 * 1024)
        {
            Summary.Text = L.T($"Nicht genug Platz: {L.Size(bytes)} nötig, {L.Size(free)} frei.",
                $"Not enough space: {L.Size(bytes)} needed, {L.Size(free)} free.");
            Summary.Foreground = (System.Windows.Media.Brush)FindResource("Danger");
            return;
        }

        StartButton.IsEnabled = ready.Count > 0;
        if (ready.Count == 0) CancelButton.Content = L.T("Schließen", "Close");
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        var ready = Ready;
        long total = Math.Max(1, ready.Sum(i => i.SizeBytes));
        long done = 0;
        var clock = Stopwatch.StartNew();
        _cancel = new CancellationTokenSource();
        _running = true;
        StartButton.IsEnabled = false;

        var progress = new Progress<long>(_ =>
        {
            long now = Interlocked.Read(ref done);
            Bar.Value = now / (double)total;
            double seconds = Math.Max(0.5, clock.Elapsed.TotalSeconds);
            double speed = now / seconds;
            string left = speed > 0 ? TimeSpan.FromSeconds((total - now) / speed).ToString(@"h\:mm\:ss") : "";
            ProgressText.Text = L.T($"{L.Size(now)} von {L.Size(total)}  ·  {L.Size((long)speed)}/s  ·  noch {left}",
                $"{L.Size(now)} of {L.Size(total)}  ·  {L.Size((long)speed)}/s  ·  {left} left");
        });

        long lastReport = 0;
        foreach (var item in ready)
        {
            if (_cancel.IsCancellationRequested) { item.Status = ImportStatus.Cancelled; continue; }
            item.Status = ImportStatus.Copying;
            long before = Interlocked.Read(ref done);
            try
            {
                await Task.Run(() => Importer.CopyAsync(item, n =>
                {
                    long now = Interlocked.Add(ref done, n);
                    if (now - Interlocked.Read(ref lastReport) > 8 * 1024 * 1024)
                    {
                        Interlocked.Exchange(ref lastReport, now);
                        ((IProgress<long>)progress).Report(now);
                    }
                }, _cancel.Token));
                item.Status = ImportStatus.Done;
                CopiedAny = true;
            }
            catch (OperationCanceledException)
            {
                item.Status = ImportStatus.Cancelled;
                Interlocked.Exchange(ref done, before);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                item.Error = ex.Message;
                item.Status = ImportStatus.Failed;
                Interlocked.Exchange(ref done, before);
            }
        }

        _running = false;
        int ok = ready.Count(i => i.Status == ImportStatus.Done);
        int failed = ready.Count(i => i.Status == ImportStatus.Failed);
        Bar.Value = ok == ready.Count ? 1 : Bar.Value;
        Headline.Text = failed > 0
            ? L.T($"{ok} kopiert, {failed} fehlgeschlagen", $"{ok} copied, {failed} failed")
            : _cancel.IsCancellationRequested
                ? L.T($"Abgebrochen, {ok} kopiert", $"Cancelled, {ok} copied")
                : ok == 1 ? L.T("1 Spiel kopiert", "1 game copied") : L.T($"{ok} Spiele kopiert", $"{ok} games copied");
        ProgressText.Text = ok > 0
            ? L.T("Als Nächstes im Hauptfenster „Änderungen übernehmen“ wählen, damit die Spiele im PSBBN-Menü erscheinen.",
                "Next, choose \"Apply changes\" in the main window so the games appear in the PSBBN menu.")
            : "";
        CancelButton.Content = L.T("Schließen", "Close");

        // Nothing failed: no reason to keep the window open.
        if (failed == 0 && !_cancel.IsCancellationRequested && _items.All(i => i.Status == ImportStatus.Done)) Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (_running) _cancel?.Cancel();
        else Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_running)
        {
            _cancel?.Cancel();
            e.Cancel = true; // stay open to show what was copied and what was not
            return;
        }
        base.OnClosing(e);
    }
}
