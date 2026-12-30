using System.Globalization;
using System.Text.RegularExpressions;

namespace JustModIt.Manager.Core.Packages;

/// <summary>
/// The variables in the arguments of a <see cref="ModuleRun"/>: <c>{in:name}</c>, <c>{pkg:name}</c> and <c>{out:name}</c> for the
/// step's files, <c>{tmp}</c>, and <c>{segment:index}</c>, <c>{segment:start}</c>, <c>{segment:end}</c>, <c>{segment:length}</c>
/// and <c>{segment:seek}</c>, a second before the start, for the piece a run makes. Other text in braces stays, since modules such
/// as FFmpeg use braces themselves.
/// </summary>
public static partial class StepArguments
{
    // Longer than the time of any piece a package may name.
    private const int LongestNumber = 16;

    /// <summary>Whether a text can name a module or a file of a step, a letter and up to 31 more letters, digits and hyphens.</summary>
    /// <param name="name">The name, in lower case; null is none.</param>
    public static bool IsName(string? name) => name is not null && Name().IsMatch(name);

    /// <summary>Where a module sees a file of its step, e.g. <c>/in/video.mp4</c>.</summary>
    /// <param name="variable">The variable that names the file, without braces, e.g. <c>in:video</c>.</param>
    /// <param name="path">The path the package gives the file, whose extension the module sees; one ending in '/' is a folder.</param>
    public static string PathOf(string variable, string path) => $"/{variable.Replace(':', '/')}{Path.GetExtension(path)}";

    /// <summary>The variables of a run, without braces, that name neither a file of its step nor a piece the run makes.</summary>
    /// <param name="run">The run.</param>
    /// <param name="paths">The step's files by the variables that name them.</param>
    public static IEnumerable<string> Unknown(ModuleRun run, IReadOnlyDictionary<string, string> paths) =>
        run.Args.SelectMany(arg => Variable().Matches(arg)).Select(NameOf).Where(name => ValueOf(name, paths, run.Segments, 0) is null);

    /// <summary>
    /// The room that a run's arguments take over all its pieces once every variable is filled in, in characters, each argument with
    /// one more for its end and a variable that names no file with sixteen.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="paths">The step's files by the variables that name them.</param>
    public static long LengthOf(ModuleRun run, IReadOnlyDictionary<string, string> paths) => (run.Segments?.Count ?? 1) * run.Args.Sum(arg =>
        1L + arg.Length + Variable().Matches(arg).Sum(match => (paths.GetValueOrDefault(NameOf(match))?.Length ?? LongestNumber) - match.Length));

    /// <summary>Whether an operation's runs have no more and no longer arguments than a package may name.</summary>
    /// <param name="runs">The operation's runs.</param>
    /// <param name="paths">The step's files by the variables that name them.</param>
    public static bool AreWithinLimits(IReadOnlyCollection<ModuleRun> runs, IReadOnlyDictionary<string, string> paths) =>
        runs.All(run => run.Args.Count <= ModuleRun.MaxArgs && run.Args.All(arg => arg.Length <= ModuleRun.MaxArgLength))
        && runs.Sum(run => LengthOf(run, paths)) <= CustomOperation.MaxArgumentsLength;

    /// <summary>The arguments of a run with every variable filled in, once for each piece it makes.</summary>
    /// <param name="run">The run, whose variables are all known.</param>
    /// <param name="paths">Where the module sees each file of its step (<see cref="PathOf"/>), by the variable that names it.</param>
    public static IReadOnlyList<IReadOnlyList<string>> Expand(ModuleRun run, IReadOnlyDictionary<string, string> paths) =>
    [
        .. Enumerable.Range(0, run.Segments?.Count ?? 1).Select(IReadOnlyList<string> (index) =>
            [.. run.Args.Select(arg => Variable().Replace(arg, match => ValueOf(NameOf(match), paths, run.Segments, index) ?? match.Value))]),
    ];

    private static string NameOf(Match match) => match.Value[1..^1];

    private static string? ValueOf(string variable, IReadOnlyDictionary<string, string> paths, StepSegments? segments, int index) =>
        (variable, segments) switch
        {
            ("tmp", _) => "/tmp",
            ("segment:index", not null) => index.ToString(CultureInfo.InvariantCulture),
            ("segment:start", { Length: var length }) => Seconds(index * length),
            ("segment:end", { Length: var length }) => Seconds((index + 1) * length),
            ("segment:length", { Length: var length }) => Seconds(length),
            ("segment:seek", { Length: var length }) => Seconds(Math.Max(0, (index * length) - 1)),
            _ => paths.GetValueOrDefault(variable),
        };

    private static string Seconds(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    [GeneratedRegex(@"\{(?:tmp|(?:in|pkg|out|segment):[^{}]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();
}
