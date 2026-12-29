using System.Text.Json.Serialization;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>What the step runner is to do, the one line of JSON it reads before it works.</summary>
/// <param name="Modules">The modules' files, as handles the runner has, by what stages call them.</param>
internal sealed record RunnerRequest(IReadOnlyDictionary<string, long> Modules);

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
/// <param name="Text">What a refused module needs.</param>
/// <param name="Refusal">Why a module cannot run.</param>
internal sealed record RunnerReport(RunnerReportKind Kind, string? Text = null, ModuleProblem? Refusal = null);

internal enum RunnerReportKind
{
    /// <summary>A module cannot run.</summary>
    Refused,

    /// <summary>Every module that can run is compiled.</summary>
    Ready,
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RunnerRequest))]
[JsonSerializable(typeof(RunnerReport))]
internal sealed partial class RunnerJsonContext : JsonSerializerContext;

/// <summary>How the step runner ends when it cannot work at all.</summary>
internal static class RunnerExitCodes
{
    /// <summary>The system does not let the runner make code, which a module becomes before it runs.</summary>
    public const int CodeForbidden = 122;
}
