using System.Globalization;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Protocol.Transport;

namespace JustModIt.Manager.Ui;

/// <summary>How the player reports a problem with the app: where, and with which logs.</summary>
internal static class ProblemReports
{
    /// <summary>The address of the bug form, prefilled with the app's and the system's version and nothing else.</summary>
    /// <param name="context">What the window knows about the app.</param>
    /// <returns>Null when the app has no place for reports.</returns>
    public static Uri? Address(UiContext context)
    {
        if (context.IssuesAddress is not { } issues)
        {
            return null;
        }

        // With issue forms a plain new issue lands on the template chooser; the bug form's field ids take the values.
        var query = "template=bug_report.yml&version=" + Uri.EscapeDataString(context.Version)
            + "&system=" + Uri.EscapeDataString(context.System.ToString());
        return new UriBuilder(issues) { Query = query }.Uri;
    }

    /// <summary>Saves the logs as a diagnostic report where the player says.</summary>
    /// <param name="services">The window's services.</param>
    /// <returns>Whether it is saved, with a sentence that says so or not; null when the player named no file.</returns>
    public static async Task<(bool IsSaved, string Text)?> SaveAsync(UiServices services)
    {
        var name = Text.Format(Strings.Shell_ReportFileName, ("product", services.Context.ProductName),
            ("date", services.Clock.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var report = new FileKind(Strings.Shell_ReportFileType, ".zip");
        if (await services.Pickers.PickSaveFileAsync(Strings.Shell_SaveReportTitle, name, report).ConfigureAwait(true) is not { } path)
        {
            return null;
        }

        try
        {
            await services.Agent.RequestAsync(new SaveDiagnosticReport(path)).ConfigureAwait(true);
            return (true, Text.Format(Strings.Shell_ReportSaved, ("file", Path.GetFileName(path))));
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or RequestFailedException)
        {
            return (false, Strings.Shell_ReportFailed);
        }
    }
}
