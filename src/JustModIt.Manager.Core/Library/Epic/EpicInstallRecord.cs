using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;

namespace JustModIt.Manager.Core.Library.Epic;

/// <summary>What the Epic Games Launcher or Legendary recorded about an install.</summary>
/// <param name="GameId">The base game's catalog namespace, which DLC shares and which keys the game.</param>
/// <param name="InstallPath">The folder the launcher installed into, as it recorded it.</param>
/// <param name="LibraryId">The <see cref="LibraryLocation.Id"/> of the source that holds the record.</param>
internal sealed record EpicInstallRecord(string GameId, string InstallPath, string LibraryId) : IInstallRecord
{
    /// <summary>The launcher's id of the installed app, which starts it.</summary>
    public required string AppName { get; init; }

    public string? CatalogItemId { get; init; }

    public string? Name { get; init; }

    public string? BuildId { get; init; }

    public bool IsDlc { get; init; }

    public OperatingSystemKind Platform { get; init; }

    public GameLaunch? Launch { get; init; }

    /// <inheritdoc cref="InstalledGame.FileLists"/>
    public ValueList<string> FileLists { get; init; }

    /// <summary>What the launcher reports doing with the game, such as updating it; null when it reports nothing.</summary>
    public GameInstallState? Activity { get; init; }

    /// <summary>When the launcher last wrote what it records about the game.</summary>
    public DateTimeOffset? ActivityAt { get; init; }

    /// <summary>Tells the system a build is made for by the name Epic gives it.</summary>
    /// <param name="platform">The name a launcher recorded; may be null.</param>
    internal static OperatingSystemKind PlatformOf(string? platform) => platform?.ToUpperInvariant() switch
    {
        "WINDOWS" or "WIN32" => OperatingSystemKind.Windows,
        "MAC" => OperatingSystemKind.MacOS,
        "LINUX" => OperatingSystemKind.Linux,
        _ => OperatingSystemKind.Unknown,
    };

    /// <summary>
    /// Keeps the games among <paramref name="records"/>, each with the files of the DLC installed into its folder and what its
    /// launcher reports doing with it, since that writes the game's folder too.
    /// </summary>
    /// <param name="records">Every record of one source, games and DLC.</param>
    internal static List<EpicInstallRecord> FoldDlc(IReadOnlyList<EpicInstallRecord> records) =>
    [
        .. records.Where(record => !record.IsDlc).Select(game =>
        {
            List<EpicInstallRecord> dlc =
                [.. records.Where(record => record.IsDlc && PathComparison.AreSame(record.InstallPath, game.InstallPath))];
            return game with
            {
                FileLists = [.. game.FileLists, .. dlc.SelectMany(record => record.FileLists)],
                Activity = game.Activity ?? dlc.Select(record => record.Activity).FirstOrDefault(activity => activity is not null),
                ActivityAt = dlc.Select(record => record.ActivityAt).Append(game.ActivityAt).Max(),
            };
        }),
    ];
}
