using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The custom steps of an advanced part: what the pages change in them and their rows among the other steps.
public sealed partial class ReviewViewModel
{
    private const int FindingsShown = 3;

    /// <summary>
    /// Puts a changed custom step into the part shown. The steps that copied the files it takes now go with the same change, and a toast
    /// offers them back.
    /// </summary>
    /// <param name="index">The place of the step it replaces.</param>
    /// <param name="step">The step.</param>
    internal void ChangeCustom(int index, CustomStep step)
    {
        var part = _session.Part;
        var changed = part.WithCustomStep(step, index);
        if (changed.Steps.Count < part.Steps.Count)
        {
            List<(int Index, ProjectStep Step)> taken = [.. part.Steps.Index().Where(each => each.Item is CopyFileStep && !changed.Steps.Contains(each.Item))];
            Follow([.. Places().Where(place => !taken.Exists(gone => gone.Index == place))]);
            ShowWayBack(Icons.Info, Text.Format(Strings.Creator_CopiesTaken, ("count", taken.Count)), () => PutBack(part.Name, taken));
        }

        _session.ChangePart(_ => changed);
    }

    /// <summary>The plans of the part's versions that run a step, the chosen version's first.</summary>
    /// <param name="step">The step's place.</param>
    internal List<PackagePlan> PlansOf(int step) =>
        [.. PartPlans().Where(plan => plan.Operations.Any(operation => operation.StepIndex == step && operation.Item is not null)).OrderByDescending(plan => ReferenceEquals(plan, _session.Review?.Plan))];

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

    /// <summary>How a list names one of a step's results.</summary>
    /// <param name="index">Its place in the step.</param>
    internal static string NameOf(int index) => Text.Format(Strings.Creator_SetName, ("number", index + 1));

    // The author's module that the step runs.
    private static string ModuleOf(CustomStep step) => step.Items.SelectMany(item => item.Runs).Select(run => run.Module).FirstOrDefault("");

    private static string NameOf(CustomStep step) => step.Title.Length > 0 ? step.Title : Strings.Creator_CustomModule;

    private static string DetailOf(CustomStep step) => GameWording.Join(
    [
        CreatorWording.GameIndexName(ModuleOf(step)),
        Text.Format(Strings.Creator_ResultCount, ("count", step.Items.Sum(item => item.Files.Keys.Count(variable => variable.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal))))),
    ]);

    // A finding names the result it is about, unless the step has one or shares what is wrong, such as an argument.
    private static List<FindingLine> LinesOf(CustomStep step, PackagePlan plan, IEnumerable<PlanFinding> findings)
    {
        List<FindingLine> lines =
        [
            .. findings.Select(finding => (Line: Line(finding, isStep: true), Finding: finding))
                .Select(found => step.Items.Count < 2 || found.Finding.Kind is FindingKind.StepUnknownVariable or FindingKind.StepArgumentsTooLong ? found.Line
                    : found.Line with { Text = Text.Format(Strings.Creator_ItemFinding, ("item", NameOf(plan.Operations[found.Finding.OperationIndex!.Value].Item!.Index)), ("finding", found.Line.Text)) })
                .Distinct(),
        ];
        return lines.Count <= FindingsShown ? lines
            : [.. lines[..FindingsShown], new FindingLine(Text.Format(Strings.Creator_MoreFindings, ("count", lines.Count - FindingsShown)), Tone.Neutral)];
    }
}
