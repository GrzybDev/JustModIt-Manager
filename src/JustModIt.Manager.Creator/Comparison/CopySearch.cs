using System.Security.Cryptography;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Creator.Comparison;

/// <summary>
/// Finds the author's files that hold a game file's content under another path, which a package must never carry and
/// which for a new file most likely means the author renamed a game file, as the package can do instead.
/// </summary>
internal sealed class CopySearch
{
    /// <summary>Small files share content by chance (empty configs, placeholder images), and they carry no game assets.</summary>
    public const long MinSize = 1 << 10;

    private readonly GameIndex _game;
    private readonly IReadOnlyList<GameIndex> _others;
    private readonly List<FolderComparer.Candidate> _candidates;

    // The paths of the files that a store's list names without their sizes, by the hash it names them by, so one hash of an
    // author's file looks among all of them.
    private readonly Dictionary<HashAlgorithmName, ILookup<string, string>> _unsized;

    /// <summary>
    /// Picks the author's files worth searching; one of the same size as its game counterpart is left out, as being a
    /// copy of yet another game file of that very size is too unlikely to hash more for.
    /// </summary>
    /// <param name="game">The game listing to search.</param>
    /// <param name="others">The other versions sharing the author's folder.</param>
    /// <param name="candidates">The author's files, as listed.</param>
    public CopySearch(GameIndex game, IReadOnlyList<GameIndex> others, List<FolderComparer.Candidate> candidates)
    {
        _game = game;
        _others = others;
        _unsized = others.Prepend(game).SelectMany(index => index.WithoutSize())
            .SelectMany(file => file.Shipped.Select(content => (content.Algorithm, content.Hash, file.File!.Path)))
            .GroupBy(content => content.Algorithm)
            .ToDictionary(group => group.Key, group => group.ToLookup(content => content.Hash, content => content.Path));
        _candidates =
        [
            .. candidates.Where(candidate => candidate.Game?.Stamp.Size != candidate.Stamp.Size && candidate.Stamp.Size >= MinSize
                && (_unsized.Count > 0 || OtherFilesOfSize(candidate).Any())),
        ];
    }

    /// <summary>What the search hashes, some of it more than once here and in the comparison.</summary>
    public IEnumerable<FileRead> Reads() => _candidates.SelectMany(candidate => OtherFilesOfSize(candidate)
        .SelectMany(other => ContentHashes.ReadsFor(candidate.FullPath, candidate.Stamp.Size, other))
        .Concat(_unsized.Keys.Select(algorithm => new FileRead(candidate.FullPath, candidate.Stamp.Size, algorithm))));

    /// <summary>Finds the copies, and proposes a rename for each new file with exactly one likely game file behind it.</summary>
    /// <param name="files">The author's files, classified.</param>
    /// <param name="missing">Game files the author probably removed.</param>
    /// <param name="hashes">The hashes the comparison already made.</param>
    /// <param name="tracker">Reports the search's progress.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>What was found, by the path of the author's file.</returns>
    public async Task<Dictionary<string, (string CopyOf, string? RenameFrom)>> RunAsync(IReadOnlyList<ComparedFile> files,
        IReadOnlyList<ComparedFile> missing, ContentHashes hashes, FolderComparer.Tracker tracker, CancellationToken cancellationToken)
    {
        var replacedOrRemoved = files.Where(file => file.Difference == FileDifference.Changed).Concat(missing)
            .Select(file => file.Path).ToHashSet(PackagePath.Comparer);
        var keptUnchanged = files.Where(file => file is { Difference: FileDifference.Identical, RepeatsUnlisted: false }).Select(file => file.Path)
            .ToHashSet(PackagePath.Comparer);
        var found = new Dictionary<string, (string CopyOf, string? RenameFrom)>(PackagePath.Comparer);
        var proposals = new List<(string NewPath, string From)>();
        // What another version holds at this very path is that game's own, wherever else its content lies.
        foreach (var candidate in _candidates.Where(candidate => !keptUnchanged.Contains(candidate.Path)))
        {
            tracker.Searching(candidate.Path);
            var matches = await MatchesAsync(candidate, hashes, tracker.Bytes, cancellationToken).ConfigureAwait(false);
            if (matches.Count == 0)
            {
                continue;
            }

            found[candidate.Path] = (Prefer(matches, candidate.Path, replacedOrRemoved)[0], null);
            // A game file that the author's folder keeps unchanged stays where it is, so this is a duplicate. A tie that
            // the preferences cannot break is left alone too: renaming the wrong copy could break the game.
            var sources = Prefer([.. matches.Where(path => !keptUnchanged.Contains(path) && _game.TryGetFile(path, out _))], candidate.Path, replacedOrRemoved);
            if (candidate.Game is null && sources.Count == 1)
            {
                proposals.Add((candidate.Path, sources[0]));
            }
        }

        foreach (var group in proposals.GroupBy(proposal => proposal.From, PackagePath.Comparer))
        {
            var chosen = Narrow(Narrow([.. group], proposal => SameName(proposal.From, proposal.NewPath)),
                proposal => SameFolder(proposal.From, proposal.NewPath))[0];
            found[chosen.NewPath] = found[chosen.NewPath] with { RenameFrom = chosen.From };
        }

        return found;
    }

    private async Task<List<string>> MatchesAsync(FolderComparer.Candidate candidate, ContentHashes hashes, IProgress<long> bytes,
        CancellationToken cancellationToken)
    {
        var matches = new List<string>();
        foreach (var other in OtherFilesOfSize(candidate))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await hashes.HoldsAsync(candidate.FullPath, candidate.Stamp.Size, other, bytes, cancellationToken).ConfigureAwait(false) == true)
            {
                matches.Add(_game.Spell(other.File!.Path));
            }
        }

        foreach (var (algorithm, paths) in _unsized)
        {
            if (await hashes.TryHashAsync(new FileRead(candidate.FullPath, candidate.Stamp.Size, algorithm), bytes, cancellationToken).ConfigureAwait(false) is { } hash)
            {
                matches.AddRange(paths[hash].Where(path => !IsSame(path, candidate.Path)).Select(_game.Spell));
            }
        }

        return [.. matches.Distinct(PackagePath.Comparer)];
    }

    // Same name, then same folder, then a game file the author replaced or removed.
    private static List<string> Prefer(List<string> matches, string newPath, HashSet<string> replacedOrRemoved) =>
        Narrow(Narrow(Narrow(matches, path => SameName(path, newPath)), path => SameFolder(path, newPath)),
            replacedOrRemoved.Contains);

    private static List<T> Narrow<T>(List<T> items, Func<T, bool> preference)
    {
        var preferred = items.Where(preference).ToList();
        return preferred.Count > 0 ? preferred : items;
    }

    private static bool IsSame(string first, string second) => PackagePath.Comparer.Equals(first, second);

    private IEnumerable<Counterpart> OtherFilesOfSize(FolderComparer.Candidate candidate) =>
        _others.Prepend(_game).SelectMany(index => index.WithSize(candidate.Stamp.Size)).Where(other => !IsSame(other.File!.Path, candidate.Path));

    private static bool SameName(string first, string second) => IsSame(GameIndex.NameOf(first), GameIndex.NameOf(second));

    private static bool SameFolder(string first, string second) =>
        IsSame(GameIndex.DirectoryOf(first), GameIndex.DirectoryOf(second));
}
