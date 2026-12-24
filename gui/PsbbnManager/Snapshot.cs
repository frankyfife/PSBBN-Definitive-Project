using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PsbbnManager;

/// <summary>
/// A copy of the game list kept on the PC, so the library can still be browsed
/// while the drive sits in the PS2.
/// </summary>
public sealed class Snapshot
{
    public DateTime Date { get; set; }
    public string Version { get; set; } = "";
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public List<SnapshotGame> Games { get; set; } = [];

    public sealed class SnapshotGame
    {
        public string Title { get; set; } = "";
        public string GameId { get; set; } = "";
        public string Publisher { get; set; } = "";
        public GamePlatform Platform { get; set; }
        public string Media { get; set; } = "";
        public string FileName { get; set; } = "";
        public long SizeBytes { get; set; }
        public GameState State { get; set; }
        public bool ShowInMenu { get; set; }
        public string HiddenKey { get; set; } = "";
        public string? Cover { get; set; }
        public List<string[]> Art { get; set; } = [];
        public List<string[]> Config { get; set; } = [];
    }

    private static string Dir => Path.Combine(AppSettings.DataDir, "snapshot");
    private static string FilePath => Path.Combine(Dir, "library.json");

    public static void Save(PsbbnDrive drive, IEnumerable<GameEntry> games)
    {
        try
        {
            string art = Path.Combine(Dir, "art");
            Directory.CreateDirectory(art);
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string Keep(string source)
            {
                // name by content location so re-saving does not copy unchanged files again
                string name = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
                    source + "|" + File.GetLastWriteTimeUtc(source).Ticks)))[..20] + Path.GetExtension(source);
                string target = Path.Combine(art, name);
                if (!File.Exists(target)) File.Copy(source, target);
                keep.Add(name);
                return name;
            }

            var snapshot = new Snapshot
            {
                Date = DateTime.Now,
                Version = drive.Version,
                TotalBytes = drive.TotalBytes,
                FreeBytes = drive.FreeBytes,
            };

            foreach (var g in games)
            {
                snapshot.Games.Add(new SnapshotGame
                {
                    Title = g.Title, GameId = g.GameId, Publisher = g.Publisher, Platform = g.Platform, Media = g.Media,
                    FileName = g.FileName, SizeBytes = g.SizeBytes, State = g.State, ShowInMenu = g.ShowInMenu,
                    HiddenKey = g.HiddenKey,
                    Cover = g.CoverPath != null ? Keep(g.CoverPath) : null,
                    Art = g.Art.Select(a => new[] { a.Kind, Keep(a.Path) }).ToList(),
                    Config = g.Config.Select(c => new[] { c.Key, c.Value }).ToList(),
                });
            }

            File.WriteAllText(FilePath, JsonSerializer.Serialize(snapshot));
            foreach (var file in Directory.EnumerateFiles(art))
                if (!keep.Contains(Path.GetFileName(file))) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static Snapshot? Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    public List<GameEntry> ToGames()
    {
        string art = Path.Combine(Dir, "art");
        string? Local(string? name) => name != null && File.Exists(Path.Combine(art, name)) ? Path.Combine(art, name) : null;

        return Games.Select(g => new GameEntry
        {
            Title = g.Title, GameId = g.GameId, Publisher = g.Publisher, Platform = g.Platform, Media = g.Media,
            FilePath = g.FileName, SizeBytes = g.SizeBytes, State = g.State, ShowInMenu = g.ShowInMenu,
            HiddenKey = g.HiddenKey, IsLive = false,
            CoverPath = Local(g.Cover),
            Art = g.Art.Where(a => a.Length == 2 && Local(a[1]) != null).Select(a => new ArtFile(a[0], Local(a[1])!)).ToList(),
            Config = g.Config.Where(c => c.Length == 2).Select(c => new ConfigLine(c[0], c[1])).ToList(),
        }).ToList();
    }
}
