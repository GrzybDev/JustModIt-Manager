using System.Security.Cryptography;
using JustModIt.Manager.Core.Downloads;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>
/// The files that custom steps made, each named after its SHA-256, which tells all that its module and originals could, so an
/// update, a repair, a test install and another store's copy of the game take a file from here instead of making it again.
/// </summary>
/// <param name="directory">The custom steps' folder, <see cref="AppDataLocations.CustomStepsDirectory"/>.</param>
/// <param name="time">Tells when a file was last used.</param>
/// <param name="maxBytes">The most bytes that pruning leaves.</param>
public sealed class StepResults(string directory, TimeProvider time, long maxBytes = StepResults.MaxBytes)
{
    public const long MaxBytes = 5L << 30;

    private readonly string _directory = Path.Combine(directory, "results");

    /// <summary>The custom steps' folder.</summary>
    public string Root => directory;

    /// <summary>Whether a file of this length and name is kept; its bytes are checked where they are used.</summary>
    /// <param name="content">The file's content, with a lower-case hash.</param>
    public bool Has(FileContent content) => new FileInfo(PathOf(content.Sha256)) is { Exists: true } file && file.Length == content.Size;

    /// <summary>Whether a file is kept with the very bytes it should have; one that lost them is deleted.</summary>
    /// <param name="content">The file's content, with a lower-case hash.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public async Task<bool> HasWholeAsync(FileContent content, CancellationToken cancellationToken)
    {
        if (!Has(content))
        {
            return false;
        }

        if (FileHash.Matches(await FileHash.ComputeAsync(PathOf(content.Sha256), HashAlgorithmName.SHA256, null, cancellationToken)
            .ConfigureAwait(false), content.Sha256))
        {
            return true;
        }

        Remove(content.Sha256);
        return false;
    }

    /// <summary>Opens a kept file for reading, which counts as its use.</summary>
    /// <param name="sha256">The file's hash in lower-case hex.</param>
    /// <exception cref="FileNotFoundException">The file is not kept any more.</exception>
    public Stream OpenRead(string sha256)
    {
        var path = PathOf(sha256);
        Stamp(path);
        return FileOperations.OpenRead(path);
    }

    /// <summary>Moves a finished file in, once its bytes are those it should have and no program's.</summary>
    /// <param name="path">The file, on the same drive; one that is refused or kept already stays there.</param>
    /// <param name="content">What it should hold, with a lower-case hash.</param>
    /// <param name="cancellationToken">Stops before the file is moved.</param>
    /// <returns>
    /// Null once the file is kept; <see cref="StepProblem.ResultDiffers"/> for other bytes, <see cref="StepProblem.ModuleFailed"/>
    /// for a file that starts like a program.
    /// </returns>
    public async Task<StepProblem?> AddAsync(string path, FileContent content, CancellationToken cancellationToken)
    {
        // Writing is what lets the file be flushed on Windows.
        var stream = await TransientFileRetry.RunAsync(() => Task.FromResult(new FileStream(path, FileMode.Open, FileAccess.ReadWrite,
            FileShare.Read, bufferSize: 0, FileOptions.Asynchronous | FileOptions.SequentialScan)), time, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var start = new byte[ProgramNames.StartLength];
            var read = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            if (ProgramNames.StartsLikeProgram(start.AsSpan(0, read)))
            {
                return StepProblem.ModuleFailed;
            }

            stream.Position = 0;
            if (stream.Length != content.Size || !FileHash.Matches(await FileHash.ComputeAsync(stream, HashAlgorithmName.SHA256, null,
                cancellationToken).ConfigureAwait(false), content.Sha256))
            {
                return StepProblem.ResultDiffers;
            }

            stream.Flush(flushToDisk: true);
        }

        var result = PathOf(content.Sha256);
        // Another job may have made the same file, and an install that reads it now would not let it be replaced on Windows.
        if (!Has(content))
        {
            Directory.CreateDirectory(_directory);
            await TransientFileRetry.RunAsync(() => File.Move(path, result, overwrite: true), time, cancellationToken).ConfigureAwait(false);
        }

        Stamp(result);
        return null;
    }

    /// <summary>Deletes a kept file, such as one that turned out damaged.</summary>
    /// <param name="sha256">The file's hash in lower-case hex.</param>
    public void Remove(string sha256) => AtomicFile.TryDelete(PathOf(sha256));

    /// <summary>
    /// Deletes files that no install lists a week after their last use, then the longest unused ones, those of installs
    /// included, whose bytes their games still hold, until the rest fits the limit.
    /// </summary>
    /// <param name="keep">The hashes that installs list, in lower-case hex.</param>
    /// <param name="cancellationToken">Stops between two files.</param>
    public Task PruneAsync(IReadOnlySet<string> keep, CancellationToken cancellationToken) =>
        DeleteAsync(keep, time.GetUtcNow().UtcDateTime - PackageDownloader.PartialLifetime, maxBytes, cancellationToken);

    /// <summary>Deletes every file that no install lists, as the player asked, and the app's own modules, which it can download again.</summary>
    /// <param name="keep">The hashes that installs list, in lower-case hex.</param>
    /// <param name="cancellationToken">Stops between two files.</param>
    public async Task ClearAsync(IReadOnlySet<string> keep, CancellationToken cancellationToken)
    {
        await DeleteAsync(keep, DateTime.MaxValue, long.MaxValue, cancellationToken).ConfigureAwait(false);
        var modules = Path.Combine(directory, "modules");
        foreach (var module in Directory.Exists(modules) ? Directory.EnumerateFiles(modules) : [])
        {
            AtomicFile.TryDelete(module);
        }
    }

    private Task DeleteAsync(IReadOnlySet<string> keep, DateTime lastUse, long limit, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        var files = new DirectoryInfo(_directory).EnumerateFiles()
            .Select(file => (File: file, IsExpired: file.LastWriteTimeUtc < lastUse && !keep.Contains(file.Name)))
            .OrderByDescending(item => item.IsExpired).ThenBy(item => item.File.LastWriteTimeUtc).ToList();
        var bytes = files.Sum(item => item.File.Length);
        foreach (var (file, isExpired) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isExpired || bytes > limit)
            {
                bytes -= file.Length;
                AtomicFile.TryDelete(file.FullName);
            }
        }
    }, cancellationToken);

    private string PathOf(string sha256) => Path.Combine(_directory, sha256);

    private void Stamp(string path) => File.SetLastWriteTimeUtc(path, time.GetUtcNow().UtcDateTime);
}
