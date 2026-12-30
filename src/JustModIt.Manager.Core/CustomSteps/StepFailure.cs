using System.Text.Json.Serialization;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>Why a custom step gave no file.</summary>
public enum StepProblem
{
    /// <summary>This system cannot isolate the module.</summary>
    SandboxMissing,

    /// <summary>The system or an antivirus kept the runner from starting.</summary>
    Blocked,

    /// <summary>The module ended with an error or gave a file that may not be installed.</summary>
    ModuleFailed,

    OutOfMemory,

    TimedOut,

    /// <summary>The file differs from the one the package's authors checked.</summary>
    ResultDiffers,
}

/// <summary>A custom step that gave no file.</summary>
/// <param name="Problem">What went wrong.</param>
/// <param name="File">The file it was to make, the first of several, game-relative.</param>
public sealed record StepFailure(StepProblem Problem, string File)
{
    /// <summary>Whether another try on this computer could end otherwise, unlike a module that fails or gives other bytes.</summary>
    [JsonIgnore]
    public bool MayPass => Problem is not (StepProblem.ModuleFailed or StepProblem.ResultDiffers);
}
