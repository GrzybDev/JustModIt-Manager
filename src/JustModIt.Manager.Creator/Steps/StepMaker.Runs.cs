using System.Security.Cryptography;
using JustModIt.Manager.Core;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;

namespace JustModIt.Manager.Creator.Steps;

public sealed partial class StepMaker
{
    // Their files lie on the disk together.
    private const int MaxAtOnce = 8;

    /// <summary>The bytes of memory a run is expected to take, which only its first run tells; a film of 2160p takes a little less.</summary>
    internal const long ExpectedMemory = 1L << 30;

    private const long SmallestOutputLimit = 1L << 30;
    private const int LargestGrowth = 8;

    // No output of a step has such a name.
    private const string OriginalFrames = "/out/.original";
    private const string ResultFrames = "/out/.result";

    /// <summary>All that a run may take while the author, who can stop it, waits for it.</summary>
    internal static readonly StepLimits AuthorsLimits = new(StepLimits.MaxBytes, StepLimits.MaxBytes, TimeSpan.MaxValue);

    // Checks the subtitles of films, all that are to be made in the first round, and makes the files of some.
    private async Task MakeAsync(Run run, IReadOnlyList<PlannedOperation> operations, IReadOnlyList<PlannedOperation> toCheck, Tracker tracker, CancellationToken cancellationToken)
    {
        if (runner is not { IsAvailable: true })
        {
            throw Failed(BuildFailure.StepsUnavailable, operations[0]);
        }

        var folder = Path.Combine(workDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            await CheckSubtitlesAsync(toCheck, cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(folder);
            var modulePaths = new Dictionary<string, string>();
            List<Work> works = [];
            foreach (var operation in operations)
            {
                works.Add(await LayOutAsync(run, operation, modulePaths, folder, cancellationToken).ConfigureAwait(false));
            }

            // An own module may depend on what differs between two runs, so it has to give its files twice, the second time as players run it.
            List<Work> again = [];
            await RunAsync(works, ExpectedMemory).ConfigureAwait(false);
            if (again.Count > 0)
            {
                await RunAsync(again, again.Max(work => work.First!.Measured.MemoryBytes)).ConfigureAwait(false);
            }

            // Nothing is built without one of them, so the first that cannot be used ends the others.
            async Task RunAsync(List<Work> group, long memory)
            {
                List<(Work Work, ModuleOutcome Outcome)> doubtful = [];
                await StartAsync(group.Select(work => work.Job), memory, new InlineProgress<ModuleProgress>(progress =>
                    {
                        // A file is finished once it is kept.
                        if (progress.Fraction < 1)
                        {
                            tracker.Report(group[progress.Job].Operation, group[progress.Job].Share(progress.Fraction));
                        }
                    }),
                    async (job, outcome) =>
                    {
                        if (outcome.Problem is null && group[job].LacksFrames)
                        {
                            doubtful.Add((group[job], outcome));
                        }
                        else
                        {
                            await KeepAsync(group[job], outcome).ConfigureAwait(false);
                        }
                    }).ConfigureAwait(false);
                if (doubtful.Count > 0)
                {
                    await StartAsync(doubtful.Select(film => film.Work.Count), memory, progress: null,
                        (job, count) => KeepAsync(doubtful[job].Work, count.Problem is null ? doubtful[job].Outcome : count)).ConfigureAwait(false);
                }
            }

            Task StartAsync(IEnumerable<ModuleJob> jobs, long memory, IProgress<ModuleProgress>? progress, Func<int, ModuleOutcome, Task> finished) =>
                runner.RunAsync(new ModuleWork(modulePaths, [.. jobs], StepLimits.RunsAtOnce(memory, isBackground: false), IsBackground: false, folder), progress,
                    finished, cancellationToken);

            async Task KeepAsync(Work work, ModuleOutcome outcome)
            {
                var row = await CheckAsync(work, outcome, cancellationToken).ConfigureAwait(false);
                if (work is { IsOwn: true, First: null })
                {
                    again.Add(work.Again(row));
                }
                else
                {
                    run.Made[work.Operation] = await RecordAsync(run, row).ConfigureAwait(false);
                    tracker.Report(work.Operation, 1);
                }
            }
        }
        catch (IOException exception) when (IOErrors.IsDiskFull(exception))
        {
            throw Failed(BuildFailure.NoSpaceForSteps, operations[0]);
        }
        catch (CatalogueException)
        {
            throw Failed(BuildFailure.ModuleUnavailable, operations[0]);
        }
        finally
        {
            DeleteWork(folder);
        }
    }

    // FFmpeg ends well without the subtitles it has no font for or cannot read, so they are drawn over nothing before hours may go into
    // the films, which takes a moment.
    private async Task CheckSubtitlesAsync(IReadOnlyList<PlannedOperation> operations, CancellationToken cancellationToken)
    {
        List<(PlannedOperation Operation, FilmRun Run)> films = [];
        foreach (var operation in operations)
        {
            if (FilmArguments.SubtitlesOf(operation.Item!.Step.Runs) is { } filter && operation.Item.Payloads.FirstOrDefault(file => file.Name == FilmArguments.SubtitlesName) is { } subtitles)
            {
                var length = SubtitleFile.Read(await _fileSystem.ReadAllBytesAsync(subtitles.File!.FullPath, SubtitleFile.MaxSize, cancellationToken).ConfigureAwait(false), "").Length;
                films.Add((operation, SubtitleCheck.RunFor(operation.Item, filter, length)));
            }
        }

        if (films.Count > 0)
        {
            var answers = await new FilmRuns(runner!, getModule, workDirectory).RunAsync([.. films.Select(film => film.Run)], cancellationToken).ConfigureAwait(false);
            films.Zip(answers).ToList().ForEach(film => CheckSubtitles(film.First.Operation, film.Second.Log));
        }
    }

    private static void CheckSubtitles(PlannedOperation operation, string log)
    {
        if (SubtitleCheck.Read(new FilmRunResult(null, log, [])) is { ShowsAll: false } subtitles)
        {
            throw Failed(subtitles.IsReadable ? BuildFailure.FontMissing : BuildFailure.SubtitlesUnreadable, operation, new ModuleOutcome(null, log, 0, 0, 0));
        }
    }

    /// <summary>Deletes what the runs of an earlier window left, as the window starts and before any run of its own.</summary>
    /// <param name="workDirectory">Where running steps work.</param>
    public static void EmptyWorkFolder(string workDirectory)
    {
        if (Directory.Exists(workDirectory))
        {
            // Listed at once, so a run that starts meanwhile keeps its folder.
            Array.ForEach(Directory.GetDirectories(workDirectory), DeleteWork);
        }
    }

    /// <summary>Deletes the folder of ended runs; what cannot be deleted goes at the next start of the window.</summary>
    /// <param name="folder">The folder.</param>
    internal static void DeleteWork(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    // The game's files are read where they are; the author's are copied, so an editor can save them meanwhile.
    private async Task<Work> LayOutAsync(Run run, PlannedOperation operation, Dictionary<string, string> modulePaths, string folder, CancellationToken cancellationToken)
    {
        var item = operation.Item!;
        var files = await HashAsync(run, FilesOf(operation, run.Made.GetValueOrDefault), cancellationToken).ConfigureAwait(false);
        List<ModuleInput> inputs = [];
        foreach (var file in files)
        {
            var isModule = !file.Name.StartsWith(PackagePath.Separator);
            var path = isModule && file.Path is null ? await getModule(file.Name, cancellationToken).ConfigureAwait(false)
                : file.Path is { } original && inputs.Count < item.Inputs.Count ? original
                : await CopyAsync(file).ConfigureAwait(false);
            if (isModule)
            {
                modulePaths[file.Sha256] = path;
            }
            else
            {
                inputs.Add(new ModuleInput(file.Name, path));
            }
        }

        // What was hashed and copied is what the plan saw.
        CheckUnchanged(files);
        var own = Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N"))).FullName;
        if (StepParts.TextOf(item.Step) is { } parts)
        {
            inputs.Add(new ModuleInput(item.ModulePaths[StepParts.Variable], Path.Combine(own, StepParts.FileName)));
            await File.WriteAllTextAsync(inputs[^1].HostPath, parts, cancellationToken).ConfigureAwait(false);
        }

        // A film cut into pieces may lose frames without an error, so the film and the result are listed behind the same start of the
        // module, without decoding. More frames are fine: AVI and OGV films that skip some have them filled in to keep their time.
        var cut = item.Inputs.Count > 0 ? item.Step.Runs.FirstOrDefault(each => each.Segments is not null) : null;
        var limit = Math.Max(SmallestOutputLimit, LargestGrowth * files.Sum(file => file.Size));
        // Numbered, since a project of someone else's may give an output any name.
        List<ModuleOutput> outputs =
        [
            .. item.Outputs.Select(output => output.ModulePath).Concat(cut is null ? [] : [OriginalFrames, ResultFrames])
                .Select((path, index) => new ModuleOutput(path, Path.Combine(own, $"{index}"), limit)),
        ];
        var hashes = files.ToDictionary(file => file.Name, file => file.Sha256);
        List<ModuleStage> stages = [.. item.Step.Runs.Select(each => new ModuleStage(hashes[each.Module], StepArguments.Expand(each.ToModuleRun(each.Module), item.ModulePaths)))];
        if (cut is not null)
        {
            stages.Add(new ModuleStage(hashes[cut.Module], [FrameList.Arguments(inputs[0].ModulePath, OriginalFrames), FrameList.Arguments(outputs[0].ModulePath, ResultFrames)]));
        }

        return new Work(operation, files, new ModuleJob(inputs, outputs, stages, AuthorsLimits));

        // Once each, since films of one step share their fonts and their module.
        async Task<string> CopyAsync(StepRecordFile file)
        {
            var copy = Path.Combine(folder, file.Sha256);
            if (!File.Exists(copy))
            {
                using var source = file.Path is { } path ? _fileSystem.OpenRead(path, FileShare.Read) : results.OpenRead(file.Sha256);
                using var destination = File.Create(copy);
                await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            }

            return copy;
        }
    }

    private void CheckUnchanged(IEnumerable<StepRecordFile> files)
    {
        if (files.Where(file => file is { Path: { } path, LastWriteTime: { } written } && !new FileStamp(file.Size, written).Matches(_fileSystem.GetEntry(path)))
            .Select(file => file.Path!).ToList() is { Count: > 0 } changed)
        {
            throw new PackageBuildException(BuildFailure.FilesChanged, changed);
        }
    }

    // Keeps what a job gave unless its module has to give it again, and tells what the record says of it.
    private async Task<StepRecord> CheckAsync(Work work, ModuleOutcome outcome, CancellationToken cancellationToken)
    {
        var item = work.Operation.Item!;
        if (outcome.Problem is { } failed)
        {
            // A file past every limit differs from nothing yet.
            throw Failed(BuildFailure.StepFailed, work.Operation, outcome with { Problem = failed == StepProblem.ResultDiffers ? StepProblem.ModuleFailed : failed });
        }

        CheckUnchanged(work.Files.Take(item.Inputs.Count));
        if (work.LacksFrames)
        {
            throw Failed(BuildFailure.FramesLost, work.Operation, outcome);
        }

        // Arguments the author wrote may draw subtitles otherwise.
        if (!work.IsOwn)
        {
            CheckSubtitles(work.Operation, outcome.Log);
        }

        var outputs = new Dictionary<string, FileContent>();
        foreach (var (output, file) in item.Outputs.Zip(work.Job.Outputs))
        {
            var content = new FileContent(new FileInfo(file.HostPath).Length,
                await FileHash.ComputeAsync(file.HostPath, HashAlgorithmName.SHA256, null, cancellationToken).ConfigureAwait(false));
            var problem = content.Size == 0 ? null
                : work.First is { } first && first.Outputs[output.Name] != content ? StepProblem.ResultDiffers
                : work is { IsOwn: true, First: null } ? null
                : await results.AddAsync(file.HostPath, content, cancellationToken).ConfigureAwait(false);
            if (content.Size == 0 || problem is not null)
            {
                // The store of results refuses only programs this way.
                throw Failed(problem == StepProblem.ModuleFailed ? BuildFailure.StepResultIsProgram : BuildFailure.StepFailed, work.Operation,
                    outcome with { Problem = problem }, output.Path);
            }

            outputs[output.Name] = content;
        }

        return work.First ?? new StepRecord(DefinitionOf(item), work.Files, outputs, new StepMeasure(outcome.CpuSeconds, outcome.MemoryBytes, outcome.TemporaryBytes)) { Log = outcome.Log };
    }

    private static PackageBuildException Failed(BuildFailure failure, PlannedOperation operation, ModuleOutcome? outcome = null, string? path = null) =>
        new(failure, [path ?? operation.Path]) { Problem = outcome?.Problem, Log = outcome?.Log ?? "", Operation = operation };

    /// <summary>An operation whose files lie ready for the runner.</summary>
    /// <param name="Operation">The operation.</param>
    /// <param name="Files">What goes in, the game's files first.</param>
    /// <param name="Job">What the runner does, its first outputs being the operation's.</param>
    /// <param name="First">What the first run of an own module gave; null for the first run.</param>
    private sealed record Work(PlannedOperation Operation, IReadOnlyList<StepRecordFile> Files, ModuleJob Job, StepRecord? First = null)
    {
        public bool IsOwn => Operation.Item!.Modules.Count > 0;

        // Whether the list of the result, the last output, has fewer frames than that of the film, the one before it.
        public bool LacksFrames => Job.Outputs.Count > Operation.Item!.Outputs.Count && FramesOf(Job.Outputs[^1]) < FramesOf(Job.Outputs[^2]);

        // Lists the film anew, now the pictures it shows: the first list has frames, too, that a film stores but hides, or that hold none.
        public ModuleJob Count => Job with
        {
            Inputs = [Job.Inputs[0]],
            Outputs = [Job.Outputs[^2]],
            Stages = [new ModuleStage(Job.Stages[^1].Module, [FrameList.Arguments(Job.Inputs[0].ModulePath, OriginalFrames, isDecoded: true)])],
        };

        public double Share(double fraction) => !IsOwn ? fraction : First is null ? fraction / 2 : (1 + fraction) / 2;

        public Work Again(StepRecord first) => this with
        {
            First = first,
            Job = Job with
            {
                Limits = StepLimits.For(first.Measured, Operation.Item!.Step.Runs.Select(run => run.ToModuleRun(run.Module))),
                Outputs =
                [
                    .. Job.Outputs.Select((output, index) => output with
                    {
                        HostPath = output.HostPath + ".again",
                        Limit = Operation.Item.Outputs.ElementAtOrDefault(index) is { } made ? StepLimits.ForOutput(first.Outputs[made.Name].Size) : output.Limit,
                    }),
                ],
            },
        };

        private static int FramesOf(ModuleOutput list) => FrameList.Read(File.ReadLines(list.HostPath)).Times.Count;
    }

    // Tells every file as one of all that are made, weighted by what they read.
    private sealed class Tracker(IProgress<StepMakingProgress>? sink, IReadOnlyList<PlannedOperation> operations, TimeProvider time)
    {
        private readonly StepsPace _pace = new([.. operations.Select(operation => 1d + operation.Item!.Inputs.Sum(input => input.File?.Stamp.Size ?? 0))], time);

        public void Report(PlannedOperation operation, double fraction)
        {
            _pace.Report(operations.Index().First(each => each.Item == operation).Index, fraction);
            var current = operations[_pace.Current];
            sink?.Report(new StepMakingProgress(GameIndex.NameOf(current.Path), _pace.Current + 1, operations.Count, _pace.Fraction, _pace.TimeLeft));
        }
    }
}
