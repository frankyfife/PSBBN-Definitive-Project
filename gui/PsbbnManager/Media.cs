using System.Diagnostics;
using System.IO;

namespace PsbbnManager;

/// <summary>One kind of media PSBBN can hold, and what the user picked for it.</summary>
public sealed class MediaSource : Observable
{
    public string Task { get; }
    public string Name { get; }
    public string Hint { get; }
    private readonly string[] _extensions;
    private readonly bool _recursive;

    public MediaSource(string task, string name, string hint, bool recursive, params string[] extensions)
    {
        Task = task;
        Name = name;
        Hint = hint;
        _recursive = recursive;
        _extensions = extensions;
    }

    /// <summary>A whole folder, used in place.</summary>
    public string? Folder { get; private set; }
    /// <summary>Single files, gathered in a temporary folder.</summary>
    public List<string> Files { get; } = [];
    public int Count { get; private set; }
    public long Bytes { get; private set; }

    public bool HasContent => Count > 0;

    public string Status
    {
        get
        {
            if (Folder == null && Files.Count == 0) return L.T("Nichts ausgewählt", "Nothing selected");
            string what = Count == 1 ? L.T("1 Datei", "1 file") : L.T($"{Count} Dateien", $"{Count} files");
            string where = Folder != null ? Folder : L.T("einzelne Dateien", "single files");
            return Count == 0
                ? L.T($"Keine passenden Dateien in {where}", $"No matching files in {where}")
                : $"{what}  ·  {L.Size(Bytes)}  ·  {where}";
        }
    }

    public bool Accepts(string file) => _extensions.Contains(Path.GetExtension(file).ToLowerInvariant());

    public void SetFolder(string folder)
    {
        Folder = Path.GetFullPath(folder); // also turns / into \, which linking needs
        Files.Clear();
        Recount();
    }

    public void AddFiles(IEnumerable<string> files)
    {
        Folder = null;
        foreach (var f in files.Where(Accepts).Select(Path.GetFullPath))
            if (!Files.Contains(f, StringComparer.OrdinalIgnoreCase)) Files.Add(f);
        Recount();
    }

    public void Clear()
    {
        Folder = null;
        Files.Clear();
        Recount();
    }

    private void Recount()
    {
        IEnumerable<string> all = Files;
        if (Folder != null)
        {
            try
            {
                all = Directory.EnumerateFiles(Folder, "*",
                        _recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                    .Where(f => Accepts(f) && !Path.GetFileName(f).StartsWith('.')).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = []; }
        }

        Count = 0;
        Bytes = 0;
        foreach (var f in all)
        {
            try { Bytes += new FileInfo(f).Length; Count++; }
            catch (IOException) { }
        }
        Raise(nameof(Status));
        Raise(nameof(HasContent));
    }
}

/// <summary>
/// Builds the folder the media installer reads from: one sub-folder per kind (music, movie, photo).
/// A chosen folder is linked in place (no copy); single files are hard-linked or copied.
/// </summary>
public static class MediaStaging
{
    public static string Root => Path.Combine(AppSettings.DataDir, "media");

    public static void Prepare(IEnumerable<MediaSource> sources)
    {
        Directory.CreateDirectory(Root);
        foreach (var source in sources)
        {
            string target = Path.Combine(Root, source.Task);
            Remove(target);

            if (source.Folder != null && source.HasContent)
            {
                MakeJunction(target, source.Folder);
                continue;
            }

            Directory.CreateDirectory(target);
            foreach (var file in source.Files)
            {
                string copy = Path.Combine(target, Path.GetFileName(file));
                if (File.Exists(copy)) continue;
                if (!TryHardLink(copy, file)) File.Copy(file, copy);
            }
        }
    }

    /// <summary>Removes what Prepare created. Linked folders are only unlinked, never emptied.</summary>
    public static void Clean()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var dir in Directory.GetDirectories(Root)) Remove(dir);
    }

    private static void Remove(string path)
    {
        if (!Directory.Exists(path)) return;
        var info = new DirectoryInfo(path);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            Directory.Delete(path, false); // removes the link, not what it points to
            return;
        }
        foreach (var file in info.GetFiles()) file.Delete(); // copies or hard links of the user's files
        foreach (var sub in info.GetDirectories())
        {
            // only folders the installer left behind (its "tmp" work folder)
            if (!sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) sub.Delete(true);
            else sub.Delete();
        }
        info.Delete();
    }

    private static void MakeJunction(string link, string target)
    {
        var info = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", link, target }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(link))
            throw new IOException(L.T($"Der Ordner konnte nicht eingebunden werden: {target}", $"Could not link the folder: {target}"));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);

    private static bool TryHardLink(string newFile, string existingFile) =>
        string.Equals(Path.GetPathRoot(newFile), Path.GetPathRoot(existingFile), StringComparison.OrdinalIgnoreCase)
        && CreateHardLink(newFile, existingFile, IntPtr.Zero);

    /// <summary>C:\Users\me\x → /mnt/c/Users/me/x, the way WSL sees Windows drives.</summary>
    public static string ToLinuxPath(string windowsPath)
    {
        string full = Path.GetFullPath(windowsPath);
        if (full.Length < 3 || full[1] != ':')
            throw new IOException(L.T("Netzwerkpfade werden hier nicht unterstützt.", "Network paths are not supported here."));
        return $"/mnt/{char.ToLowerInvariant(full[0])}{full[2..].Replace('\\', '/')}".TrimEnd('/');
    }
}
