using System.Text;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Steps;

namespace JustModIt.Manager.Creator.Films;

/// <summary>A question to FFmpeg about files.</summary>
/// <param name="Inputs">The files, read where they are.</param>
/// <param name="Arguments">FFmpeg's arguments, which write nothing or <see cref="OutputPath"/>.</param>
public sealed record FilmRun(IReadOnlyList<ModuleInput> Inputs, IReadOnlyList<string> Arguments)
{
    /// <summary>Where the run writes its answer.</summary>
    public const string OutputPath = "/out/answer";

    /// <summary>A question about the author's files of a film.</summary>
    /// <param name="film">The film's item of a plan, which gives the files as the step takes them.</param>
    /// <param name="arguments">FFmpeg's arguments, with the variables of those files.</param>
    /// <param name="inputs">Other files it takes.</param>
    internal static FilmRun Over(PlannedItem film, IEnumerable<string> arguments, params ReadOnlySpan<ModuleInput> inputs)
    {
        var run = FilmArguments.Run(arguments);
        return new FilmRun([.. inputs, .. film.Payloads.Select(file => new ModuleInput(file.ModulePath, file.File!.FullPath))], StepArguments.Expand(run.ToModuleRun(run.Module), film.ModulePaths)[0]);
    }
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
    /// <summary>How many questions are asked at once: each reads a whole film, so more would only fight over the disk.</summary>
    public const int MostAtOnce = 4;

    private const long LargestAnswer = 64 << 20;

    /// <summary>Asks the questions off the calling thread.</summary>
    /// <param name="runs">The questions.</param>
    /// <param name="cancellationToken">Ends FFmpeg at once.</param>
    /// <returns>The answers, in the order of the questions.</returns>
    /// <exception cref="Core.Catalog.CatalogueException">FFmpeg could not be downloaded.</exception>
    /// <exception cref="IOException">A file could not be read, or the disk with the app's cache is full.</exception>
    public async Task<IReadOnlyList<FilmRunResult>> RunAsync(IReadOnlyList<FilmRun> runs, CancellationToken cancellationToken)
    {
        var answers = new FilmRunResult[runs.Count];
        await RunAsync(runs, (index, answer) => answers[index] = answer, cancellationToken).ConfigureAwait(false);
        return answers;
    }

    /// <summary>Asks the questions off the calling thread, a few at a time in their order.</summary>
    /// <param name="runs">The questions.</param>
    /// <param name="answered">Takes each answer with its question's place as it comes, on any thread, since many films' answers would fill the memory.</param>
    /// <param name="cancellationToken">Ends FFmpeg at once.</param>
    /// <exception cref="Core.Catalog.CatalogueException">FFmpeg could not be downloaded.</exception>
    /// <exception cref="IOException">A file could not be read, or the disk with the app's cache is full.</exception>
    public Task RunAsync(IReadOnlyList<FilmRun> runs, Action<int, FilmRunResult> answered, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var module = await getModule(ModuleCatalogue.Ffmpeg, cancellationToken).ConfigureAwait(false);
        var folder = Directory.CreateDirectory(Path.Combine(workDirectory, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            List<ModuleJob> jobs =
            [
                .. runs.Select((run, index) => new ModuleJob(run.Inputs, [new ModuleOutput(FilmRun.OutputPath, Path.Combine(folder, $"{index}"), LargestAnswer)],
                    [new ModuleStage(ModuleCatalogue.Ffmpeg, [run.Arguments])], StepMaker.AuthorsLimits)),
            ];
            await runner.RunAsync(new ModuleWork(new Dictionary<string, string> { [ModuleCatalogue.Ffmpeg] = module }, jobs,
                    Math.Min(MostAtOnce, StepLimits.RunsAtOnce(StepMaker.ExpectedMemory, isBackground: false)), IsBackground: false, folder),
                progress: null, async (index, outcome) =>
                {
                    var answer = jobs[index].Outputs[0].HostPath;
                    answered(index, new FilmRunResult(outcome.Problem, outcome.Log, outcome.Problem is null ? await File.ReadAllBytesAsync(answer, cancellationToken).ConfigureAwait(false) : []));
                    File.Delete(answer);
                }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            StepMaker.DeleteWork(folder);
        }
    }, cancellationToken);
}
