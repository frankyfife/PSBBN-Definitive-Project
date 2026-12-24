using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PsbbnManager;

public sealed class JobProgress
{
    public string? Step { get; init; }
    public string? Line { get; init; }
    public (int Current, int Total)? Progress { get; init; }
    public string? Error { get; init; }
}

/// <summary>Starts a background job from the window and follows its log.</summary>
public static class Jobs
{
    public static JobSpec Create(string action, DiskInfo disk, AppSettings settings, Dictionary<string, string>? answers = null)
    {
        string id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + action;
        string dir = Path.Combine(AppSettings.DataDir, "jobs");
        Directory.CreateDirectory(dir);
        return new JobSpec
        {
            Id = id,
            Action = action,
            DiskNumber = disk.Number,
            DiskModel = disk.FriendlyName,
            DiskSerial = disk.SerialNumber,
            DiskSize = disk.Size,
            Language = L.ScriptLanguage(),
            Answers = answers ?? new Dictionary<string, string>(),
            Distro = settings.Distro,
            RepoUrl = settings.RepoUrl,
            Branch = settings.Branch,
            RepoPath = settings.RepoPath,
            LogPath = Path.Combine(dir, id + ".log"),
            ResultPath = Path.Combine(dir, id + ".result.json"),
            CancelPath = Path.Combine(dir, id + ".cancel"),
        };
    }

    /// <summary>The answers the game installer needs, from the options the user picked.</summary>
    public static Dictionary<string, string> GameAnswers(AppSettings s) => new()
    {
        ["POPS_CONTINUE"] = "y",
        ["CHANGE_GAMES_PATH"] = "n",
        ["INSTALL_TYPE"] = "2",          // keep what is on the drive, add what is new
        ["SYNC_EMPTY"] = "n",
        ["LOADER_CORE"] = s.LoaderCore == "NEUTRINO" ? "2" : "1",
        ["RETROACHIEVEMENTS"] = s.RetroAchievements ? "y" : "n",
        ["COMPRESS"] = "n",
        ["DECOMPRESS"] = "n",
        ["WIDESCREEN"] = s.Widescreen ? "y" : "n",
        ["PS2_VMC"] = s.Ps2Vmc ? "y" : "n",
        ["HDTVFIX"] = s.HdtvFix ? "y" : "n",
    };

    /// <summary>Runs the job in the elevated helper. Returns when the helper has finished.</summary>
    public static async Task<JobResult> RunAsync(JobSpec job, Action<JobProgress> report, CancellationToken cancel)
    {
        string jobFile = Path.Combine(Path.GetDirectoryName(job.LogPath)!, job.Id + ".job.json");
        await File.WriteAllTextAsync(jobFile, JsonSerializer.Serialize(job), cancel);
        await File.WriteAllTextAsync(job.LogPath, "", cancel);

        var info = new ProcessStartInfo(Environment.ProcessPath!, $"--job \"{jobFile}\"")
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        if (!Helper.DevAttached) info.Verb = "runas"; // Windows asks for permission here

        Process process;
        try
        {
            process = Process.Start(info)!;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return new JobResult
            {
                ExitCode = 1223,
                Error = L.T("Die Windows-Sicherheitsabfrage wurde abgelehnt. Es wurde nichts verändert.",
                    "The Windows permission prompt was declined. Nothing was changed."),
            };
        }

        using (process)
        using (var stream = new FileStream(job.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            var pending = new StringBuilder();
            bool cancelSent = false;
            while (true)
            {
                bool exited = process.HasExited;
                ReadNew(reader, pending, report);
                if (exited) break;

                if (cancel.IsCancellationRequested && !cancelSent)
                {
                    cancelSent = true;
                    File.WriteAllText(job.CancelPath, "cancel");
                }
                await Task.Delay(200, CancellationToken.None);
            }
            ReadNew(reader, pending, report);
        }

        try
        {
            if (File.Exists(job.ResultPath))
                return JsonSerializer.Deserialize<JobResult>(await File.ReadAllTextAsync(job.ResultPath, CancellationToken.None))
                       ?? new JobResult { ExitCode = 1 };
        }
        catch (Exception e) when (e is IOException or JsonException) { }

        return new JobResult
        {
            ExitCode = 1,
            Error = L.T("Der Hintergrundauftrag wurde unerwartet beendet.", "The background job ended unexpectedly."),
        };
    }

    private static void ReadNew(StreamReader reader, StringBuilder pending, Action<JobProgress> report)
    {
        string chunk = reader.ReadToEnd();
        if (chunk.Length == 0) return;
        pending.Append(chunk);

        string text = pending.ToString();
        int last = text.LastIndexOf('\n');
        if (last < 0) return;
        pending.Clear();
        pending.Append(text[(last + 1)..]);

        foreach (var raw in text[..last].Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            report(Parse(line));
        }
    }

    private static JobProgress Parse(string line)
    {
        if (line.StartsWith("@@GUI:step:")) return new JobProgress { Step = line[11..] };
        if (line.StartsWith("@@PSBBN:error:")) return new JobProgress { Error = line[14..], Line = line[14..] };
        if (line.StartsWith("@@PSBBN:progress:"))
        {
            var parts = line[17..].Split('/');
            if (parts.Length == 2 && int.TryParse(parts[0], out int current) && int.TryParse(parts[1], out int total) && total > 0)
                return new JobProgress { Progress = (current, total) };
            return new JobProgress();
        }
        if (line.StartsWith("@@PSBBN:media:") || line.StartsWith("@@PSBBN:extras:"))
        {
            string step = line[(line.LastIndexOf(':') + 1)..] switch
            {
                "music" => L.T("Musik wird übertragen …", "Transferring music …"),
                "movie" => L.T("Filme werden umgewandelt und übertragen …", "Converting and transferring movies …"),
                "photo" => L.T("Fotos werden übertragen …", "Transferring photos …"),
                "init_music" => L.T("Musik-Sammlung wird geleert …", "Emptying the music collection …"),
                "buttons" => L.T("Tastenbelegung wird geändert …", "Changing the button layout …"),
                "screen" => L.T("Bildformat wird geändert …", "Changing the screen size …"),
                "language" => L.T("Sprache wird geändert …", "Changing the language …"),
                "cache" => L.T("Cache wird geleert …", "Clearing the cache …"),
                "linux" => L.T("PS2 Linux wird installiert …", "Installing PS2 Linux …"),
                _ => "",
            };
            return step.Length > 0 ? new JobProgress { Step = step } : new JobProgress();
        }
        if (line.StartsWith("@@")) return new JobProgress(); // other machine lines are not for people
        if (line.StartsWith("[X]")) return new JobProgress { Error = line[3..].Trim(), Line = line };
        return new JobProgress { Line = line };
    }
}
