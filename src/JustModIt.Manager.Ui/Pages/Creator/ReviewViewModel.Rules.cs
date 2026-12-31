using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Rules;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Overlays;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

public sealed partial class ReviewViewModel
{
    private const string OwnCode = "own";
    private const string OtherTool = "other";

    private readonly Dictionary<string, RuleRow> _ruleRows = new(StringComparer.Ordinal);

    // The shared rows (SharedRowOf) whose files the author answers for one by one.
    private readonly HashSet<string> _separate = new(PackagePath.Comparer);

    /// <summary>
    /// The rules that wait for the author: those to fix or to answer, every added library, which counts as the authors'
    /// code until the author says otherwise, and what is only worth knowing.
    /// </summary>
    public ObservableCollection<RuleRow> OpenRules { get; } = [];

    /// <summary>The author's files that no step takes, until the author puts them in or leaves them out.</summary>
    public ObservableCollection<RuleRow> OutsideRules { get; } = [];

    /// <summary>The other rules, which the author accepted or answered, and the files the author leaves out.</summary>
    public ObservableCollection<RuleRow> AcceptedRules { get; } = [];

    [ObservableProperty]
    public partial string RulesState { get; private set; } = "";

    [ObservableProperty]
    public partial Tone RulesTone { get; private set; }

    /// <summary>The rules found nothing that keeps the site from taking the package.</summary>
    [ObservableProperty]
    public partial bool RulesMet { get; private set; }

    // A store library renamed away and replaced is found in both operations, and leaving out one leaves the other against
    // the rules.
    [RelayCommand]
    private void ExcludeRule(RuleRow rule)
    {
        if (IsAdvanced)
        {
            var steps = rule.Findings.Select(finding => finding.StepIndex).OfType<int>().Distinct().OrderDescending().ToList();
            _session.ChangePart(part => part with
            {
                Steps = new(steps.Aggregate(part.Steps.Items, (remaining, step) => remaining.RemoveAt(step))),
            });
            return;
        }

        ChooseAll(rule.Findings.Select(finding => RowOf(finding)?.Entry).OfType<ReviewEntry>()
            .Where(entry => entry.Choices.Contains(FileChoice.Skip)), _ => FileChoice.Skip);
    }

    // A file left out goes in the way the comparison proposes, e.g. as a patch, and one whose patch would not work goes in whole.
    [RelayCommand]
    private async Task IncludeRuleAsync(RuleRow rule)
    {
        var paths = rule.Findings.Where(finding => !finding.IsProgram).Select(finding => finding.Path!).ToHashSet(PackagePath.Comparer);
        if (IsAdvanced)
        {
            await PutInAsync(paths).ConfigureAwait(true);
            return;
        }

        ChooseAll(_session.Review?.Entries.Where(entry => paths.Contains(entry.File.Path)) ?? [],
            entry => entry.DefaultChoice == FileChoice.Skip ? entry.Including : FileChoice.Copy);
    }

    private void ChooseAll(IEnumerable<ReviewEntry> entries, Func<ReviewEntry, FileChoice> choose)
    {
        List<ReviewEntry> chosen = [.. entries];
        _session.ChangePart(part => chosen.Aggregate(part, (changed, entry) => changed.WithChoice(entry, choose(entry))));
    }

    [RelayCommand]
    private void Accept(string key) => _session.Change(project => project.Acknowledge(key));

    [RelayCommand]
    private void UndoAccept(string key) => _session.Change(project => project.Unacknowledge(key));

    [RelayCommand]
    private void AcceptRule(RuleRow rule) => Answer(rule, isAccepted: true);

    [RelayCommand]
    private void UndoRule(RuleRow rule) => Answer(rule, isAccepted: false);

    private void Answer(RuleRow rule, bool isAccepted)
    {
        if (rule.IsOutside)
        {
            _session.ChangePart(part => part.LeaveOut(PathsOf(rule), isAccepted));
            return;
        }

        _session.Change(project => KeysOf(rule).Aggregate(project, (changed, key) => isAccepted ? changed.Acknowledge(key) : changed.Unacknowledge(key)));
    }

    private static List<string> KeysOf(RuleRow rule) => [.. rule.Findings.Select(finding => finding.AcknowledgementKey).OfType<string>()];

