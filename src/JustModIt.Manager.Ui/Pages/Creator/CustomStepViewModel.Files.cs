using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The files that the chosen result takes, by the variables its arguments name them with, and the arguments, which all results share.
public abstract partial class CustomStepViewModel
{
    private const string GameFile = "in";
    private const string Result = "out";

    /// <summary>What <see cref="PickAsync"/> picks: a file of the author's.</summary>
    protected const string AuthorFile = "pkg";

    /// <summary>What <see cref="PickAsync"/> picks: a folder of the author's.</summary>
    protected const string AuthorFolder = "folder";

    private int _filesOf = -1;

    /// <summary>What the buttons add: a game file, a file or a folder of the author's, or a result.</summary>
    public static IReadOnlyList<StepFileKind> FileKinds =>
        [.. new[] { GameFile, AuthorFile, AuthorFolder, Result }.Select(kind => new StepFileKind(kind, Text.Format(Strings.Creator_AddStepFile, ("kind", kind))))];

    /// <summary>What the variables in the arguments stand for.</summary>
    public static string ArgumentsHelp => Text.Format(Strings.Creator_ArgumentsHelp);

    /// <summary>The chosen result's files: the game's, the author's and the results.</summary>
    public ObservableCollection<StepFileRow> Files { get; } = [];

    /// <summary>The modules' arguments as a command line.</summary>
    [ObservableProperty]
    public partial string Arguments { get; set; } = "";

    /// <summary>What is wrong with the arguments, such as a variable that names no file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArgumentsProblem))]
    public partial IReadOnlyList<FindingLine> ArgumentsProblems { get; private set; } = [];

    public bool HasArgumentsProblem => ArgumentsProblems.Count > 0;

    /// <summary>What the author should know about the arguments; empty for nothing.</summary>
    public virtual string ArgumentsHint => "";

    /// <summary>The runs that arguments typed by the author stand for.</summary>
    /// <param name="item">A result as it is now.</param>
    /// <param name="arguments">The arguments.</param>
    protected abstract StepRun RunOf(StepItem item, IReadOnlyList<string> arguments);

    /// <summary>The arguments of a result as the author writes them.</summary>
    /// <param name="item">The result.</param>
    protected abstract IReadOnlyList<string> ArgumentsOf(StepItem item);

    /// <summary>Whether the step can do without a file.</summary>
    /// <param name="variable">The variable that names it.</param>
    protected virtual bool CanRemove(string variable) => true;

    [RelayCommand]
    private async Task AddFileAsync(string kind)
    {
        // A result asks for its place in its row, since it may go in place of a game file or be a new one.
        if (kind == Result)
        {
            Add(StepItem.OutputPrefix, "result", "");
        }
        else if (await PickAsync(kind).ConfigureAwait(true) is { } path)
        {
            Add(kind == GameFile ? StepItem.InputPrefix : StepItem.PayloadPrefix, NameOf(path), path);
        }
    }

    [RelayCommand]
    private async Task ChooseFileAsync(StepFileRow row)
    {
        if (row is { IsResult: true, HasPath: true } or { IsNew: true })
        {
            row.IsNew = false;
            Use(row, "");
        }
        else if (await PickAsync(row.Variable.StartsWith(StepItem.InputPrefix, StringComparison.Ordinal) || row.IsResult ? GameFile
            : row.Icon == Icons.Folder ? AuthorFolder : AuthorFile).ConfigureAwait(true) is { } path)
        {
            Use(row, path);
        }
    }

    [RelayCommand]
    private static void NameNewFile(StepFileRow row) => row.IsNew = true;

    [RelayCommand]
    private void RemoveFile(StepFileRow row) =>
        Change(step => step with { Items = [.. step.Items.Select(item => item with { Files = item.Files.Remove(row.Variable) })] });

    partial void OnArgumentsChanged(string value)
    {
        if (!WritesArguments)
        {
            return;
        }

        var arguments = Parse(value);
        Change(step => step with { Items = [.. step.Items.Select(item => ArgumentsOf(item).SequenceEqual(arguments) ? item : item with { Runs = [RunOf(item, arguments)] })] });
    }

    private ValueList<string> Parse(string text) => CommandLine.Parse(text, IsOwn ? "" : ModuleCatalogue.Ffmpeg);

    // Every result takes the same variables, as they share the arguments. A folder of the author's is most likely shared too.
    private void Add(string prefix, string name, string path)
    {
        var taken = Step.Items.SelectMany(item => item.Files.Keys).ToHashSet(StringComparer.Ordinal);
        var variable = prefix + name;
        for (var number = 2; taken.Contains(variable); number++)
        {
            variable = $"{prefix}{name}-{number.ToString(Text.Culture)}";
        }

        var isShared = prefix == StepItem.PayloadPrefix && IsFolder(path);
        Change(step => step with { Items = [.. step.Items.Select((item, index) => item with { Files = item.Files.SetItem(variable, index == _chosen || isShared ? path : "") })] });
    }

    /// <summary>
    /// Another result with the same arguments and variables. The author's folders and what every result shares stay, and the other
    /// files are the result's own.
    /// </summary>
    protected StepItem NewItem()
    {
        var items = Step.Items;
        return items[0] with
        {
            Files = items[0].Files.Aggregate(items[0].Files, (files, file) => files.SetItem(file.Key, IsShared(file.Key, file.Value) ? file.Value : "")),
        };

        bool IsShared(string variable, string path) => variable.StartsWith(StepItem.PayloadPrefix, StringComparison.Ordinal)
            && (IsFolder(path) || (items.Count > 1 && items.All(item => item.Files.GetValueOrDefault(variable) == path)));
    }

