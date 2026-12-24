using System.IO;
using System.Text;

namespace PsbbnManager;

public enum ImportStatus { Waiting, Copying, Done, Skipped, Failed, Cancelled }

/// <summary>One game that is about to be copied to the PS2 drive.</summary>
public sealed class ImportItem : Observable
{
    public string Title { get; init; } = "";
    public GamePlatform Platform { get; init; }
    public string Media { get; init; } = "";
    public string GameId { get; init; } = "";
    public long SizeBytes { get; init; }
    /// <summary>Source file and the file it becomes on the drive.</summary>
    public List<(string Source, string Target)> Files { get; init; } = [];
    /// <summary>A CUE sheet to write when the source had none.</summary>
    public (string Path, string Text)? GeneratedCue { get; init; }
    /// <summary>Raw BIN image of a PS2 CD game that is turned into an ISO while copying.</summary>
    public BinToIso? Convert { get; init; }
    /// <summary>Why this item cannot be copied, or null.</summary>
    public string? Problem { get; init; }

    private ImportStatus _status;
    public ImportStatus Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(StatusText)); } }

    private string? _error;
    public string? Error { get => _error; set { if (Set(ref _error, value)) Raise(nameof(StatusText)); } }

    public string Target => Media.Length == 0 ? "" : Media == "PS1" ? "PS1" : $"PS2 · {Media}";
    public string SizeText => SizeBytes > 0 ? L.Size(SizeBytes) : "";

    public string StatusText => Status switch
    {
        ImportStatus.Waiting => L.T("wartet", "waiting"),
        ImportStatus.Copying => L.T("wird kopiert", "copying"),
        ImportStatus.Done => L.T("fertig", "done"),
        ImportStatus.Skipped => Problem ?? L.T("übersprungen", "skipped"),
        ImportStatus.Cancelled => L.T("abgebrochen", "cancelled"),
        _ => Error ?? L.T("fehlgeschlagen", "failed"),
    };
}

/// <summary>Where the data track of a raw BIN image sits.</summary>
public sealed record BinToIso(string Source, string Target, int SectorSize, int DataOffset, long Sectors);

/// <summary>Works out where dropped files belong and copies them to the PS2 drive.</summary>
public static class Importer
{
    private const long CdLimit = 900L * 1024 * 1024; // larger than any CD, whatever the file system says
    private static readonly string[] Wanted = [".iso", ".zso", ".cue", ".bin"];

