using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PsbbnManager;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public enum GamePlatform { Ps2, Ps1 }

/// <summary>What the PS2 knows about a game that sits on the drive.</summary>
public enum GameState
{
    /// <summary>Copied to the drive, but the installer has not run since.</summary>
    New,
    /// <summary>Set up and shown in the PSBBN Game Collection / HOSDMenu browser.</summary>
    InMenu,
    /// <summary>Set up, but only reachable through RiptOPL.</summary>
    LoaderOnly,
}

public sealed record ArtFile(string Kind, string Path);

/// <summary>One line of a game's OPL configuration file, with a readable label and value.</summary>
public sealed record ConfigLine(string Key, string Value)
{
    public string Label => Key switch
    {
        "Title" => L.T("Titel", "Title"),
        "Description" => L.T("Beschreibung", "Description"),
        "Release" => L.T("Erschienen", "Released"),
        "Developer" => L.T("Entwickler", "Developer"),
        "Genre" => "Genre",
        "Players" => L.T("Spieler", "Players"),
        "Rating" => L.T("Bewertung", "Rating"),
        "Vmode" => L.T("Bildnorm", "Video mode"),
        "Scan" => L.T("Bildsignal", "Scan mode"),
        "Aspect" => L.T("Bildformat", "Aspect ratio"),
        "Parental" => L.T("Altersfreigabe", "Age rating"),
        "Notes" => L.T("Hinweise", "Notes"),
        _ => Key,
    };

    public string Display
    {
        get
        {
            int slash = Value.IndexOf('/');
            string tail = slash >= 0 ? Value[(slash + 1)..] : Value;
            return Key switch
            {
                "Rating" when int.TryParse(tail, out int stars) && stars is >= 0 and <= 5 =>
                    new string('★', stars) + new string('☆', 5 - stars),
                "Aspect" => tail switch { "w" => "16:9", "s" => "4:3", "w1" => "16:9", "w2" => "16:9", _ => tail },
                "Vmode" => tail.ToUpperInvariant().Replace("MULTI", "PAL / NTSC"),
                "Players" or "Scan" or "Parental" => tail,
                _ => Value,
            };
        }
    }

    public bool IsLong => Key is "Description" or "Notes";
}

public sealed class GameEntry : Observable
{
    public GamePlatform Platform { get; init; }
    /// <summary>DVD, CD or PS1.</summary>
    public string Media { get; init; } = "";
    /// <summary>The ISO/ZSO file, or the CUE file of a PS1 game.</summary>
    public string FilePath { get; init; } = "";
    /// <summary>Every file that belongs to the game (ISO, or CUE plus BIN files).</summary>
    public List<string> Files { get; init; } = [];
    public long SizeBytes { get; init; }
    public string GameId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string? CoverPath { get; init; }
    public List<ArtFile> Art { get; init; } = [];
    public List<ConfigLine> Config { get; init; } = [];
    public string? ConfigPath { get; init; }
    /// <summary>The line a front end writes to hidden.list to keep the game out of the menu.</summary>
    public string HiddenKey { get; init; } = "";
    public GameState State { get; init; }

    private bool _showInMenu = true;
    /// <summary>What the user wants: show the game in the PSBBN menu after the next update.</summary>
    public bool ShowInMenu
    {
        get => _showInMenu;
        set { if (Set(ref _showInMenu, value)) { Raise(nameof(StateText)); Raise(nameof(IsPending)); Raise(nameof(StateKind)); } }
    }

    public string FileName => Path.GetFileName(FilePath);
    public string SizeText => L.Size(SizeBytes);
    public string PlatformText => Platform == GamePlatform.Ps2 ? "PS2" : "PS1";
    public bool HasCover => CoverPath != null;
    public bool HasArt => Art.Count > 0;
    public bool HasConfig => Config.Count > 0;
    public string SystemText => Platform == GamePlatform.Ps1
        ? "PlayStation (BIN/CUE)"
        : $"PlayStation 2 · {Media}" + (FilePath.EndsWith(".zso", StringComparison.OrdinalIgnoreCase) ? L.T(" · komprimiert", " · compressed") : "");
    public string DisplayId => string.IsNullOrEmpty(GameId) ? "—" : GameId;

    public string Region
    {
        get
        {
            if (GameId.Length < 4) return "—";
            return GameId[..4] switch
            {
                "SLUS" or "SCUS" or "PBPX" or "LSP9" => "NTSC-U",
                "SLES" or "SCES" or "SCED" or "SLED" => "PAL",
                "SLPS" or "SLPM" or "SCPS" or "SCPM" or "SCPN" or "PAPX" or "PCPX" or "SLAJ" or "SCAJ" or "SCKA" or "SLKA" => "NTSC-J",
                _ => "—",
            };
        }
    }

    /// <summary>True when the next update changes something for this game.</summary>
    public bool IsPending => State switch
    {
        GameState.New => true,
        GameState.InMenu => !ShowInMenu,
        GameState.LoaderOnly => ShowInMenu,
        _ => false,
    };

    /// <summary>Pending, Active or Quiet: picks the colour of the status text.</summary>
    public string StateKind => IsPending ? "Pending" : State == GameState.InMenu ? "Active" : "Quiet";

    /// <summary>False for entries that come from the saved copy while the drive is away.</summary>
    public bool IsLive { get; init; } = true;

