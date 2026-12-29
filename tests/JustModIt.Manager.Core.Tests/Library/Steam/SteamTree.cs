using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Library.Steam;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace JustModIt.Manager.Core.Tests.Library.Steam;

/// <summary>A Steam installation in memory: a root with its registry values, libraries, manifests and downloads.</summary>
internal sealed class SteamTree
{
    public const string SteamKey = @"Software\Valve\Steam";

    public static readonly DateTimeOffset WrittenAt = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>An app info cache of invented apps, which <see cref="SteamAppInfoTests"/> describes.</summary>
    public static readonly byte[] AppInfo = File.ReadAllBytes(Path.Join(AppContext.BaseDirectory, "Library", "Steam", "Fixtures", "appinfo.vdf"));

    private readonly List<(string Path, bool? Mounted)> _listed = [];

    /// <summary>Creates a Steam root with its <c>steamapps</c> folder.</summary>
    /// <param name="root">
    /// The root folder; when null, <c>C:\Steam</c> on Windows and the native client's folder in the Linux home elsewhere.
    /// </param>
    /// <param name="registered">Whether the user's registry names the root, as Steam itself does on Windows.</param>
    public SteamTree(string? root = null, bool registered = true)
    {
        Root = root ?? (OperatingSystem.IsWindows()
            ? @"C:\Steam"
            : Path.Join(TestEnvironments.Linux.HomeDirectory, ".local", "share", "Steam"));
        RootId = Root;
        Files.AddDirectory(Path.Join(Root, "steamapps"));
        if (registered && OperatingSystem.IsWindows())
        {
            // Steam writes the path in lower case with forward slashes, and the provider reports the root as written.
            var steamPath = Root.Replace('\\', '/').ToLowerInvariant();
            Registry.SetText(RegistryHive.CurrentUser, RegistryView.Default, SteamKey, "SteamPath", steamPath);
            RootId = PathComparison.Normalize(steamPath);
        }
    }

    public string Root { get; }

    /// <summary>The root as the provider reports it.</summary>
    public string RootId { get; }

    public InMemoryFileSystem Files { get; } = new();

    public InMemoryRegistry Registry { get; } = new();

    /// <summary>The provider's clock, a day after the manifests were written.</summary>
    public FakeTimeProvider Time { get; } = new(WrittenAt.AddDays(1));

    /// <summary>Creates a Steam provider over this installation.</summary>
    /// <param name="environment">The system the provider runs on; <see cref="TestEnvironments.Host"/> when null.</param>
    /// <param name="files">What the provider reads through, such as a wrapper around <see cref="Files"/>; <see cref="Files"/> when null.</param>
    /// <param name="time">The provider's clock; <see cref="Time"/> when null.</param>
    public SteamLibraryProvider CreateProvider(LibraryEnvironment? environment = null, IFileSystem? files = null, TimeProvider? time = null) =>
        new(files ?? Files, Registry, environment ?? TestEnvironments.Host, time ?? Time, NullLogger<SteamLibraryProvider>.Instance);

    public Task<StoreScan> ScanAsync(params string[] manualFolders) =>
        CreateProvider().ScanAsync(new LibraryScanContext([.. manualFolders]), TestContext.Current.CancellationToken);

    /// <summary>Adds a library to the root's lists (both copies), creates its <c>steamapps</c> folder and returns its path.</summary>
    /// <param name="path">The library's folder as the lists name it.</param>
    /// <param name="mounted">The lists' <c>mounted</c> flag; left out when null.</param>
    /// <param name="create">Whether to create the <c>steamapps</c> folder.</param>
    public string AddLibrary(string path, bool? mounted = null, bool create = true)
    {
        if (create)
        {
            Files.AddDirectory(Path.Join(path, "steamapps"));
        }

        _listed.Add((path, mounted));
        WriteLibraryLists();
        return path;
    }

    /// <summary>Writes an app's manifest, creates its game folder and returns the manifest's path.</summary>
    /// <param name="appId">The Steam app id.</param>
    /// <param name="name">The app's name, also its folder unless <paramref name="installDir"/> is given.</param>
    /// <param name="stateFlags">The manifest's <c>StateFlags</c>; 4 is fully installed.</param>
    /// <param name="library">The library holding the app; the root when null.</param>
    /// <param name="installDir">The folder under <c>steamapps\common</c>; <paramref name="name"/> when null.</param>
    /// <param name="createFolder">Whether to create the game folder.</param>
    /// <param name="extra">More manifest lines, written as given.</param>
    /// <param name="writtenAt">When the manifest was written; <see cref="WrittenAt"/> when null.</param>
    /// <param name="sizeOnDisk">The manifest's <c>SizeOnDisk</c> in bytes.</param>
    /// <param name="buildId">The manifest's <c>buildid</c>.</param>
    public string AddApp(uint appId, string name, ulong stateFlags = 4, string? library = null, string? installDir = null,
        bool createFolder = true, string extra = "", DateTimeOffset? writtenAt = null, ulong sizeOnDisk = 1000, string buildId = "100")
    {
        library ??= Root;
        installDir ??= name;
        var id = appId.ToString(CultureInfo.InvariantCulture);
        var manifest = $$"""
            "AppState"
            {
            	"appid"		"{{id}}"
            	"Universe"		"1"
            	"name"		"{{name}}"
            	"StateFlags"		"{{stateFlags}}"
            	"installdir"		"{{installDir}}"
            	"SizeOnDisk"		"{{sizeOnDisk}}"
            	"buildid"		"{{buildId}}"
            	{{extra}}
            }
            """;
        var path = Files.AddFile(ManifestPath(appId, library), manifest, writtenAt ?? WrittenAt);
        if (createFolder)
        {
            Files.AddDirectory(Path.Join(library, "steamapps", "common", installDir));
        }

        return path;
    }

