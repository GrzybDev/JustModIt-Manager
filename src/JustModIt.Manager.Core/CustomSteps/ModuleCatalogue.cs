using JustModIt.Manager.Core.IO;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>A module the app itself offers, which packages name by its id and hash.</summary>
/// <param name="Id">Its id in manifests.</param>
/// <param name="Version">The version of what it holds, then the number of its build.</param>
/// <param name="Sha256">The hash of the unpacked file, in lower-case hex.</param>
/// <param name="Size">The unpacked file's size in bytes.</param>
/// <param name="DownloadSize">What its download takes, in bytes.</param>
public sealed record AppModule(string Id, string Version, string Sha256, long Size, long DownloadSize)
{
    /// <summary>The name of its download, the module packed with Brotli.</summary>
    internal string FileName => $"{Id}-{Version}.wasm.br";
}

/// <summary>
/// The app's own modules, every version ever released, since a package gives its authors' bytes only with the very module
/// it was made with.
/// </summary>
public static class ModuleCatalogue
{
    /// <summary>The id of the module that holds FFmpeg's command line.</summary>
    public const string Ffmpeg = "ffmpeg";

    /// <summary>Every module, the newest version of each first.</summary>
    public static IReadOnlyList<AppModule> All { get; } =
    [
        new(Ffmpeg, "5.1.11-1", "2f27c020ef22a1368b5d6609ae6db32bb7da54ca805f5dd8c4d32d84881960e3", 16_388_743, 3_637_737),
    ];

    /// <summary>The module a package names; null for one this version of the app does not know.</summary>
    /// <param name="id">The module's id.</param>
    /// <param name="sha256">The hash of its file in hex.</param>
    public static AppModule? Find(string id, string sha256) =>
        All.FirstOrDefault(module => module.Id == id && FileHash.Matches(module.Sha256, sha256));

    /// <summary>The newest version of a module, with which new packages are made.</summary>
    /// <param name="id">The module's id.</param>
    public static AppModule Newest(string id) => All.First(module => module.Id == id);
}
