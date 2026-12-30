using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Localization;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The folder with the fonts that subtitles are drawn with, which the package carries, since FFmpeg has none of its own.
public sealed partial class FilmStepViewModel
{
    /// <summary>The folder with fonts; empty while there is none.</summary>
    [ObservableProperty]
    public partial string FontsText { get; private set; } = "";

    /// <summary>The step has films and no font for their subtitles.</summary>
    [ObservableProperty]
    public partial bool LacksFonts { get; private set; }

    public static string NoFontsText => Text.Format(Strings.Creator_FilmProblem, ("problem", "NoFonts")) + ".";

    // The folder of the films there are, else the one found in the author's folder.
    private string FontsFolder => Step.Items.Select(item => FileOf(item, Fonts)).FirstOrDefault(folder => folder.Length > 0) ?? _fontsFound ?? "";

    [RelayCommand]
    private async Task ChooseFontsAsync()
    {
        if (await PickAsync(AuthorFolder).ConfigureAwait(true) is { } folder)
        {
            UseFonts(folder);
        }
    }

    private void UseFonts(string folder) => Change(step => step with { Items = [.. step.Items.Select(item => item.Files.Count == 0 ? item : item with { Files = item.Files.SetItem(Fonts, folder) })] });

    private void ShowFonts()
    {
        var folder = FontsFolder;
        var hasFilms = HasPreset && Items.Count > 0;
        // Every film shares the folder.
        LacksFonts = hasFilms && !PayloadsOf(0, Fonts).Any(file => FilmMatch.IsFont(file.Path)) && (folder.Length == 0 || OperationsOf(0).Any());
        FontsText = !hasFilms || LacksFonts ? "" : Text.Format(Strings.Creator_FilmFonts, ("folder", folder + "/"));
    }
}
