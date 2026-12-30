using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Overlays;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The custom steps of an advanced part: adding one, what the pages change in them and their rows among the other steps.
public sealed partial class ReviewViewModel
{
    private const string Films = "films";
    private const string OwnModule = "module";
    private const int FindingsShown = 3;

    /// <summary>The creator's library page, which tells whether this computer has the sandbox.</summary>
    public CreatorPageViewModel Creator => _page.Creator;

    /// <summary>A module the author chose is being looked at, which starts a program.</summary>
    [ObservableProperty]
    public partial bool IsInspecting { get; private set; }

    [RelayCommand]
    private async Task AddCustomAsync()
    {
        _page.ClearProblem();
        var answer = await _page.Services.Dialogs.ShowAsync(new ChoiceDialogViewModel(Strings.Creator_CustomTitle, Strings.Creator_CustomText,
        [
            new DialogChoice(Films, Icons.Film, Strings.Creator_CustomFfmpeg, Strings.Creator_CustomFilms),
            new DialogChoice(OwnModule, Icons.Package, Strings.Creator_CustomModule, Strings.Creator_CustomModuleText),
        ])).ConfigureAwait(true);
        if (answer.Key == Films)
        {
            AddCustom(_session.Comparison is not { } comparison ? FilmStepViewModel.StepOf(null, null)
                : await Task.Run(() => FilmStepViewModel.StepOf(FilmMatch.Of(comparison, FilmMatch.SubtitleExtensions), FilmMatch.FontsFolder(comparison))).ConfigureAwait(true));
        }
        else if (answer.Key == OwnModule && await PickModuleAsync().ConfigureAwait(true) is { } module)
        {
            AddCustom(new CustomStep { Items = [new StepItem { Runs = [new StepRun(module, [])] }] });
        }
    }

    // A module lies in the author's folder like every file of a package, and one the sandbox cannot run is refused at once.
    private async Task<string?> PickModuleAsync()
    {
        if (_session.Comparison is not { } comparison || await _page.Services.Pickers.PickFileAsync(Strings.Creator_PickFileTitle,
            new FileKind(Strings.Creator_CustomModule, ".wasm"), comparison.AuthorDirectory).ConfigureAwait(true) is not { } file)
        {
            return null;
        }

        if (AuthorPathOf(file) is not { } path)
        {
            _page.ShowProblem("", Strings.Creator_ModuleOutside);
            return null;
        }

        var (problem, detail) = ("", "");
        try
        {
            IsInspecting = true;
            var info = await Task.Run(() => Creator.Services.Context.Steps!.InspectAsync(file, CancellationToken.None)).ConfigureAwait(true);
            (problem, detail) = (info.Problem?.ToString() ?? "", info.Detail ?? "");
        }
        catch (RunnerBlockedException)
        {
            problem = nameof(StepProblem.Blocked);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = "Unreadable";
        }
        finally
        {
            IsInspecting = false;
        }

        if (problem.Length > 0)
        {
            _page.ShowProblem("", Text.Format(Strings.Creator_ModuleProblem, ("problem", problem), ("file", CreatorWording.GameIndexName(path)), ("detail", detail)));
            return null;
        }

        return path;
    }

    private void AddCustom(CustomStep step)
    {
        ChangeCustom(null, step);
        _page.OpenStep(_session.Part.Steps.Count - 1);
    }

    /// <summary>
    /// Puts a custom step into the part shown. The steps that copied the files it takes now go with the same change, and a toast
    /// offers them back.
    /// </summary>
    /// <param name="index">The place of the step it replaces; null adds it at the end.</param>
    /// <param name="step">The step.</param>
    internal void ChangeCustom(int? index, CustomStep step)
    {
        var part = _session.Part;
        var changed = part.WithCustomStep(step, index);
        if (changed.Steps.Count < part.Steps.Count + (index is null ? 1 : 0))
        {
            List<(int Index, ProjectStep Step)> taken = [.. part.Steps.Index().Where(each => each.Item is CopyFileStep && !changed.Steps.Contains(each.Item))];
            Follow([.. Places().Where(place => !taken.Exists(gone => gone.Index == place)).Select(place => (int?)place), .. index is null ? new int?[1] : []]);
            ShowWayBack(Icons.Info, Text.Format(Strings.Creator_CopiesTaken, ("count", taken.Count)), () => PutBack(part.Name, taken));
        }

        _session.ChangePart(_ => changed);
    }