    public string StateText => State switch
    {
        GameState.New => ShowInMenu
            ? L.T("Neu hinzugefügt", "Newly added")
            : L.T("Neu, bleibt ausgeblendet", "New, stays hidden"),
        GameState.InMenu => ShowInMenu
            ? L.T("Im PSBBN-Menü", "In the PSBBN menu")
            : L.T("Wird ausgeblendet", "Will be hidden"),
        _ => ShowInMenu
            ? L.T("Wird eingeblendet", "Will be shown")
            : L.T("Nur in RiptOPL", "RiptOPL only"),
    };
}

/// <summary>The exFAT games partition of a PS2 drive as Windows sees it.</summary>
public sealed class PsbbnDrive
{
    /// <summary>Drive root with trailing backslash, for example "G:\".</summary>
    public string Root { get; init; } = "";
    public bool IsFolder { get; init; }
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }
    public string Version { get; init; } = "";
    public Dictionary<string, string> Info { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public DiskInfo? Disk { get; set; }

    public bool HasPsbbn => !string.IsNullOrWhiteSpace(Version);
    public string StateDir => Path.Combine(Root, "psbbn-gui");
    public string Get(string key) => Info.TryGetValue(key, out var value) ? value : "";
}

/// <summary>A physical disk as reported by Windows.</summary>
public sealed class DiskInfo
{
    public int Number { get; set; }
    public string FriendlyName { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string BusType { get; set; } = "";
    public string PartitionStyle { get; set; } = "";
    public long Size { get; set; }
    public bool IsBoot { get; set; }
    public bool IsSystem { get; set; }
    public bool IsOffline { get; set; }
    public bool HasPsbbn { get; set; }
    public string DriveLetters { get; set; } = "";

    [JsonIgnore] public string SizeText => L.Size(Size);
    /// <summary>Disks that hold Windows are never offered for installation.</summary>
    [JsonIgnore] public bool IsProtected => IsBoot || IsSystem;
    [JsonIgnore] public bool IsTooSmall => Size < 31L * 1024 * 1024 * 1024;
    /// <summary>Built-in disks (NVMe, SATA …) are only offered after the user explicitly allows them.</summary>
    [JsonIgnore] public bool IsInternal => BusType is not ("USB" or "SD" or "MMC" or "1394");
    [JsonIgnore] public bool AllowInternal { get; set; }
    [JsonIgnore] public bool CanInstall => !IsProtected && !IsTooSmall && (!IsInternal || AllowInternal);

    [JsonIgnore]
    public string Detail
    {
        get
        {
            var parts = new List<string> { L.T($"Datenträger {Number}", $"Disk {Number}"), BusType };
            if (Note.Length > 0) parts.Add(Note);
            return string.Join("  ·  ", parts);
        }
    }

    [JsonIgnore]
    public string Note
    {
        get
        {
            if (IsProtected) return L.T("Windows-Laufwerk, gesperrt", "Windows disk, locked");
            if (IsTooSmall) return L.T("zu klein (mindestens 32 GB)", "too small (32 GB minimum)");
            string letters = DriveLetters.Length > 0 ? L.T($"Laufwerk {DriveLetters}", $"Drive {DriveLetters}") : "";
            if (IsInternal && !AllowInternal)
                return (letters.Length > 0 ? letters + ", " : "") + L.T("eingebautes Laufwerk, gesperrt", "built-in disk, locked");
            if (HasPsbbn) return (letters.Length > 0 ? letters + ", " : "") + L.T("PSBBN vorhanden", "PSBBN found");
            if (IsOffline) return L.T("derzeit offline", "currently offline");
            return letters;
        }
    }
}

public sealed class AppSettings
{
    /// <summary>OPL or NEUTRINO.</summary>
    public string LoaderCore { get; set; } = "OPL";
    public bool RetroAchievements { get; set; }
    public bool Widescreen { get; set; }
    public bool Ps2Vmc { get; set; }
    public bool HdtvFix { get; set; }

    public string Distro { get; set; } = "PSBBN";
    public string RepoUrl { get; set; } = "https://github.com/frankyfife/PSBBN-Definitive-Project.git";
    public string Branch { get; set; } = "feature/windows-gui";
    public string RepoPath { get; set; } = "/opt/psbbn-gui/PSBBN-Definitive-Project";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PSBBN-Manager");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string FilePath => Path.Combine(DataDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return new AppSettings();
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options)); }
        catch (IOException) { }
    }
}

/// <summary>One background job, handed from the window to the elevated helper as a JSON file.</summary>
public sealed class JobSpec
{
    public string Id { get; set; } = "";
    /// <summary>games, media, install, hosdmenu, update or terminal.</summary>
    public string Action { get; set; } = "";
    public int DiskNumber { get; set; } = -1;
    public string DiskModel { get; set; } = "";
    public string DiskSerial { get; set; } = "";
    public long DiskSize { get; set; }
    public string Language { get; set; } = "eng";
    /// <summary>Answers for the installer, keyed like PSBBN_ANSWER_&lt;KEY&gt;.</summary>
    public Dictionary<string, string> Answers { get; set; } = new();
    /// <summary>Further variables for the scripts, for example PSBBN_MEDIA or PSBBN_PATH.</summary>
    public Dictionary<string, string> Variables { get; set; } = new();
    public string Distro { get; set; } = "PSBBN";
    public string RepoUrl { get; set; } = "";
    public string Branch { get; set; } = "";
    public string RepoPath { get; set; } = "";
    public string LogPath { get; set; } = "";
    public string ResultPath { get; set; } = "";
    public string CancelPath { get; set; } = "";
}

public sealed class JobResult
{
    public int ExitCode { get; set; }
    public string Error { get; set; } = "";
}
