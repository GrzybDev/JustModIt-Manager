using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;

namespace JustModIt.Manager.Creator.Films;

/// <summary>The game's films and the author's files that belong to them by their names.</summary>
/// <param name="Films">Each film a file was found for, with the file, by the film's path.</param>
/// <param name="FilmCount">How many films the game has.</param>
/// <param name="Unmatched">The files that belong to no film.</param>
public sealed record FilmMatch(ValueList<(string Film, string File)> Films, int FilmCount, ValueList<string> Unmatched)
{
    /// <summary>The extensions of subtitle files, those that style their text first.</summary>
    public static readonly ValueList<string> SubtitleExtensions = [".ass", ".ssa", ".srt", ".vtt"];

    /// <summary>The extensions of recordings.</summary>
    public static readonly ValueList<string> SoundExtensions = [".wav", ".flac", ".ogg", ".opus", ".m4a", ".aac", ".mp3", ".ac3", ".wma"];

    // An .ogg is a sound far more often than a film, and the count of films would be wrong with a game's sounds in it.
    private static readonly string[] FilmExtensions =
        [".mp4", ".m4v", ".mov", ".webm", ".emov", ".mkv", ".avi", ".ogv", ".wmv", ".mpg", ".mpeg", ".flv", ".bik", ".bk2", ".usm", ".smk"];

    /// <summary>
    /// Finds the files' films: the one with the longest name that the file's own name starts with, as intro.mp4 of intro_pl.ass and
    /// intro.polish.srt, the one in the same folder first.
    /// </summary>
    /// <param name="comparison">Gives the game's files and the author's.</param>
    /// <param name="extensions">Which of the author's files to look at; of several for one film, those of the first extension go first.</param>
    public static FilmMatch Of(FolderComparison comparison, ValueList<string> extensions)
    {
        var films = comparison.Game.Files.Where(path => HasOneOf(path, FilmExtensions)).Order(PackagePath.Comparer).ToList();
        var files = comparison.Files.Select(file => file.AuthorPath).OfType<string>().Where(path => HasOneOf(path, extensions)).Select(path => (Path: path, Film: FilmOf(path))).ToList();
        return new FilmMatch(
            [
                .. files.Where(file => file.Film is not null).GroupBy(file => file.Film!).OrderBy(film => film.Key, PackagePath.Comparer)
                    .Select(film => (film.Key, film.Select(file => file.Path).OrderBy(path => extensions.Items.IndexOf(Path.GetExtension(path).ToLowerInvariant())).ThenBy(path => path.Length).First())),
            ],
            films.Count,
            [.. files.Where(file => file.Film is null).Select(file => file.Path)]);

        string? FilmOf(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            return films.Where(film => Path.GetFileNameWithoutExtension(film) is var own && name.StartsWith(own, StringComparison.OrdinalIgnoreCase)
                    && (name.Length == own.Length || name[own.Length] is '.' or '_' or '-' or ' '))
                .OrderByDescending(film => Path.GetFileNameWithoutExtension(film).Length)
                .ThenByDescending(film => PackagePath.Comparer.Equals(GameIndex.DirectoryOf(film), GameIndex.DirectoryOf(path))).FirstOrDefault();
        }
    }

    /// <summary>The usual name of the author's folder with fonts.</summary>
    public const string FontsName = "fonts";

    /// <summary>Whether a file is a font, by its name.</summary>
    /// <param name="path">The file's path.</param>
    public static bool IsFont(string path) => HasOneOf(path, [".ttf", ".otf"]);

    /// <summary>The author's folder that holds fonts, the one called <see cref="FontsName"/> first.</summary>
    /// <param name="comparison">Gives the author's files.</param>
    /// <returns>Null when no folder holds any.</returns>
    public static string? FontsFolder(FolderComparison comparison) => comparison.Files.Select(file => file.AuthorPath).OfType<string>()
        .Where(IsFont).Select(GameIndex.DirectoryOf).Where(folder => folder.Length > 0)
        .OrderByDescending(folder => PackagePath.Comparer.Equals(folder, FontsName)).ThenBy(folder => folder.Length).FirstOrDefault();

    private static bool HasOneOf(string path, IEnumerable<string> extensions) => extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
