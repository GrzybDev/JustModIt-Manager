using System.Text;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Core.Library.Steam;

/// <summary>
/// Reads the systems that Steam's app info cache names for apps and their depots, each app's data as binary KeyValues whose
/// keys index a string table: from the 256 files that clients since November 2026 split the cache into
/// (<c>appcache/appinfo/appinfo_00.vdf</c> to <c>appinfo_ff.vdf</c>) or the one file before (<c>appcache/appinfo.vdf</c>).
/// </summary>
internal static class SteamAppInfo
{
    private const uint Magic = 0x07564429;

    private const uint SplitMagic = 0x0756442A;

    private const int Sha1Size = 20;

    // Info state, last change, PICS token, SHA-1 of the text info, change number, SHA-1 of the binary info.
    private const int EntryHeaderSize = 4 + 4 + 8 + Sha1Size + 4 + Sha1Size;

    private const string OsList = "oslist";

    /// <summary>Gives the cache's files that tell of the given apps, each with its apps.</summary>
    /// <param name="fileSystem">Tells whether the client splits the cache.</param>
    /// <param name="root">Steam's folder.</param>
    /// <param name="appIds">The apps to read.</param>
    public static IEnumerable<(string File, IReadOnlySet<uint> AppIds)> FilesOf(IFileSystem fileSystem, string root, IReadOnlySet<uint> appIds)
    {
        var cache = Path.Join(root, SteamPaths.AppCache);
        var split = Path.Join(cache, SteamPaths.SplitAppInfo);
        // Something may leave an empty appinfo.vdf behind, so the folder decides.
        return fileSystem.DirectoryExists(split)
            ? appIds.GroupBy(FileIndexOf).Select(apps => (Path.Join(split, $"appinfo_{apps.Key:x2}.vdf"), (IReadOnlySet<uint>)apps.ToHashSet()))
            : [(Path.Join(cache, SteamPaths.AppInfoFile), appIds)];
    }

    /// <summary>Reads what one of the cache's files names for the given apps, skipping every other app.</summary>
    /// <param name="stream">The file, readable and seekable; it stays open.</param>
    /// <param name="appIds">The apps to read; an app the file lacks is left out of the result.</param>
    /// <exception cref="InvalidDataException">The cache has another layout or is damaged.</exception>
    public static Dictionary<uint, SteamAppSystems> Read(Stream stream, IReadOnlySet<uint> appIds)
    {
        try
        {
            // The entries are read a few bytes at a time and mostly skipped, so a buffer saves a system call per field. It
            // is not disposed, since that would close the caller's stream.
            return ReadEntries(new BufferedStream(stream, 1 << 16), appIds);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("Steam's app info cache ends early.", exception);
        }
    }

    private static Dictionary<uint, SteamAppSystems> ReadEntries(Stream stream, IReadOnlySet<uint> appIds)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var magic = reader.ReadUInt32();
        if (magic == SplitMagic)
        {
            return ReadSplit(reader.ReadBytes((int)Math.Min(stream.Length, int.MaxValue)), appIds);
        }

        if (magic != Magic)
        {
            throw new InvalidDataException("Steam's app info cache is in a layout this app does not read.");
        }

        reader.ReadUInt32();
        var tableOffset = reader.ReadInt64();
        var entries = stream.Position;
        if (tableOffset < entries || tableOffset > stream.Length)
        {
            throw new InvalidDataException("Steam's app info cache names a string table outside the file.");
        }

        stream.Position = tableOffset;
        var keys = ReadKeys(reader.ReadUInt32(), reader.ReadBytes((int)Math.Min(stream.Length - tableOffset, int.MaxValue)));
        stream.Position = entries;
        var found = new Dictionary<uint, SteamAppSystems>();
        for (var appId = reader.ReadUInt32(); appId != 0; appId = reader.ReadUInt32())
        {
            var size = reader.ReadUInt32();
            if (size < EntryHeaderSize || size > tableOffset - stream.Position)
            {
                throw new InvalidDataException($"The entry of app {appId} in Steam's app info cache runs past the entries.");
            }

            if (appIds.Contains(appId))
            {
                stream.Seek(EntryHeaderSize, SeekOrigin.Current);
                found[appId] = ReadSystems(reader.ReadBytes((int)size - EntryHeaderSize), keys);
            }
            else
            {
                stream.Seek(size, SeekOrigin.Current);
            }
        }