    /// <summary>What makes a step's results on the versions that run it, the chosen version's first.</summary>
    /// <param name="step">The step's place.</param>
    internal List<StepOperation> OperationsOf(int step) =>
    [
        .. PartCells().OrderByDescending(cell => cell == _session.Selected).SelectMany(cell => _session.ReviewOf(cell)?.Plan is not { } plan ? [] : plan.Operations.Index()
            .Where(operation => operation.Item.StepIndex == step && operation.Item.Item is not null)
            .Select(operation => new StepOperation(GameWording.StoreName(cell.Version.Store), operation.Item,
                [.. plan.Findings.Where(finding => finding.OperationIndex == operation.Index && finding.Kind != FindingKind.StepModule)]))),
    ];

    /// <summary>The step's row in the list of steps.</summary>
    /// <param name="step">The step's place.</param>
    internal StepRow? RowOf(int step) => _steps.ElementAtOrDefault(step);

    /// <summary>Tells again which custom steps have all their files made, once the plans or the project's record changed.</summary>
    internal void ShowMade()
    {
        var operations = PartPlans().SelectMany(plan => plan.Operations).ToLookup(operation => operation.StepIndex);
        foreach (var row in _steps)
        {
            // A row stands for whichever step is at its place now.
            var tells = row is { Kind: OperationKind.Custom, HasProblem: false };
            row.IsMade = tells && operations[row.Index].Any() && operations[row.Index].All(operation => _page.MadeOf(operation) is not null);
            row.MadeText = tells ? Text.Format(Strings.Creator_FilmState, ("state", row.IsMade ? "Ready" : "NotMade")) : "";
        }

        _page.StepPage?.Show();
    }

    /// <summary>How a list names one of a step's results: a film by its path, a set of files by its number.</summary>
    /// <param name="step">The step.</param>
    /// <param name="index">The result's place in it.</param>
    internal static string NameOf(CustomStep step, int index) => step.RunsOwnModule ? Text.Format(Strings.Creator_SetName, ("number", index + 1))
        : step.Items[index].Files.GetValueOrDefault(FilmStepViewModel.Film, "");

    private static string NameOf(CustomStep step) =>
        step.Title.Length > 0 ? step.Title : step.RunsOwnModule ? Strings.Creator_CustomModule : FilmStepViewModel.PresetName(step.Preset);

    private static string ModuleOf(CustomStep step) => step.RunsOwnModule ? CreatorWording.GameIndexName(step.Items[0].Runs[0].Module) : Strings.Creator_CustomFfmpeg;

    private static string DetailOf(CustomStep step) => GameWording.Join(
    [
        ModuleOf(step),
        !step.RunsOwnModule ? Text.Format(Strings.Creator_FilmCount, ("count", step.Items.Count(item => item.Files.Count > 0))) : Text.Format(Strings.Creator_ResultCount, ("count", step.Items.Sum(item => item.Files.Keys.Count(variable => variable.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal))))),
    ]);

    // A finding names the result it is about, unless the step has one or shares what is wrong, such as an argument.
    private static List<FindingLine> LinesOf(CustomStep step, PackagePlan plan, IEnumerable<PlanFinding> findings)
    {
        // Told apart before they are worded, since a step may have hundreds of films to say the same of.
        var found = findings.Select(finding => (Finding: finding, Item: step.Items.Count < 2 || finding.Kind is FindingKind.StepUnknownVariable or FindingKind.StepArgumentsTooLong || FilmStepViewModel.IsShared(step, finding) ? null
                : plan.Operations[finding.OperationIndex!.Value].Item?.Index)).DistinctBy(each => (each.Finding.Kind, each.Finding.Path, each.Finding.RelatedPath, each.Item)).ToList();
        List<FindingLine> lines = [.. found.Take(FindingsShown).Select(each => Line(each.Finding, isStep: true) with
        {
            Text = (FilmStepViewModel.Missing(step, each.Finding) ?? CreatorWording.Finding(each.Finding, isStep: true)) is var text && each.Item is { } item
                ? Text.Format(Strings.Creator_ItemFinding, ("item", NameOf(step, item)), ("finding", text)) : text,
        })];
        return found.Count <= FindingsShown ? lines : [.. lines, new FindingLine(Text.Format(Strings.Creator_MoreFindings, ("count", found.Count - FindingsShown)), Tone.Neutral)];
    }
}
