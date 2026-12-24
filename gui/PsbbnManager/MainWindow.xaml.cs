using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;

namespace PsbbnManager;

public sealed class MainViewModel : Observable
{
    public ObservableCollection<GameEntry> Games { get; } = [];
    public ICollectionView View { get; }

    public PsbbnDrive? Drive { get; private set; }
    public InstalledState State { get; private set; } = new();
    public Snapshot? Offline { get; private set; }

    public string Filter { get; set; } = "All";
    public string Search { get; set; } = "";

    private GameEntry? _selected;
    public GameEntry? Selected { get => _selected; set => Set(ref _selected, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }

    private string _busyText = "";
    public string BusyText { get => _busyText; set => Set(ref _busyText, value); }

    public MainViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Games);
        View.Filter = o => Matches((GameEntry)o);
    }

    private bool Matches(GameEntry g)
    {
        bool kind = Filter switch
        {
            "Ps2" => g.Platform == GamePlatform.Ps2,
            "Ps1" => g.Platform == GamePlatform.Ps1,
            "Pending" => g.IsPending,
            _ => true,
        };
        if (!kind) return false;
        if (Search.Length == 0) return true;
        return g.Title.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
               || g.GameId.Contains(Search, StringComparison.OrdinalIgnoreCase)
               || g.FileName.Contains(Search, StringComparison.CurrentCultureIgnoreCase);
    }

    public void Show(PsbbnDrive? drive, LibrarySnapshot? library, Snapshot? offline)
    {
        string? keep = Selected?.HiddenKey;
        Drive = drive;
        Offline = drive == null ? offline : null;
        State = library?.State ?? new InstalledState();

        foreach (var g in Games) g.PropertyChanged -= OnGameChanged;
        Games.Clear();
        var list = library?.Games ?? Offline?.ToGames() ?? [];
        foreach (var g in list.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            g.PropertyChanged += OnGameChanged;
            Games.Add(g);
        }
        Selected = Games.FirstOrDefault(g => g.HiddenKey == keep);
        RaiseAll();
    }

    private void OnGameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GameEntry.IsPending)) RaisePending();
    }

    public void RefreshView()
    {
        View.Refresh();
        Raise(nameof(CountText));
        Raise(nameof(IsEmptyList));
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
                 {
                     nameof(IsConnected), nameof(HasPsbbn), nameof(HasLibrary), nameof(DriveTitle), nameof(DriveDetail), nameof(UsedFraction),
                     nameof(SpaceText), nameof(Banner), nameof(EmptyTitle), nameof(EmptyHint),
                 })
            Raise(name);
        RefreshView();
        RaisePending();
    }

    private void RaisePending()
    {
        Raise(nameof(PendingCount));
        Raise(nameof(PendingTitle));
        Raise(nameof(PendingDetail));
        Raise(nameof(ApplyText));
        Raise(nameof(Banner));
    }

    public bool IsConnected => Drive != null;
    /// <summary>True when the connected drive carries the full PSBBN system (media needs it).</summary>
    public bool HasPsbbn => Drive is { HasPsbbn: true } && !Drive.Version.StartsWith("HOSDMenu");
    public bool HasLibrary => Drive != null || Offline != null;

    public string DriveTitle => Drive != null
        ? (Drive.HasPsbbn ? $"PSBBN {Drive.Version.TrimStart('v', 'V')}" : L.T("PS2-Laufwerk", "PS2 drive")) + "  ·  " + (Drive.IsFolder ? Path.GetFileName(Drive.Root.TrimEnd('\\')) : Drive.Root.TrimEnd('\\'))
        : L.T("Keine PS2-Festplatte angeschlossen", "No PS2 drive connected");

    public string DriveDetail
    {
        get
        {
            if (Drive == null)
                return Offline != null
                    ? L.T($"Gezeigt wird der Stand vom {Offline.Date:g}", $"Showing the state of {Offline.Date:g}")
                    : L.T("PS2-Festplatte per USB anschließen", "Connect the PS2 drive by USB");
            var parts = new List<string>();
            if (Drive.Disk != null) parts.Add($"{Drive.Disk.FriendlyName} ({Drive.Disk.SizeText})");
            string core = State.Install.TryGetValue("LOADER_CORE", out var c) ? c : "";
            if (core.Length > 0) parts.Add(L.T("Spielestart über ", "Games start with ") + (core == "NEUTRINO" ? "Neutrino" : "OPL"));
            if (Drive.IsFolder) parts.Add(L.T("Ordner (Testmodus)", "Folder (test mode)"));
            return string.Join("  ·  ", parts);
        }
    }

    public double UsedFraction => Drive is { TotalBytes: > 0 } ? 1.0 - Drive.FreeBytes / (double)Drive.TotalBytes : 0;

    public string SpaceText => Drive == null ? ""
        : L.T($"{L.Size(Drive.FreeBytes)} frei von {L.Size(Drive.TotalBytes)}", $"{L.Size(Drive.FreeBytes)} free of {L.Size(Drive.TotalBytes)}");

    public string? Banner
    {
        get
        {
            if (Drive == null && Offline != null)
                return L.T(
                    "Die Festplatte ist nicht angeschlossen. Du siehst den zuletzt gespeicherten Stand; zum Hinzufügen oder Ändern die Festplatte per USB an den PC anschließen.",
                    "The drive is not connected. You are looking at the last saved state; connect the drive by USB to add or change games.");
            if (Drive != null && !Drive.HasPsbbn)
                return L.T(
                    "Auf diesem Laufwerk wurde keine PSBBN-Installation gefunden. Über „Festplatte einrichten“ lässt es sich einrichten.",
                    "No PSBBN installation was found on this drive. Use \"Set up a drive\" to install it.");
            return null;
        }
    }

    public string EmptyTitle => !HasLibrary
        ? L.T("Keine PS2-Festplatte gefunden", "No PS2 drive found")
        : Games.Count == 0 ? L.T("Noch keine Spiele", "No games yet") : L.T("Keine Treffer", "No matches");

    public string EmptyHint => !HasLibrary
        ? L.T("Schließe die Festplatte deiner PS2 per USB an diesen PC an. Ist sie noch nicht für PSBBN vorbereitet, kannst du sie hier einrichten.",
            "Connect your PS2's drive to this PC by USB. If it is not prepared for PSBBN yet, you can set it up here.")
        : Games.Count == 0
            ? L.T("Ziehe PS2-Spiele (ISO, ZSO) oder PS1-Spiele (BIN/CUE) aus dem Explorer in dieses Fenster.",
                "Drag PS2 games (ISO, ZSO) or PS1 games (BIN/CUE) from Explorer into this window.")
            : L.T("Für diese Suche oder diesen Filter gibt es keine Spiele.", "No games match this search or filter.");

    public bool IsEmptyList => HasLibrary && View.IsEmpty;

    public string CountText
    {
        get
        {
            int shown = View.Cast<object>().Count();
            long bytes = View.Cast<GameEntry>().Sum(g => g.SizeBytes);
            return L.T($"{shown} Spiele  ·  {L.Size(bytes)}", $"{shown} games  ·  {L.Size(bytes)}");
        }
    }

    public int PendingCount => Games.Count(g => g.IsPending) + State.Missing.Count;

    public string PendingTitle
    {
        get
        {
            int n = PendingCount;
            if (n == 0) return L.T("Alles auf dem Stand der PS2", "Everything matches the PS2");
            return n == 1
                ? L.T("1 Änderung ist noch nicht auf der PS2 sichtbar", "1 change is not visible on the PS2 yet")
                : L.T($"{n} Änderungen sind noch nicht auf der PS2 sichtbar", $"{n} changes are not visible on the PS2 yet");
        }
    }

    public string PendingDetail
    {
        get
        {
            if (PendingCount == 0)
                return L.T("Neue Spiele einfach in dieses Fenster ziehen.", "Just drag new games into this window.");
            var parts = new List<string>();
            int added = Games.Count(g => g.State == GameState.New);
            int toggled = Games.Count(g => g.IsPending && g.State != GameState.New);
            if (added > 0) parts.Add(L.T($"{added} neu", $"{added} new"));
            if (State.Missing.Count > 0) parts.Add(L.T($"{State.Missing.Count} entfernt", $"{State.Missing.Count} removed"));
            if (toggled > 0) parts.Add(L.T($"{toggled} ein- oder ausgeblendet", $"{toggled} shown or hidden"));
            return string.Join("  ·  ", parts) + L.T(
                "  —  „Änderungen übernehmen“ lädt Cover und trägt die Spiele ins PSBBN-Menü ein.",
                "  —  \"Apply changes\" downloads artwork and adds the games to the PSBBN menu.");
        }
    }

    public string ApplyText => PendingCount == 0
        ? L.T("Menü neu aufbauen …", "Rebuild the menu …")
        : L.T("Änderungen übernehmen …", "Apply changes …");
}

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private Task? _reload;

    public MainWindow()
    {
        InitializeComponent();
        Win32.DarkTitleBar(this);
        DataContext = _vm;
        DropTitle.Text = L.T("Spiele hier ablegen", "Drop games here");
        DropHint.Text = L.T("PS2: ISO oder ZSO   ·   PS1: BIN/CUE   ·   auch ganze Ordner", "PS2: ISO or ZSO   ·   PS1: BIN/CUE   ·   whole folders too");
        Loaded += async (_, _) => await ReloadAsync();
    }

    public MainViewModel ViewModel => _vm;

    /// <summary>Reads the drive again. Safe to call at any time.</summary>
    public Task ReloadAsync()
    {
        // A second caller waits for the read that is already running.
        if (_reload is { IsCompleted: false }) return _reload;
        return _reload = ReloadCoreAsync();
    }

    private async Task ReloadCoreAsync()
    {
        _vm.BusyText = L.T("Laufwerk wird gelesen …", "Reading the drive …");
        _vm.IsBusy = true;
        try
        {
            CoverConverter.Clear();
            var (drive, library) = await Task.Run(() =>
            {
                var d = Drives.FindPsbbnDrive();
                if (d == null) return ((PsbbnDrive?)null, (LibrarySnapshot?)null);
                if (!d.IsFolder) d.Disk = Drives.DiskOfDrive(d.Root);
                var lib = Library.Scan(d);
                Snapshot.Save(d, lib.Games);
                return (d, lib);
            });
            _vm.Show(drive, library, drive == null ? Snapshot.Load() : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _vm.Show(null, null, Snapshot.Load());
            Dialogs.Error(this, L.T("Das Laufwerk konnte nicht gelesen werden.", "The drive could not be read."), e.Message);
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    // ----- filter and search -------------------------------------------------

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        _vm.Filter = (string)((RadioButton)sender).Tag;
        _vm.RefreshView();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _vm.Search = SearchBox.Text.Trim();
        _vm.RefreshView();
    }

    // ----- adding games --------------------------------------------------------

    private static bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop);

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        bool ok = HasFiles(e) && _vm.IsConnected && !_vm.IsBusy;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!HasFiles(e) || !_vm.IsConnected) return;
        var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
        Activate();
        await ImportAsync(paths);
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Spiele hinzufügen", "Add games"),
            Multiselect = true,
            Filter = L.T("Spiele (ISO, ZSO, CUE, BIN)|*.iso;*.zso;*.cue;*.bin|Alle Dateien|*.*",
                "Games (ISO, ZSO, CUE, BIN)|*.iso;*.zso;*.cue;*.bin|All files|*.*"),
        };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FileNames);
    }

    public async Task ImportAsync(IEnumerable<string> paths)
    {
        if (_vm.Drive == null) return;
        var window = new ImportWindow(_vm.Drive, paths.ToList()) { Owner = this };
        window.ShowDialog();
        if (window.CopiedAny) await ReloadAsync();
    }

    // ----- the selected game -----------------------------------------------------

    private void OnShowInMenuClick(object sender, RoutedEventArgs e) => SaveHidden();

    private void SaveHidden()
    {
        if (_vm.Drive == null) return;
        try { Library.WriteHidden(_vm.Drive, _vm.Games); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, L.T("Die Auswahl konnte nicht gespeichert werden.", "The selection could not be saved."), ex.Message);
        }
    }

    private void OnArtClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string path && File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { IsLive: true } game && File.Exists(game.FilePath))
            Process.Start("explorer.exe", $"/select,\"{game.FilePath}\"");
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) OnDeleteClick(sender, e);
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Drive == null || _vm.Selected is not { IsLive: true } game) return;

        bool ok = Dialogs.Confirm(this,
            L.T($"„{game.Title}“ löschen?", $"Delete \"{game.Title}\"?"),
            L.T($"Das Spiel ({game.SizeText}) wird dauerhaft vom Laufwerk gelöscht, zusammen mit seinem Artwork und seiner Konfiguration. Spielstände auf der Memory Card bleiben erhalten.",
                $"The game ({game.SizeText}) is permanently deleted from the drive, together with its artwork and configuration. Saves on the memory card are kept."),
            L.T("Löschen", "Delete"), danger: true);
        if (!ok) return;

        try
        {
            foreach (var file in game.Files)
                if (File.Exists(file)) File.Delete(file);

            if (game.Platform == GamePlatform.Ps1)
            {
                var folder = Path.GetDirectoryName(game.FilePath)!;
                bool isGameFolder = !string.Equals(Path.GetFileName(folder), "games", StringComparison.OrdinalIgnoreCase)
                                    && !string.Equals(Path.GetFileName(folder), "Ember", StringComparison.OrdinalIgnoreCase);
                if (isGameFolder && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
            }

            // Artwork and configuration belong to the title ID; keep them if another copy of the game remains.
            bool shared = _vm.Games.Any(g => g != game && g.GameId.Length > 0 && g.GameId == game.GameId);
            if (!shared)
            {
                foreach (var art in game.Art)
                    if (File.Exists(art.Path)) File.Delete(art.Path);
                if (game.ConfigPath != null && File.Exists(game.ConfigPath)) File.Delete(game.ConfigPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, L.T("Das Spiel konnte nicht vollständig gelöscht werden.", "The game could not be deleted completely."), ex.Message);
        }

        await ReloadAsync();
        SaveHidden();
    }

    // ----- jobs that need the drive in Linux -------------------------------------

    private DiskInfo? CurrentDisk()
    {
        var disk = _vm.Drive?.Disk;
        if (disk == null)
        {
            Dialogs.Error(this, L.T("Das Laufwerk lässt sich keinem Datenträger zuordnen.", "The drive cannot be matched to a physical disk."),
                L.T("Bitte die Festplatte neu anschließen und „Neu laden“ wählen.", "Please reconnect the drive and choose \"Reload\"."));
            return null;
        }
        if (disk.IsProtected)
        {
            Dialogs.Error(this, L.T("Dieses Laufwerk gehört zu Windows.", "This disk belongs to Windows."),
                L.T("Aus Sicherheitsgründen wird es nicht angefasst.", "For safety it will not be touched."));
            return null;
        }
        return disk;
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        var disk = CurrentDisk();
        if (disk == null || _vm.Drive == null) return;

        var options = new ApplyWindow(_vm, _settings) { Owner = this };
        if (options.ShowDialog() != true) return;

        SaveHidden();
        var job = Jobs.Create("games", disk, _settings, Jobs.GameAnswers(_settings));
        await RunJobAsync(job, L.T("Änderungen werden übernommen", "Applying changes"),
            L.T("Die Spiele sind jetzt im PSBBN-Menü eingetragen. Du kannst die Festplatte sicher entfernen und in die PS2 einbauen.",
                "The games are now in the PSBBN menu. You can safely remove the drive and put it into the PS2."));
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        var disk = CurrentDisk();
        if (disk == null) return;
        bool ok = Dialogs.Confirm(this, L.T("PSBBN-System aktualisieren?", "Update the PSBBN system?"),
            L.T("Die Systemsoftware auf der Festplatte wird auf den neuesten Stand gebracht. Spiele und Spielstände bleiben erhalten. Windows fragt dafür nach Administratorrechten.",
                "The system software on the drive is brought up to date. Games and saves are kept. Windows will ask for administrator permission."),
            L.T("Aktualisieren", "Update"));
        if (!ok) return;

        await RunJobAsync(Jobs.Create("update", disk, _settings), L.T("PSBBN wird aktualisiert", "Updating PSBBN"),
            L.T("Das PSBBN-System ist auf dem neuesten Stand.", "The PSBBN system is up to date."));
    }

    private async void OnMediaClick(object sender, RoutedEventArgs e)
    {
        var disk = CurrentDisk();
        if (disk == null) return;
        var media = new MediaWindow(disk, _settings) { Owner = this };
        if (media.ShowDialog() != true || media.Job == null) return;

        bool erase = media.Job.Variables["PSBBN_MEDIA"] == "init_music";
        try
        {
            await RunJobAsync(media.Job,
                erase ? L.T("Musik wird gelöscht", "Erasing the music") : L.T("Medien werden übertragen", "Transferring media"),
                erase ? L.T("Die Musik-Sammlung auf der PS2 ist jetzt leer.", "The music collection on the PS2 is now empty.")
                    : L.T("Musik, Filme und Fotos sind übertragen und erscheinen in den PSBBN-Kanälen.",
                        "Music, movies and photos are transferred and appear in the PSBBN channels."));
        }
        finally
        {
            try { MediaStaging.Clean(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private async void OnExtrasClick(object sender, RoutedEventArgs e)
    {
        var disk = CurrentDisk();
        if (disk == null) return;
        var extras = new ExtrasWindow(disk, _settings) { Owner = this };
        if (extras.ShowDialog() != true) return;

        if (extras.OpenClassicMenu)
        {
            // The original text menu, in its own console window. The drive is away from Windows while it is open.
            await RunJobAsync(Jobs.Create("terminal", disk, _settings), L.T("Klassisches Menü", "Classic menu"),
                L.T("Das Menü wurde geschlossen.", "The menu was closed."));
            return;
        }

        if (extras.Job != null)
            await RunJobAsync(extras.Job, L.T("Einstellungen werden angewendet", "Applying the settings"),
                L.T("Die Einstellungen sind auf der Festplatte gespeichert.", "The settings are saved on the drive."));
    }

    private async void OnSetupClick(object sender, RoutedEventArgs e)
    {
        var setup = new SetupWindow(_settings) { Owner = this };
        if (setup.ShowDialog() != true || setup.Job == null) return;
        await RunJobAsync(setup.Job, L.T("Festplatte wird eingerichtet", "Setting up the drive"),
            L.T("Die Festplatte ist eingerichtet. Jetzt kannst du Spiele in dieses Fenster ziehen.",
                "The drive is set up. You can now drag games into this window."));
    }

    private async Task RunJobAsync(JobSpec job, string title, string successText)
    {
        CoverConverter.Clear();
        var window = new JobWindow(job, title, successText) { Owner = this };
        window.ShowDialog();

        // Windows needs a moment to show the drive again.
        _vm.BusyText = L.T("Warte auf das Laufwerk …", "Waiting for the drive …");
        _vm.IsBusy = true;
        for (int i = 0; i < 20 && await Task.Run(Drives.FindPsbbnDrive) == null; i++) await Task.Delay(500);
        _vm.IsBusy = false;
        await ReloadAsync();
    }

    // ----- small things ---------------------------------------------------------

    private async void OnReloadClick(object sender, RoutedEventArgs e) => await ReloadAsync();

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        var menu = MoreButton.ContextMenu!;
        menu.DataContext = _vm;
        menu.PlacementTarget = MoreButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnOpenDriveClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Drive != null) Process.Start(new ProcessStartInfo(_vm.Drive.Root) { UseShellExecute = true });
    }

    private void OnLogsClick(object sender, RoutedEventArgs e)
    {
        string dir = Path.Combine(AppSettings.DataDir, "jobs");
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }
}
