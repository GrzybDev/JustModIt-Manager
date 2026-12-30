using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>The page of a custom step that runs a module of the author's own, which has a licence and may take several sets of files.</summary>
public sealed partial class ModuleStepViewModel : CustomStepViewModel
{
    /// <summary>Opens the page of a step.</summary>
    /// <param name="page">The project's page.</param>
    /// <param name="index">The step's place in the part shown.</param>
    /// <param name="item">The place in the step of the set of files to show.</param>
    public ModuleStepViewModel(ProjectPageViewModel page, int index, int item)
        : base(page, index, item)
    {
        Notice = new RuleRow("module") { Kind = RuleKind.Module, Path = Module };
    }

    /// <summary>The module's name, licence and source, which the hosting rules' card asks for as well.</summary>
    public RuleRow Notice { get; }

    public override bool ShowsItems => Items.Count > 1;

    public override string AddItemText => Strings.Creator_AddSet;

    public override string AddItemHint => Strings.Creator_AddSetHint;

    public override string MakeText => Strings.Creator_Trial;

    protected override bool IsOwn => true;

    private string Module => Step.Items[0].Runs[0].Module;

    internal override void Show()
    {
        Page.Review.ShowNotice(Notice);
        base.Show();
    }

    // The new set takes the same variables. The author's folders and what every set shares stay, and the other files are the set's own.
    protected override Task AddItemAsync()
    {
        var items = Step.Items;
        AddItems([items[0] with
        {
            Files = items[0].Files.Aggregate(items[0].Files, (files, file) => files.SetItem(file.Key, IsShared(file.Key, file.Value) ? file.Value : "")),
        }]);
        return Task.CompletedTask;

        bool IsShared(string variable, string path) => variable.StartsWith(StepItem.PayloadPrefix, StringComparison.Ordinal)
            && (IsFolder(path) || (items.Count > 1 && items.All(item => item.Files.GetValueOrDefault(variable) == path)));
    }

    protected override string ModuleText => Text.Format(Strings.Creator_ModuleTitle, ("file", CreatorWording.GameIndexName(Module)),
        ("size", Formats.FileSize(Session.Comparison?.FindAuthorFile(Module)?.Author?.Size ?? 0)));

    protected override void Describe(StepItemRow row, StepItem item)
    {
        (row.Icon, row.Name) = (Icons.Folder, ReviewViewModel.NameOf(row.Index));
        // A set is told by its game file, since the author's files may be the same in every one.
        row.Detail = GameWording.Join([item.Files.Where(file => file.Value.Length > 0 && !file.Key.StartsWith(StepItem.PayloadPrefix, StringComparison.Ordinal))
            .OrderBy(file => file.Key, StringComparer.Ordinal).Select(file => file.Value).FirstOrDefault() ?? "", Text.Format(Strings.Creator_FileCount, ("count", item.Files.Count))]);
    }

    protected override string Tell(StepRecord made) =>
        Text.Format(Strings.Creator_TrialDone, ("size", SizeOf(made)), ("time", Formats.Duration(TimeSpan.FromSeconds(made.Measured.CpuSeconds))));

    protected override StepRun RunOf(StepItem item, IReadOnlyList<string> arguments) => item.Runs[0] with { Arguments = [.. arguments] };

    protected override IReadOnlyList<string> ArgumentsOf(StepItem item) => [.. item.Runs[0].Arguments];
}
