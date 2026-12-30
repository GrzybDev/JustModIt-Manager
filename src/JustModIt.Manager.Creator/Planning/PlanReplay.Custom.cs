using System.Collections.Immutable;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Steps;

namespace JustModIt.Manager.Creator.Planning;

internal sealed partial class PlanReplay
{
    // Every problem of the item is reported at once, and its results count as written, so the steps after it are checked too.
    private PlannedOperation Custom(PlannedOperation operation)
    {
        var item = operation.Item!;
        List<PlannedStepFile> inputs = [];
        List<PlannedStepFile> payloads = [];
        List<PlannedStepFile> outputs = [];
        var modulePaths = new Dictionary<string, string>(StringComparer.Ordinal);
        // Inputs come before outputs in this order, which one that takes an input's place relies on.
        foreach (var (variable, chosen) in item.Step.Files.OrderBy(file => file.Key, StringComparer.Ordinal))
        {
            var name = variable[(variable.IndexOf(':', StringComparison.Ordinal) + 1)..];
            var path = _game.Spell(chosen);
            // As the package will name it, since the module sees the extension of that.
            var modulePath = modulePaths[variable] = StepArguments.PathOf(variable, variable[..^name.Length] == StepItem.PayloadPrefix ? chosen : path);
            switch (variable[..^name.Length])
            {
                case var _ when chosen.Length == 0:
                    Add(FindingKind.StepFileNotChosen, operation, InBraces(variable));
                    break;
                case StepItem.InputPrefix when IsValidInGame(operation, path) && HeldFile(operation, path) is { } held:
                    inputs.Add(new PlannedStepFile(name, path, modulePath, held.Content, held.MadeBy));
                    break;
                case StepItem.OutputPrefix when IsValidInGame(operation, path) && CanHoldFile(operation, path):
                    if (outputs.Any(IsAtPath) || (StateOf(path).Origin == Origin.Written && !inputs.Any(IsAtPath)))
                    {
                        Add(FindingKind.DuplicatePath, operation, path);
                    }

                    CheckResult(operation, path, _game.TryGetFile(path, out var replaced) ? replaced : null);
                    outputs.Add(new PlannedStepFile(name, path, modulePath));
                    break;
                case StepItem.PayloadPrefix when _comparison.FindAuthorFile(chosen) is null && FilesBelow(name, chosen).ToList() is { Count: > 0 } files:
                    modulePaths[variable] = StepArguments.PathOf(variable, chosen + PackagePath.Separator);
                    payloads.AddRange(files);
                    break;
                case StepItem.PayloadPrefix when SourceOf(operation, chosen) is { } file:
                    payloads.Add(new PlannedStepFile(name, chosen, modulePath, file));
                    break;
            }

            bool IsAtPath(PlannedStepFile file) => PackagePath.Comparer.Equals(file.Path, path);
        }

        var runs = item.Step.Runs;
        // A film gets its runs once it has all its files, so one that lacks a file says so already.
        if ((runs.Count == 0 && !item.Step.Files.Values.Contains("")) || !item.Step.Files.Keys.Any(variable => variable.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal)))
        {
            Add(FindingKind.StepWithoutItems, operation, operation.Path);
        }

        if (item.Step.MadeFrom is { } size && inputs is [{ File: { } original }, ..] && original.Stamp.Size != size)
        {
            Add(FindingKind.StepInputChanged, operation, inputs[0].Path);
        }

        if (runs.Any(run => run.Segments is not null))
        {
            modulePaths[StepParts.Variable] = StepArguments.PathOf(StepParts.Variable, StepParts.FileName);
        }

        if (payloads.Count > CustomOperation.MaxPayloadFiles || modulePaths.Count > CustomOperation.MaxNames)
        {
            Add(FindingKind.TooManyFiles, operation, operation.Path);
        }

        List<(string Module, FileReference File)> modules =
        [
            .. runs.Where(run => run.IsOwn).Select(run => run.Module).Distinct(PackagePath.Comparer)
                .Select(module => (Module: module, File: SourceOf(operation, module))).Where(module => module.File is not null).Select(module => (module.Module, module.File!)),
        ];
        List<ModuleRun> named = [.. runs.Select(run => run.ToModuleRun(run.Module))];
        // A step without files has every variable of its arguments still to come.
        foreach (var unknown in item.Step.Files.Count == 0 ? [] : named.SelectMany(run => StepArguments.Unknown(run, modulePaths)).Distinct(StringComparer.Ordinal))
        {
            Add(FindingKind.StepUnknownVariable, operation, operation.Path, related: InBraces(unknown));
        }

        if (!StepArguments.AreWithinLimits(named, modulePaths))
        {
            Add(FindingKind.StepArgumentsTooLong, operation, operation.Path);
        }

        foreach (var (module, _) in modules.Where(module => module.File.Stamp.Size > PackageModule.MaxSize))
        {
            Add(FindingKind.StepModuleTooLarge, operation, module);
        }

        var resolved = operation with
        {
            Item = item with
            {
                Inputs = [.. inputs],
                Payloads = [.. payloads],
                Outputs = [.. outputs],
                Modules = [.. modules],
                ModulePaths = new(modulePaths.ToImmutableDictionary()),
            },
        };
        WriteResults(resolved, Origin.Written);
        return resolved;
    }

    private static string InBraces(string variable) => $"{{{variable}}}";

    // A version's own folder may lie in its layout, so a file is found by either path and keeps the one the step names.
    private IEnumerable<PlannedStepFile> FilesBelow(string name, string folder)
    {
        var prefix = folder + PackagePath.Separator;
        foreach (var file in _comparison.Files)
        {
            if (file is { AuthorPath: { } authorPath, Author: { } stamp }
                && new[] { authorPath, file.Path }.FirstOrDefault(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) is { } path)
            {
                var inside = path[prefix.Length..];
                yield return new PlannedStepFile(name, prefix + inside, $"{StepArguments.PathOf(StepItem.PayloadPrefix + name, prefix)}/{inside}",
                    new FileReference(_comparison.AuthorFullPath(authorPath), stamp));
            }
        }
    }

    // Nobody can look at a result before the install, so none may be a program, also under a name a later step gives it or in the
    // place of a program that no name tells, whose right to run it would keep.
    private void CheckResult(PlannedOperation operation, string path, GameFile? replaced = null)
    {
        if (ProgramNames.IsProgram(path) || (replaced is not null && _comparison.StartsLikeProgram(replaced)))
        {
            Add(FindingKind.StepResultIsProgram, operation, path);
        }
    }

    private void WriteResults(PlannedOperation operation, Origin origin)
    {
        foreach (var output in operation.Item!.Outputs)
        {
            Write(output.Path, null, origin, new StepOutput(operation, output.Name));
        }
    }
}
