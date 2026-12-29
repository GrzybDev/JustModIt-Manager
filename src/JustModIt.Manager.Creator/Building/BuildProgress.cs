namespace JustModIt.Manager.Creator.Building;

public enum BuildStage
{
    /// <summary>Making sure the files are as the plan saw them.</summary>
    Checking,

    Copying,

    /// <summary>Hashing the original a patch is made against.</summary>
    HashingOriginal,

    CreatingPatch,

    /// <summary>Hashing the game's own files that the package's software changes while the game runs, for the manifest.</summary>
    HashingRuntimeFiles,

    WritingManifest,

    /// <summary>Making the files of custom steps, before any package is written.</summary>
    MakingResults,
}

/// <summary>How far the making of custom steps' files has got.</summary>
/// <param name="File">The name of the file being made, the first of those made side by side.</param>
/// <param name="Number">Its place among the files to make, from 1.</param>
/// <param name="Count">How many files are to be made.</param>
/// <param name="Fraction">How much of them all is done, from 0 to 1.</param>
/// <param name="Left">How long the rest takes at the pace so far; null until that tells something.</param>
public sealed record StepMakingProgress(string File, int Number, int Count, double Fraction, TimeSpan? Left);

/// <summary>
/// Progress of a package build, weighted by bytes: a copy counts its file, a patch its original (hashed) and the
/// author's file (encoded).
/// </summary>
/// <param name="Stage">What the build is doing.</param>
/// <param name="CurrentFile">
/// The game path of the copy or patch being written, or the name of a custom step's file; null while checking or writing the manifest.
/// </param>
/// <param name="FileNumber">The file being worked on, counting copies, patches and custom steps' files from 1.</param>
/// <param name="FileCount">Those files in all.</param>
/// <param name="BytesDone">Weighted bytes done so far.</param>
/// <param name="BytesTotal">Weighted bytes of the whole build.</param>
public readonly record struct BuildProgress(BuildStage Stage, string? CurrentFile, int FileNumber, int FileCount, long BytesDone,
    long BytesTotal);
