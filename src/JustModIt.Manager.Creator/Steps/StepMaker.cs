using System.Security.Cryptography;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;

namespace JustModIt.Manager.Creator.Steps;

/// <summary>
/// Makes the files of custom steps for the author, for a page and for a build alike. The project's record remembers what made
/// each, so nothing is made twice, and the finished files go where an install looks for them.
/// </summary>
/// <param name="runner">Runs the modules; null where the app has no sandbox for them.</param>
/// <param name="getModule">Gives the file of one of the app's own modules by its id; a <see cref="CatalogueException"/> says why it could not.</param>
/// <param name="results">Keeps the finished files.</param>
/// <param name="library">Holds the project's record.</param>
/// <param name="workDirectory">Where running steps work, on the drive of <paramref name="results"/> and used by nothing else.</param>
/// <param name="time">Tells how long the rest takes; null for the system clock.</param>
/// <param name="fileSystem">Reads the files; null for the real file system.</param>
public sealed partial class StepMaker(IModuleRunner? runner, Func<string, CancellationToken, Task<string>> getModule, StepResults results, ProjectLibrary library, string workDirectory,
    TimeProvider? time = null, IFileSystem? fileSystem = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly IFileSystem _fileSystem = fileSystem ?? PhysicalFileSystem.Instance;

    /// <summary>What the project's record knows of an operation's files, told by sizes and times alone, so no file is read.</summary>
    /// <param name="operation">A custom operation of a plan.</param>
    /// <param name="record">The project's record; null for none.</param>
    /// <returns>Null when the files are still to be made, or only their originals' bytes could tell.</returns>
    public static StepRecord? Find(PlannedOperation operation, BuildRecord? record) =>
        RowByTimes(operation, FilesOf(operation, source => Find(source, record)), record?.Steps ?? []);

    /// <summary>Makes the files of custom operations that no earlier run made, off the calling thread; each finished one is kept at once.</summary>
    /// <param name="project">The project whose record is used.</param>
    /// <param name="operations">Custom operations of plans; those whose files they read are made as well.</param>
    /// <param name="progress">Receives how far the work is; null for none.</param>
    /// <param name="cancellationToken">Ends the modules at once.</param>
    /// <returns>What made each operation's files.</returns>
    /// <exception cref="PackageBuildException">An operation's files cannot be made, which ends the others.</exception>
    public Task<IReadOnlyDictionary<PlannedOperation, StepRecord>> MakeAsync(Guid project, IEnumerable<PlannedOperation> operations,
        IProgress<StepMakingProgress>? progress, CancellationToken cancellationToken) => Task.Run<IReadOnlyDictionary<PlannedOperation, StepRecord>>(async () =>
    {
        List<PlannedOperation> all = [];
        foreach (var operation in operations)
        {
            AddAfterSources(operation, all);
        }

        var rows = (await library.ReadBuildAsync(project, cancellationToken).ConfigureAwait(false))?.Steps ?? [];
        var made = new Dictionary<PlannedOperation, StepRecord>();
        var run = new Run(project, [.. rows], new ContentHashes(_fileSystem), made);
        for (Tracker? tracker = null; ;)
        {
            foreach (var operation in all.Where(each => !made.ContainsKey(each)))
            {
                if (await KnownAsync(run, operation, cancellationToken).ConfigureAwait(false) is { } known)
                {
                    made[operation] = known;
                    tracker?.Report(operation, 1);
                }
            }

            // A record is enough for a package, but a step that reads another's file needs the file itself.
            foreach (var source in Enumerable.Reverse(all).Where(each => !made.ContainsKey(each)).SelectMany(SourcesOf))
            {
                if (made.TryGetValue(source.Operation, out var known) && !results.Has(known.Outputs[source.Name]))
                {
                    made.Remove(source.Operation);
                }
            }

            List<PlannedOperation> missing = [.. all.Where(each => !made.ContainsKey(each))];
            if (missing.Count == 0)
            {
                return made;
            }

            // Two versions of the game may ship one film, which is then made once and known for the other.
            var round = new Dictionary<string, PlannedOperation>();
            foreach (var operation in missing.Where(each => SourcesOf(each).All(source => made.ContainsKey(source.Operation))))
            {
                round.TryAdd(KeyOf(DefinitionOf(operation.Item!), await HashAsync(run, FilesOf(operation, made.GetValueOrDefault), cancellationToken).ConfigureAwait(false)), operation);
            }

            var isFirst = tracker is null;
            if (tracker is null)
            {
                // Said at once, since the modules' first word comes only once they are compiled.
                tracker = new Tracker(progress, missing, _time);
                tracker.Report(missing[0], 0);
            }

            await MakeAsync(run, [.. round.Values.Take(MaxAtOnce)], isFirst ? missing : [], tracker, cancellationToken).ConfigureAwait(false);
        }
    }, cancellationToken);

    /// <summary>
    /// The hash of all that decides an operation's files beside the bytes that go in: its runs, the names the modules see and
    /// what the sandbox gives them, so a later sandbox never takes over an earlier one's file.
    /// </summary>
    /// <param name="item">What the operation runs.</param>
    internal static string DefinitionOf(PlannedItem item)
    {
        using var text = new MemoryStream();
        using var writer = new BinaryWriter(text);
        // The list of the pieces holds their number and length.
        foreach (var part in new[] { PackageCapabilities.WasiSandbox, StepParts.TextOf(item.Step) ?? "" }
            .Concat(item.Step.Runs.SelectMany(run => run.Arguments.Prepend(run.Module).Append("")))
            .Concat(item.ModulePaths.OrderBy(file => file.Key, StringComparer.Ordinal).SelectMany(file => new[] { file.Key, file.Value })))
        {
            writer.Write(part);
        }

        return Convert.ToHexStringLower(SHA256.HashData(text.ToArray()));
    }

    private static void AddAfterSources(PlannedOperation operation, List<PlannedOperation> all)
    {
        if (!all.Contains(operation))
        {
            SourcesOf(operation).ToList().ForEach(source => AddAfterSources(source.Operation, all));
            all.Add(operation);
        }
    }

    private static IEnumerable<StepOutput> SourcesOf(PlannedOperation operation) => operation.Item!.Inputs.Select(input => input.MadeBy).OfType<StepOutput>();

    // Everything an operation reads, the game's files first and its modules last, a file on disk without its hash.
    private static List<StepRecordFile> FilesOf(PlannedOperation operation, Func<PlannedOperation, StepRecord?> madeBy)
    {
        const string Unknown = "?";
        var item = operation.Item!;
        return
        [
            .. item.Inputs.Select(input => input.File is { } file ? OnDisk(input.ModulePath, file)
                : madeBy(input.MadeBy!.Operation)?.Outputs[input.MadeBy.Name] is { } made ? new StepRecordFile(input.ModulePath, made.Sha256, made.Size)
                : new StepRecordFile(input.ModulePath, Unknown, 0)),
            .. item.Payloads.Select(file => OnDisk(file.ModulePath, file.File!)),
            .. item.Modules.Select(module => OnDisk(module.Module, module.File)),
            .. item.Step.Runs.Where(run => !run.IsOwn).Select(run => run.Module).Distinct().Select(id => new StepRecordFile(id, ModuleCatalogue.All.FirstOrDefault(module => module.Id == id)?.Sha256 ?? Unknown, 0)),
        ];

        static StepRecordFile OnDisk(string name, FileReference file) => new(name, "", file.Stamp.Size, file.FullPath, file.Stamp.LastWriteTime);
    }

    private static StepRecord? RowByTimes(PlannedOperation operation, List<StepRecordFile> files, IEnumerable<StepRecord> rows)
    {
        var definition = DefinitionOf(operation.Item!);
        return rows.FirstOrDefault(row => row.Definition == definition
            && row.Files.Select(file => file.Path is null ? file : file with { Sha256 = "" }).SequenceEqual(files));
    }

    // All that decides what an operation gives.
    private static string KeyOf(string definition, IEnumerable<StepRecordFile> hashed) => definition + string.Concat(hashed.Select(file => $"\n{file.Name} {file.Sha256}"));

    private async Task<StepRecord?> KnownAsync(Run run, PlannedOperation operation, CancellationToken cancellationToken)
    {
        var files = FilesOf(operation, run.Made.GetValueOrDefault);
        if (RowByTimes(operation, files, run.Rows) is { } known)
        {
            return known;
        }

        // Another store's equal film, or a file that was only touched, is known by its new path and time from then on.
        files = await HashAsync(run, files, cancellationToken).ConfigureAwait(false);
        var key = KeyOf(DefinitionOf(operation.Item!), files);
        return run.Rows.Find(row => KeyOf(row.Definition, row.Files) == key) is { } same
            ? await RecordAsync(run, same with { Files = files }).ConfigureAwait(false)
            : null;
    }

    private static async Task<List<StepRecordFile>> HashAsync(Run run, List<StepRecordFile> files, CancellationToken cancellationToken)
    {
        List<StepRecordFile> hashed = [];
        foreach (var file in files)
        {
            hashed.Add(file.Path is not { } path ? file : file with
            {
                Sha256 = await run.Hashes.TryHashAsync(new FileRead(path, file.Size, HashAlgorithmName.SHA256), progress: null, cancellationToken).ConfigureAwait(false)
                    ?? throw new PackageBuildException(BuildFailure.Unreadable, [path]),
            });
        }

        return hashed;
    }

    private async Task<StepRecord> RecordAsync(Run run, StepRecord row)
    {
        run.Rows.Insert(0, row);
        // Not to be stopped: the file is kept, and only the record tells what made it.
        await library.UpdateBuildAsync(run.Project, record => (record ?? new BuildRecord([])).WithStep(row), CancellationToken.None).ConfigureAwait(false);
        return row;
    }

    /// <summary>What one making of files goes by.</summary>
    /// <param name="Project">The project.</param>
    /// <param name="Rows">What its record knows, the newest first.</param>
    /// <param name="Hashes">Hashes each file once.</param>
    /// <param name="Made">What is known or made so far.</param>
    private sealed record Run(Guid Project, List<StepRecord> Rows, ContentHashes Hashes, Dictionary<PlannedOperation, StepRecord> Made);
}
