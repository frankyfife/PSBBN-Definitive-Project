using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PsbbnManager;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;

        string? Value(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        DispatcherUnhandledException += (_, error) =>
        {
            error.Handled = true;
            try { File.AppendAllText(Path.Combine(AppSettings.DataDir, "error.log"), $"{DateTime.Now:s} {error.Exception}\n\n"); }
            catch (IOException) { }
            if (MainWindow is { IsVisible: true } owner)
                Dialogs.Error(owner, L.T("Unerwarteter Fehler", "Unexpected error"), error.Exception.Message);
        };

        if (Value("--lang") is { } lang) L.German = lang.StartsWith("de", StringComparison.OrdinalIgnoreCase);

        // The elevated helper: no window, just the job.
        if (Value("--job") is { } jobFile)
        {
            int code = await Task.Run(() => Helper.Run(jobFile));
            Shutdown(code);
            return;
        }

        Drives.FolderOverride = Value("--root") ?? Environment.GetEnvironmentVariable("PSBBN_GUI_ROOT");

        // Scripted import without a window: --copy <result file> <games...>
        if (Value("--copy") is { } report)
        {
            Shutdown(await CopyAsync(report, args));
            return;
        }

        // Scripted media staging (used by the tests): --stage-media <job file> --music <dir> --movie <dir> --photo <file or dir>
        if (Value("--stage-media") is { } stagedJob)
        {
            int staged = 1;
            try { staged = StageMedia(stagedJob, Value("--music"), Value("--movie"), Value("--photo"), Value("--jobfile")); }
            catch (Exception error) { File.WriteAllText(stagedJob + ".error.txt", error.ToString()); }
            Shutdown(staged);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;

        // Development helper: --shot <png> [--view setup|apply|import|job] [--select <text>] renders a window to a picture and quits.
        if (Value("--shot") is { } shot)
        {
            await ScreenshotAsync(window, shot, Value("--view"), Value("--select"), args);
            Shutdown();
            return;
        }

        window.Show();

        // Games given on the command line (or dropped on the program icon) are offered for import.
        var files = args.Where(a => !a.StartsWith("--") && (File.Exists(a) || Directory.Exists(a)) && a != Drives.FolderOverride).ToList();
        if (files.Count > 0)
        {
            await window.ReloadAsync();
            await window.ImportAsync(files);
        }
    }

    private static int StageMedia(string output, string? music, string? movie, string? photo, string? template)
    {
        var sources = new[]
        {
            new MediaSource("music", "music", "", true, ".mp3", ".m4a", ".flac", ".ogg"),
            new MediaSource("movie", "movie", "", false, ".mp4", ".mkv", ".avi", ".mov", ".mpg"),
            new MediaSource("photo", "photo", "", false, ".jpg", ".jpeg", ".png"),
        };
        var picks = new[] { music, movie, photo };
        for (int i = 0; i < 3; i++)
        {
            if (picks[i] == null) continue;
            if (Directory.Exists(picks[i])) sources[i].SetFolder(picks[i]!);
            else sources[i].AddFiles(picks[i]!.Split('|'));
        }

        MediaStaging.Prepare(sources);
        var job = System.Text.Json.JsonSerializer.Deserialize<JobSpec>(File.ReadAllText(template!))!;
        job.Action = "media";
        job.Answers = new Dictionary<string, string> { ["MOVIE_TOO_LONG"] = "y" };
        job.Variables["PSBBN_MEDIA"] = string.Join(",", sources.Where(x => x.HasContent).Select(x => x.Task));
        job.Variables["PSBBN_PATH"] = MediaStaging.ToLinuxPath(MediaStaging.Root);
        string dir = Path.GetDirectoryName(output)!;
        job.Id = "test-media";
        job.LogPath = Path.Combine(dir, "test-media.log");
        job.ResultPath = Path.Combine(dir, "test-media.result.json");
        job.CancelPath = Path.Combine(dir, "test-media.cancel");
        File.WriteAllText(output, System.Text.Json.JsonSerializer.Serialize(job));
        return 0;
    }

    private static async Task<int> CopyAsync(string report, string[] args)
    {
        var lines = new List<string>();
        int failed = 0;
        var drive = Drives.FindPsbbnDrive();
        if (drive == null)
        {
            await File.WriteAllTextAsync(report, "no PS2 drive found\n");
            return 2;
        }

        var paths = args.Where(a => !a.StartsWith("--") && a != report && a != Drives.FolderOverride && (File.Exists(a) || Directory.Exists(a)));
        foreach (var item in Importer.Plan(drive, paths))
        {
            if (item.Status == ImportStatus.Waiting)
            {
                try
                {
                    await Importer.CopyAsync(item, _ => { }, CancellationToken.None);
                    item.Status = ImportStatus.Done;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    item.Error = e.Message;
                    item.Status = ImportStatus.Failed;
                }
            }
            if (item.Status != ImportStatus.Done) failed++;
            lines.Add($"{item.Status}|{item.Target}|{item.GameId}|{item.Title}|{item.SizeBytes}|{item.StatusText}");
        }
        await File.WriteAllLinesAsync(report, lines);
        return failed == 0 ? 0 : 1;
    }

    private static async Task ScreenshotAsync(MainWindow main, string path, string? view, string? select, string[] args)
    {
        if (args.Contains("--tall")) main.Height = 1250;
        main.Show();
        await main.ReloadAsync();
        await Task.Delay(400);
        var vm = main.ViewModel;
        if (select != null)
            vm.Selected = vm.Games.FirstOrDefault(g => g.Title.Contains(select, StringComparison.OrdinalIgnoreCase));

        if (args.Contains("--bottom"))
        {
            await Task.Delay(200);
            main.DetailsScroll.ScrollToEnd();
        }

        Window target = main;
        switch (view)
        {
            case "setup":
                target = new SetupWindow(AppSettings.Load()) { Owner = main };
                break;
            case "apply":
                target = new ApplyWindow(vm, AppSettings.Load()) { Owner = main };
                break;
            case "extras":
                target = new ExtrasWindow(new DiskInfo(), AppSettings.Load()) { Owner = main };
                break;
            case "media":
                target = new MediaWindow(new DiskInfo(), AppSettings.Load()) { Owner = main };
                break;
            case "import" when vm.Drive != null:
                target = new ImportWindow(vm.Drive, args.Where(a => File.Exists(a) || Directory.Exists(a)).Where(a => a != Drives.FolderOverride).ToList()) { Owner = main };
                break;
        }
        if (view == "job" && Array.IndexOf(args, "--jobfile") is var at and >= 0)
        {
            // Runs a prepared job in the progress window and takes one picture midway and one at the end.
            var spec = System.Text.Json.JsonSerializer.Deserialize<JobSpec>(await File.ReadAllTextAsync(args[at + 1]))!;
            var job = new JobWindow(spec, L.T("Änderungen werden übernommen", "Applying changes"),
                L.T("Die Spiele sind jetzt im PSBBN-Menü eingetragen.", "The games are now in the PSBBN menu.")) { Owner = main };
            job.Show();
            bool midway = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (job.Result == null)
            {
                await Task.Delay(500);
                if (!midway && clock.Elapsed.TotalSeconds > 45)
                {
                    midway = true;
                    Render((FrameworkElement)job.Content, Path.ChangeExtension(path, ".mid.png"));
                }
            }
            await Task.Delay(800);
            target = job;
        }
        else if (target != main) target.Show();

        await Task.Delay(view == "setup" ? 5000 : 1500);
        await target.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        Render((FrameworkElement)target.Content, path);
    }

    private static void Render(FrameworkElement root, string path)
    {
        double scale = 1.25;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle((Brush)Current.Resources["Bg"], null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            context.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
