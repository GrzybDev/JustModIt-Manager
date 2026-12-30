using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>
/// The page of a custom step that runs FFmpeg, whose results are the game's films: what is done to them, a preset or arguments of
/// the author's own, and for a preset the author's files that go with each film.
/// </summary>
public sealed partial class FilmStepViewModel : CustomStepViewModel
{
    /// <summary>The variable that names the game's film.</summary>
    internal const string Film = StepItem.InputPrefix + "video";

    /// <summary>The variable that names the film made of it.</summary>
    internal const string MadeFilm = StepItem.OutputPrefix + "video";

    /// <summary>The variable that names a film's subtitles.</summary>
    internal const string Subtitles = StepItem.PayloadPrefix + "subtitles";

    /// <summary>The variable that names the folder with the fonts of all subtitles.</summary>
    internal const string Fonts = StepItem.PayloadPrefix + "fonts";

    /// <summary>The variable that names a recording for a film.</summary>
    internal const string Audio = StepItem.PayloadPrefix + "audio";

    private const string PlaceOption = "place";
    private const string InsteadPlace = "instead";
    private const string BesidePlace = "beside";

    // A film that grows this much is worth a word; most grow a little.
    private const double LargerFrom = 1.5;

    // FFmpeg that is on this computer already answers sooner, so the page does not flash.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(0.5);

    // The preset the author chose last, while its files are looked for.
    private string _wanted = "";

    /// <summary>Opens the page of a step and has FFmpeg downloaded when this computer lacks it.</summary>
    /// <param name="page">The project's page.</param>
    /// <param name="index">The step's place in the part shown.</param>
    /// <param name="item">The place in the step of the film to show.</param>
    public FilmStepViewModel(ProjectPageViewModel page, int index, int item)
        : base(page, index, item) => _ = FetchAsync();

    /// <summary>FFmpeg is being downloaded, once per computer.</summary>
    [ObservableProperty]
    public partial bool IsFetching { get; private set; }

    public static string FetchingText => Text.Format(Strings.Creator_ModuleFetching, ("size", DownloadSize));

    /// <summary>Why FFmpeg cannot tell anything of the films, such as that it could not be downloaded; empty while it can.</summary>
    [ObservableProperty]
    public partial string FfmpegProblem { get; private set; } = "";

    /// <summary>What can be done to the films.</summary>
    public ObservableCollection<FilmChoice> Presets { get; } = [];

    /// <summary>A preset writes the arguments, and the page asks only for what they need.</summary>
    public bool HasPreset => Step.Preset.Length > 0;

    /// <summary>The films get another sound track rather than subtitles.</summary>
    public bool IsAudio => Step.Preset == CustomStep.AudioPreset;

    /// <summary>Whether a recording goes in place of the film's own sound tracks or beside them.</summary>
    public ObservableCollection<FilmChoice> PlaceChoices { get; } = [];

    public string EmptyText => Text.Format(Strings.Creator_FilmsEmptyText, ("preset", Step.Preset));

    /// <summary>How many of the game's films the author's files belong to by their names; empty while nothing tells.</summary>
    [ObservableProperty]
    public partial string MatchedText { get; private set; } = "";

    /// <summary>The step has no film yet, since no file belongs to one by its name.</summary>
    public bool IsEmptyPreset => HasPreset && Items.Count == 0 && !Unmatched.Any(file => file.Film is not null);

    /// <summary>The author's files that belong to no film, each to be given one by hand, or to one that is not on the list.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<UnmatchedFile> Unmatched { get; private set; } = [];

    /// <summary>What a preset runs for the chosen film, to read.</summary>
    [ObservableProperty]
    public partial string PresetArguments { get; private set; } = "";

