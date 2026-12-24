using System.IO;
using System.Text;

namespace PsbbnManager;

/// <summary>What the installer recorded on the drive the last time it ran.</summary>
public sealed class InstalledState
{
    /// <summary>False when the installer never wrote a record (drive set up with the classic scripts only).</summary>
    public bool Exists { get; init; }
    public HashSet<string> Known { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> InMenu { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Titles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Install { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Games the installer knows whose files are gone from the drive.</summary>
    public List<string> Missing { get; } = [];
}

public sealed class LibrarySnapshot
{
    public List<GameEntry> Games { get; init; } = [];
    public InstalledState State { get; init; } = new();
    public int PendingCount => Games.Count(g => g.IsPending) + State.Missing.Count;
}

/// <summary>Reads the games, artwork and settings from the exFAT partition of the PS2 drive.</summary>
public static class Library
{
    private static readonly string[] Ps2Extensions = [".iso", ".zso"];

    // The artwork names RiptOPL / OPL use, in display order.
    private static readonly (string Suffix, string De, string En)[] ArtKinds =
    [
        ("COV", "Cover", "Cover"),
        ("COV2", "Rückseite", "Back cover"),
        ("LAB", "Buchrücken", "Spine"),
        ("ICO", "Disc", "Disc"),
        ("LGO", "Logo", "Logo"),
        ("BG", "Hintergrund", "Background"),
        ("SCR", "Bild 1", "Screenshot 1"),
        ("SCR2", "Bild 2", "Screenshot 2"),
    ];

    public static string Ps2Key(string fileName) => "PS2|" + fileName;
    public static string Ps1Key(string folderName) => "PS1|" + folderName;

    public static LibrarySnapshot Scan(PsbbnDrive drive)
    {
        var state = ReadState(drive);
        var hidden = ReadHidden(drive);
        var games = new List<GameEntry>();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var media in new[] { "DVD", "CD" })
        {
            var dir = Path.Combine(drive.Root, media);
            if (!Directory.Exists(dir)) continue;

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith('.') || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Ps2Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;

                string key = Ps2Key(name);
                found.Add(key);
                var disc = file.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? DiscImage.Read(file) : DiscInfo.None;
                games.Add(Build(drive, state, hidden, GamePlatform.Ps2, media, file, [file],
                    disc.GameId ?? "", key, Path.GetFileNameWithoutExtension(file)));
            }
        }

        foreach (var cue in FindCueFiles(drive))
        {
            var folder = Path.GetDirectoryName(cue)!;
            bool ownFolder = !PathEquals(folder, Path.Combine(drive.Root, "Ember", "games"))
                             && !PathEquals(folder, Path.Combine(drive.Root, "Ember"));
            // The installer moves every game into a folder named after its CUE file.
            string folderName = ownFolder ? Path.GetFileName(folder) : Path.GetFileNameWithoutExtension(cue);
            string key = Ps1Key(folderName);
            if (!found.Add(key)) continue; // further discs of a multi-disc game in the same folder

            var files = new List<string> { cue };
            files.AddRange(CueSheet.ReferencedFiles(cue).Where(File.Exists));
            if (ownFolder)
            {
                foreach (var other in Directory.EnumerateFiles(folder))
                    if (!files.Contains(other, StringComparer.OrdinalIgnoreCase)) files.Add(other);
            }

            var firstBin = files.FirstOrDefault(f => f.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));
            var disc = firstBin != null ? DiscImage.Read(firstBin) : DiscInfo.None;
            games.Add(Build(drive, state, hidden, GamePlatform.Ps1, "PS1", cue, files,
                disc.GameId ?? "", key, folderName));
        }

        foreach (var key in state.Known)
            if (!found.Contains(key))
                state.Missing.Add(state.Titles.TryGetValue(key, out var title) ? title : key);

        games.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));
        return new LibrarySnapshot { Games = games, State = state };
    }

    private static bool PathEquals(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> FindCueFiles(PsbbnDrive drive)
    {
        var ember = Path.Combine(drive.Root, "Ember");
        if (!Directory.Exists(ember)) yield break;

        var folders = new List<string> { ember };
        var games = Path.Combine(ember, "games");
        if (Directory.Exists(games))
        {
            folders.Add(games);
            folders.AddRange(Directory.EnumerateDirectories(games).OrderBy(d => d, StringComparer.OrdinalIgnoreCase));
        }

        foreach (var folder in folders)
            foreach (var cue in Directory.EnumerateFiles(folder, "*.cue").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                yield return cue;
    }

    private static GameEntry Build(PsbbnDrive drive, InstalledState state, HashSet<string> hidden,
        GamePlatform platform, string media, string file, List<string> files, string gameId,
        string key, string fallbackTitle)
    {
        var db = TitleDb.Find(platform, gameId);
        string title = state.Titles.TryGetValue(key, out var known) ? known : db?.Title ?? fallbackTitle;

        var art = new List<ArtFile>();
        string? cover = null;
        string artDir = Path.Combine(drive.Root, "ART");
        if (gameId.Length > 0 && Directory.Exists(artDir))
        {
            foreach (var kind in ArtKinds)
            {
                foreach (var ext in new[] { ".png", ".jpg" })
                {
                    var path = Path.Combine(artDir, $"{gameId}_{kind.Suffix}{ext}");
                    if (!File.Exists(path)) continue;
                    art.Add(new ArtFile(L.T(kind.De, kind.En), path));
                    if (kind.Suffix == "COV") cover = path;
                    break;
                }
            }
        }

        var config = new List<ConfigLine>();
        string? configPath = null;
        if (gameId.Length > 0)
        {
            var path = Path.Combine(drive.Root, "CFG", gameId + ".cfg");
            if (File.Exists(path))
            {
                configPath = path;
                foreach (var line in SafeReadLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) config.Add(new ConfigLine(line[..eq].Trim(), line[(eq + 1)..].Trim()));
                }
            }
        }

        GameState gameState;
        if (state.Exists)
            gameState = !state.Known.Contains(key) ? GameState.New
                : state.InMenu.Contains(key) ? GameState.InMenu : GameState.LoaderOnly;
        else
            // No record on the drive: the installer writes a CFG file for every game it sets up.
            gameState = configPath != null ? GameState.InMenu : GameState.New;

        long size = 0;
        foreach (var f in files)
        {
            try { size += new FileInfo(f).Length; } catch (IOException) { }
        }

        return new GameEntry
        {
            Platform = platform,
            Media = media,
            FilePath = file,
            Files = files,
            SizeBytes = size,
            GameId = gameId,
            Title = title,
            Publisher = db?.Publisher ?? "",
            CoverPath = cover,
            Art = art,
            Config = config,
            ConfigPath = configPath,
            HiddenKey = key,
            State = gameState,
            ShowInMenu = !hidden.Contains(key) && (gameState != GameState.LoaderOnly || HiddenFileExists(drive)),
        };
    }

    private static bool HiddenFileExists(PsbbnDrive drive) => File.Exists(HiddenPath(drive));

    private static string HiddenPath(PsbbnDrive drive) => Path.Combine(drive.StateDir, "hidden.list");

    private static IEnumerable<string> SafeReadLines(string path)
    {
        try { return File.ReadAllLines(path); }
        catch (IOException) { return []; }
    }

    private static InstalledState ReadState(PsbbnDrive drive)
    {
        var titles = Path.Combine(drive.StateDir, "titles.list");
        var state = new InstalledState { Exists = File.Exists(titles) };
        if (!state.Exists) return state;

        foreach (var line in SafeReadLines(titles))
        {
            var key = KeyOfListLine(line, out var title);
            if (key == null) continue;
            state.Known.Add(key);
            state.Titles[key] = title;
        }

        foreach (var line in SafeReadLines(Path.Combine(drive.StateDir, "selected.list")))
        {
            var key = KeyOfListLine(line, out _);
            if (key != null) state.InMenu.Add(key);
        }

        foreach (var line in SafeReadLines(Path.Combine(drive.StateDir, "install.cfg")))
        {
            int eq = line.IndexOf('=');
            if (eq > 0) state.Install[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return state;
    }

    /// <summary>title|id|publisher|type|image|japanese title|partition label</summary>
    private static string? KeyOfListLine(string line, out string title)
    {
        title = "";
        var parts = line.Split('|');
        if (parts.Length < 5) return null;
        title = parts[0].Trim();
        return parts[3].Trim() switch
        {
            "DVD" or "CD" => Ps2Key(parts[4].Trim()),
            "EMBER" => Ps1Key(parts[4].Trim()),
            _ => null,
        };
    }

    public static HashSet<string> ReadHidden(PsbbnDrive drive)
    {
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in SafeReadLines(HiddenPath(drive)))
        {
            var line = raw.Trim();
            if (line.Length > 0 && !line.StartsWith('#')) hidden.Add(line);
        }
        return hidden;
    }

    /// <summary>Saves which games should stay out of the PSBBN menu. The installer reads this file.</summary>
    public static void WriteHidden(PsbbnDrive drive, IEnumerable<GameEntry> games)
    {
        Directory.CreateDirectory(drive.StateDir);
        var lines = new List<string>
        {
            "# Titles to keep out of the PSBBN Game Collection and the HOSDMenu browser.",
            "# Written by PSBBN Manager, read by Game-Installer.sh in headless mode.",
        };
        lines.AddRange(games.Where(g => !g.ShowInMenu).Select(g => g.HiddenKey)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        File.WriteAllLines(HiddenPath(drive), lines, new UTF8Encoding(false));
    }
}

public static class CueSheet
{
    /// <summary>The files a CUE sheet refers to, as full paths next to the CUE file.</summary>
    public static List<string> ReferencedFiles(string cuePath)
    {
        var result = new List<string>();
        var folder = Path.GetDirectoryName(cuePath) ?? "";
        try
        {
            foreach (var raw in File.ReadLines(cuePath))
            {
                var line = raw.Trim();
                if (!line.StartsWith("FILE", StringComparison.OrdinalIgnoreCase)) continue;
                int first = line.IndexOf('"');
                int last = line.LastIndexOf('"');
                string name = first >= 0 && last > first
                    ? line[(first + 1)..last]
                    : line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "";
                if (name.Length > 0) result.Add(Path.Combine(folder, Path.GetFileName(name)));
            }
        }
        catch (IOException) { }
        return result;
    }
}
