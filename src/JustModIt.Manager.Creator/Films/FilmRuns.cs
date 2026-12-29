using System.Text;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Creator.Steps;

namespace JustModIt.Manager.Creator.Films;

/// <summary>A question to FFmpeg about files.</summary>
/// <param name="Inputs">The files, read where they are.</param>
/// <param name="Arguments">FFmpeg's arguments, which write nothing or <see cref="OutputPath"/>.</param>
public sealed record FilmRun(IReadOnlyList<ModuleInput> Inputs, IReadOnlyList<string> Arguments)
{
    /// <summary>Where the run writes its answer.</summary>
    public const string OutputPath = "/out/answer";
}

/// <summary>What came of a question.</summary>
/// <param name="Problem">Why FFmpeg ended without an answer; null when it ended well.</param>
/// <param name="Log">What it said.</param>
/// <param name="Output">What it wrote; empty when it ended without an answer.</param>
public sealed record FilmRunResult(StepProblem? Problem, string Log, byte[] Output)
{
    internal IEnumerable<string> OutputLines => Encoding.UTF8.GetString(Output).Split('\n');
}

/// <summary>Asks FFmpeg about films, all questions behind one start of the module.</summary>
/// <param name="runner">Runs the module.</param>
/// <param name="getModule">Gives the module's file, as <see cref="StepMaker"/> takes it.</param>
/// <param name="workDirectory">Where the runs work, used by nothing but <see cref="StepMaker"/> beside them.</param>
public sealed class FilmRuns(IModuleRunner runner, Func<string, CancellationToken, Task<string>> getModule, string workDirectory)
{
    private const long LargestAnswer = 64 << 20;

    /// <summary>Asks the questions off the calling thread.</summary>
    /// <param name="runs">The questions.</param>
    /// <param name="cancellationToken">Ends FFmpeg at once.</param>
    /// <returns>The answers, in the order of the questions.</returns>
    /// <exception cref="Core.Catalog.CatalogueException">FFmpeg could not be downloaded.</exception>
    /// <exception cref="IOException">A file could not be read, or the disk with the app's cache is full.</exception>
    public Task<IReadOnlyList<FilmRunResult>> RunAsync(IReadOnlyList<FilmRun> runs, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<FilmRunResult>>(async () =>
    {
        var module = await getModule(ModuleCatalogue.Ffmpeg, cancellationToken).ConfigureAwait(false);
        var folder = Directory.CreateDirectory(Path.Combine(workDirectory, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var answers = new FilmRunResult[runs.Count];
            List<ModuleJob> jobs =
            [
                .. runs.Select((run, index) => new ModuleJob(run.Inputs, [new ModuleOutput(FilmRun.OutputPath, Path.Combine(folder, $"{index}"), LargestAnswer)],
                    [new ModuleStage(ModuleCatalogue.Ffmpeg, [run.Arguments])], StepMaker.AuthorsLimits)),
            ];
            await runner.RunAsync(new ModuleWork(new Dictionary<string, string> { [ModuleCatalogue.Ffmpeg] = module }, jobs, StepLimits.RunsAtOnce(StepMaker.ExpectedMemory, isBackground: false), IsBackground: false, folder),
                progress: null, async (index, outcome) => answers[index] = new FilmRunResult(outcome.Problem, outcome.Log,
                    outcome.Problem is null ? await File.ReadAllBytesAsync(jobs[index].Outputs[0].HostPath, cancellationToken).ConfigureAwait(false) : []), cancellationToken).ConfigureAwait(false);
            return answers;
        }
        finally
        {
            StepMaker.DeleteWork(folder);
        }
    }, cancellationToken);
}