        return found;
    }

    // A header, an index of the apps, the string table and the apps' data, which the index tells the places of.
    private static Dictionary<uint, SteamAppSystems> ReadSplit(ReadOnlySpan<byte> file, IReadOnlySet<uint> appIds)
    {
        var reader = new ByteReader(file);
        // The universe, which of the files this is and how many there are.
        reader.Take(4 + 4 + 4);
        var count = reader.ReadUInt32();
        var indexSize = reader.ReadUInt32();
        var keyCount = reader.ReadUInt32();
        var keysSize = reader.ReadUInt32();
        var dataSize = reader.ReadUInt32();
        // Checksums of the index with the string table, and of the header.
        reader.Take(4 + 4);
        var index = new ByteReader(reader.Take(indexSize));
        var keys = ReadKeys(keyCount, reader.Take(keysSize));
        var data = reader.Take(dataSize);
        var found = new Dictionary<uint, SteamAppSystems>();
        for (var i = 0u; i < count; i++)
        {
            var appId = index.ReadUInt32();
            var offset = index.ReadUInt32();
            var size = index.ReadUInt32();
            // A summary of the app, whose length differs.
            index.Take(index.ReadUInt32());
            if (appIds.Contains(appId))
            {
                var app = new ByteReader(data);
                app.Take(offset);
                app = new ByteReader(app.Take(size));
                app.Take(Sha1Size);
                found[appId] = ReadSystems(app.Take(size - Sha1Size), keys);
            }
        }

        return found;
    }

    // Steam puts an app into the file that the low byte of MurmurHash3's finalizer of its id names.
    private static uint FileIndexOf(uint appId)
    {
        appId = (appId ^ (appId >> 16)) * 0x85EBCA6B;
        appId = (appId ^ (appId >> 13)) * 0xC2B2AE35;
        return (appId ^ (appId >> 16)) & 0xFF;
    }

    private static string[] ReadKeys(uint count, ReadOnlySpan<byte> table)
    {
        var reader = new ByteReader(table);
        // Every key takes at least its terminator, so a count beyond the table's bytes fails before the array would run out.
        var keys = new string[Math.Min(count, (uint)table.Length)];
        for (var i = 0; i < count; i++)
        {
            keys[i] = Encoding.UTF8.GetString(reader.TakeText());
        }

        return keys;
    }

    // Keeps appinfo/common/oslist and appinfo/depots/<depot>/config/oslist, walking the objects with a stack of their keys.
    private static SteamAppSystems ReadSystems(ReadOnlySpan<byte> data, string[] keys)
    {
        string? common = null;
        var depots = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = new List<string>();
        var reader = new BinaryKeyValues(data, keys);
        while (reader.Read())
        {
            switch (reader.Kind)
            {
                case BinaryKeyValueKind.Object:
                    path.Add(reader.Key);
                    break;
                case BinaryKeyValueKind.End:
                    path.RemoveAt(path.Count - 1);
                    break;
                case BinaryKeyValueKind.Text when reader.Key == OsList && path is ["appinfo", "common"]:
                    common = Encoding.UTF8.GetString(reader.Text);
                    break;
                case BinaryKeyValueKind.Text when reader.Key == OsList && path is ["appinfo", "depots", var depot, "config"]:
                    depots[depot] = Encoding.UTF8.GetString(reader.Text);
                    break;
            }
        }

        return new SteamAppSystems(common, depots);
    }
}

/// <summary>The systems that Steam's app info cache names for one app.</summary>
/// <param name="CommonOsList">The app's own list, such as <c>windows,linux</c>; null when it names none.</param>
/// <param name="DepotOsLists">The lists of the depots that name one, by depot id.</param>
internal sealed record SteamAppSystems(string? CommonOsList, IReadOnlyDictionary<string, string> DepotOsLists)
{
    /// <summary>
    /// Tells the system of the build whose depots are installed: a depot made for one system decides, Windows first,
    /// since Steam downloads a game's Windows depots exactly when it runs the game through Proton; otherwise the app's own
    /// list, where Linux wins, and without one Windows, as Steam takes it.
    /// </summary>
    /// <param name="installedDepots">The installed depots as the app manifest names them, <c>depot@manifest</c>.</param>
    public OperatingSystemKind BuildOf(IEnumerable<string> installedDepots)
    {
        var depots = installedDepots.Select(depot => DepotOsLists.GetValueOrDefault(depot.Split('@')[0])).OfType<string>()
            .Select(Systems).ToList();
        if (depots.Any(systems => systems is { Windows: true, Linux: false }))
        {
            return OperatingSystemKind.Windows;
        }

        if (depots.Any(systems => systems is { Windows: false, Linux: true }))
        {
            return OperatingSystemKind.Linux;
        }

        return Systems(CommonOsList) switch
        {
            { Linux: true } => OperatingSystemKind.Linux,
            { Windows: true } => OperatingSystemKind.Windows,
            _ => string.IsNullOrWhiteSpace(CommonOsList) ? OperatingSystemKind.Windows : OperatingSystemKind.Unknown,
        };
    }

    private static (bool Windows, bool Linux) Systems(string? osList)
    {
        var names = osList?.Split(',', StringSplitOptions.TrimEntries) ?? [];
        return (names.Contains("windows", StringComparer.OrdinalIgnoreCase), names.Contains("linux", StringComparer.OrdinalIgnoreCase));
    }
}