    // Whose code a library is changes only the answer: a name, licence and source typed for it stay. A folder's row answers
    // for each of its libraries.
    [RelayCommand]
    private void MarkOwnCode(RuleRow rule) => _session.Change(project => PathsOf(rule).Aggregate(project, (changed, path) =>
        changed.LibraryNoticeOf(path) switch
        {
            null or { IsOwn: true } => changed,
            { License.Length: 0, SourceUrl.Length: 0 } notice when notice.Name.Length == 0 || notice.Name == LibraryNotice.NameAfterFile(path)
                => changed.WithoutLibraryNotice(path),
            var notice => changed.WithLibraryNotice(notice with { IsOwn = true }),
        }));

    [RelayCommand]
    private void MarkThirdParty(RuleRow rule) => _session.Change(project => PathsOf(rule).Aggregate(project, (changed, path) =>
        changed.LibraryNoticeOf(path) switch
        {
            { IsOwn: false } => changed,
            null => changed.WithLibraryNotice(new LibraryNotice(path, "", "", LibraryNotice.NameAfterFile(path))),
            var notice => changed.WithLibraryNotice(notice with { IsOwn = false }),
        }));

    private static IReadOnlyList<string> PathsOf(RuleRow rule) => rule.IsGroup ? rule.Members : [rule.Path];

    [RelayCommand]
    private void AnswerEach(RuleRow rule)
    {
        _separate.Add(SharedRowOf(rule.Findings[0])!);
        if (_session.Review is { } review)
        {
            ShowRules(review.Plan);
        }

        _page.CountRulesAgain();
    }

    // The author's word over the rules: a known tool, the package's own code, or another author's tool, which a library alone can be.
    [RelayCommand]
    private async Task ChangeToolAsync(string path)
    {
        var rules = _page.Creator.Options.Rules;
        List<DialogChoice> choices =
        [
            .. rules.ThirdPartyTools.Select(tool => new DialogChoice(tool.Id, Icons.Package, tool.Name, "")),
            new(OwnCode, Icons.FileCode, Strings.Creator_LibraryOwnCode, Strings.Creator_ToolChoiceOwnText),
        ];
        if (rules.IsLibrary(path))
        {
            choices.Add(new DialogChoice(OtherTool, Icons.Users, Strings.Creator_LibraryThirdParty, Strings.Creator_ToolChoiceOtherText));
        }

        var answer = await _page.Services.Dialogs.ShowAsync(new ChoiceDialogViewModel(
            Text.Format(Strings.Creator_ToolChoiceTitle, ("file", path)), Strings.Creator_ToolChoiceText, choices)).ConfigureAwait(true);
        switch (answer.Key)
        {
            case null:
                return;
            case OwnCode:
                _session.Change(project => project.WithToolChoice(path, "").WithoutLibraryNotice(path));
                break;
            case OtherTool:
                _session.Change(project => project.WithToolChoice(path, "")
                    .WithLibraryNotice(new LibraryNotice(path, "", "", LibraryNotice.NameAfterFile(path))));
                break;
            case var tool:
                _session.Change(project => project.WithToolChoice(path, tool).WithoutLibraryNotice(path));
                break;
        }
    }

    [RelayCommand]
    private void AddLibraryNotice(RuleRow rule) =>
        _session.Change(project => project.WithLibraryNotice(new LibraryNotice(rule.Path, "", "", rule.FileName, IsOwn: true)));

    [RelayCommand]
    private void RemoveLibraryNotice(RuleRow rule) => _session.Change(project => project.WithoutLibraryNotice(rule.Path));

    /// <summary>
    /// How a plan's rules stand, as their rows count them: errors to fix, questions to answer, the rows that wait for the author
    /// (those and every added library) and the others, accepted or answered; a row that only tells something counts nowhere.
    /// </summary>
    /// <param name="plan">The plan, of any cell.</param>
    internal (int Errors, int Questions, int Open, int Accepted) Tally(PackagePlan plan)
    {
        int errors = 0, questions = 0, open = 0, all = 0;
        foreach (var group in RuleGroups(plan))
        {
            var first = group.First();
            if (IsInformation(first.Kind))
            {
                continue;
            }

            var isError = first.Severity == FindingSeverity.Error && first.Kind is not (FindingKind.ThirdPartyTool or FindingKind.AddedLibrary);
            var blocks = group.Any(finding => finding.BlocksBuild);
            (errors, questions, all) = (errors + (isError ? 1 : 0), questions + (!isError && blocks ? 1 : 0), all + 1);
            open += blocks || first.Kind == FindingKind.AddedLibrary ? 1 : 0;
        }

        return (errors, questions, open, all - open);
    }

