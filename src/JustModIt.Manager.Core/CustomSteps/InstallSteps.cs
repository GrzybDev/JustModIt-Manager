using System.Globalization;
using JustModIt.Manager.Core.Downloads;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Packages;
using Microsoft.Extensions.Logging;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>
/// Makes the files of an install's custom steps before anything in the game changes and keeps each as soon as it is checked,
/// so whatever ends the job leaves the game as it was and the finished files for the next try.
/// </summary>
/// <param name="results">Keeps the finished files, beside which the steps work.</param>
/// <param name="packages">Opens the install's packages.</param>
/// <param name="time">Measures how fast the work goes.</param>
/// <param name="logger">Logs what failed, with the end of the module's log.</param>
/// <param name="runner">Runs the modules; null where the app has no sandbox for them.</param>
/// <param name="appModules">Gives the file of one of the app's own modules, downloaded when it is not kept; null for an app without any.</param>
public sealed partial class InstallSteps(StepResults results, PackageReader packages, TimeProvider time, ILogger<InstallSteps> logger,
    IModuleRunner? runner = null, Func<PackageModule, IProgress<DownloadProgress>, CancellationToken, Task<string>>? appModules = null) : IDisposable
{
    /// <summary>The most steps made in one go, whose files lie on the disk together.</summary>
    internal const int MaxAtOnce = 8;

    // An antivirus may take a finished file away once, and a file of the game may be held while its turn comes.
    private const int MostTimesMade = 2;
    private const int MostEmptyRounds = 2;
    private const int LogLines = 40;

    private readonly string _work = Path.Combine(results.Root, "work");

    // One game's files keep the processor busy already, and a job of the player's never waits behind one of the automation's.
    private readonly SemaphoreSlim _playersSlot = new(1, 1);
    private readonly SemaphoreSlim _automaticSlot = new(1, 1);

    /// <summary>Whether this system can run custom steps; the first look starts a program.</summary>
    public bool IsAvailable => runner is { IsAvailable: true };

    /// <summary>The files that custom steps made.</summary>
    internal StepResults Results => results;

    public void Dispose()
    {
        _playersSlot.Dispose();
        _automaticSlot.Dispose();
    }

    /// <summary>Deletes what steps cut short by a stop left behind; called at the start, before any job makes files.</summary>
    internal void DeleteWork() => DeleteWork(_work);

    /// <summary>
    /// Makes the files an install misses, as far as the game gives their originals now; the caller then has the install
    /// checked anew, which tells what became of the rest.
    /// </summary>
    /// <param name="job">The job that installs.</param>
    /// <param name="pending">The install and its steps.</param>
    /// <param name="cancellationToken">Ends the modules at once; finished files stay kept.</param>
    /// <exception cref="InstallBlockedException">
    /// A package the install needs cannot be made, or an original stood in the way twice in a row.
    /// </exception>
    /// <exception cref="JobFailedException">The disk with the app's cache is full or fails.</exception>
    internal async Task MakeAsync(JobContext job, StepsPendingException pending, CancellationToken cancellationToken)
    {
        job.ShowFilesMade(false);
        var slot = job.Origin == JobOrigin.Automatic ? _automaticSlot : _playersSlot;
        if (!await slot.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            job.Enter(JobStage.Queued);
            await slot.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            job.Enter(JobStage.Preparing);
            // Another game's job may have made some of the files while this one waited for its turn.
            if (pending.Steps.Where(step => !step.IsMade(results)).ToList() is { Count: > 0 } steps)
            {
                await InFolderAsync(job.Game, folder => MakeAsync(job, pending.Request, steps, folder, cancellationToken)).ConfigureAwait(false);
            }

            job.ShowFilesMade(pending.Steps.All(step => step.IsMade(results) || job.Steps.HasFailed(pending.Request, step)));
            job.Enter(JobStage.Checking);
        }
        finally
        {
            slot.Release();
        }
    }

    /// <summary>
    /// Copies the files custom steps made for an install back from its game before the install is replaced, where the kept ones are
    /// gone or damaged, so neither putting it back nor a new release that keeps them has to make them again; files changed since are
    /// passed over.
    /// </summary>
    /// <param name="record">The install.</param>
    /// <param name="files">Its files.</param>
    /// <param name="cancellationToken">Stops the copies.</param>
    /// <exception cref="InstallBlockedException">Another program holds one of the files, which would keep it from being replaced too.</exception>
    /// <exception cref="JobFailedException">The disk with the app's cache is full or fails.</exception>
    internal Task KeepInstalledAsync(InstallRecord record, InstalledFiles files, CancellationToken cancellationToken) =>
        InFolderAsync(record.Game, async folder =>
        {
            foreach (var (index, file) in files.Files.Index())
            {
                if (file.Installed is not { } installed || record.StepResults?.Contains(installed.Sha256) != true)
                {
                    continue;
                }

                var content = new FileContent(installed.Size, installed.Sha256);
                var path = PackagePath.ToFullPath(record.InstallDirectory, file.Path);
                if (!await results.HasWholeAsync(content, cancellationToken).ConfigureAwait(false) && File.Exists(path))
                {
                    var copy = Path.Combine(folder, index.ToString(CultureInfo.InvariantCulture));
                    await StepInputs.CopyFromGameAsync(path, copy, file.Path, cancellationToken).ConfigureAwait(false);
                    await results.AddAsync(copy, content, cancellationToken).ConfigureAwait(false);
                }
            }
        });

    // Gives the work a folder that goes however it ends. What keeps a file of the game from being read is an issue by then, so
    // an error is one of the disk with the app's cache.
    private async Task InFolderAsync(GameKey game, Func<string, Task> work)
    {
        var folder = Path.Combine(_work, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            await work(folder).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogDiskFailed(game, exception);
            throw new JobFailedException(exception is IOException io && IOErrors.IsDiskFull(io)
                ? new JobFailure(JobFailureReason.NotEnoughSpace) { Location = results.Root }
                : new JobFailure(JobFailureReason.DiskError));
        }
        finally
        {
            DeleteWork(folder);
        }
    }

    private async Task MakeAsync(JobContext job, InstallRequest request, List<PendingStep> steps, string folder, CancellationToken cancellationToken)
    {
        var attempts = job.Steps;
        if (runner is not { IsAvailable: true })
        {
            steps.ForEach(step => attempts.Fail(request, step, StepProblem.SandboxMissing));
            return;
        }

        if (steps.Find(step => attempts.TimesMade(step) >= MostTimesMade) is { } vanished)
        {
            throw new IOException($"The file '{vanished.File}' was made and is gone again.");
        }

        var package = await request.OpenPackagesAsync(packages, cancellationToken).ConfigureAwait(false);
        await using (package.ConfigureAwait(false))
        {
            var inputs = new StepInputs(package, results, Path.Combine(folder, "package"));
            // First, so a computer without a network learns of it before any file of the game is copied.
            var modules = await GetModulesAsync(job, steps, inputs, cancellationToken).ConfigureAwait(false);
            var outcomes = attempts.Outcomes;
            var progress = new StepsProgress(job, steps, time);
            InstallBlockedException? inTheWay = null;
            // The base's steps come first, and a step waits for the files that others make, also for its own that an equal step makes.
            while (steps.Where(step => !attempts.HasFailed(request, step) && !step.IsMade(results) && step.Inputs.All(IsAtHand))
                .DistinctBy(step => step.Key).Take(MaxAtOnce).ToList() is { Count: > 0 } group)
            {
                steps.RemoveAll(group.Contains);
                var directory = Path.Combine(folder, steps.Count.ToString(CultureInfo.InvariantCulture));
                var ready = new List<(PendingStep Step, ModuleJob Job)>();
                foreach (var (index, step) in group.Index())
                {
                    try
                    {
                        ready.Add((step, await inputs.LayOutAsync(step, Path.Combine(directory, index.ToString(CultureInfo.InvariantCulture)),
                            cancellationToken).ConfigureAwait(false)));
                    }
                    catch (InstallBlockedException blocked)
                    {
                        // The other films of a game that holds one can be made all the same.
                        inTheWay ??= blocked;
                        progress.Report(step, 1);
                    }
                }

                if (ready.Count > 0)
                {
                    var isBackground = job.Origin == JobOrigin.Automatic;
                    var used = ready.SelectMany(item => item.Job.Stages).Select(stage => stage.Module).Distinct();
                    var work = new ModuleWork(used.ToDictionary(module => module, module => modules[module]), [.. ready.Select(item => item.Job)],
                        StepLimits.RunsAtOnce(ready.Max(item => item.Step.Result.Measured.MemoryBytes), isBackground), isBackground, directory);
                    await runner.RunAsync(work, new InlineProgress<ModuleProgress>(made => progress.Report(ready[made.Job].Step, made.Fraction)),
                        (index, outcome) => FinishAsync(ready[index].Step, ready[index].Job, outcome), cancellationToken).ConfigureAwait(false);
                }

                DeleteWork(directory);
                steps.Where(step => attempts.HasFailed(request, step) || step.IsMade(results)).ToList().ForEach(step => progress.Report(step, 1));
            }

            attempts.EmptyRounds = attempts.Outcomes > outcomes ? 0 : attempts.EmptyRounds + 1;
            if (attempts.EmptyRounds == MostEmptyRounds)
            {
                throw inTheWay ?? (Exception)new IOException("The files that custom steps need are gone.");
            }

            async Task FinishAsync(PendingStep step, ModuleJob made, ModuleOutcome outcome)
            {
                if (await KeepAsync(step, made, outcome, cancellationToken).ConfigureAwait(false) is { } problem)
                {
                    LogStepFailed(step.File, problem, string.Join('\n', outcome.Log.Split('\n').TakeLast(LogLines)));
                    attempts.Fail(request, step, problem);
                }
                else
                {
                    attempts.Succeed(step);
                }

                progress.Report(step, 1);
            }
        }
    }

    // By their hashes, since a base and its add-on may give one id to different modules.
    private async Task<Dictionary<string, string>> GetModulesAsync(JobContext job, List<PendingStep> steps, StepInputs inputs,
        CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var module in steps.SelectMany(step => step.Step.Modules).DistinctBy(module => module.Sha256))
        {
            if (module.Source is { } entry)
            {
                var (path, sha256) = await inputs.UnpackAsync(entry, cancellationToken).ConfigureAwait(false);
                files[module.Sha256] = FileHash.Matches(sha256, module.Sha256) ? path
                    : throw new InvalidPackageException(PackageError.PayloadMismatch, entry);
            }
            else
            {
                files[module.Sha256] = appModules is null ? throw new InvalidPackageException(PackageError.UnsupportedCapability, module.Id)
                    : await appModules(module, job.DownloadProgress, cancellationToken).ConfigureAwait(false);
            }
        }

        job.Enter(JobStage.Preparing);
        return files;
    }

    // Moves the step's files in at once, unless one of them is not what the package says.
    private async Task<StepProblem?> KeepAsync(PendingStep step, ModuleJob job, ModuleOutcome outcome, CancellationToken cancellationToken)
    {
        var problem = outcome.Problem;
        foreach (var (output, made) in problem is null ? step.Step.Outputs.Zip(job.Outputs) : [])
        {
            problem ??= await results.AddAsync(made.HostPath, step.Result.Outputs[output.Name], cancellationToken).ConfigureAwait(false);
        }

        return problem;
    }

    private bool IsAtHand(SimulatedFile file) => file switch
    {
        { Patched: { } original } => IsAtHand(original),
        { WrittenBy: WriteResultStep made } => results.Has(made.Content),
        _ => true,
    };

    private void DeleteWork(string folder)
    {
        try
        {
            FileOperations.DeleteOwnDirectory(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next start deletes it.
            LogWorkLeft(exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The custom step for {File} failed: {Problem}\n{Log}")]
    private partial void LogStepFailed(string file, StepProblem problem, string log);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The files of custom steps for {Game} could not be written")]
    private partial void LogDiskFailed(GameKey game, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The files that custom steps worked on could not be deleted: {Error}")]
    private partial void LogWorkLeft(string error);
}
