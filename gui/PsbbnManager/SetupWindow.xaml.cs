using System.Windows;
using System.Windows.Controls;

namespace PsbbnManager;

/// <summary>Picks a disk and the partition sizes, then hands over an install job.</summary>
public partial class SetupWindow : Window
{
    private readonly AppSettings _settings;
    private DiskInfo? _disk;
    private bool _ready;

    /// <summary>The job to run, set when the user confirmed.</summary>
    public JobSpec? Job { get; private set; }

    private static string Word => L.T("LÖSCHEN", "ERASE");

    public SetupWindow(AppSettings settings)
    {
        InitializeComponent();
        Win32.DarkTitleBar(this);
        _settings = settings;
        MusicBox.Text = "10";
        ContentsBox.Text = "10";
        ReserveBox.Text = "0";
        ConfirmPrompt.Text = L.T($"Zum Bestätigen {Word} eingeben:", $"Type {Word} to confirm:");
        _ready = true;
        Loaded += async (_, _) => await LoadDisksAsync();
        Update();
    }

    private bool Psbbn => ModePsbbn.IsChecked == true;

    private async Task LoadDisksAsync()
    {
        _disk = null;
        DiskList.ItemsSource = null;
        DiskStatus.Text = L.T("Laufwerke werden gesucht …", "Looking for disks …");
        try
        {
            var disks = await Task.Run(Drives.ListDisks);
            bool allow = AllowInternal.IsChecked == true;
            foreach (var d in disks) d.AllowInternal = allow;
            DiskList.ItemsSource = disks;
            DiskStatus.Text = disks.Any(d => d.CanInstall)
                ? L.T("Das Windows-Laufwerk ist immer gesperrt. Eingebaute Laufwerke sind gesperrt, solange sie unten nicht ausdrücklich zugelassen werden.",
                    "The Windows disk is always locked. Built-in disks are locked unless they are explicitly allowed below.")
                : L.T("Keine geeignete Festplatte gefunden. Schließe die PS2-Festplatte per USB an und lade die Liste neu.",
                    "No suitable disk found. Connect the PS2 drive by USB and reload the list.");
        }
        catch (InvalidOperationException e)
        {
            DiskStatus.Text = e.Message;
        }
        Update();
    }

    private async void OnReloadClick(object sender, RoutedEventArgs e) => await LoadDisksAsync();

    private async void OnAllowInternalClick(object sender, RoutedEventArgs e) => await LoadDisksAsync();

    private void OnDiskChecked(object sender, RoutedEventArgs e)
    {
        _disk = (DiskInfo)((RadioButton)sender).Tag;
        ConfirmBox.Text = "";
        Update();
    }

    private void OnModeChanged(object sender, RoutedEventArgs e) => Update();
    private void OnSizeChanged(object sender, TextChangedEventArgs e) => Update();
    private void OnConfirmChanged(object sender, TextChangedEventArgs e) => Update();

    /// <summary>Space the PS2's own partitions may use, in GB. Mirrors the rules of the installer scripts.</summary>
    private long MaxApaGb()
    {
        if (_disk == null) return 0;
        long sizeMb = _disk.Size / (1024 * 1024);
        if (Psbbn)
        {
            long capacity = sizeMb >= 132128 ? 131072 : sizeMb - 1056;
            return Math.Max(0, (capacity - 6144 - 6528) / 1024);
        }
        long available = Math.Min(sizeMb / 2, 2098208);
        return Math.Max(0, (available - 2048 - 6528) / 1024);
    }

    private static bool Number(TextBox box, out long value) =>
        long.TryParse(box.Text.Trim(), out value) && value >= 0;

    private void Update()
    {
        if (!_ready) return;

        var show = Psbbn ? Visibility.Visible : Visibility.Collapsed;
        MusicLabel.Visibility = MusicBox.Visibility = MusicUnit.Visibility = show;
        ContentsLabel.Visibility = ContentsBox.Visibility = ContentsUnit.Visibility = show;

        string? problem = null;
        long max = MaxApaGb();
        long music = 0, contents = 0;

        if (_disk == null)
        {
            problem = L.T("Bitte eine Festplatte auswählen.", "Please select a disk.");
            SpaceHint.Text = L.T("Wähle zuerst eine Festplatte.", "Select a disk first.");
            SpaceResult.Text = "—";
            EraseWarning.Text = L.T("Alle Daten auf der gewählten Festplatte gehen unwiderruflich verloren.",
                "All data on the selected disk will be lost for good.");
        }
        else
        {
            SpaceHint.Text = Psbbn
                ? L.T($"Für Musik, Filme und die Reserve stehen zusammen bis zu {max} GB bereit. Der gesamte Rest wird zum Speicher für Spiele.",
                    $"Music, movies and the reserve can use up to {max} GB together. All the rest becomes storage for games.")
                : L.T($"Als Reserve sind bis zu {max} GB möglich. Der gesamte Rest wird zum Speicher für Spiele.",
                    $"The reserve can be up to {max} GB. All the rest becomes storage for games.");

            EraseWarning.Text = L.T(
                $"Alle Daten auf „{_disk.FriendlyName}“ ({_disk.SizeText}, Datenträger {_disk.Number}{(_disk.DriveLetters.Length > 0 ? ", Laufwerk " + _disk.DriveLetters : "")}) gehen unwiderruflich verloren.",
                $"All data on \"{_disk.FriendlyName}\" ({_disk.SizeText}, disk {_disk.Number}{(_disk.DriveLetters.Length > 0 ? ", drive " + _disk.DriveLetters : "")}) will be lost for good.");

            bool numbers = Number(ReserveBox, out long reserve);
            if (Psbbn) numbers &= Number(MusicBox, out music) & Number(ContentsBox, out contents);

            if (!numbers)
                problem = L.T("Bitte ganze Zahlen eingeben.", "Please enter whole numbers.");
            else if (Psbbn && (music < 1 || contents < 1))
                problem = L.T("Musik sowie Filme und Fotos brauchen je mindestens 1 GB.", "Music and movies/photos need at least 1 GB each.");
            else if (music + contents + reserve > max)
                problem = L.T($"Zusammen sind höchstens {max} GB möglich.", $"At most {max} GB are possible together.");

            if (problem == null)
            {
                long system = Psbbn ? 13 : 9;
                long games = _disk.Size / (1024 * 1024 * 1024) - system - music - contents - reserve;
                SpaceResult.Text = L.T($"Speicher für Spiele: rund {games} GB", $"Storage for games: about {games} GB");
            }
            else
            {
                SpaceResult.Text = "—";
            }
        }

        if (problem == null && !string.Equals(ConfirmBox.Text.Trim(), Word, StringComparison.CurrentCultureIgnoreCase))
            problem = L.T($"Zum Starten unten {Word} eintippen.", $"Type {Word} below to start.");

        Problem.Text = problem ?? "";
        StartButton.IsEnabled = problem == null;
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (_disk == null || !_disk.CanInstall) return;

        Number(ReserveBox, out long reserve);
        var answers = new Dictionary<string, string>
        {
            ["ERASE_DRIVE"] = "yes",
            ["RESERVE"] = reserve > 0 ? "y" : "n",
            ["RESERVE_GB"] = reserve.ToString(),
            ["PROCEED"] = "y",
        };
        if (Psbbn)
        {
            Number(MusicBox, out long music);
            Number(ContentsBox, out long contents);
            answers["MUSIC_GB"] = music.ToString();
            answers["CONTENTS_GB"] = contents.ToString();
        }

        Job = Jobs.Create(Psbbn ? "install" : "hosdmenu", _disk, _settings, answers);
        DialogResult = true;
    }
}
