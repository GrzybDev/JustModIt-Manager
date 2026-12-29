using System.Collections.Frozen;
using System.Security.Cryptography;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Creator.Projects;

namespace JustModIt.Manager.Creator.Comparison;

/// <summary>How many of an author's files differ, by size and time alone, from what an earlier look at the folder listed.</summary>
/// <param name="Changed">Files listed then whose size or time differs now.</param>
/// <param name="Added">Files that were not listed then.</param>
/// <param name="Removed">Files listed then that are gone.</param>
public readonly record struct FileChanges(int Changed, int Added, int Removed)
{
    // Hidden files are the author's too, and Linux counts every dot name as hidden, such as a loader's .doorstop_version.
    private static readonly EnumerationOptions AuthorFiles = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    // What git and the file managers of Windows and of KDE keep in a folder, which no game reads.
    private static readonly FrozenSet<string> LeftOut =
        FrozenSet.Create(StringComparer.OrdinalIgnoreCase, ".git", "Thumbs.db", "desktop.ini", ".directory");

    public int Count => Changed + Added + Removed;

    /// <summary>Lists an author's folder off the calling thread and sets its files against their stamps; no file is opened.</summary>
    /// <param name="folder">The author's folder.</param>
    /// <param name="files">The stamps listed before, by path inside the folder.</param>
    /// <param name="skipped">Folders within it that hold other parts' files.</param>
    /// <param name="access">Gives up on opening the folder when its drive does not answer.</param>
    /// <param name="fileSystem">Lists the folder.</param>
    /// <param name="cancellationToken">Stops the listing, or the wait for one that a drive holds up.</param>
    /// <returns>The changes; null when the folder is not there, cannot be listed or its drive does not answer.</returns>
    public static async Task<FileChanges?> CheckAsync(string folder, IReadOnlyDictionary<string, FileStamp> files, IReadOnlyList<string> skipped,
        LibraryAccess access, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(async () =>
            {
                if (!await FolderExistsAsync(access, fileSystem, folder, cancellationToken).ConfigureAwait(false))
                {
                    return (FileChanges?)null;
                }

                int changed = 0, added = 0, listed = 0;
                foreach (var entry in List(fileSystem, folder, skipped, cancellationToken))
                {
                    if (!files.TryGetValue(PackagePath.FromFullPath(folder, entry.FullPath), out var stamp))
                    {
                        added++;
                        continue;
                    }

                    listed++;
                    if (!stamp.Matches(entry))
                    {
                        changed++;
                    }
                }

                return new FileChanges(changed, added, files.Count - listed);
            }, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// What changed in an author's folder since a build read it, as a comparison found the folder. A file whose stamp alone
    /// changed is read only when the build holds its hash and its size is the same, and it counts as changed unless its bytes are.
    /// </summary>
    /// <param name="comparison">The folder as compared now.</param>
    /// <param name="built">The folder as the build read it.</param>
    /// <param name="fileSystem">Reads the files; null for the real file system.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public static Task<BuildChanges> SinceAsync(FolderComparison comparison, FolderBuild built, IFileSystem? fileSystem,
        CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var hashes = new ContentHashes(fileSystem ?? PhysicalFileSystem.Instance);
        var before = new Dictionary<string, BuiltFile>(built.Files);
        List<ComparedFile> changed = [];
        Dictionary<string, BuiltFile> restamped = [];
        foreach (var file in comparison.Files.Where(file => file.Author is not null))
        {
            var stamp = file.Author!.Value;
            if (!before.Remove(file.AuthorPath!, out var read) || read.Size != stamp.Size)
            {
                changed.Add(file);
            }
            else if (read.LastWriteTime != stamp.LastWriteTime)
            {
                // Only the files the build carried have a hash; any other under a new stamp counts as changed.
                if (read.Sha256 is { } hash
                    && await hashes.TryHashAsync(new FileRead(comparison.AuthorFullPath(file.AuthorPath!), stamp.Size, HashAlgorithmName.SHA256), null, cancellationToken).ConfigureAwait(false) is { } now
                    && FileHash.Matches(now, hash))
                {
                    restamped[file.AuthorPath!] = read with { LastWriteTime = stamp.LastWriteTime };
                }
                else
                {
                    changed.Add(file);
                }
            }
        }

        return new BuildChanges(changed, before.Count, restamped);
    }, cancellationToken);

    /// <summary>
    /// Whether a folder is there, the only read of a folder given a time limit, since a large listing may well outlast one.
    /// </summary>
    /// <param name="access">Gives up on the folder when its drive does not answer.</param>
    /// <param name="fileSystem">Looks the folder up.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="cancellationToken">Stops the wait for a drive that does not answer.</param>
    /// <exception cref="TimeoutException">The folder's drive does not answer.</exception>
    internal static Task<bool> FolderExistsAsync(LibraryAccess access, IFileSystem fileSystem, string folder, CancellationToken cancellationToken) =>
        // A folder of a project made on another system, such as D:\… on Linux, is not here, though .NET would look for it in
        // the current folder.
        Path.IsPathFullyQualified(folder)
            ? access.ReadAsync(folder, _ => Task.FromResult(fileSystem.DirectoryExists(folder)), cancellationToken)
            : Task.FromResult(false);

    /// <summary>
    /// The files of an author's folder, without links, the folders of other parts and what git and file managers keep there.
    /// </summary>
    /// <param name="fileSystem">Lists the folder.</param>
    /// <param name="folder">The author's folder.</param>
    /// <param name="skipped">Folders within it that hold other parts' files.</param>
    /// <param name="cancellationToken">Stops the listing between files.</param>
    internal static IEnumerable<FileEntry> List(IFileSystem fileSystem, string folder, IReadOnlyList<string> skipped, CancellationToken cancellationToken)
    {
        var left = skipped.Select(fileSystem.GetCanonicalPath).ToList();
        // Walked here, not by the listing's recursion, so a .git folder and its thousands of objects are never listed.
        var folders = new Queue<string>([folder]);
        while (folders.TryDequeue(out var current))
        {
            foreach (var entry in fileSystem.Enumerate(current, "*", AuthorFiles))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsLink || LeftOut.Contains(entry.Name))
                {
                    continue;
                }

                if (!entry.IsDirectory)
                {
                    yield return entry;
                }
                else if (!left.Exists(skip => PathComparison.IsWithin(skip, entry.FullPath)))
                {
                    folders.Enqueue(entry.FullPath);
                }
            }
        }
    }
}

/// <summary>What changed in an author's folder since a build read it.</summary>
/// <param name="Changed">The compared files added or changed since.</param>
/// <param name="Removed">How many files the build read are gone.</param>
/// <param name="Restamped">The files whose bytes are still those the build read under a new stamp, with that stamp, for the record.</param>
public sealed record BuildChanges(IReadOnlyList<ComparedFile> Changed, int Removed, IReadOnlyDictionary<string, BuiltFile> Restamped)
{
    public int Count => Changed.Count + Removed;
}
