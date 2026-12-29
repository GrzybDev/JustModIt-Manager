using System.Text.Json.Serialization;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>What the step runner is to do, the one line of JSON it reads before it works.</summary>
/// <param name="Modules">The modules' files, as handles the runner has, by what stages call them.</param>
/// <param name="Temporary">The handle of the file that holds what modules write beside their declared outputs.</param>
/// <param name="Parallel">How many runs may go on at once.</param>
/// <param name="Jobs">The jobs; with none the runner only tells what the modules are.</param>
internal sealed record RunnerRequest(IReadOnlyDictionary<string, long> Modules, long Temporary, int Parallel, IReadOnlyList<RunnerJob> Jobs);

/// <summary>A <see cref="ModuleJob"/> with its files open.</summary>
/// <param name="Inputs">The files its modules may read.</param>
/// <param name="Outputs">The files they make.</param>
/// <param name="Stages">What runs.</param>
/// <param name="MemoryLimit">The bytes of memory each run may have.</param>
/// <param name="TemporaryLimit">The bytes of the temporary file that the job may hold.</param>
internal sealed record RunnerJob(IReadOnlyList<RunnerInput> Inputs, IReadOnlyList<RunnerOutput> Outputs, IReadOnlyList<ModuleStage> Stages,
    long MemoryLimit, long TemporaryLimit);

/// <summary>A file a module may read.</summary>
/// <param name="Path">Where the module sees it.</param>
/// <param name="Handle">The handle the runner has of it.</param>
internal sealed record RunnerInput(string Path, long Handle);

/// <summary>A file a module makes.</summary>
/// <param name="Path">Where the module writes it.</param>
/// <param name="Handle">The handle the runner has of it.</param>
/// <param name="Limit">The most bytes it may have.</param>
internal sealed record RunnerOutput(string Path, long Handle, long Limit);

/// <summary>One line the step runner writes, which the app trusts no more than the modules the runner runs.</summary>
/// <param name="Kind">What it tells.</param>
/// <param name="Job">The index of the job it is about.</param>
/// <param name="Run">For a run, its number within the job.</param>
/// <param name="Text">A line of the job's log, or what a refused module needs.</param>
/// <param name="Fraction">For <see cref="RunnerReportKind.Progress"/>, how far the job is by what its runs read, from 0 to 1.</param>
/// <param name="Refusal">Why a module cannot run.</param>
/// <param name="Problem">Why a finished job failed; null when every run ended well.</param>
/// <param name="MemoryBytes">The most memory one run of a finished job took.</param>
/// <param name="TemporaryBytes">The most bytes of the temporary file that a finished job held.</param>
internal sealed record RunnerReport(RunnerReportKind Kind, int Job = 0, int Run = 0, string? Text = null, double Fraction = 0,
    ModuleProblem? Refusal = null, StepProblem? Problem = null, long MemoryBytes = 0, long TemporaryBytes = 0);

internal enum RunnerReportKind
{
    /// <summary>A module cannot run, so the jobs that need it fail.</summary>
    Refused,

    /// <summary>Every module that can run is compiled.</summary>
    Ready,

    Started,

    Ended,

    Progress,

    Log,

    /// <summary>No run of the job goes on any more, so its files can be taken from the runner.</summary>
    Finished,

    /// <summary>The disk took no more bytes, which no module can do anything about.</summary>
    DiskFull,
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RunnerRequest))]
[JsonSerializable(typeof(RunnerReport))]
internal sealed partial class RunnerJsonContext : JsonSerializerContext;

/// <summary>How the step runner ends when it cannot work at all; the program that isolates it on Linux uses the same numbers.</summary>
internal static class RunnerExitCodes
{
    /// <summary>The system lacks the sandbox.</summary>
    public const int NoSandbox = 120;

    /// <summary>One of the files could not be opened.</summary>
    public const int NoFile = 121;

    /// <summary>The system does not let the runner make code, which a module becomes before it runs.</summary>
    public const int CodeForbidden = 122;
}
