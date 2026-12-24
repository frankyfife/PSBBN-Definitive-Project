using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace PsbbnManager;

/// <summary>Picks music, movies and photos and hands over a media job.</summary>
public partial class MediaWindow : Window
{
    private readonly DiskInfo _disk;
    private readonly AppSettings _settings;
    private readonly List<MediaSource> _sources;

    /// <summary>The job to run, set when the user confirmed.</summary>
    public JobSpec? Job { get; private set; }

    public MediaWindow(DiskInfo disk, AppSettings settings)
    {
        InitializeComponent();
        Win32.DarkTitleBar(this);
        _disk = disk;
        _settings = settings;
        _sources =
        [
            new MediaSource("music", L.T("Musik", "Music"),
                L.T("MP3, M4A, FLAC, OGG – Unterordner werden mitgenommen", "MP3, M4A, FLAC, OGG – sub-folders are included"),
                true, ".mp3", ".m4a", ".flac", ".ogg"),
            new MediaSource("movie", L.T("Filme", "Movies"),
                L.T("MP4, MKV, AVI, MOV, MPG und weitere – nur Dateien direkt im Ordner", "MP4, MKV, AVI, MOV, MPG and more – only files directly in the folder"),
                false, ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".webm", ".mpg", ".mpeg", ".vob", ".ts", ".m2ts", ".mts", ".ogv", ".pss", ".psm"),
            new MediaSource("photo", L.T("Fotos", "Photos"),
                L.T("JPG, PNG, BMP, GIF, TIFF, WEBP, HEIC – nur Dateien direkt im Ordner", "JPG, PNG, BMP, GIF, TIFF, WEBP, HEIC – only files directly in the folder"),
                false, ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif"),
        ];
        foreach (var s in _sources) s.PropertyChanged += (_, _) => StartButton.IsEnabled = _sources.Any(x => x.HasContent);
        Sources.ItemsSource = _sources;
    }

    private static MediaSource SourceOf(object sender) => (MediaSource)((FrameworkElement)sender).Tag;

    private void OnChooseClick(object sender, RoutedEventArgs e)
    {
        var source = SourceOf(sender);
        var dialog = new OpenFolderDialog { Title = source.Name };
        if (dialog.ShowDialog(this) == true) source.SetFolder(dialog.FolderName);
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => SourceOf(sender).Clear();

    private void OnSourceDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnSourceDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var source = SourceOf(sender);
        var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
        e.Handled = true;

        // One folder is used in place; anything else is treated as a set of files.
        if (paths.Length == 1 && Directory.Exists(paths[0]))
        {
            source.SetFolder(paths[0]);
            return;
        }
        source.AddFiles(paths.Where(File.Exists));
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        try
        {
            MediaStaging.Prepare(_sources);
            Job = Jobs.Create("media", _disk, _settings, new Dictionary<string, string> { ["MOVIE_TOO_LONG"] = "y" });
            Job.Variables["PSBBN_MEDIA"] = string.Join(",", _sources.Where(s => s.HasContent).Select(s => s.Task));
            Job.Variables["PSBBN_PATH"] = MediaStaging.ToLinuxPath(MediaStaging.Root);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, L.T("Die Dateien konnten nicht vorbereitet werden.", "The files could not be prepared."), ex.Message);
        }
    }

    private void OnEraseMusicClick(object sender, RoutedEventArgs e)
    {
        bool ok = Dialogs.Confirm(this, L.T("Gesamte Musik auf der PS2 löschen?", "Erase all music on the PS2?"),
            L.T("Die Musik-Sammlung auf der Festplatte wird vollständig geleert. Die Dateien auf deinem PC sind davon nicht betroffen.",
                "The music collection on the drive is emptied completely. The files on your PC are not affected."),
            L.T("Musik löschen", "Erase music"), danger: true);
        if (!ok) return;

        try
        {
            MediaStaging.Prepare([]);
            Job = Jobs.Create("media", _disk, _settings, new Dictionary<string, string> { ["MUSIC_INIT"] = "y" });
            Job.Variables["PSBBN_MEDIA"] = "init_music";
            Job.Variables["PSBBN_PATH"] = MediaStaging.ToLinuxPath(MediaStaging.Root);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, L.T("Das hat nicht geklappt.", "That did not work."), ex.Message);
        }
    }
}
