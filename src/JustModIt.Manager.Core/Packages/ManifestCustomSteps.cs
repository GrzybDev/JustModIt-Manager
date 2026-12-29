using System.Collections.Immutable;
using System.IO.Compression;
using JustModIt.Manager.Core.Collections;

namespace JustModIt.Manager.Core.Packages;

/// <summary>Turns a manifest's modules and custom operations into validated package steps.</summary>
internal static class ManifestCustomSteps
{
    /// <summary>The manifest's modules by id, those the package carries checked against the archive.</summary>
    /// <param name="manifest">The manifest as read.</param>
    /// <param name="files">The archive's file entries by normalised name.</param>
    /// <exception cref="InvalidPackageException">The archive lacks a module as the manifest describes it, or one is too large.</exception>
    public static IReadOnlyDictionary<string, PackageModule> Modules(PackageManifest manifest, IReadOnlyDictionary<string, ZipArchiveEntry> files)
    {
        var modules = manifest.Modules ?? [];
        foreach (var module in modules)
        {
            if (module.Source is { } source && ManifestSteps.Payload(source, PackageLayout.FilesFolder, files).Length is var size
                && (size != module.Size || size > PackageModule.MaxSize))
            {
                throw new InvalidPackageException(PackageError.PayloadMismatch, source);
            }
        }

        return modules.Sum(module => module.Source is null ? 0 : module.Size) <= PackageModule.MaxTotalSize ? modules.ToDictionary(module => module.Id)
            : throw Invalid("modules");
    }

    /// <summary>The step of a custom operation.</summary>
    /// <param name="operation">The operation as read.</param>
    /// <param name="modules">The manifest's modules by id.</param>
    /// <param name="files">The archive's file entries by normalised name.</param>
    /// <param name="folders">The rules of the game's target, which the game paths follow; null for none.</param>
    /// <exception cref="InvalidPackageException">The operation is malformed or unsafe, or does not match the archive.</exception>
    public static RunModulesStep ToStep(CustomOperation operation, IReadOnlyDictionary<string, PackageModule> modules,
        IReadOnlyDictionary<string, ZipArchiveEntry> files, IReadOnlyList<FolderRename>? folders)
    {
        var sources = operation.Payloads ?? ImmutableDictionary<string, string>.Empty;
        (string Variable, string Name, string Path)[] named =
        [
            .. operation.Inputs.Select(file => ($"in:{file.Key}", file.Key, file.Value)),
            .. sources.Select(file => ($"pkg:{file.Key}", file.Key, file.Value)),
            .. operation.Outputs.Select(file => ($"out:{file.Key}", file.Key, file.Value)),
        ];
        // The serializer checks the nullability of properties but not of a dictionary's values.
        if (named.Length > CustomOperation.MaxNames || !named.All(file => StepArguments.IsName(file.Name) && file.Path is not null)
            || operation.Outputs.Count == 0 || operation.Title?.Length > CustomOperation.MaxTitleLength)
        {
            throw Invalid("custom");
        }

        var paths = named.ToDictionary(file => file.Variable, file => StepArguments.PathOf(file.Variable, file.Path));
        List<StepPayload> payloads = [.. sources.SelectMany(source => PayloadsOf(source.Value, paths[$"pkg:{source.Key}"], files))];
        if (payloads.Count > CustomOperation.MaxPayloadFiles)
        {
            throw Invalid("payloads");
        }

        List<StepFile> outputs = [.. operation.Outputs.Select(file => FileOf(file, paths[$"out:{file.Key}"], folders))];
        if (outputs.Find(output => ProgramNames.IsProgram(output.Path)) is { } program)
        {
            throw new InvalidPackageException(PackageError.InvalidPath, program.Path);
        }

        if (outputs.DistinctBy(output => output.Path, PackagePath.Comparer).Count() != outputs.Count)
        {
            throw Invalid("outputs");
        }

        CheckRuns(operation.Runs, modules, paths);
        return new RunModulesStep(operation.Title,
            [.. operation.Inputs.Select(file => FileOf(file, paths[$"in:{file.Key}"], folders))],
            payloads,
            outputs,
            [.. operation.Runs.Select(run => run.Module).Distinct().Select(id => modules[id])],
            operation.Runs,
            ResultsOf(operation),
            paths);
    }

