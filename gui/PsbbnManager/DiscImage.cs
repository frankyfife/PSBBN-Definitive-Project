using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PsbbnManager;

public enum DiscSystem { Unknown, Ps1, Ps2 }

public sealed record DiscInfo(DiscSystem System, string? GameId)
{
    public static readonly DiscInfo None = new(DiscSystem.Unknown, null);
}

/// <summary>
/// Reads the boot entry (SYSTEM.CNF) from a PS1/PS2 disc image: plain ISO files with
/// 2048-byte sectors as well as raw BIN files with 2352-byte sectors.
/// </summary>
public static partial class DiscImage
{
    // sector size, offset of the user data inside a sector
    private static readonly (int Size, int Offset)[] Layouts =
    [
        (2048, 0),   // ISO
        (2352, 24),  // BIN, MODE2/2352 (PS1 and PS2 CDs)
        (2352, 16),  // BIN, MODE1/2352
        (2336, 8),   // MODE2/2336
    ];

    [GeneratedRegex(@"BOOT2\s*=\s*cdrom0?:\\*([^;\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Boot2Regex();

    [GeneratedRegex(@"BOOT\s*=\s*cdrom:\\*([^;\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BootRegex();

    public static DiscInfo Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
            return Read(stream);
        }
        catch (IOException) { return DiscInfo.None; }
        catch (UnauthorizedAccessException) { return DiscInfo.None; }
    }

    public static DiscInfo Read(Stream stream)
    {
        foreach (var layout in Layouts)
        {
            var text = ReadSystemCnf(stream, layout.Size, layout.Offset);
            if (text == null) continue;

            var match = Boot2Regex().Match(text);
            if (match.Success) return new DiscInfo(DiscSystem.Ps2, NormalizeId(match.Groups[1].Value));

            match = BootRegex().Match(text);
            if (match.Success) return new DiscInfo(DiscSystem.Ps1, NormalizeId(match.Groups[1].Value));

            return DiscInfo.None;
        }
        return DiscInfo.None;
    }

    /// <summary>
    /// True for DVD images. PS2 DVDs carry a UDF file system next to ISO 9660, PS2 CDs do not,
    /// which is more reliable than guessing from the file size.
    /// </summary>
    public static bool IsDvd(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            for (int sector = 16; sector < 32; sector++)
            {
                var data = ReadSector(stream, sector, 2048, 0);
                if (data == null) break;
                string id = Encoding.ASCII.GetString(data, 1, 5);
                if (id is "NSR02" or "NSR03" or "BEA01") return true;
                if (id != "CD001" && id != "TEA01" && id != "BOOT2") break;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>The sector layout of a raw image, or null when it is not a readable ISO 9660 image.</summary>
    public static (int Size, int Offset)? DetectLayout(Stream stream)
    {
        foreach (var layout in Layouts)
        {
            var pvd = ReadSector(stream, 16, layout.Size, layout.Offset);
            if (IsPrimaryVolumeDescriptor(pvd)) return layout;
        }
        return null;
    }

    private static string NormalizeId(string value)
    {
        value = value.Trim().TrimStart('\\', '/').ToUpperInvariant();
        return value;
    }

    private static bool IsPrimaryVolumeDescriptor(byte[]? sector) =>
        sector != null && sector[0] == 1 &&
        sector[1] == 'C' && sector[2] == 'D' && sector[3] == '0' && sector[4] == '0' && sector[5] == '1';

    private static byte[]? ReadSector(Stream stream, long lba, int sectorSize, int offset)
    {
        long position = lba * sectorSize + offset;
        if (position + 2048 > stream.Length) return null;
        var buffer = new byte[2048];
        stream.Position = position;
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer, read, buffer.Length - read);
            if (n <= 0) return null;
            read += n;
        }
        return buffer;
    }

    private static string? ReadSystemCnf(Stream stream, int sectorSize, int offset)
    {
        var pvd = ReadSector(stream, 16, sectorSize, offset);
        if (!IsPrimaryVolumeDescriptor(pvd)) return null;

        // Root directory record sits at byte 156 of the primary volume descriptor.
        uint rootLba = BitConverter.ToUInt32(pvd!, 156 + 2);
        uint rootSize = BitConverter.ToUInt32(pvd!, 156 + 10);
        int sectors = (int)Math.Min((rootSize + 2047) / 2048, 32);

        for (int s = 0; s < sectors; s++)
        {
            var dir = ReadSector(stream, rootLba + s, sectorSize, offset);
            if (dir == null) break;

            int pos = 0;
            while (pos < 2048)
            {
                int length = dir[pos];
                if (length == 0) break; // the rest of this sector is padding
                if (pos + length > 2048 || length < 34) break;

                int nameLength = dir[pos + 32];
                string name = Encoding.ASCII.GetString(dir, pos + 33, Math.Min(nameLength, length - 33));
                if (name.StartsWith("SYSTEM.CNF", StringComparison.OrdinalIgnoreCase))
                {
                    uint fileLba = BitConverter.ToUInt32(dir, pos + 2);
                    uint fileSize = BitConverter.ToUInt32(dir, pos + 10);
                    var data = ReadSector(stream, fileLba, sectorSize, offset);
                    if (data == null) return "";
                    return Encoding.ASCII.GetString(data, 0, (int)Math.Min(fileSize, 2048));
                }
                pos += length;
            }
        }
        return ""; // a valid disc without SYSTEM.CNF
    }
}
