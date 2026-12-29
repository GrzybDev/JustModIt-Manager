using System.Globalization;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Patching;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>
/// Writes the files that custom steps read: the package's own, and the game's as they are at a step's place in the install,
/// copied so that a step never holds one open that the game or a store's update wants.
/// </summary>
/// <param name="package">The install's opened packages.</param>
/// <param name="results">The files that earlier steps made.</param>
/// <param name="folder">Where the package's files go.</param>
internal sealed class StepInputs(CompositePackage package, StepResults results, string folder)
{
    private readonly Dictionary<string, (string Path, string Sha256)> _unpacked = new(StringComparer.Ordinal);

    /// <summary>Writes everything a step reads and says what the runner does with it.</summary>
    /// <param name="pending">The step.</param>
    /// <param name="directory">The step's own folder, which is created.</param>
    /// <param name="cancellationToken">Stops the copies.</param>
    /// <exception cref="InstallBlockedException">The game does not give one of the originals as the check found it.</exception>
    public async Task<ModuleJob> LayOutAsync(PendingStep pending, string directory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var (step, result) = (pending.Step, pending.Result);
        var inputs = new List<ModuleInput>();
        foreach (var (input, held) in step.Inputs.Zip(pending.Inputs))
        {
            var path = Path.Combine(directory, "in-" + input.Name);
            await PlaceAsync(held, result.Inputs[input.Name], input.Path, path, cancellationToken).ConfigureAwait(false);
            inputs.Add(new ModuleInput(input.ModulePath, path));
        }

        foreach (var payload in step.Payloads)
        {
            inputs.Add(new ModuleInput(payload.ModulePath, (await UnpackAsync(payload.Entry, cancellationToken).ConfigureAwait(false)).Path));
        }

        return new ModuleJob(inputs,
            [.. step.Outputs.Select(output => new ModuleOutput(output.ModulePath, Path.Combine(directory, "out-" + output.Name),
                StepLimits.ForOutput(result.Outputs[output.Name].Size)))],
            [.. step.Runs.Select(run => new ModuleStage(step.Modules.Single(module => module.Id == run.Module).Sha256, StepArguments.Expand(run, step.Paths)))],
            StepLimits.For(result.Measured, step.Runs));
    }

    /// <summary>A package's entry as a file of its own, unpacked once however many steps read it.</summary>
    /// <param name="entry">The entry's name.</param>
    /// <param name="cancellationToken">Stops unpacking it.</param>
    public async Task<(string Path, string Sha256)> UnpackAsync(string entry, CancellationToken cancellationToken)
    {
        if (!_unpacked.TryGetValue(entry, out var file))
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, _unpacked.Count.ToString(CultureInfo.InvariantCulture));
            var content = await WriteAsync(await package.OpenEntryAsync(entry, cancellationToken).ConfigureAwait(false), path, cancellationToken)
                .ConfigureAwait(false);
            _unpacked[entry] = file = (path, content.Sha256);
        }

        return file;
    }

    /// <summary>Copies a file of the game, which programs may go on using.</summary>
    /// <param name="source">The file's full path.</param>
    /// <param name="path">The new file.</param>
    /// <param name="gamePath">The file as the game's issues name it.</param>
    /// <param name="cancellationToken">Stops the copy.</param>
    /// <exception cref="InstallBlockedException">The file is gone, or a program or its permissions keep it from being read.</exception>
    public static async Task<FileSnapshot> CopyFromGameAsync(string source, string path, string gamePath, CancellationToken cancellationToken)
    {
        try
        {
            var copy = await FileOperations.CopySharedAsync(source, path, progress: null, cancellationToken).ConfigureAwait(false);
            // The copy is the app's to work with, whatever the game lets do with its own file.
            FileOperations.SetMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return copy;
        }
        catch (Exception exception) when (IssueOf(exception, gamePath) is { } issue)
        {
            throw new InstallBlockedException([issue], exception);
        }
    }

    private async Task PlaceAsync(SimulatedFile file, FileContent content, string gamePath, string path, CancellationToken cancellationToken)
    {
        FileSnapshot placed;
        switch (file)
        {
            case { WrittenBy: PatchStep patch, Patched: { } original }:
                var source = path + "-original";
                await PlaceAsync(original, new FileContent(patch.SourceSize, patch.SourceSha256), gamePath, source, cancellationToken).ConfigureAwait(false);
                var payload = await package.OpenEntryAsync(patch.Entry, cancellationToken).ConfigureAwait(false);
                await using (payload.ConfigureAwait(false))
                {
                    await XDelta3Patcher.DecodeAsync(source, payload, path, new PatchTarget(patch.TargetSize, patch.TargetSha256), progress: null,
                        cancellationToken).ConfigureAwait(false);
                }

                FileOperations.DeleteFile(source);
                return;
            case { WrittenBy: CopyStep copy }:
                placed = await WriteAsync(await package.OpenEntryAsync(copy.Entry, cancellationToken).ConfigureAwait(false), path, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case { WrittenBy: WriteResultStep made }:
                placed = await WriteAsync(results.OpenRead(made.Content.Sha256), path, cancellationToken).ConfigureAwait(false);
                break;
            default:
                placed = await CopyFromGameAsync(file.DiskPath!, path, gamePath, cancellationToken).ConfigureAwait(false);
                break;
        }

        if (placed.Size != content.Size || !FileHash.Matches(placed.Sha256, content.Sha256))
        {
            if (file.WrittenBy is WriteResultStep damaged)
            {
                results.Remove(damaged.Content.Sha256);
            }

            throw new InstallBlockedException([new FileMismatchIssue(gamePath, AlreadyPatched: false)]);
        }
    }

    private static async Task<FileSnapshot> WriteAsync(Stream content, string path, CancellationToken cancellationToken)
    {
        await using (content.ConfigureAwait(false))
        {
            return await FileOperations.WriteNewFileAsync(content, path, progress: null, cancellationToken).ConfigureAwait(false);
        }
    }

    // Null for an error of the disk the copy goes to.
    private static InstallIssue? IssueOf(Exception exception, string gamePath) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException => new MissingFileIssue(gamePath),
        FileChangedWhileReadException => new FileLockedIssue(gamePath, []),
        IOException io when IOErrors.IsSharingViolation(io) => new FileLockedIssue(gamePath, []),
        UnauthorizedAccessException => new PermissionRequiredIssue(gamePath),
        _ => null,
    };
}
