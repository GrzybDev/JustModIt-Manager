using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>The page of a custom step that runs FFmpeg, whose results are the game's films.</summary>
public sealed partial class FilmStepViewModel : CustomStepViewModel
{
    /// <summary>The variable that names the game's film.</summary>
    internal const string Film = StepItem.InputPrefix + "video";

    /// <summary>The variable that names the film made of it.</summary>
    internal const string MadeFilm = StepItem.OutputPrefix + "video";

    // FFmpeg that is on this computer already answers sooner, so the page does not flash.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(0.5);

    /// <summary>Opens the page of a step and has FFmpeg downloaded when this computer lacks it.</summary>
    /// <param name="page">The project's page.</param>
    /// <param name="index">The step's place in the part shown.</param>
    /// <param name="item">The place in the step of the film to show.</param>
    public FilmStepViewModel(ProjectPageViewModel page, int index, int item)
        : base(page, index, item) => _ = FetchAsync();

    /// <summary>FFmpeg is being downloaded, once per computer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnPart))]
    public partial bool IsFetching { get; private set; }

    public static string FetchingText => Text.Format(Strings.Creator_ModuleFetching, ("size", DownloadSize));

    /// <summary>Why FFmpeg could not be downloaded; empty while nothing went wrong.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnPart))]
    public partial string FetchProblem { get; private set; } = "";

    public override bool HasOwnPart => IsFetching || FetchProblem.Length > 0;

    public override bool HasFiles => Items.Count > 0;

    public override string ItemsTitle => Strings.Creator_Films;

    public override bool ShowsItems => true;

    public override string AddItemText => Strings.Creator_AddFilm;

    public override string AddItemHint => "";

    public override string ArgumentsHint => Strings.Creator_ArgumentsOwn;

    public override string MakeText => Strings.Creator_MakeFilm;

    public override string? MakeHint => Strings.Creator_MakeFilmHint;

    protected override bool IsOwn => false;

    protected override string ModuleText => Strings.Creator_CustomFfmpeg;

    private static string DownloadSize => Formats.FileSize(ModuleCatalogue.Newest(ModuleCatalogue.Ffmpeg).DownloadSize);

    [RelayCommand]
    private async Task FetchAsync()
    {
        FetchProblem = "";
        await Page.Creator.LookForSandboxAsync().ConfigureAwait(true);
        if (!Page.Creator.HasSandbox)
        {
            return;
        }

        var fetched = Page.Creator.PrepareModuleAsync(ModuleCatalogue.Ffmpeg);
        await Task.WhenAny(fetched, Task.Delay(Patience, Page.Services.Clock)).ConfigureAwait(true);
        IsFetching = !fetched.IsCompleted;
        var failure = (await fetched.ConfigureAwait(true)).Failure;
        IsFetching = false;
        FetchProblem = failure is { } reason ? Text.Format(Strings.Creator_ModuleFetchFailed, ("size", DownloadSize), ("reason", reason.ToString())) : "";
    }

    // A film made of a game's film takes its place, which is what the game plays.
    protected override async Task AddItemAsync()
    {
        var files = await Page.Services.Pickers.PickFilesAsync(Strings.Creator_PickGameFileTitle, Session.Comparison?.GameDirectory).ConfigureAwait(true);
        var known = Step.Items.Select(item => item.Files.GetValueOrDefault(Film)).ToHashSet(PackagePath.Comparer);
        List<StepItem> added =
        [
            .. files.Select(Page.Review.GamePathOf).OfType<string>().Where(known.Add).Select(film => NewItem() is var item
                ? item with { Files = item.Files.SetItem(Film, film).SetItem(MadeFilm, film) } : item),
        ];
        if (added.Count > 0)
        {
            AddItems(added);
        }
    }

    protected override bool CanRemove(string variable) => variable is not (Film or MadeFilm);

    protected override void Describe(StepItemRow row, StepItem item)
    {
        var made = item.Files.GetValueOrDefault(MadeFilm, "");
        (row.Icon, row.Name) = (Icons.Film, ReviewViewModel.NameOf(Step, row.Index));
        row.Detail = made.Length == 0 ? "" : Text.Format(Strings.Creator_FilmReplaces, ("same", Session.Comparison?.Game.TryGetFile(made, out _) == true ? "true" : "false"), ("path", made));
    }

    protected override string SizeOf(StepRecord made) =>
        Text.Format(Strings.Creator_FilmState, ("state", "Made"), ("size", base.SizeOf(made)), ("original", Formats.FileSize(made.Files[0].Size)));

    protected override StepRun RunOf(StepItem item, IReadOnlyList<string> arguments) => FilmArguments.Run(arguments);

    // What stands in front of every list is no work of the author's.
    protected override IReadOnlyList<string> ArgumentsOf(StepItem item) => [.. item.Runs[^1].Arguments.Skip(FilmArguments.Common.Count)];
}