    // The author decides about a file, not about each operation the rules find it in, e.g. a store library renamed away and
    // replaced. Files that one answer covers share a row unless the author answers for each; those accepted earlier stand apart
    // from new ones that still ask.
    private IEnumerable<IGrouping<string, PlanFinding>> RuleGroups(PackagePlan plan)
    {
        var rules = plan.Findings.Where(finding => IsHosting(finding.Kind)).ToList();
        var asking = rules.Where(finding => finding.BlocksBuild || finding is { Kind: FindingKind.OutsideSteps, IsAcknowledged: false })
            .Select(finding => finding.Kind).ToHashSet();
        string? SharedKey(PlanFinding finding) => SharedRowOf(finding) is not { } row || _separate.Contains(row) ? null
            : $"{finding.Kind}:{row}{(finding.IsAcknowledged && asking.Contains(finding.Kind) ? ":accepted" : "")}";
        var shared = rules.GroupBy(SharedKey).Where(row => row.Key is not null && row.DistinctBy(finding => finding.Path, PackagePath.Comparer).Skip(1).Any())
            .Select(row => row.Key).ToHashSet();
        return rules.GroupBy(finding => SharedKey(finding) is { } row && shared.Contains(row) ? row : $"{finding.Kind}:{finding.ToolId ?? finding.Path}", StringComparer.Ordinal);
    }

    // The row a finding shares with others: the libraries of a folder without a licence, such as a loader's mods, and the files
    // that one rule finds, of which a package may hold hundreds. Null for a row of its own.
    private static string? SharedRowOf(PlanFinding finding) => finding.Kind switch
    {
        FindingKind.AddedLibrary when finding.AcknowledgementKey is null => CreatorWording.FolderOf(finding.Path!),
        FindingKind.CopyOfGameFile or FindingKind.WholeGameFile or FindingKind.WholeGameArchive
            or FindingKind.NotFromStore or FindingKind.LeftOutNotFromStore or FindingKind.LeftOutLikeOtherVersion
            or FindingKind.OutsideSteps or FindingKind.ChangedStoreFile => finding.Kind.ToString(),
        _ => null,
    };

    private void ShowRules(PackagePlan plan)
    {
        List<RuleRow> rows = [.. RuleGroups(plan).Select(found => RuleOf(found.Key, [.. found], plan))];
        ReviewRows.Remember(_ruleRows, rows);
        Controls.CardGrid.Sync(OutsideRules, [.. rows.Where(row => row.OffersSkip)]);
        Controls.CardGrid.Sync(OpenRules, [.. rows.Where(row => !row.OffersSkip && (!row.IsAccepted || row.IsLibrary))]);
        Controls.CardGrid.Sync(AcceptedRules, [.. rows.Where(row => row.IsAccepted && !row.IsLibrary)]);
        foreach (var row in rows)
        {
            ShowNotice(row);
        }

        var (errors, questions, _, _) = Tally(plan);
        RulesMet = errors == 0 && questions == 0;
        RulesTone = errors > 0 ? Tone.Danger : questions > 0 ? Tone.Warning : Tone.Success;
        RulesState = RulesMet
            ? Strings.Creator_RulesMet
            : GameWording.Join(
            [
                errors > 0 ? Text.Format(Strings.Creator_RulesErrors, ("count", errors)) : "",
                questions > 0 ? Text.Format(Strings.Creator_RulesQuestions, ("count", questions)) : "",
            ]);
    }

