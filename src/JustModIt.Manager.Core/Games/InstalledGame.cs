using JustModIt.Manager.Core.Collections;

namespace JustModIt.Manager.Core.Games;

/// <summary>A game a store or launcher installed on this machine, as the store's own files describe it.</summary>
public sealed record InstalledGame
{
    public required GameKey Key { get; init; }

    /// <summary>The store's name for the game; its id when the store names none.</summary>
    public required string Name { get; init; }

    /// <summary>The canonical folder of the game.</summary>
    public required string InstallDirectory { get; init; }

    /// <summary>The library the game was found in (<see cref="Library.LibraryLocation.Id"/>).</summary>
    public required string LibraryId { get; init; }

    /// <summary>The store's build of the installed files; text, because GOG build ids exceed 2^53.</summary>
    public string? BuildId { get; init; }

    public GameInstallState State { get; init; }

    public GameStateReason Reason { get; init; }

    /// <summary>When the store last wrote its records of the game, after which changing files waits for a quiet period.</summary>
    public DateTimeOffset? StoreActivityAt { get; init; }

    /// <summary>
    /// When the store last installed or updated the game's files, which a later file was written after; null when its records
    /// do not say, which leaves <see cref="StoreActivityAt"/>.
    /// </summary>
    public DateTimeOffset? StoreUpdatedAt { get; init; }

    /// <summary>The operating system the installed build is made for.</summary>
    public OperatingSystemKind Platform { get; init; }

    /// <summary>
    /// Language tags (<c>pl</c>, <c>pt-BR</c>) that the store's files name for this install, each offered officially, though
    /// usually just the one the game was installed in, so a missing language may still be offered.
    /// </summary>
    public ValueList<string> Languages { get; init; }

    /// <summary>
    /// The installed content parts with their versions, such as Steam's depots with their manifests, which change with an
    /// update, a language switch or added content even when the build stays; empty when the store names none.
    /// </summary>
    public ValueList<string> Content { get; init; }

    /// <summary>
    /// The full paths where the store keeps the lists of the files it installed, whether they are there or not; empty when it
    /// keeps them in the game's folder or nowhere known.
    /// </summary>
    public ValueList<string> FileLists { get; init; }

    /// <summary>How the store or launcher that installed the game starts it; null when the app cannot start it.</summary>
    public GameLaunch? Launch { get; init; }

    /// <summary>
    /// Kept from an earlier scan because the store's records could not be read this time; not trusted for writing.
    /// </summary>
    public bool IsStale { get; init; }

    public bool IsReady => State == GameInstallState.Installed && !IsStale;

    /// <summary>
    /// The state and reason to act on: unknown for a stale record, since one kept from an earlier scan is no ground for
    /// changing anything.
    /// </summary>
    public (GameInstallState State, GameStateReason Reason) TrustedState() =>
        IsStale ? (GameInstallState.Unknown, GameStateReason.UnreadableStoreData) : (State, Reason);

    /// <summary>This game as it is kept while its library is offline, such as on an unplugged drive.</summary>
    public InstalledGame AsOffline() =>
        this with { State = GameInstallState.Offline, Reason = GameStateReason.LibraryOffline, IsStale = false };
}
