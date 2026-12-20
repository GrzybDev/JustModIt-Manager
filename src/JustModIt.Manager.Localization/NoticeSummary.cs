namespace JustModIt.Manager.Localization;

/// <summary>
/// The automation's summaries of one look at the player's games, worded the same in the tray and in the window: how many
/// have a project to install, an update or a repair, each in a sentence of its own, and which took achievement texts.
/// </summary>
public static class NoticeSummary
{
    /// <summary>A notice's message, then the line that the package was made for another version of the game, if it was.</summary>
    /// <param name="message">The notice's message.</param>
    /// <param name="unconfirmed">Why the version was not confirmed, by name; null when the package was made for this one.</param>
    public static string WithVersion(string message, string? unconfirmed) =>
        unconfirmed is null ? message : message + "\n" + Text.Format(Strings.GamePage_InstallWarning, ("reason", unconfirmed));

    /// <summary>Words a summary; a game with an update or a repair is counted there and not among those to install.</summary>
    /// <param name="games">Every game the summary is about.</param>
    /// <param name="updates">Those of <paramref name="games"/> with an update.</param>
    /// <param name="repairs">Those of <paramref name="games"/> whose install needs a repair.</param>
    /// <typeparam name="TGame">How the games are told apart.</typeparam>
    public static string Format<TGame>(IReadOnlyCollection<TGame> games, IReadOnlyCollection<TGame> updates,
        IReadOnlyCollection<TGame> repairs)
    {
        (string Pattern, int Count)[] parts =
        [
            (Strings.NoticeAvailableSummary, games.Count(game => !updates.Contains(game) && !repairs.Contains(game))),
            (Strings.NoticeUpdatesSummary, updates.Count),
            (Strings.NoticeRepairsSummary, repairs.Count),
        ];
        return string.Join(" ", parts.Where(part => part.Count > 0).Select(part => Text.Format(part.Pattern, ("count", part.Count))));
    }

    /// <summary>
    /// Words the notice of achievement texts that came on by themselves: one game by its name, several by their count and the
    /// first two names.
    /// </summary>
    /// <param name="names">The games' names, in the notice's order.</param>
    /// <param name="restartNeeded">Steam shows the texts only once it starts again.</param>
    /// <returns>The title, and the message; null for one game that needs nothing more said.</returns>
    public static (string Title, string? Message) AchievementTexts(IReadOnlyList<string> names, bool restartNeeded)
    {
        var several = names.Count > 1;
        var restart = restartNeeded ? Text.Format(Strings.NoticeAchievementTextsRestart, ("several", several ? "true" : "false")) : null;
        if (!several)
        {
            return (Text.Format(Strings.NoticeAchievementTextsTitle, ("game", names.Count > 0 ? names[0] : "")), restart);
        }

        var games = Text.Format(Strings.NoticeAchievementTextsGames, ("first", names[0]), ("second", names[1]), ("rest", names.Count - 2));
        return (Text.Format(Strings.NoticeAchievementTextsSummaryTitle, ("count", names.Count)), restart is null ? games : $"{games} {restart}");
    }
}
