using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PsbbnManager;

/// <summary>Finds the PS2 drive and lists the physical disks of this PC.</summary>
public static class Drives
{
    /// <summary>
    /// A folder to use instead of a real drive (for development and tests),
    /// set with --root or the PSBBN_GUI_ROOT environment variable.
    /// </summary>
    public static string? FolderOverride { get; set; }

    /// <summary>The exFAT partition named OPL that the installer creates, if a PS2 drive is connected.</summary>
    public static PsbbnDrive? FindPsbbnDrive()
    {
        if (!string.IsNullOrEmpty(FolderOverride))
        {
            if (!Directory.Exists(FolderOverride)) return null;
            var root = Path.GetFullPath(FolderOverride);
            if (!root.EndsWith('\\')) root += "\\";
            var info = new DriveInfo(Path.GetPathRoot(root)!);
            return WithVersion(new PsbbnDrive
            {
                Root = root,
                IsFolder = true,
                TotalBytes = info.TotalSize,
                FreeBytes = info.AvailableFreeSpace,
            });
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                if (!string.Equals(drive.VolumeLabel, "OPL", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(drive.DriveFormat, "exFAT", StringComparison.OrdinalIgnoreCase)) continue;

                return WithVersion(new PsbbnDrive
                {
                    Root = drive.RootDirectory.FullName,
                    TotalBytes = drive.TotalSize,
                    FreeBytes = drive.AvailableFreeSpace,
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    private static PsbbnDrive WithVersion(PsbbnDrive drive)
    {
        var path = Path.Combine(drive.Root, "version.txt");
        if (!File.Exists(path)) return drive;

        string version = "";
        var info = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) { if (version.Length == 0) version = line; continue; }
                info[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }
        catch (IOException) { }

        // HOSDMenu-only drives have no PSBBN version line, only OSDMenu = x.y.z
        if (version.Length == 0 && info.TryGetValue("OSDMenu", out var osd)) version = "HOSDMenu " + osd;

        return new PsbbnDrive
        {
            Root = drive.Root,
            IsFolder = drive.IsFolder,
            TotalBytes = drive.TotalBytes,
            FreeBytes = drive.FreeBytes,
            Version = version,
            Info = info,
        };
    }

    private const string DiskScript = """
        $disks = Get-Disk | Sort-Object Number | ForEach-Object {
          $d = $_
          $letters = @(); $psbbn = $false
          Get-Partition -DiskNumber $d.Number -ErrorAction SilentlyContinue | ForEach-Object {
            if ($_.DriveLetter) { $letters += "$($_.DriveLetter):" }
            $v = $_ | Get-Volume -ErrorAction SilentlyContinue
            if ($v -and $v.FileSystemLabel -eq 'OPL') { $psbbn = $true }
          }
          [pscustomobject]@{
            Number = [int]$d.Number
            FriendlyName = "$($d.FriendlyName)".Trim()
            SerialNumber = "$($d.SerialNumber)".Trim()
            BusType = "$($d.BusType)"
            PartitionStyle = "$($d.PartitionStyle)"
            Size = [long]$d.Size
            IsBoot = [bool]$d.IsBoot
            IsSystem = [bool]$d.IsSystem
            IsOffline = [bool]$d.IsOffline
            HasPsbbn = $psbbn
            DriveLetters = ($letters -join ' ')
          }
        }
        ConvertTo-Json -InputObject @($disks) -Compress
        """;

    /// <summary>All physical disks. Needs no admin rights.</summary>
    public static List<DiskInfo> ListDisks()
    {
        var json = RunPowerShell(DiskScript, out var error);
        if (error.Length > 0 || string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException(
                L.T("Die Laufwerke konnten nicht aufgelistet werden. ", "Could not list the disks. ") + error);
        return JsonSerializer.Deserialize<List<DiskInfo>>(json) ?? [];
    }

    /// <summary>The physical disk a drive letter lives on.</summary>
    public static DiskInfo? DiskOfDrive(string root)
    {
        if (root.Length < 2 || root[1] != ':') return null;
        string letter = root[..2];
        try
        {
            return ListDisks().FirstOrDefault(d =>
                d.DriveLetters.Split(' ').Contains(letter, StringComparer.OrdinalIgnoreCase));
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Runs a PowerShell script and returns what it printed. <paramref name="error"/> is empty on success.</summary>
    public static string RunPowerShell(string script, out string error)
    {
        // Failures are reported through the exit code. PowerShell also writes progress records to the
        // error stream when it is redirected, so "something on stderr" alone does not mean failure.
        string wrapped = """
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            $ProgressPreference = 'SilentlyContinue'
            try {

            """ + script + """

            } catch {
              [Console]::Error.WriteLine('PSERROR:' + $_.Exception.Message)
              exit 1
            }
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));
        var info = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        error = "";
        if (process.ExitCode != 0)
        {
            string text = stderr.Result;
            int at = text.IndexOf("PSERROR:", StringComparison.Ordinal);
            error = at >= 0 ? text[(at + 8)..].Trim() : $"PowerShell exit code {process.ExitCode}";
        }
        return output.Trim();
    }
}
