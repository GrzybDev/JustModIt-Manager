using System.Text.Json.Serialization;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>What the step runner is to do, the one line of JSON it reads before it works.</summary>
/// <param name="Modules">The modules' files, as handles the runner has, by what stages call them.</param>
internal sealed record RunnerRequest(IReadOnlyDictionary<string, long> Modules);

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