    /// <summary>Which preset the arguments come from.</summary>
    [ObservableProperty]
    public partial string ArgumentsFrom { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowArgumentsText), nameof(ShowArgumentsIcon))]
    public partial bool ShowsArguments { get; private set; }

    public string ShowArgumentsText => ShowsArguments ? Strings.GamePage_CollapseChoice : Strings.Creator_ShowArguments;

    public Avalonia.Media.Geometry ShowArgumentsIcon => ShowsArguments ? Icons.ChevronUp : Icons.ChevronDown;

    public override bool HasFiles => Items.Count > 0;

    public override bool WritesArguments => !HasPreset;

    public override bool ShowsMaking => HasFiles && !HasPreview;

    public override bool ShowsItems => true;

    public override string ItemsName => Strings.Creator_Films;

    public override string AddItemText => Strings.Creator_AddFilm;

    public override string AddItemHint => "";

    public override string ArgumentsHint => Strings.Creator_ArgumentsOwn;

    public override string MakeText => Strings.Creator_MakeFilm;

    public override string? MakeHint => Strings.Creator_MakeFilmHint;

    protected override bool IsOwn => false;

    protected override string ModuleText => Strings.Creator_CustomFfmpeg;

    private static string DownloadSize => Formats.FileSize(ModuleCatalogue.Newest(ModuleCatalogue.Ffmpeg).DownloadSize);

    // The author's file of each film.
    private string Second => IsAudio ? Audio : Subtitles;

    /// <summary>What is done to the films, in the words of the page's pills.</summary>
    /// <param name="preset">The preset; empty for arguments of the author's own.</param>
    internal static string PresetName(string preset) => Text.Format(Strings.Creator_FilmPreset, ("preset", preset));

    /// <summary>A step that draws the author's subtitles into the films they belong to by their names.</summary>
    /// <param name="match">The films with their subtitles; null while nothing tells.</param>
    /// <param name="fonts">The author's folder with fonts; null for none.</param>
    internal static CustomStep StepOf(FilmMatch? match, string? fonts) => new() { Preset = CustomStep.SubtitlesPreset, Items = ItemsOf(CustomStep.SubtitlesPreset, match, fonts ?? "") };

    /// <summary>What a preset's film lacks, as the page says it, since its author never sees the variables.</summary>
    /// <param name="step">The step.</param>
    /// <param name="finding">What is wrong with it.</param>
    /// <returns>Null for anything but a missing file of a preset's.</returns>
    internal static string? Missing(CustomStep step, PlanFinding finding) => step.Preset.Length == 0 || finding.Kind != FindingKind.StepFileNotChosen ? null
        : Text.Format(Strings.Creator_FilmProblem, ("problem", IsShared(step, finding) ? "NoFonts" : step.Preset == CustomStep.AudioPreset ? "NoAudio" : "NoSubtitles"));

    /// <summary>Whether a preset's missing file is the fonts that all of its films share.</summary>
    /// <param name="step">The step.</param>
    /// <param name="finding">What is wrong with it.</param>
    internal static bool IsShared(CustomStep step, PlanFinding finding) => step.Preset.Length > 0 && finding.Kind == FindingKind.StepFileNotChosen && finding.Path == $"{{{Fonts}}}";

    internal override void Show()
    {
        base.Show();
        if (Page.StepPage != this)
        {
            return;
        }

        FilmChoice.Show(Presets, [.. new[] { CustomStep.SubtitlesPreset, CustomStep.AudioPreset, "" }.Select(preset => (preset, PresetName(preset)))], Step.Preset, UsePresetCommand);
        FilmChoice.Show(PlaceChoices, [.. new[] { InsteadPlace, BesidePlace }.Select(place => (place, Text.Format(Strings.Creator_FilmTrack, ("place", place))))], Step.Options.GetValueOrDefault(PlaceOption, InsteadPlace), UsePlaceCommand,
            place => Text.Format(Strings.Creator_FilmTrackHint, ("place", place)));
        OnPropertyChanged(nameof(HasPreset));
        OnPropertyChanged(nameof(IsAudio));
        OnPropertyChanged(nameof(EmptyText));
        PresetArguments = !HasPreset || Chosen is not { Index: var chosen } ? ""
            : string.Join("\n\n", Step.Items[chosen].Runs.Select(run => $"{ModuleCatalogue.Ffmpeg} {CommandLine.Format([.. run.Arguments.Skip(FilmArguments.Common.Count)])}"));
        ArgumentsFrom = Text.Format(Strings.Creator_ArgumentsFrom, ("preset", PresetName(Step.Preset)));
        IsReading = HasPreset && Items.Any(row => IsWaiting(row.Index));
        ShowFonts();
        ShowMatch();
        OnPropertyChanged(nameof(IsEmptyPreset));
        ShowPreview();
        _ = LookAsync();
    }

    // A command that waits for its last run would disable the pills, which takes the keyboard's focus away from the pressed one.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task UsePresetAsync(string preset)
    {
        _wanted = preset;
        var match = preset.Length == 0 || preset == Step.Preset ? null : await MatchAsync(preset).ConfigureAwait(true);
        if (_wanted != preset || Step.Preset == preset || Page.StepPage != this || !CanEdit)
        {
            return;
        }

        var before = Step;
        var items = preset.Length == 0 ? WithOwnArguments(before)
            : Items.Count == 0 ? ItemsOf(preset, match, FontsFolder)
            : [.. before.Items.Select(item => ItemOf(preset, FileOf(item, Film), FileOf(item, preset == CustomStep.AudioPreset ? Audio : Subtitles) is { Length: > 0 } file ? file : FileFor(match, FileOf(item, Film)), FontsFolder))];
        Change(step => step with { Preset = preset, Options = default, Items = items });
        // Files, a font or arguments the author chose do not come back with the preset.
        Page.Review.ShowWayBack(Icons.Pencil, Text.Format(Strings.Creator_PresetUsed, ("preset", PresetName(preset))),
            () => Change(step => step with { Preset = before.Preset, Options = before.Options, Items = before.Items }));
    }

    // The arguments are one list for all films, so the first film's stand for the others'.
    private static ValueList<StepItem> WithOwnArguments(CustomStep step)
    {
        var runs = step.Items.FirstOrDefault(item => item.Runs.Count > 0) is { } made ? FilmArguments.Whole(made.Runs, FileOf(made, Film)) : FilmArguments.Plain;
        return [.. step.Items.Select(item => item with { Runs = runs, MadeFrom = null })];
    }

    [RelayCommand]
    private void UsePlace(string place) => Change(step => step with { Options = step.Options.SetItem(PlaceOption, place), Items = [.. step.Items.Select(item => item with { Runs = default })] });

    [RelayCommand]
    private void ToggleArguments() => ShowsArguments = !ShowsArguments;

    // A film made of a game's film takes its place, which is what the game plays.
    protected override async Task AddItemAsync()
    {
        var files = await Page.Services.Pickers.PickFilesAsync(Strings.Creator_PickGameFileTitle, Session.Comparison?.GameDirectory).ConfigureAwait(true);
        var match = HasPreset ? await MatchAsync(Step.Preset).ConfigureAwait(true) : null;
        var known = Step.Items.Select(item => item.Files.GetValueOrDefault(Film)).ToHashSet(PackagePath.Comparer);
        List<StepItem> added =
        [
            .. files.Select(Page.Review.GamePathOf).OfType<string>().Where(known.Add).Select(film => HasPreset ? ItemOf(Step.Preset, film, FileFor(match, film), FontsFolder)
                : NewItem() is var item ? item with { Files = item.Files.SetItem(Film, film).SetItem(MadeFilm, film) } : item),
        ];
        if (added.Count > 0)
        {
            AddItems(added);
        }
    }

    private async Task PickFileAsync(int index)
    {
        if (CanEdit && await PickAsync(AuthorFile).ConfigureAwait(true) is { } path)
        {
            ChangeItem(index, item => item with { Files = item.Files.SetItem(Second, path) });
        }
    }

    // A film on the list already takes the file, too.
    [RelayCommand]
    private async Task ChooseFilmAsync(UnmatchedFile unmatched)
    {
        if ((unmatched.Film ?? await Page.Review.PickGameFileAsync().ConfigureAwait(true)) is not { } film)
        {
            return;
        }

        if (Items.FirstOrDefault(row => PackagePath.Comparer.Equals(row.Name, film)) is { } row)
        {
            ChangeItem(row.Index, item => item with { Files = item.Files.SetItem(Second, unmatched.File) });
        }
        else
        {
            AddItems([ItemOf(Step.Preset, film, unmatched.File, FontsFolder)]);
        }
    }

    protected override bool CanRemove(string variable) => variable is not (Film or MadeFilm);

    protected override void Describe(StepItemRow row, StepItem item)
    {
        var index = row.Index;
        (row.Icon, row.Name) = (Icons.Film, FileOf(item, Film));
        var made = FileOf(item, MadeFilm);
        var replaces = made.Length == 0 ? "" : Text.Format(Strings.Creator_FilmReplaces, ("same", Session.Comparison?.Game.TryGetFile(made, out _) == true ? "true" : "false"), ("path", made));
        row.Note = NoteOf(index);
        row.Pick = HasPreset ? () => PickFileAsync(index) : null;
        var lacksFile = HasPreset && FileOf(item, Second).Length == 0;
        var isStopped = HasPreset && !row.HasProblem && EndOf(index) is { IsStopped: true };
        row.ChangeName = HasPreset && !lacksFile ? Text.Format(Strings.Creator_ChangeFilmFile, ("preset", Step.Preset), ("film", row.Name)) : "";
        row.Detail = !HasPreset ? replaces : row.HasProblem ? "" : GameWording.Join([FileOf(item, Second), SubtitlesOf(index)?.CodePage is { } page ? Text.Format(Strings.Creator_FilmEncoding, ("name", $"Windows-{page.ToString(Text.Culture)}")) : "",
            replaces, isStopped ? row.State.Label : ""]);
        (row.ActionText, row.Act) = lacksFile ? (Text.Format(Strings.Creator_ChooseFilmFile, ("preset", Step.Preset)), row.Pick)
            : ClosedOf(index) is not null ? (Strings.Library_Retry, TryAgainAsync)
            : isStopped ? (MakeText, () => MakeAsync(row))
            : HasPreset && EndOf(index)?.Failure == BuildFailure.FramesLost ? (Strings.Creator_FilmWhole, () => MakeWholeAsync(index)) : ("", null);
    }

    private Task MakeAsync(StepItemRow row)
    {
        Chosen = row;
        return MakeCommand.ExecuteAsync(null);
    }

    private Task TryAgainAsync()
    {
        Page.Creator.Films!.TryAgain();
        Show();
        return Task.CompletedTask;
    }

    private Task MakeWholeAsync(int index)
    {
        ChangeItem(index, item => item with { Runs = FilmArguments.Whole(item.Runs, FileOf(item, Film)) });
        return Task.CompletedTask;
    }

    protected override LineContent StateOf(int index) => HasPreset && IsWaiting(index)
        ? new LineContent(Icons.LoaderCircle, Tone.Neutral, Text.Format(Strings.Creator_FilmState, ("state", "Reading"))) { IsBusy = true } : base.StateOf(index);

    protected override string SizeOf(StepRecord made) =>
        Text.Format(Strings.Creator_FilmState, ("state", "Made"), ("size", base.SizeOf(made)), ("original", Formats.FileSize(made.Files[0].Size)));

    protected override StepRun RunOf(StepItem item, IReadOnlyList<string> arguments) => FilmArguments.Run(arguments);

    // What stands in front of every list is no work of the author's.
    protected override IReadOnlyList<string> ArgumentsOf(StepItem item) => item.Runs.Count == 0 ? [] : [.. item.Runs[^1].Arguments.Skip(FilmArguments.Common.Count)];

    private static string FileOf(StepItem item, string variable) => item.Files.GetValueOrDefault(variable, "");

    private static StepItem ItemOf(string preset, string film, string file, string fonts)
    {
        var files = new Dictionary<string, string> { [Film] = film, [MadeFilm] = film, [preset == CustomStep.AudioPreset ? Audio : Subtitles] = file };
        if (preset != CustomStep.AudioPreset)
        {
            files[Fonts] = fonts;
        }

        return new StepItem { Files = new(files.ToImmutableDictionary()) };
    }

    private static ValueList<StepItem> ItemsOf(string preset, FilmMatch? match, string fonts) =>
        match is not { Films.Count: > 0 } ? [new StepItem()] : [.. match.Films.Select(film => ItemOf(preset, film.Film, film.File, fonts))];

    private static string FileFor(FilmMatch? match, string film) => match?.Films.Items.FirstOrDefault(found => PackagePath.Comparer.Equals(found.Film, film)).File ?? "";

    private string NoteOf(int index) => MadeOf(index) is { } made && made.Outputs.Values.Sum(output => output.Size) / (double)made.Files[0].Size is >= LargerFrom and var times
        ? Text.Format(Strings.Creator_FilmLarger, ("times", Formats.Number(Math.Round(times, 1))), ("crf", Step.Items[index].Runs.Any(run => run.Arguments.Contains("-crf")) ? "true" : "false")) : "";

    // What stands in the way of a film, in the order the author can solve it. Findings that only say that the step is not set yet are
    // told by the film's state, and those about fonts once for every film.
    protected override string ProblemOf(int index)
    {
        if (!HasPreset)
        {
            return base.ProblemOf(index);
        }

        var item = Step.Items[index];
        var file = FileOf(item, Second);
        var reading = ReadingOf(FilmOf(index));
        var recording = IsAudio ? ReadingOf(PayloadsOf(index, Audio).FirstOrDefault()?.File) : null;
        return file.Length == 0 ? Problem(IsAudio ? "NoAudio" : "NoSubtitles")
            : ClosedOf(index) is { } closed ? Text.Format(Strings.Creator_ModuleProblem, ("problem", "Unreadable"), ("file", closed), ("detail", ""))
            : !IsReplaced(index, item) && OperationsOf(index).FirstOrDefault(operation => operation.Findings.Any(finding => finding.Kind == FindingKind.StepInputChanged)) is { } other ? $"{Problem("OtherVersion", ("store", other.Store))}. {WayOut("OtherVersion")}"
            : CheckOf(index) is { IsReadable: false } ? Problem("Encoding", ("file", file))
            : CheckOf(index) is { IsSubtitles: false } ? Problem("NotSubtitles", ("file", file))
            : recording is { Facts: null or { Sounds.Count: 0 } } ? Problem("NotAudio", ("file", file))
            : reading is { Unreadable: { } format } ? $"{Problem("CannotRead", ("codec", format))}. {WayOut("CannotRead")}"
            : reading is { Facts: null } ? Problem("Damaged")
            : !IsAudio && reading is { Facts: { } facts } && !FilmArguments.CanWrite(facts) ? Problem("CannotWrite", ("codec", facts.CodecName))
            : recording is not null && reading is { Facts: { } sounding } && TrackOf(Step, item, sounding, recording.Facts!.Sounds[0]) is null
                ? Problem(FilmArguments.Track(sounding, FileOf(item, Film), recording.Facts.Sounds[0], isBeside: false, "") is null ? "CannotWriteSound" : "OneTrack", ("codec", sounding.Sounds.Count > 0 ? sounding.Sounds[0].Codec.ToUpperInvariant() : ""))
            : EndOf(index)?.Failure == BuildFailure.FramesLost ? Problem("FramesLost")
            : FindingsOf(index).FirstOrDefault(finding => finding.BlocksBuild && finding.Kind is not (FindingKind.StepWithoutItems or FindingKind.StepFileNotChosen or FindingKind.StepInputChanged)) is { } finding
                ? CreatorWording.Finding(finding, isStep: true) : EndOf(index)?.Problem ?? "";

        static string Problem(string problem, params (string Name, object? Value)[] values) => Text.Format(Strings.Creator_FilmProblem, [("problem", problem), .. values]);

        static string WayOut(string problem) => Text.Format(Strings.Creator_FilmWayOut, ("problem", problem));
    }

    // The author may have finished a film's file since the step was added, or taken the film off, so what belongs to a film that is not
    // on the list is told, with the way to add it.
    private void ShowMatch()
    {
        var match = HasPreset ? Match : null;
        var found = (match?.Films ?? []).ToDictionary(film => film.Film, film => film.File, PackagePath.Comparer);
        MatchedText = match is not { FilmCount: > 0 } ? "" : Text.Format(Strings.Creator_FilmsMatched,
            ("matched", Step.Items.Count(item => found.GetValueOrDefault(FileOf(item, Film)) is { } file && PackagePath.Comparer.Equals(file, FileOf(item, Second)))), ("count", match.FilmCount));
        var used = Step.Items.SelectMany(item => new[] { FileOf(item, Second), FileOf(item, Film) }).ToHashSet(PackagePath.Comparer);
        List<UnmatchedFile> unmatched =
        [
            .. (match?.Unmatched ?? []).Where(file => !used.Contains(file)).Select(file => new UnmatchedFile(file, Text.Format(Strings.Creator_FilmsUnmatched, ("files", file)))),
            .. found.Where(film => !used.Contains(film.Key) && !used.Contains(film.Value))
                .Select(film => new UnmatchedFile(film.Value, Text.Format(Strings.Creator_FilmLeftOut, ("file", film.Value), ("film", film.Key)), film.Key)),
        ];
        if (!unmatched.SequenceEqual(Unmatched))
        {
            Unmatched = unmatched;
        }
    }
}
