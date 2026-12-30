using System.Collections.ObjectModel;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Localization;
using SkiaSharp;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The fonts that subtitles are drawn with, which the package carries, since FFmpeg has none of its own and leaves out, without a
// word, what it has no font for.
public sealed partial class FilmStepViewModel
{
    private const string FontOption = "font";
    private const string SizeOption = "size";
    private const int DefaultSize = 18;

    private static readonly string[] InterFiles = ["Inter-Regular.ttf", "Inter-Bold.ttf"];

    private ValueList<FileReference> _fontFiles;
    private IReadOnlyList<string> _families = [];

    /// <summary>The folder with fonts and the families in it; empty while there is none.</summary>
    [ObservableProperty]
    public partial string FontsText { get; private set; } = "";

    /// <summary>The step has films and no font for their subtitles.</summary>
    [ObservableProperty]
    public partial bool LacksFonts { get; private set; }

    /// <summary>The fonts and letters that subtitles need and the folder lacks.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> FontProblems { get; private set; } = [];

    /// <summary>Some subtitles have no look of their own, so the author gives them one.</summary>
    [ObservableProperty]
    public partial bool AsksForLook { get; private set; }

    /// <summary>The families to choose from for subtitles without a look of their own.</summary>
    public ObservableCollection<FilmChoice> FontChoices { get; } = [];

    public ObservableCollection<FilmChoice> SizeChoices { get; } = [];

    /// <summary>There is more than one family to choose from.</summary>
    [ObservableProperty]
    public partial bool HasFontChoice { get; private set; }

    public static string NoFontsText => Text.Format(Strings.Creator_FilmProblem, ("problem", "NoFonts")) + ".";

    public static string UseInterHint => Text.Format(Strings.Creator_UseInterHint, ("folder", FilmMatch.FontsName));

    // The folder of the films there are, else the one found in the author's folder.
    private string FontsFolder => Step.Items.Select(item => FileOf(item, Fonts)).FirstOrDefault(folder => folder.Length > 0) ?? _fontsFound ?? "";

    // Every film shares the folder.
    private ValueList<FileReference> FontFiles => [.. PayloadsOf(0, Fonts).Where(file => FilmMatch.IsFont(file.Path)).Select(file => file.File!)];

    private bool HasPlainSubtitles => Step.Items.Any(item => SubtitleFile.IsPlain(FileOf(item, Subtitles)));

    // The font chosen may have left the folder since; until the folder is read, it is taken to be there.
    private string? FontOf(CustomStep step) => step.Options.GetValueOrDefault(FontOption) is { } chosen && (_families.Count == 0 || _families.Contains(chosen, StringComparer.OrdinalIgnoreCase)) ? chosen
        : _families.Count > 0 ? _families[0] : null;

    private static int SizeOf(CustomStep step) => int.TryParse(step.Options.GetValueOrDefault(SizeOption), Text.Culture, out var size) ? size : DefaultSize;

    [RelayCommand]
    private void UseFont(string family) => Change(step => step with { Options = step.Options.SetItem(FontOption, family) });

    [RelayCommand]
    private void UseSize(string size) => Change(step => step with { Options = step.Options.SetItem(SizeOption, size) });

    [RelayCommand]
    private async Task ChooseFontsAsync()
    {
        if (await PickAsync(AuthorFolder).ConfigureAwait(true) is { } folder)
        {
            UseFonts(folder);
        }
    }

    // The app's own typeface, whose licence stands in its files; a file of the author's by the same name stays.
    [RelayCommand]
    private async Task UseInterAsync()
    {
        if (Session.Comparison is not { } comparison)
        {
            return;
        }

        Page.ClearProblem();
        try
        {
            await Task.Run(async () =>
            {
                foreach (var name in InterFiles)
                {
                    var path = Path.Combine(comparison.AuthorDirectory, FilmMatch.FontsName, name);
                    if (!File.Exists(path))
                    {
                        using var font = AssetLoader.Open(new Uri($"avares://Avalonia.Fonts.Inter/Assets/{name}"));
                        await AtomicFile.WriteAsync(path, (file, token) => new ValueTask(font.CopyToAsync(file, token)), CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Page.ShowProblem("", Strings.Creator_ExportFailed);
            return;
        }

        await Page.CheckAsync(anyway: true).ConfigureAwait(true);
        if (Page.StepPage == this)
        {
            UseFonts(FilmMatch.FontsName);
        }
    }

    private void UseFonts(string folder) => Change(step => step with { Items = [.. step.Items.Select(item => item.Files.Count == 0 ? item : item with { Files = item.Files.SetItem(Fonts, folder) })] });

    private async Task ReadFamiliesAsync(ValueList<FileReference> files)
    {
        _families = files.Count == 0 ? [] : await Page.Creator.Access.ReadAsync(files[0].FullPath, _ => Task.FromResult<IReadOnlyList<string>>(
            [.. files.Select(file => FamilyOf(file.FullPath)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]), _left.Token).ConfigureAwait(true);
        _fontFiles = files;

        static string? FamilyOf(string path)
        {
            using var font = SKTypeface.FromFile(path);
            return font?.FamilyName;
        }
    }

    private void ShowFonts()
    {
        var files = FontFiles;
        var folder = FontsFolder;
        var hasFilms = HasPreset && !IsAudio && Items.Count > 0;
        LacksFonts = hasFilms && files.Count == 0 && (folder.Length == 0 || OperationsOf(0).Any());
        FontsText = !hasFilms || LacksFonts ? "" : Text.Format(Strings.Creator_FilmFonts, ("folder", folder + "/"), ("count", _families.Count), ("families", string.Join(", ", _families)));
        AsksForLook = hasFilms && HasPlainSubtitles && _families.Count > 0;
        HasFontChoice = _families.Count > 1;
        FilmChoice.Show(FontChoices, _families.Select(family => (family, family)), FontOf(Step) ?? "", UseFontCommand);
        FilmChoice.Show(SizeChoices, [Size("14", "small"), Size("18", "medium"), Size("22", "large")], SizeOf(Step).ToString(Text.Culture), UseSizeCommand);

        List<SubtitleCheck> checks = [.. Items.Select(row => CheckOf(row.Index)).OfType<SubtitleCheck>()];
        List<string> problems =
        [
            .. checks.SelectMany(check => check.MissingFonts).Distinct().Select(font => Text.Format(Strings.Creator_FilmProblem, ("problem", "MissingFont"), ("font", font))),
            .. checks.SelectMany(check => check.MissingLetters).GroupBy(missing => missing.Font).Select(font => Text.Format(Strings.Creator_FilmProblem, ("problem", "MissingLetters"),
                ("font", font.Key), ("letters", string.Join(' ', font.SelectMany(missing => missing.Letters.EnumerateRunes()).Distinct())))),
        ];
        problems = [.. problems.Select(problem => problem + ".")];
        if (!problems.SequenceEqual(FontProblems))
        {
            FontProblems = problems;
        }

        static (string, string) Size(string size, string name) => (size, Text.Format(Strings.Creator_FilmFontSize, ("size", name)));
    }
}
