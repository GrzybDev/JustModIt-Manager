namespace JustModIt.Manager.Core.Packages;

/// <summary>A WebAssembly module that a package's custom operations run, one of the app's own or one the package carries.</summary>
/// <param name="Id">What runs call it, a name by <see cref="StepArguments.IsName"/>.</param>
/// <param name="Sha256">The SHA-256 of the module's file in hex.</param>
/// <param name="Source">The payload entry holding it, under <c>files/</c>; null for one of the app's own.</param>
/// <param name="Size">The entry's size in bytes, needed with <paramref name="Source"/>.</param>
/// <param name="Notice">
/// The name of its entry among <see cref="PackageManifest.ThirdPartyNotices"/>, needed with <paramref name="Source"/>.
/// </param>
public sealed record PackageModule(string Id, string Sha256, string? Source = null, long? Size = null, string? Notice = null)
{
    /// <summary>The most bytes a module may have, since compiling one takes about 32 times its size in memory.</summary>
    public const int MaxSize = 32 << 20;

    /// <summary>The most bytes the modules that a package carries may have together.</summary>
    public const int MaxTotalSize = 2 * MaxSize;
}

/// <summary>
/// Makes files of the game on the player's computer by running modules in the sandbox over files of the game and of the package,
/// which an app without the sandbox cannot do, so it needs <see cref="PackageCapabilities.WasiSandbox"/> as well.
/// </summary>
public sealed record CustomOperation : PackageOperation
{
    public const int MaxTitleLength = 200;

    /// <summary>The most inputs, payloads and outputs together.</summary>
    public const int MaxNames = 64;

    /// <summary>The most package files its payloads name, a folder's each on its own.</summary>
    public const int MaxPayloadFiles = 4096;

    public const int MaxRuns = 256;

    /// <summary>The most pieces its runs make together.</summary>
    public const int MaxPieces = 10_000;

    /// <summary>The most characters the arguments of all its pieces have together (<see cref="StepArguments.LengthOf"/>).</summary>
    public const int MaxArgumentsLength = 2 << 20;

    public const int MaxResults = 8;

    /// <summary>The most bytes a file it reads or makes may have, and a run's memory and temporary files.</summary>
    public const long MaxBytes = 1L << 40;

    /// <summary>The most seconds of processor time it may name, and the longest piece of a film.</summary>
    public const int MaxSeconds = 1_000_000;

    /// <summary>The author's words for the step, which a player reads while its files are made; null for the app's own.</summary>
    public string? Title { get; init; }

    /// <summary>The game files the modules read, as the operations before this one leave them, by name.</summary>
    public required IReadOnlyDictionary<string, string> Inputs { get; init; }

    /// <summary>
    /// The package files they read, by name: an entry under <c>files/</c>, or a folder of entries when it ends in '/'.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Payloads { get; init; }

    /// <summary>Where the files they make go in the game, by name; the path of an input replaces that file.</summary>
    public required IReadOnlyDictionary<string, string> Outputs { get; init; }

    /// <summary>What runs, one after another over the same files.</summary>
    public required IReadOnlyList<ModuleRun> Runs { get; init; }

    /// <summary>What each set of originals gives, of which the first whose inputs all match is taken.</summary>
    public required IReadOnlyList<CustomResult> Results { get; init; }
}

/// <summary>One run of a module, or several side by side that each make a piece.</summary>
/// <param name="Module">The id of the module in <see cref="PackageManifest.Modules"/>.</param>
/// <param name="Args">Its arguments, with variables in braces (see <see cref="StepArguments"/>).</param>
/// <param name="Segments">The pieces it makes; null for a single run.</param>
public sealed record ModuleRun(string Module, IReadOnlyList<string> Args, StepSegments? Segments = null)
{
    public const int MaxArgs = 256;

    public const int MaxArgLength = 4096;
}

/// <summary>The pieces a run makes side by side, each the same length of a film.</summary>
/// <param name="Count">How many pieces.</param>
/// <param name="Length">The seconds each takes, with up to three decimals.</param>
public sealed record StepSegments(int Count, decimal Length);

/// <summary>The files that one set of originals gives.</summary>
/// <param name="Inputs">What every input holds, by name.</param>
/// <param name="Outputs">What every output then holds, by name.</param>
/// <param name="Measured">What making them took on the author's computer.</param>
public sealed record CustomResult(IReadOnlyDictionary<string, FileContent> Inputs, IReadOnlyDictionary<string, FileContent> Outputs,
    StepMeasure Measured);

/// <summary>What a custom operation took on the author's computer.</summary>
/// <param name="CpuSeconds">The processor time of all its runs.</param>
/// <param name="MemoryBytes">The most memory one run took.</param>
/// <param name="TemporaryBytes">The most bytes that lay in the runs' temporary folder.</param>
public sealed record StepMeasure(double CpuSeconds, long MemoryBytes, long TemporaryBytes);
