using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>Writes a file that a custom step made before the install, taken from <see cref="StepResults"/>.</summary>
/// <param name="Path">The game-relative destination.</param>
/// <param name="Content">What the file holds.</param>
internal sealed record WriteResultStep(string Path, FileContent Content) : PackageStep;

/// <summary>A custom step as the check before an install played it.</summary>
/// <param name="Step">The step.</param>
/// <param name="Result">What the originals the game holds give.</param>
/// <param name="Inputs">What each of the step's inputs holds at its place in the install.</param>
/// <param name="Part">The optional part the step belongs to, counted from 0; null for a part the install needs.</param>
internal sealed record PendingStep(RunModulesStep Step, CustomResult Result, IReadOnlyList<SimulatedFile> Inputs, int? Part)
{
    /// <summary>The name of the file it makes, the first of several, for the player.</summary>
    public string File => Path.GetFileName(Step.Outputs[0].Path);

    /// <summary>Tells the step apart from others across checks: the hash of the first file it makes.</summary>
    public string Key => Result.Outputs[Step.Outputs[0].Name].Sha256;

    /// <summary>Whether every file the step makes is kept already.</summary>
    /// <param name="results">The files that custom steps made.</param>
    public bool IsMade(StepResults results) => Step.Outputs.All(output => results.Has(Result.Outputs[output.Name]));
}

/// <summary>An install can go ahead once files that custom steps make are there; nothing has changed yet.</summary>
/// <param name="request">The install, whose check found nothing else in the way.</param>
/// <param name="steps">The steps whose files are missing, in the order they run.</param>
internal sealed class StepsPendingException(InstallRequest request, IReadOnlyList<PendingStep> steps)
    : Exception($"{steps.Count} custom steps have files to make first.")
{
    public InstallRequest Request => request;

    public IReadOnlyList<PendingStep> Steps => steps;
}
