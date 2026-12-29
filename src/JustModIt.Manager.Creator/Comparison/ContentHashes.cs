using System.Collections.Concurrent;
using System.Security.Cryptography;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Creator.Comparison;

/// <summary>A file with the hash to make of it.</summary>
/// <param name="FullPath">The file, read with writers locked out.</param>
/// <param name="Size">The file's size as listed.</param>
/// <param name="Algorithm">The hash's algorithm.</param>
internal readonly record struct FileRead(string FullPath, long Size, HashAlgorithmName Algorithm);

/// <summary>Hashes of files, each made at most once per comparer however many lookups need it.</summary>
/// <param name="fileSystem">Opens the files.</param>
internal sealed class ContentHashes(IFileSystem fileSystem)
{
    // Null marks a file that could not be read. Concurrent, since a stopped comparison that a drive holds up ends on its own
    // while the next one runs.
    private readonly ConcurrentDictionary<FileRead, string?> _hashes = new();

    /// <summary>What <see cref="HoldsAsync"/> hashes for a file; nothing when the sizes already tell the two apart.</summary>
    /// <param name="fullPath">The file.</param>
    /// <param name="size">The file's size as listed.</param>
    /// <param name="other">The game's file it is set against.</param>
    public static IReadOnlyList<FileRead> ReadsFor(string fullPath, long size, Counterpart other) =>
        !other.MayHold(size) ? []
        : other.Shipped.Count > 0 ? [new FileRead(fullPath, size, other.Shipped[0].Algorithm)]
        : [new FileRead(fullPath, size, HashAlgorithmName.SHA256), new FileRead(other.File!.FullPath, size, HashAlgorithmName.SHA256)];

    /// <summary>The bytes that hashing files would still read, each counted once, without those already asked for.</summary>
    /// <param name="files">The files.</param>
    public long BytesToRead(IEnumerable<FileRead> files) => files.Distinct().Where(file => !_hashes.ContainsKey(file)).Sum(file => file.Size);

    /// <summary>Whether a file holds the content of a game's file: of what the store ships, where that is known, without reading the game's.</summary>
    /// <param name="fullPath">The file.</param>
    /// <param name="size">The file's size as listed.</param>
    /// <param name="other">The game's file it is set against.</param>
    /// <param name="progress">Receives the bytes hashed; null for none.</param>
    /// <param name="cancellationToken">Cancels the hashing.</param>
    /// <returns>Null when a file to hash is locked or unreadable.</returns>
    public async Task<bool?> HoldsAsync(string fullPath, long size, Counterpart other, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        List<string> hashes = [];
        foreach (var file in ReadsFor(fullPath, size, other))
        {
            if (await TryHashAsync(file, progress, cancellationToken).ConfigureAwait(false) is not { } hash)
            {
                return null;
            }

            hashes.Add(hash);
        }

        return hashes switch
        {
            [var held] => other.Shipped.Any(content => FileHash.Matches(held, content.Hash)),
            [var held, var theirs] => FileHash.Matches(held, theirs),
            _ => false,
        };
    }

    /// <summary>The file's hash, made only the first time it is asked for.</summary>
    /// <param name="file">The file; its size counts as done when it cannot be read.</param>
    /// <param name="progress">Receives the bytes hashed, including the rest of an unreadable file, so the progress reaches its end.</param>
    /// <param name="cancellationToken">Cancels the hashing.</param>
    /// <returns>Null for a file that is locked or unreadable.</returns>
    public async Task<string?> TryHashAsync(FileRead file, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (_hashes.TryGetValue(file, out var known))
        {
            return known;
        }

        long done = 0;
        var counting = new Core.InlineProgress<long>(bytes =>
        {
            done += bytes;
            progress?.Report(bytes);
        });
        try
        {
            // Writers are locked out, so the content cannot change halfway through.
            var stream = fileSystem.OpenRead(file.FullPath, FileShare.Read);
            await using (stream.ConfigureAwait(false))
            {
                return _hashes[file] = await FileHash.ComputeAsync(stream, file.Algorithm, counting, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _hashes[file] = null;
            progress?.Report(Math.Max(file.Size - done, 0));
            return null;
        }
    }
}
