using System.IO;

namespace PsbbnManager;

/// <summary>Game names by title ID, from the databases that ship with the main project.</summary>
public static class TitleDb
{
    public sealed record Entry(string Title, string Publisher);

    private static readonly Lazy<Dictionary<string, Entry>> Ps2 = new(() => Load("TitlesDB_PS2.csv"));
    private static readonly Lazy<Dictionary<string, Entry>> Ps1 = new(() => Load("TitlesDB_PS1.csv"));

    public static Entry? Find(GamePlatform platform, string gameId)
    {
        if (string.IsNullOrEmpty(gameId)) return null;
        var db = platform == GamePlatform.Ps2 ? Ps2.Value : Ps1.Value;
        return db.TryGetValue(gameId, out var entry) ? entry : null;
    }

    private static Dictionary<string, Entry> Load(string file)
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(AppContext.BaseDirectory, "data", file);
        if (!File.Exists(path)) return result;

        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split('|');
            if (parts.Length < 2 || parts[0].Length == 0) continue;
            result.TryAdd(parts[0].Trim(), new Entry(parts[1].Trim(), parts.Length > 2 ? parts[2].Trim() : ""));
        }
        return result;
    }
}