    public string ManifestPath(uint appId, string? library = null) =>
        Path.Join(library ?? Root, "steamapps", $"appmanifest_{appId.ToString(CultureInfo.InvariantCulture)}.acf");

    public string GameFolder(string installDir, string? library = null) => Path.Join(library ?? Root, "steamapps", "common", installDir);

    /// <summary>Creates the app's folder under <c>steamapps\downloading</c>, as Steam does while it downloads.</summary>
    /// <param name="appId">The app being downloaded.</param>
    /// <param name="changedAt">When Steam last changed the download; long before <see cref="Time"/> unless given.</param>
    public void AddDownload(uint appId, DateTimeOffset? changedAt = null) =>
        Files.AddDirectory(Path.Join(Root, "steamapps", "downloading", appId.ToString(CultureInfo.InvariantCulture)),
            lastWriteTimeUtc: changedAt ?? WrittenAt);

    /// <summary>Writes the root's app info cache, <see cref="AppInfo"/> unless given.</summary>
    /// <param name="content">The cache's bytes.</param>
    public void AddAppInfo(byte[]? content = null) => Files.AddFile(Path.Join(Root, "appcache", "appinfo.vdf"), content ?? AppInfo);

    /// <summary>Writes one of the files that clients since November 2026 split the app info cache into.</summary>
    /// <param name="name">The file's name.</param>
    /// <param name="content">The file's bytes, as <see cref="SplitAppInfo"/> gives them.</param>
    public void AddSplitAppInfo(string name, byte[] content) => Files.AddFile(Path.Join(Root, "appcache", "appinfo", name), content);

    /// <summary>Lays apps of <see cref="AppInfo"/> out as one of the files of a split cache.</summary>
    /// <param name="appIds">The apps the file holds.</param>
    public static byte[] SplitAppInfo(params uint[] appIds)
    {
        const int TextInfoSize = 4 + 4 + 8 + 20 + 4;
        var keysAt = (int)BinaryPrimitives.ReadInt64LittleEndian(AppInfo.AsSpan(8));
        var index = new List<byte>();
        var data = new List<byte>();
        for (var at = 16; Number(at) != 0; at += 8 + (int)Number(at + 4))
        {
            var app = AppInfo.AsSpan(at + 8 + TextInfoSize, (int)Number(at + 4) - TextInfoSize);
            if (appIds.Contains(Number(at)))
            {
                // Steam's summaries differ in length by the content an app adds and the countries it names.
                var summary = new byte[64 + (Number(at) / 1000)];
                index.AddRange([.. Numbers(Number(at), (uint)data.Count, (uint)app.Length, (uint)summary.Length), .. summary]);
                data.AddRange(app);
            }
        }

        var keys = AppInfo[(keysAt + 4)..];
        return
        [
            .. Numbers(0x0756442A, 1, 0, 256, (uint)appIds.Length, (uint)index.Count, Number(keysAt), (uint)keys.Length, (uint)data.Count, 0, 0),
            .. index, .. keys, .. data,
        ];

        static uint Number(int at) => BinaryPrimitives.ReadUInt32LittleEndian(AppInfo.AsSpan(at));
        static IEnumerable<byte> Numbers(params uint[] numbers) => numbers.SelectMany(BitConverter.GetBytes);
    }

    public void SetUpdating(uint appId) =>
        Registry.SetValue(RegistryHive.CurrentUser, RegistryView.Default, $@"{SteamKey}\Apps\{appId}", "Updating", RegistryValue.FromDWord(1));

    private void WriteLibraryLists()
    {
        var builder = new StringBuilder("\"libraryfolders\"\n{\n");
        builder.Append(CultureInfo.InvariantCulture, $"\t\"0\"\n\t{{\n\t\t\"path\"\t\t\"{TestPaths.Escaped(Root)}\"\n\t}}\n");
        for (var i = 0; i < _listed.Count; i++)
        {
            var (path, mounted) = _listed[i];
            builder.Append(CultureInfo.InvariantCulture, $"\t\"{i + 1}\"\n\t{{\n\t\t\"path\"\t\t\"{TestPaths.Escaped(path)}\"\n");
            if (mounted is { } isMounted)
            {
                builder.Append(CultureInfo.InvariantCulture, $"\t\t\"mounted\"\t\t\"{(isMounted ? 1 : 0)}\"\n");
            }

            builder.Append("\t}\n");
        }

        var text = builder.Append("}\n").ToString();
        Files.AddFile(Path.Join(Root, "steamapps", "libraryfolders.vdf"), text);
        Files.AddFile(Path.Join(Root, "config", "libraryfolders.vdf"), text);
    }
}