    private RuleRow RuleOf(string key, IReadOnlyList<PlanFinding> findings, PackagePlan plan)
    {
        var finding = findings[0];
        var tool = finding.ToolId is { } id ? _page.Creator.Options.Rules.ThirdPartyTools.FirstOrDefault(rule => rule.Id == id) : null;
        var carried = tool is null ? null : plan.Tools.FirstOrDefault(found => found.Id == tool.Id);
        var blocks = findings.Any(found => found.BlocksBuild);
        var kind = finding.Kind switch
        {
            FindingKind.ThirdPartyTool => RuleKind.Tool,
            FindingKind.AddedLibrary => RuleKind.Library,
            FindingKind.StepModule => RuleKind.Module,
            FindingKind.OutsideSteps => RuleKind.Outside,
            var found when IsInformation(found) => RuleKind.Information,
            _ when finding.Severity == FindingSeverity.Error => RuleKind.Error,
            _ => RuleKind.Accept,
        };
        var notice = kind == RuleKind.Library ? _session.Project.LibraryNoticeOf(finding.Path!) : null;
        var row = _ruleRows.GetValueOrDefault(key) ?? new RuleRow(key);
        row.Findings = findings;
        row.Kind = kind;
        row.Title = CreatorWording.RuleTitle(finding, tool is null ? ""
            : carried?.Recognized?.Version is { } version ? Text.Format(Strings.Creator_ToolVersion, ("tool", tool.Name), ("version", version))
            : tool.Name, _page.GameStoreName);
        row.ToolFiles = tool is not null && carried is not null ? CreatorWording.ToolFiles(tool, carried) : "";
        var writes = tool is null ? [] : PresetWrites(plan, tool, carried);
        row.WritesTitle = writes.Count > 0 ? Text.Format(Strings.Creator_ToolWrites, ("tool", tool!.Name)) : "";
        row.Writes = [.. writes.Select(write => write.Path)];
        row.WriteNotes = [.. writes.Select(write => Text.Format(Strings.Creator_ToolWrite, ("kind", write.IsFolder ? "folder" : "file")))];
        row.LooseFiles = tool is null || carried is null ? []
            : [.. carried.Paths.Where(path => !CreatorWording.IsInFolderOf(tool, carried, path))
                .Select(path => new ToolFile(path, Text.Format(Strings.Creator_FileOfTool, ("file", path), ("tool", tool.Name))))];
        ShowMembers(row, [.. findings.DistinctBy(found => found.Path, PackagePath.Comparer)]);
        row.Text = Text.Format(Strings.Creator_RuleText, ("kind", CreatorWording.KindOf(finding)), ("count", Math.Max(row.Members.Count, 1)), ("storeId", CheckStore),
            ("step", findings.All(IsCustom) ? "true" : "false"));
        var isOutside = kind == RuleKind.Outside && !finding.IsAcknowledged;
        row.Tone = kind == RuleKind.Error ? Tone.Danger
            : kind == RuleKind.Information || isOutside ? Tone.Info
            : blocks ? Tone.Warning
            : kind == RuleKind.Library && notice is null ? Tone.Neutral
            : Tone.Success;
        row.Icon = kind == RuleKind.Error ? Icons.CircleX
            : kind == RuleKind.Information ? Icons.Info
            : kind == RuleKind.Outside ? Icons.File
            : blocks || kind == RuleKind.Library ? Icons.FileCode
            : Icons.CircleCheck;
        var isChanged = finding.Kind == FindingKind.ChangedStoreFile;
        row.CanExclude = !isChanged && kind is RuleKind.Error or RuleKind.Information && findings.All(CanExclude);
        row.CanInclude = (IsLeftOut(finding.Kind) && !finding.IsAcknowledged) || (isChanged && !IsAdvanced && findings.Any(found => !found.IsProgram));
        row.OffersStoreCheck = isChanged && CanCheckFiles;
        row.Step = kind == RuleKind.Error && IsCustom(finding) ? finding.StepIndex : null;
        row.IsAccepted = !blocks && !isOutside && kind != RuleKind.Information;
        row.IsThirdParty = notice is { IsOwn: false };
        row.HasNotice = notice is not null;
        row.ToolId = finding.ToolId ?? "";
        row.Path = finding.Path ?? "";
        return row;
    }

