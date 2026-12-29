namespace JustModIt.Manager.Creator.Steps;

/// <summary>The list of the pieces that a run of a custom step makes, which the creator writes for the run that joins them.</summary>
public static class StepParts
{
    /// <summary>The variable that names the list, which no file of a step takes.</summary>
    public const string Variable = "pkg:parts";

    internal const string FileName = "parts.txt";
}
