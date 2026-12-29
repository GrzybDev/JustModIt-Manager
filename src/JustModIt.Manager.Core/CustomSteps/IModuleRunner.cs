using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>Runs modules in the sandbox; Core's tests use one that works on the files directly.</summary>
public interface IModuleRunner
{
    /// <summary>
    /// Whether this computer has both layers of the sandbox; the first look starts a program, so it is asked off the UI thread.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Runs every job and calls <paramref name="finished"/> once for each, with its problem when it failed, while the others go on.
    /// </summary>
    /// <param name="work">The jobs, whose modules' hashes the caller checked.</param>
    /// <param name="progress">Receives how far each job is; may be null.</param>
    /// <param name="finished">
    /// Takes a job's index and outcome, after which its outputs can be read and moved; what it throws ends every job and comes
    /// out of the call.
    /// </param>
    /// <param name="cancellationToken">Ends every job at once.</param>
    /// <exception cref="IOException">Something stopped the whole call, such as a full disk.</exception>
    Task RunAsync(ModuleWork work, IProgress<ModuleProgress>? progress, Func<int, ModuleOutcome, Task> finished, CancellationToken cancellationToken);

    /// <summary>What a <c>.wasm</c> file is, without running it.</summary>
    /// <param name="path">The file's full path.</param>
    /// <param name="cancellationToken">Stops the look.</param>
    /// <exception cref="RunnerBlockedException">The system did not start the program that looks.</exception>
    /// <exception cref="IOException">The file could not be read, or the program ended without an answer.</exception>
    Task<ModuleInfo> InspectAsync(string path, CancellationToken cancellationToken);
}

/// <summary>What one call of the runner does.</summary>
/// <param name="Modules">The modules' files, each compiled once, by what stages call them, such as an id or a hash.</param>
/// <param name="Jobs">The jobs, independent of each other.</param>
/// <param name="Parallel">How many runs may go on at once (<see cref="StepLimits.RunsAtOnce(long, bool)"/>).</param>
/// <param name="IsBackground">Lets every other program go first, not only those in front.</param>
/// <param name="TemporaryDirectory">Where the runs' temporary files lie; the caller deletes it.</param>
public sealed record ModuleWork(IReadOnlyDictionary<string, string> Modules, IReadOnlyList<ModuleJob> Jobs, int Parallel, bool IsBackground,
    string TemporaryDirectory);

/// <summary>Runs over the same files, such as those that make one film.</summary>
/// <param name="Inputs">The files the modules may read.</param>
/// <param name="Outputs">The files they make, which do not exist yet; one that no run writes ends up empty.</param>
/// <param name="Stages">What runs: a stage starts once every run of the one before has ended.</param>
/// <param name="Limits">What each run may take.</param>
public sealed record ModuleJob(IReadOnlyList<ModuleInput> Inputs, IReadOnlyList<ModuleOutput> Outputs, IReadOnlyList<ModuleStage> Stages,
    StepLimits Limits);

/// <summary>A file a module may read.</summary>
/// <param name="ModulePath">Where the module sees it, e.g. <c>/in/video.mp4</c>.</param>
/// <param name="HostPath">The file's full path.</param>
public sealed record ModuleInput(string ModulePath, string HostPath);

/// <summary>A file a module makes.</summary>
/// <param name="ModulePath">Where the module writes it, e.g. <c>/out/video.mp4</c>.</param>
/// <param name="HostPath">The file's full path.</param>
/// <param name="Limit">The most bytes it may have.</param>
public sealed record ModuleOutput(string ModulePath, string HostPath, long Limit);

/// <summary>Runs of one module that go on side by side.</summary>
/// <param name="Module">The module's key in <see cref="ModuleWork.Modules"/>.</param>
/// <param name="Runs">The arguments of each run, as <see cref="StepArguments.Expand"/> gives them.</param>
public sealed record ModuleStage(string Module, IReadOnlyList<IReadOnlyList<string>> Runs);

/// <summary>How far a job is.</summary>
/// <param name="Job">The job's index in <see cref="ModuleWork.Jobs"/>.</param>
/// <param name="Fraction">From 0 to 1, never going back.</param>
public sealed record ModuleProgress(int Job, double Fraction);

/// <summary>How a job ended.</summary>
/// <param name="Problem">Why it failed; null when every run ended well.</param>
/// <param name="Log">The end of what its modules wrote, without control characters.</param>
/// <param name="CpuSeconds">The processor time of all its runs.</param>
/// <param name="MemoryBytes">The most memory one run took.</param>
/// <param name="TemporaryBytes">The most bytes that lay in its temporary folder.</param>
public sealed record ModuleOutcome(StepProblem? Problem, string Log, double CpuSeconds, long MemoryBytes, long TemporaryBytes);

/// <summary>What a <c>.wasm</c> file is.</summary>
/// <param name="Problem">Why the sandbox cannot run it; null when it can.</param>
/// <param name="Detail">What <see cref="ModuleProblem.MissingImport"/> names, e.g. <c>env.log</c>; null for the others.</param>
public sealed record ModuleInfo(ModuleProblem? Problem, string? Detail);

/// <summary>Why the sandbox cannot run a file as a module.</summary>
public enum ModuleProblem
{
    /// <summary>The file is no WebAssembly.</summary>
    NotModule,

    /// <summary>The file is a WASI component, not a module compiled for <c>wasm32-wasip1</c>.</summary>
    Component,

    /// <summary>The module has no start function, so there is nothing to run.</summary>
    Library,

    /// <summary>The module shares its memory between threads.</summary>
    Threads,

    /// <summary>The module has more bytes than <see cref="PackageModule.MaxSize"/>.</summary>
    TooLarge,

    /// <summary>The module needs a function or a feature the sandbox lacks.</summary>
    MissingImport,
}
