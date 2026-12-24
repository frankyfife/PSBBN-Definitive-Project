using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PsbbnManager;

/// <summary>
/// The part that needs admin rights. It runs as a short-lived second process (started with --job),
/// hands exactly one disk to WSL, runs the installer scripts there and gives the disk back to Windows.
/// </summary>
public static partial class Helper
{
    /// <summary>Development switch: the disk is already attached to WSL, so skip attach/detach (no admin rights needed).</summary>
    public static bool DevAttached => Environment.GetEnvironmentVariable("PSBBN_GUI_DEV_ATTACHED") == "1";

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]|\x1B\][^\a]*\a|\x1B[()][A-Z0-9]")]
    private static partial Regex AnsiRegex();

    [GeneratedRegex(@"^\s*(\[[|/\\-]\] |\[\s*\d+%\] \[)")]
    private static partial Regex SpinnerRegex();

    [GeneratedRegex(@"^/[A-Za-z0-9._/\-]+$")]
    private static partial Regex SafePathRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]+$")]
    private static partial Regex SafeWordRegex();

    private sealed class Log(string path) : IDisposable
    {
        private readonly StreamWriter _writer = new(
            new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete),
            new UTF8Encoding(false)) { AutoFlush = true };
        private readonly object _lock = new();

        public void Line(string text)
        {
            lock (_lock) _writer.WriteLine(text);
        }

        /// <summary>A headline the window shows above the progress bar.</summary>
        public void Step(string de, string en) => Line("@@GUI:step:" + L.T(de, en));

        public void Dispose() => _writer.Dispose();
    }

    public static int Run(string jobFile)
    {
        JobSpec job;
        try
        {
            job = JsonSerializer.Deserialize<JobSpec>(File.ReadAllText(jobFile))
                  ?? throw new InvalidDataException("empty job");
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
        {
            return 2;
        }

        var result = new JobResult();
        using var log = new Log(job.LogPath);
        bool attached = false;

        try
        {
            if (!SafePathRegex().IsMatch(job.RepoPath) || !SafeWordRegex().IsMatch(job.Distro))
                throw new InvalidOperationException("Invalid job settings.");

            log.Step("Laufwerk wird geprüft …", "Checking the disk …");
            var disk = Verify(job);
            log.Line($"Disk {disk.Number}: {disk.FriendlyName}, {L.Size(disk.Size)}, {disk.BusType}");

            log.Step("Linux-Umgebung wird vorbereitet …", "Preparing the Linux environment …");
            EnsureDistro(job, log);
            EnsureBackend(job, log);

            string device;
            if (DevAttached)
            {
                device = FindDevice(job, null)
                         ?? throw new InvalidOperationException("The disk is not attached to WSL.");
            }
            else
            {
                log.Step("Laufwerk wird an Linux übergeben …", "Handing the disk to Linux …");
                var before = BlockDevices(job);
                Verify(job); // again, right before the disk is taken away from Windows
                RunPowerShell($"Set-Disk -Number {job.DiskNumber} -IsOffline $true");
                attached = true;
                var (code, output) = Wsl(job, $"--mount \\\\.\\PHYSICALDRIVE{job.DiskNumber} --bare");
                if (code != 0)
                    throw new InvalidOperationException(L.T("Das Laufwerk konnte nicht an WSL übergeben werden: ",
                        "Could not attach the disk to WSL: ") + output);

                device = "";
                for (int i = 0; i < 30 && device.Length == 0; i++)
                {
                    Thread.Sleep(500);
                    device = FindDevice(job, before) ?? "";
                }
                if (device.Length == 0)
                    throw new InvalidOperationException(L.T("Das Laufwerk ist in WSL nicht aufgetaucht.",
                        "The disk did not show up in WSL."));
            }

            string serial = LinuxOutput(job, $"lsblk -dn -o SERIAL {device}").Trim();
            log.Line($"Linux device: {device} serial: {serial}");

            if (job.Action == "terminal")
            {
                log.Step("Klassisches Menü ist geöffnet …", "The classic menu is open …");
                result.ExitCode = RunTerminal(job, device, serial);
            }
            else
            {
                log.Step("Installer wird gestartet …", "Starting the installer …");
                result.ExitCode = RunBackend(job, device, serial, log);
                if (result.ExitCode != 0 && result.Error.Length == 0)
                    result.Error = L.T($"Der Installer wurde mit Fehler {result.ExitCode} beendet.",
                        $"The installer ended with error {result.ExitCode}.");
            }
        }
        catch (Exception e)
        {
            result.ExitCode = result.ExitCode == 0 ? 1 : result.ExitCode;
            result.Error = e.Message;
            log.Line("@@PSBBN:error:" + e.Message);
        }
        finally
        {
            if (attached)
            {
                log.Step("Laufwerk wird an Windows zurückgegeben …", "Returning the disk to Windows …");
                try
                {
                    Wsl(job, $"--unmount \\\\.\\PHYSICALDRIVE{job.DiskNumber}");
                    RunPowerShell($"Set-Disk -Number {job.DiskNumber} -IsOffline $false");
                }
                catch (Exception e)
                {
                    log.Line("@@PSBBN:error:" + e.Message);
                    if (result.Error.Length == 0) result.Error = e.Message;
                }
            }

            try { File.WriteAllText(job.ResultPath, JsonSerializer.Serialize(result)); }
            catch (IOException) { }
            log.Line("@@GUI:finished:" + result.ExitCode);
        }

        return result.ExitCode;
    }

    /// <summary>
    /// The safety net: the disk must still be the one the user picked in the window,
    /// and it must never be the disk Windows runs from.
    /// </summary>
    private static DiskInfo Verify(JobSpec job)
    {
        var disk = Drives.ListDisks().FirstOrDefault(d => d.Number == job.DiskNumber)
                   ?? throw new InvalidOperationException(L.T("Das Laufwerk wurde nicht gefunden.", "The disk was not found."));

        if (disk.IsBoot || disk.IsSystem)
            throw new InvalidOperationException(L.T("Abgebrochen: Das ist ein Windows-Laufwerk.",
                "Aborted: this is a Windows disk."));

        if (!string.Equals(disk.FriendlyName, job.DiskModel, StringComparison.Ordinal) ||
            disk.Size != job.DiskSize ||
            !string.Equals(disk.SerialNumber, job.DiskSerial, StringComparison.Ordinal))
            throw new InvalidOperationException(L.T(
                "Abgebrochen: Das Laufwerk hat sich seit der Auswahl geändert.",
                "Aborted: the disk changed since it was selected."));

        return disk;
    }

    private static List<string> BlockDevices(JobSpec job) =>
        LinuxOutput(job, "lsblk -dn -o NAME").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>The Linux device of the job's disk: the one that is new and has exactly the expected size.</summary>
    private static string? FindDevice(JobSpec job, List<string>? before)
    {
        var matches = new List<string>();
        foreach (var line in LinuxOutput(job, "lsblk -dn -b -o NAME,SIZE").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !long.TryParse(parts[1], out long size)) continue;
            if (before != null && before.Contains(parts[0])) continue;
            if (size == job.DiskSize) matches.Add("/dev/" + parts[0]);
        }
        return matches.Count == 1 ? matches[0] : null;
    }

    private static void EnsureDistro(JobSpec job, Log log)
    {
        var (code, output) = Wsl(job, "--list --quiet");
        if (code != 0)
            throw new InvalidOperationException(L.T(
                "WSL ist auf diesem PC nicht eingerichtet. Bitte einmal „wsl --install --no-distribution“ in einer Administrator-Konsole ausführen, den PC neu starten und es erneut versuchen.",
                "WSL is not set up on this PC. Run \"wsl --install --no-distribution\" in an administrator console once, restart the PC and try again."));

        var distros = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (distros.Contains(job.Distro, StringComparer.OrdinalIgnoreCase)) return;

        log.Step("Linux (Debian) wird heruntergeladen, einmalig …", "Downloading Linux (Debian), once …");
        (code, output) = Wsl(job, $"--install --distribution Debian --version 2 --name {job.Distro} --no-launch", log);
        if (code != 0)
            throw new InvalidOperationException(L.T("Debian konnte nicht in WSL installiert werden: ",
                "Could not install Debian in WSL: ") + output);
    }

    private static void EnsureBackend(JobSpec job, Log log)
    {
        string url = Quote(job.RepoUrl), branch = Quote(job.Branch), path = Quote(job.RepoPath);
        string script = $$"""
            set -e
            export DEBIAN_FRONTEND=noninteractive
            # The scripts call sudo throughout, and a fresh Debian image has neither sudo nor git.
            if ! command -v git >/dev/null 2>&1 || ! command -v sudo >/dev/null 2>&1; then
                apt-get update && apt-get install -y git sudo
            fi
            if [ ! -d {{path}}/.git ]; then
                mkdir -p "$(dirname {{path}})"
                git clone --branch {{branch}} {{url}} {{path}}
            elif git -C {{path}} remote get-url origin >/dev/null 2>&1; then
                git -C {{path}} pull --ff-only || echo "git pull failed, continuing with the installed version"
            fi
            """;

        int code = RunLinuxScript(job, script, log);
        if (code != 0)
            throw new InvalidOperationException(L.T(
                "Die Installer-Skripte konnten nicht geladen werden (Internetverbindung?).",
                "Could not download the installer scripts (internet connection?)."));
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static int RunBackend(JobSpec job, string device, string serial, Log log)
    {
        var info = WslStartInfo(job, BackendArguments(job, serial));
        var names = new List<string> { "PSBBN_HEADLESS", "PSBBN_ACTION", "SYS_LANG", "PSBBN_DEVICE" };
        info.Environment["PSBBN_DEVICE"] = device;
        info.Environment["PSBBN_HEADLESS"] = "1";
        info.Environment["PSBBN_ACTION"] = job.Action;
        info.Environment["SYS_LANG"] = job.Language;

        var answers = new Dictionary<string, string>(job.Answers);
        if (!SafeWordRegex().IsMatch(serial)) answers["DEVICE"] = device; // no usable serial: answer the question instead
        foreach (var (key, value) in answers)
        {
            if (!SafeWordRegex().IsMatch(key)) continue;
            info.Environment["PSBBN_ANSWER_" + key] = value;
            names.Add("PSBBN_ANSWER_" + key);
        }
        foreach (var (key, value) in job.Variables)
        {
            if (!key.StartsWith("PSBBN_") || !SafeWordRegex().IsMatch(key)) continue;
            info.Environment[key] = value;
            names.Add(key);
        }
        // WSLENV forwards these variables from Windows into the Linux process.
        info.Environment["WSLENV"] = string.Join(":", names.Select(n => n + "/u"));

        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var pump1 = Pump(process.StandardOutput, log);
        var pump2 = Pump(process.StandardError, log);

        while (!process.WaitForExit(500))
        {
            if (!File.Exists(job.CancelPath)) continue;
            log.Line("@@PSBBN:error:" + L.T("Vom Benutzer abgebrochen.", "Cancelled by the user."));
            Wsl(job, $"-d {job.Distro} -u root -- pkill -TERM -f PSBBN-Definitive-Patch.sh");
            Wsl(job, $"-d {job.Distro} -u root -- pkill -TERM -f -- -Installer.sh");
            if (!process.WaitForExit(15000)) process.Kill(true);
            Task.WaitAll([pump1, pump2], 5000);
            return 130;
        }

        Task.WaitAll([pump1, pump2], 5000);
        return process.ExitCode;
    }

    private static string BackendArguments(JobSpec job, string serial)
    {
        string wslSerial = SafeWordRegex().IsMatch(serial) ? " " + serial : "";
        return $"-d {job.Distro} -u root --cd {job.RepoPath} -- ./PSBBN-Definitive-Patch.sh -wsl{wslSerial}";
    }

    /// <summary>Media and Extras still use the original text menu: open it in a console window.</summary>
    private static int RunTerminal(JobSpec job, string device, string serial)
    {
        // The console window inherits this process's variables; WSLENV passes them on into Linux.
        Environment.SetEnvironmentVariable("PSBBN_DEVICE", device);
        Environment.SetEnvironmentVariable("SYS_LANG", job.Language);
        Environment.SetEnvironmentVariable("WSLENV", "PSBBN_DEVICE/u:SYS_LANG/u");
        var info = new ProcessStartInfo("wsl.exe", BackendArguments(job, serial)) { UseShellExecute = true };
        using var process = Process.Start(info)!;
        process.WaitForExit();
        return 0; // closing the menu is not an error
    }

    private static Task Pump(StreamReader reader, Log log) => Task.Run(() =>
    {
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            line = AnsiRegex().Replace(line, "").TrimEnd();
            if (line.Length == 0 || SpinnerRegex().IsMatch(line)) continue; // skip spinner frames and download bars
            log.Line(line);
        }
    });

    private static ProcessStartInfo WslStartInfo(JobSpec job, string arguments)
    {
        var info = new ProcessStartInfo("wsl.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.Environment["WSL_UTF8"] = "1";
        return info;
    }

    private static (int Code, string Output) Wsl(JobSpec job, string arguments, Log? log = null)
    {
        using var process = Process.Start(WslStartInfo(job, arguments))!;
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        string all = (output + "\n" + error.Result).Replace("\0", "").Trim();
        if (log != null && all.Length > 0) log.Line(all);
        return (process.ExitCode, all);
    }

    private static string LinuxOutput(JobSpec job, string command)
    {
        var (code, output) = Wsl(job, $"-d {job.Distro} -u root -- {command}");
        if (code != 0) throw new InvalidOperationException($"wsl: {command}: {output}");
        return output;
    }

    private static int RunLinuxScript(JobSpec job, string script, Log log)
    {
        using var process = Process.Start(WslStartInfo(job, $"-d {job.Distro} -u root -- bash -s"))!;
        var pump1 = Pump(process.StandardOutput, log);
        var pump2 = Pump(process.StandardError, log);
        process.StandardInput.Write(script.Replace("\r\n", "\n") + "\n");
        process.StandardInput.Close();
        process.WaitForExit();
        Task.WaitAll([pump1, pump2], 5000);
        return process.ExitCode;
    }

    private static void RunPowerShell(string command)
    {
        Drives.RunPowerShell("$ErrorActionPreference = 'Stop'\n" + command, out var error);
        if (error.Length > 0) throw new InvalidOperationException(error);
    }
}
