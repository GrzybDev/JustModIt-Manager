using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Ui.Pages.Library;

namespace JustModIt.Manager.Ui.Pages.Creator;

// What the projects' custom steps run with: the sandbox, the app's own modules, which the agent keeps, and what makes the files.
public sealed partial class CreatorPageViewModel
{
    private Task? _sandbox;

    /// <summary>This computer can run custom steps; true until <see cref="LookForSandboxAsync"/> found otherwise.</summary>
    [ObservableProperty]
    public partial bool HasSandbox { get; private set; } = true;

    /// <summary>Makes the files of custom steps for their pages and for builds.</summary>
    internal StepMaker Maker { get; }

    /// <summary>What is known of the films and subtitles of custom steps; null where nothing can read them.</summary>
    internal FilmReader? Films { get; }

    /// <summary>Looks once whether this computer has the sandbox, off the UI thread, since the look starts a program.</summary>
    internal Task LookForSandboxAsync()
    {
        return _sandbox ??= LookAsync();

        async Task LookAsync() => HasSandbox = await Task.Run(() => Services.Context.Steps is { IsAvailable: true }).ConfigureAwait(true);
    }

    /// <summary>Asks the agent for one of the app's own modules, which it downloads when it is not on this computer.</summary>
    /// <param name="id">The module's id.</param>
    internal async Task<ModulePrepared> PrepareModuleAsync(string id) =>
        await AgentRequests.AskQuietlyAsync(Agent, new PrepareModule(id)).ConfigureAwait(true) as ModulePrepared ?? new ModulePrepared(Failure: JobFailureReason.ServerError);

    // The files are made on the thread pool, and the agent is asked from the window's.
    private async Task<string> GetModuleAsync(string id, CancellationToken cancellationToken) =>
        (await Dispatcher.UIThread.InvokeAsync(() => PrepareModuleAsync(id)).WaitAsync(cancellationToken).ConfigureAwait(false)).Path
            ?? throw new CatalogueException(CatalogueErrorReason.ServerError, $"The agent could not give the module {id}.");
}