    // The files of a row that answers for several, which stay unfolded and scrolled while they are the same.
    private void ShowMembers(RuleRow row, List<PlanFinding> files)
    {
        List<string> paths = files.Count > 1 ? [.. files.Select(file => file.Path!)] : [];
        List<string> notes = [.. files.Take(paths.Count).Select(file => row.IsLibrary ? Strings.Creator_LibraryOwnNote
            : file.Size is { } size ? Formats.FileSize(size) : "")];
        if (!paths.SequenceEqual(row.Members, StringComparer.Ordinal) || !notes.SequenceEqual(row.MemberNotes, StringComparer.Ordinal))
        {
            (row.Members, row.MemberNotes) = (paths, notes);
            row.Files = row.IsLibrary || !row.IsGroup ? null : GameWording.FoldedFiles(paths, notes);
        }

        if (row.IsLibraryGroup)
        {
            var folder = CreatorWording.FolderOf(paths[0]).TrimEnd(PackagePath.Separator);
            row.Title = Text.Format(Strings.Creator_LibraryGroupTitle, ("count", paths.Count), ("folder", folder), ("root", folder.Length == 0 ? "true" : "false"));
        }
        else if (row.IsGroup)
        {
            row.Title = Text.Format(Strings.Creator_RuleGroupTitle, ("kind", CreatorWording.KindOf(files[0])), ("count", paths.Count), ("store", _page.GameStoreName));
        }
    }

    // What the plan declares from the tool's preset: its files, then its folders, as the manifest names them.
    private static List<(string Path, bool IsFolder)> PresetWrites(PackagePlan plan, ThirdPartyTool tool, PlannedTool? carried) =>
    [
        .. plan.RuntimeFiles.Where(file => file.Tool == tool.Id).Select(file => (file.Path, false)),
        .. carried is null ? [] : plan.RuntimeFolders.Where(folder => tool.RuntimeFolders.Any(preset => PackagePath.Comparer.Equals(folder,
            carried.Folder.Length == 0 ? preset : carried.Folder + PackagePath.Separator + preset))).Select(folder => (folder + PackagePath.Separator, true)),
    ];

    /// <summary>
    /// Fills a row with the licence and source the project gives. Until the author gives a tool's, the preset's show, and the first
    /// edit makes them the author's.
    /// </summary>
    /// <param name="row">The row of a tool, a library or a module.</param>
    internal void ShowNotice(RuleRow row)
    {
        // Showing them does not write them back as an edit.
        row.Edited = null;
        var preset = row.IsTool ? _page.Creator.Options.Rules.ThirdPartyTools.FirstOrDefault(rule => rule.Id == row.ToolId)?.Preset : null;
        var own = row.IsTool ? _session.Project.ToolNotices.FirstOrDefault(notice => notice.ToolId == row.ToolId) : null;
        row.IsPreset = own is null && preset is not null;
        var (name, license, source, complete) = row.IsTool
            ? (own ?? preset) is { } tool
                ? ("", tool.License, tool.SourceUrl, tool.IsComplete)
                : ("", "", "", false)
            : _session.Project.LibraryNoticeOf(row.Path) is { } library
                ? (library.Name, library.License, library.SourceUrl, library.IsComplete)
                : ("", "", "", false);
        (row.LibraryName, row.License, row.Source, row.IsComplete) = (name, license, source, complete);
        row.KnownNotice = row.NeedsNotice && !complete ? _page.Creator.Library.KnownNotice(_session.Project.Id, row.IsTool ? row.ToolId : "", row.IsTool ? "" : row.Path) : null;
        row.UseNoticeText = row.KnownNotice is { } known ? Text.Format(Strings.Creator_UseNotice, ("project", ProjectCard.NameOf(known.Project))) : "";
        row.Edited = row.IsTool
            ? edited => _session.Change(project => project.WithToolNotice(new ToolNotice(edited.ToolId, edited.License, edited.Source)))
            : edited => _session.Change(project => project.WithLibraryNotice(
                new LibraryNotice(edited.Path, edited.License, edited.Source, edited.LibraryName, IsOwn: edited.IsLibrary && !edited.IsThirdParty)));
    }

    [RelayCommand]
    private void ShowStep(int step) => _page.OpenStep(step);

    private bool IsCustom(PlanFinding finding) => finding.StepIndex is { } step && _session.Part.Steps.ElementAtOrDefault(step) is CustomStep;

    // A custom step makes several files, so the one a rule is about is changed on its page.
    private bool CanExclude(PlanFinding finding) =>
        IsAdvanced ? finding.StepIndex is not null && !IsCustom(finding) : RowOf(finding)?.Entry?.Choices.Contains(FileChoice.Skip) == true;

    private OperationRow? RowOf(PlanFinding finding) =>
        finding.OperationIndex is { } index && _session.Review is { } review && index < review.Plan.Operations.Count
            ? _operationRows.GetValueOrDefault(KeyOf(review.Plan.Operations[index])) as OperationRow
            : null;
}
