using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Installation;

internal sealed partial class InstallSimulation
{
    /// <summary>The custom steps played so far, whose files the install takes from the store of results.</summary>
    public List<PendingStep> CustomSteps { get; } = [];

    // The writes of the files that a custom step gives for what its inputs hold at its place in the install.
    private async Task<IReadOnlyList<PackageStep>> RunModulesAsync(RunModulesStep step, CancellationToken cancellationToken)
    {
        var inputs = new List<SimulatedFile>();
        foreach (var input in step.Inputs)
        {
            progress.StartFile(input.Path);
            if (Resolve(input.Path) is not { } path)
            {
                continue;
            }

            if (StateOf(path) is { } held)
            {
                inputs.Add(held);
            }
            else
            {
                Raise(new MissingFileIssue(input.Path));
            }
        }

        var targets = step.Outputs.Select(output => Resolve(output.Path)).OfType<string>().ToList();
        if (inputs.Count < step.Inputs.Count || targets.Count < step.Outputs.Count
            || await FindResultAsync(step, inputs, targets, cancellationToken).ConfigureAwait(false) is not { } result)
        {
            return [];
        }

        CustomSteps.Add(new PendingStep(step, result, inputs, Part));
        var writes = new List<PackageStep>();
        foreach (var (output, target) in step.Outputs.Zip(targets).Where(output => CanHoldFile(output.Second, output.First.Path)))
        {
            if (await IsProgramAsync(target, cancellationToken).ConfigureAwait(false))
            {
                Raise(new UnsafePathIssue(output.Path));
                continue;
            }

            var content = result.Outputs[output.Name];
            var write = new WriteResultStep(output.Path, content);
            Write(target, output.Path, new SimulatedFile(content.Size, content.Sha256, DiskPath: null) { WrittenBy = write });
            writes.Add(write);
        }

        return writes;
    }

    // Native games often name their program without an extension, and the file in its place would keep its right to run.
    private async Task<bool> IsProgramAsync(string path, CancellationToken cancellationToken)
    {
        if (_baseline(path) is not { DiskPath: { } disk })
        {
            return false;
        }

        var file = SharedFileRead.Open(disk, SharedFileRead.Sharing);
        await using (file.ConfigureAwait(false))
        {
            var start = new byte[ProgramNames.StartLength];
            var read = await file.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            return ProgramNames.StartsLikeProgram(start.AsSpan(0, read));
        }
    }

    // What the originals the game holds give; null once every input that no set of originals knows is raised.
    private async Task<CustomResult?> FindResultAsync(RunModulesStep step, List<SimulatedFile> inputs, List<string> targets,
        CancellationToken cancellationToken)
    {
        var alreadyMade = false;
        foreach (var result in step.Results)
        {
            if (await HoldAsync(inputs, step.Inputs.Select(input => result.Inputs[input.Name])).ConfigureAwait(false))
            {
                return result;
            }

            alreadyMade |= await HoldAsync(targets.Select(StateOf), step.Outputs.Select(output => result.Outputs[output.Name])).ConfigureAwait(false);
        }

        var strangers = new List<InstallIssue>();
        foreach (var (input, held) in step.Inputs.Zip(inputs))
        {
            List<FileContent> sources = [.. step.Results.Select(result => result.Inputs[input.Name]).Distinct()];
            if (!await HoldsAnyAsync(held, sources, cancellationToken).ConfigureAwait(false))
            {
                strangers.Add(new FileMismatchIssue(input.Path, alreadyMade) { Sources = sources.Count > 1 ? [.. sources] : [] });
            }
        }

        // Files of two versions of the game may each be known without belonging together.
        strangers.DefaultIfEmpty(new FileMismatchIssue(step.Inputs[0].Path, alreadyMade)).ToList().ForEach(Raise);
        return null;

        async Task<bool> HoldAsync(IEnumerable<SimulatedFile?> files, IEnumerable<FileContent> contents)
        {
            foreach (var (file, content) in files.Zip(contents))
            {
                if (file is null || !await HasContentAsync(file, content.Size, content.Sha256, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
