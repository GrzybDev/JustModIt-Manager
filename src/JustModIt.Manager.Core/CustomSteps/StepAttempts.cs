using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>What became of a job's custom steps over all its goes at them.</summary>
internal sealed class StepAttempts
{
    private readonly Dictionary<string, StepFailure> _failures = new(PathComparison.Comparer);
    private readonly Dictionary<string, int> _made = new(StringComparer.Ordinal);

    /// <summary>Why packages the install may go without could not be made, by their paths.</summary>
    public IReadOnlyDictionary<string, StepFailure> Failures => _failures;

    /// <summary>How many steps gave their files or failed.</summary>
    public int Outcomes => _made.Values.Sum() + _failures.Count;

    /// <summary>How many goes in a row had no outcome.</summary>
    public int EmptyRounds { get; set; }

    /// <summary>How often the job made a step's files.</summary>
    /// <param name="step">The step, as any of the job's checks found it.</param>
    public int TimesMade(PendingStep step) => _made.GetValueOrDefault(step.Key);

    /// <summary>Notes that a step gave its files.</summary>
    /// <param name="step">The step.</param>
    public void Succeed(PendingStep step) => _made[step.Key] = TimesMade(step) + 1;

    /// <summary>Whether a step belongs to an add-on that failed, so nothing more is made for it.</summary>
    /// <param name="request">The install.</param>
    /// <param name="step">The step.</param>
    public bool HasFailed(InstallRequest request, PendingStep step) =>
        step.Part is { } part && _failures.ContainsKey(request.Parts[part].PackagePath);

    /// <summary>Notes that a step gave no file: the next check leaves its add-on out, while a package the install needs ends the job.</summary>
    /// <param name="request">The install.</param>
    /// <param name="step">The step.</param>
    /// <param name="problem">What went wrong.</param>
    /// <exception cref="InstallBlockedException">The install needs the step's package.</exception>
    public void Fail(InstallRequest request, PendingStep step, StepProblem problem)
    {
        var failure = new StepFailure(problem, step.Step.Outputs[0].Path);
        if (step.Part is not { } part)
        {
            throw new InstallBlockedException([new StepFailedIssue(failure)]);
        }

        _failures.TryAdd(request.Parts[part].PackagePath, failure);
    }
}