    // A result that takes the place of a game file goes with it when the step reads another file.
    private void Use(StepFileRow row, string path) => ChangeItem(_chosen, item => item with
    {
        Files = item.Files.Where(file => row.HasPath && row.Variable.StartsWith(StepItem.InputPrefix, StringComparison.Ordinal) && file.Key.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal) && file.Value == item.Files[row.Variable])
            .Aggregate(item.Files.SetItem(row.Variable, path), (files, file) => files.SetItem(file.Key, path)),
    });

    /// <summary>Lets the author pick a file or a folder for the step, and tells of one that lies where the step cannot take it.</summary>
    /// <param name="kind">What to pick.</param>
    /// <returns>Its path in the game or in the author's folder; null for none.</returns>
    protected async Task<string?> PickAsync(string kind)
    {
        if (kind == GameFile)
        {
            return await Page.Review.PickGameFileAsync().ConfigureAwait(true);
        }

        var pickers = Page.Services.Pickers;
        var folder = Session.Comparison?.AuthorDirectory;
        if (await (kind == AuthorFolder ? pickers.PickFolderAsync(Strings.Creator_PickFolderTitle, folder) : pickers.PickFileAsync(Strings.Creator_PickFileTitle, startIn: folder))
            .ConfigureAwait(true) is not { } picked)
        {
            return null;
        }

        Page.ClearProblem();
        var path = Page.Review.AuthorPathOf(picked);
        if (path is null)
        {
            Page.ShowProblem("", Strings.Creator_StepFileOutside);
        }

        return path;
    }

    private bool IsFolder(string path) => Session.Comparison is { } comparison && comparison.FindAuthorFile(path) is null;

    // A name the arguments can use, from the file's own.
    private static string NameOf(string path)
    {
        var name = string.Concat(System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant().Select(letter => char.IsAsciiLetterOrDigit(letter) ? letter : '-')).Trim('-');
        name = name[..Math.Min(name.Length, 24)];
        return StepArguments.IsName(name) ? name : "file";
    }

    private void ShowFiles(StepItem item, IReadOnlyList<PlanFinding> findings)
    {
        List<string> variables = [.. item.Files.Keys.OrderBy(variable => variable.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal))
            .ThenBy(variable => variable, StringComparer.Ordinal)];
        if (_filesOf != _chosen || !Files.Select(row => row.Variable).SequenceEqual(variables))
        {
            // Another result's rows are other rows, so a new file's path is asked for where it was.
            var known = (_filesOf == _chosen ? Files : []).ToDictionary(row => row.Variable);
            _filesOf = _chosen;
            Files.Clear();
            variables.ForEach(variable => Files.Add(known.GetValueOrDefault(variable) ?? new StepFileRow(variable, CanRemove(variable))));
        }

        var ofFiles = findings.ToLookup(finding => finding.Kind is not (FindingKind.StepUnknownVariable or FindingKind.StepArgumentsTooLong));
        foreach (var row in Files)
        {
            Fill(row, item.Files[row.Variable], ofFiles[true]);
        }

        if (WritesArguments && !Parse(Arguments).SequenceEqual(ArgumentsOf(item)))
        {
            Arguments = CommandLine.Format(ArgumentsOf(item));
        }

        ArgumentsProblems = Lines(ofFiles[false]);
        // A preset's page has no such rows and tells everything in the list of results.
        Problems = !WritesArguments ? [] : Lines(ofFiles[true].Where(finding => !Files.Any(row => IsAbout(finding, row, item.Files[row.Variable]))));
    }

    // A finding names a file by its path, or by its variable while it has none.
    private static bool IsAbout(PlanFinding finding, StepFileRow row, string path) =>
        finding.Path == row.Name || (path.Length > 0 && PackagePath.Comparer.Equals(finding.Path, path));

    private void Fill(StepFileRow row, string path, IEnumerable<PlanFinding> findings)
    {
        row.Edited = null;
        var game = Session.Comparison?.Game;
        var isPayload = row.Variable.StartsWith(StepItem.PayloadPrefix, StringComparison.Ordinal);
        row.IsResult = row.Variable.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal);
        var replaces = row.IsResult && game?.TryGetFile(path, out _) == true;
        row.IsNew = row.IsResult && (row.IsNew || (path.Length > 0 && !replaces));
        var isFolder = isPayload && path.Length > 0 && IsFolder(path);
        row.Icon = row.IsResult ? Icons.CircleCheck : isFolder ? Icons.Folder : isPayload ? Icons.File : Icons.Package;
        row.Kind = Text.Format(Strings.Creator_StepFileKind, ("kind", replaces ? "instead" : row.IsResult ? Result : isFolder ? AuthorFolder : isPayload ? AuthorFile : GameFile));
        if (Typed(row) != path)
        {
            row.Path = path;
        }

        var files = isFolder ? _operations[_chosen].FirstOrDefault()?.Planned.Item!.Payloads.Count(file => $"{StepItem.PayloadPrefix}{file.Name}" == row.Variable) ?? 0 : 0;
        row.Count = files > 0 ? " · " + Text.Format(Strings.Creator_FileCount, ("count", files)) : "";
        // A result without a place is asked for it, which says all.
        row.Findings = Lines(findings.Where(finding => IsAbout(finding, row, path) && !(row.IsAsking && finding.Kind == FindingKind.StepFileNotChosen)));
        row.Edited = edited => Use(edited, Typed(edited));

        static string Typed(StepFileRow row) => row.Path.Trim().Replace('\\', PackagePath.Separator);
    }

    private static IReadOnlyList<FindingLine> Lines(IEnumerable<PlanFinding> findings) => [.. findings.Select(finding => ReviewViewModel.Line(finding, isStep: true)).Distinct()];
}