    private static StepFile FileOf(KeyValuePair<string, string> file, string modulePath, IReadOnlyList<FolderRename>? folders) =>
        new(file.Key, ManifestSteps.GamePath(file.Value, folders), modulePath);

    private static List<StepPayload> PayloadsOf(string source, string modulePath, IReadOnlyDictionary<string, ZipArchiveEntry> files)
    {
        if (!source.EndsWith(PackagePath.Separator))
        {
            return [new StepPayload(modulePath, source, ManifestSteps.Payload(source, PackageLayout.FilesFolder, files).Length)];
        }

        ManifestSteps.CheckEntryName(source[..^1], PackageLayout.FilesFolder);
        List<StepPayload> payloads =
        [
            .. files.Where(file => file.Key.StartsWith(source, StringComparison.OrdinalIgnoreCase))
                .Select(file => new StepPayload($"{modulePath}/{file.Key[source.Length..]}", file.Key, file.Value.Length)),
        ];
        return payloads.Count > 0 ? payloads : throw new InvalidPackageException(PackageError.MissingPayload, source);
    }

    private static void CheckRuns(IReadOnlyList<ModuleRun> runs, IReadOnlyDictionary<string, PackageModule> modules,
        IReadOnlyDictionary<string, string> paths)
    {
        if (runs.Count is 0 or > CustomOperation.MaxRuns || !runs.All(run => IsValid(run, modules))
            || runs.Sum(run => (long)(run.Segments?.Count ?? 0)) > CustomOperation.MaxPieces)
        {
            throw Invalid("runs");
        }

        if (runs.SelectMany(run => StepArguments.Unknown(run, paths)).FirstOrDefault() is { } unknown)
        {
            throw Invalid(unknown);
        }

        // They are filled in by the app itself, where no limit of the sandbox holds yet.
        if (runs.Sum(run => StepArguments.LengthOf(run, paths)) > CustomOperation.MaxArgumentsLength)
        {
            throw Invalid("args");
        }
    }

    private static bool IsValid(ModuleRun? run, IReadOnlyDictionary<string, PackageModule> modules) =>
        run is { Args.Count: <= ModuleRun.MaxArgs, Segments: null or { Count: > 0, Length: > 0 and <= CustomOperation.MaxSeconds } }
        && modules.ContainsKey(run.Module)
        && run.Args.All(arg => arg is { Length: <= ModuleRun.MaxArgLength })
        && (run.Segments is not { Length: var length } || decimal.Round(length, 3) == length);

    private static List<CustomResult> ResultsOf(CustomOperation operation)
    {
        List<CustomResult> results = operation.Results.Count is > 0 and <= CustomOperation.MaxResults
            ? [.. operation.Results.Select(result => Checked(result, operation))]
            : throw Invalid("results");
        return results.DistinctBy(result => new ValueDictionary<string, FileContent>(result.Inputs.ToImmutableDictionary())).Count() == results.Count
            ? results
            : throw Invalid("results");
    }

    // Sums over a whole package stay far from what their types hold.
    private static CustomResult Checked(CustomResult? result, CustomOperation operation) =>
        result is
        {
            Measured:
            {
                CpuSeconds: >= 0 and <= CustomOperation.MaxSeconds,
                MemoryBytes: >= 0 and <= CustomOperation.MaxBytes,
                TemporaryBytes: >= 0 and <= CustomOperation.MaxBytes,
            },
        }
            ? result with { Inputs = Checked(result.Inputs, operation.Inputs), Outputs = Checked(result.Outputs, operation.Outputs) }
            : throw Invalid("results");

    private static Dictionary<string, FileContent> Checked(IReadOnlyDictionary<string, FileContent> contents,
        IReadOnlyDictionary<string, string> files) =>
        contents.Count == files.Count && contents.All(content => files.ContainsKey(content.Key) && content.Value is { Size: >= 0 and <= CustomOperation.MaxBytes })
            ? contents.ToDictionary(content => content.Key, content => content.Value with { Sha256 = ManifestSteps.Sha256(content.Value.Sha256) })
            : throw Invalid("results");

    private static InvalidPackageException Invalid(string detail) => new(PackageError.InvalidManifest, detail);
}