    public static List<ImportItem> Plan(PsbbnDrive drive, IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                try
                {
                    files.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                        .Where(f => Wanted.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            else if (File.Exists(path))
            {
                files.Add(path);
            }
        }

        files = files.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

        var items = new List<ImportItem>();
        var handledBins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // CUE sheets first: they claim their BIN files.
        foreach (var cue in files.Where(f => HasExt(f, ".cue")))
            items.Add(PlanCue(drive, cue, handledBins));

        foreach (var file in files)
        {
            if (HasExt(file, ".iso")) items.Add(PlanIso(drive, file));
            else if (HasExt(file, ".zso")) items.Add(PlanZso(drive, file));
            else if (HasExt(file, ".bin") && !handledBins.Contains(file))
            {
                var siblingCue = Path.ChangeExtension(file, ".cue");
                if (File.Exists(siblingCue))
                {
                    if (!files.Contains(siblingCue, StringComparer.OrdinalIgnoreCase))
                        items.Add(PlanCue(drive, siblingCue, handledBins));
                }
                else
                {
                    items.Add(PlanLooseBin(drive, file));
                }
            }
        }

        if (items.Count == 0 && files.Count == 0)
        {
            items.Add(new ImportItem
            {
                Title = L.T("Keine Spiele gefunden", "No games found"),
                Problem = L.T("Unterstützt werden ISO, ZSO und BIN/CUE.", "Supported: ISO, ZSO and BIN/CUE."),
                Status = ImportStatus.Skipped,
            });
        }
        return items;
    }

    private static bool HasExt(string file, string ext) =>
        string.Equals(Path.GetExtension(file), ext, StringComparison.OrdinalIgnoreCase);

    private static string TitleFor(GamePlatform platform, string? id, string file) =>
        TitleDb.Find(platform, id ?? "")?.Title ?? Path.GetFileNameWithoutExtension(file);

    private static ImportItem Rejected(string file, string problem, GamePlatform platform = GamePlatform.Ps2) => new()
    {
        Title = Path.GetFileName(file),
        Platform = platform,
        Problem = problem,
        Status = ImportStatus.Skipped,
    };

    private static ImportItem PlanIso(PsbbnDrive drive, string file)
    {
        var disc = DiscImage.Read(file);
        if (disc.System == DiscSystem.Ps1)
            return Rejected(file, L.T("PS1-Spiel im ISO-Format. Bitte als BIN/CUE hinzufügen.",
                "PS1 game in ISO format. Please add it as BIN/CUE."), GamePlatform.Ps1);
        if (disc.System != DiscSystem.Ps2)
            return Rejected(file, L.T("Kein PS2-Spiel erkannt (SYSTEM.CNF fehlt).",
                "Not recognised as a PS2 game (no SYSTEM.CNF)."));

        long size = new FileInfo(file).Length;
        string media = DiscImage.IsDvd(file) || size > CdLimit ? "DVD" : "CD";
        string target = Path.Combine(drive.Root, media, Path.GetFileName(file));
        return Ps2Item(drive, file, target, media, disc.GameId, size);
    }

    private static ImportItem PlanZso(PsbbnDrive drive, string file)
    {
        // Compressed images cannot be inspected here; the installer reads them later.
        long size = new FileInfo(file).Length;
        string target = Path.Combine(drive.Root, "DVD", Path.GetFileName(file));
        return Ps2Item(drive, file, target, "DVD", null, size);
    }

    private static ImportItem Ps2Item(PsbbnDrive drive, string source, string target, string media,
        string? id, long size, BinToIso? convert = null)
    {
        string name = Path.GetFileName(target);
        foreach (var folder in new[] { "DVD", "CD" })
        {
            if (File.Exists(Path.Combine(drive.Root, folder, name)))
                return Rejected(source, L.T("Bereits auf dem Laufwerk vorhanden.", "Already on the drive."));
        }

        return new ImportItem
        {
            Title = TitleFor(GamePlatform.Ps2, id, source),
            Platform = GamePlatform.Ps2,
            Media = media,
            GameId = id ?? "",
            SizeBytes = size,
            Files = convert == null ? [(source, target)] : [],
            Convert = convert,
        };
    }

    private static ImportItem PlanCue(PsbbnDrive drive, string cue, HashSet<string> handledBins)
    {
        var bins = CueSheet.ReferencedFiles(cue);
        if (bins.Count == 0)
            return Rejected(cue, L.T("Die CUE-Datei verweist auf keine BIN-Datei.",
                "The CUE sheet does not refer to a BIN file."), GamePlatform.Ps1);

        foreach (var bin in bins) handledBins.Add(bin);
        var missing = bins.FirstOrDefault(b => !File.Exists(b));
        if (missing != null)
            return Rejected(cue, L.T($"BIN-Datei fehlt: {Path.GetFileName(missing)}",
                $"BIN file missing: {Path.GetFileName(missing)}"), GamePlatform.Ps1);

        var disc = DiscImage.Read(bins[0]);
        if (disc.System == DiscSystem.Ps2) return PlanPs2Bin(drive, bins[0], cue);
        if (disc.System != DiscSystem.Ps1)
            return Rejected(cue, L.T("Weder PS1- noch PS2-Spiel erkannt.", "Neither a PS1 nor a PS2 game."), GamePlatform.Ps1);

        string name = Path.GetFileNameWithoutExtension(cue);
        string folder = Path.Combine(drive.Root, "Ember", "games", name);
        if (Directory.Exists(folder) || File.Exists(Path.Combine(drive.Root, "Ember", "games", name + ".cue")))
            return Rejected(cue, L.T("Bereits auf dem Laufwerk vorhanden.", "Already on the drive."), GamePlatform.Ps1);

        var files = new List<(string, string)> { (cue, Path.Combine(folder, Path.GetFileName(cue))) };
        files.AddRange(bins.Select(b => (b, Path.Combine(folder, Path.GetFileName(b)))));

        return new ImportItem
        {
            Title = TitleFor(GamePlatform.Ps1, disc.GameId, cue),
            Platform = GamePlatform.Ps1,
            Media = "PS1",
            GameId = disc.GameId ?? "",
            SizeBytes = files.Sum(f => new FileInfo(f.Item1).Length),
            Files = files,
        };
    }

    private static ImportItem PlanLooseBin(PsbbnDrive drive, string bin)
    {
        var disc = DiscImage.Read(bin);
        if (disc.System == DiscSystem.Ps2) return PlanPs2Bin(drive, bin, null);
        if (disc.System != DiscSystem.Ps1)
            return Rejected(bin, L.T("Weder PS1- noch PS2-Spiel erkannt.", "Neither a PS1 nor a PS2 game."), GamePlatform.Ps1);

        string name = Path.GetFileNameWithoutExtension(bin);
        string folder = Path.Combine(drive.Root, "Ember", "games", name);
        if (Directory.Exists(folder))
            return Rejected(bin, L.T("Bereits auf dem Laufwerk vorhanden.", "Already on the drive."), GamePlatform.Ps1);

        string cueText = $"FILE \"{Path.GetFileName(bin)}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n";
        return new ImportItem
        {
            Title = TitleFor(GamePlatform.Ps1, disc.GameId, bin),
            Platform = GamePlatform.Ps1,
            Media = "PS1",
            GameId = disc.GameId ?? "",
            SizeBytes = new FileInfo(bin).Length,
            Files = [(bin, Path.Combine(folder, Path.GetFileName(bin)))],
            GeneratedCue = (Path.Combine(folder, name + ".cue"), cueText),
        };
    }

    /// <summary>PS2 CD games must be ISO files: plan a conversion of the data track.</summary>
    private static ImportItem PlanPs2Bin(PsbbnDrive drive, string bin, string? cue)
    {
        using var stream = new FileStream(bin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var layout = DiscImage.DetectLayout(stream);
        if (layout == null || layout.Value.Size == 2048)
            return Rejected(bin, L.T("Das Abbild konnte nicht gelesen werden.", "The image could not be read."));

        long sectors = stream.Length / layout.Value.Size;
        if (cue != null)
        {
            long? second = SecondTrackStart(cue, bin);
            if (second is > 0 && second < sectors) sectors = second.Value;
        }

        var disc = DiscImage.Read(stream);
        string target = Path.Combine(drive.Root, "CD", Path.GetFileNameWithoutExtension(cue ?? bin) + ".iso");
        return Ps2Item(drive, bin, target, "CD", disc.GameId, sectors * 2048,
            new BinToIso(bin, target, layout.Value.Size, layout.Value.Offset, sectors));
    }

    /// <summary>Sector where track 2 begins inside the same BIN file, if the CUE sheet says so.</summary>
    private static long? SecondTrackStart(string cue, string bin)
    {
        try
        {
            string? currentFile = null;
            int track = 0;
            foreach (var raw in File.ReadLines(cue))
            {
                var line = raw.Trim();
                if (line.StartsWith("FILE", StringComparison.OrdinalIgnoreCase))
                {
                    int a = line.IndexOf('"'), b = line.LastIndexOf('"');
                    currentFile = a >= 0 && b > a ? line[(a + 1)..b] : null;
                }
                else if (line.StartsWith("TRACK", StringComparison.OrdinalIgnoreCase))
                {
                    track++;
                }
                else if (track == 2 && line.StartsWith("INDEX", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(Path.GetFileName(currentFile), Path.GetFileName(bin), StringComparison.OrdinalIgnoreCase))
                        return null;
                    var time = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last().Split(':');
                    if (time.Length != 3) return null;
                    return (long.Parse(time[0]) * 60 + long.Parse(time[1])) * 75 + long.Parse(time[2]);
                }
            }
        }
        catch (Exception e) when (e is IOException or FormatException) { }
        return null;
    }

    /// <summary>Copies one game. Files are written as *.part and renamed when complete.</summary>
    public static async Task CopyAsync(ImportItem item, Action<long> onBytes, CancellationToken cancel)
    {
        var written = new List<string>();
        try
        {
            if (item.Convert != null)
            {
                string target = item.Convert.Target;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                written.Add(target + ".part");
                await ConvertAsync(item.Convert, target + ".part", onBytes, cancel);
                File.Move(target + ".part", target);
                return;
            }

            foreach (var (source, target) in item.Files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                written.Add(target + ".part");
                await CopyFileAsync(source, target + ".part", onBytes, cancel);
            }

            foreach (var (_, target) in item.Files) File.Move(target + ".part", target, true);

            if (item.GeneratedCue is { } cue)
                await File.WriteAllTextAsync(cue.Path, cue.Text, new UTF8Encoding(false), cancel);
        }
        catch
        {
            foreach (var part in written)
            {
                try { File.Delete(part); } catch (IOException) { }
            }
            // Do not leave an empty game folder behind.
            foreach (var folder in item.Files.Select(f => Path.GetDirectoryName(f.Target)!).Distinct())
            {
                try
                {
                    if (item.Platform == GamePlatform.Ps1 && Directory.Exists(folder) &&
                        !Directory.EnumerateFileSystemEntries(folder).Any())
                        Directory.Delete(folder);
                }
                catch (IOException) { }
            }
            throw;
        }
    }

    private static async Task CopyFileAsync(string source, string target, Action<long> onBytes, CancellationToken cancel)
    {
        const int bufferSize = 4 * 1024 * 1024;
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous);

        var buffer = new byte[bufferSize];
        int read;
        while ((read = await input.ReadAsync(buffer, cancel)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancel);
            onBytes(read);
        }
        await output.FlushAsync(cancel);
    }

    private static async Task ConvertAsync(BinToIso job, string target, Action<long> onBytes, CancellationToken cancel)
    {
        const int batch = 1024; // sectors per read
        await using var input = new FileStream(job.Source, FileMode.Open, FileAccess.Read, FileShare.Read,
            1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None,
            1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);

        var raw = new byte[batch * job.SectorSize];
        var data = new byte[batch * 2048];
        long remaining = job.Sectors;
        while (remaining > 0)
        {
            int want = (int)Math.Min(batch, remaining);
            int got = 0;
            while (got < want * job.SectorSize)
            {
                int n = await input.ReadAsync(raw.AsMemory(got, want * job.SectorSize - got), cancel);
                if (n <= 0) break;
                got += n;
            }
            int sectors = got / job.SectorSize;
            if (sectors == 0) break;

            for (int i = 0; i < sectors; i++)
                Buffer.BlockCopy(raw, i * job.SectorSize + job.DataOffset, data, i * 2048, 2048);

            await output.WriteAsync(data.AsMemory(0, sectors * 2048), cancel);
            onBytes(sectors * 2048L);
            remaining -= sectors;
        }
        await output.FlushAsync(cancel);
    }
}
