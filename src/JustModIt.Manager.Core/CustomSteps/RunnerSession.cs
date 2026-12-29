using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>What one process of the step runner works on.</summary>
/// <param name="work">What the call is about.</param>
/// <param name="left">The jobs left, from which each that the runner finishes goes.</param>
/// <param name="compilingTime">The processor time the runner may use while no run goes on.</param>
/// <param name="finished">Takes each job that the runner finishes.</param>
internal sealed class RunnerSession(ModuleWork work, List<JobState> left, TimeSpan compilingTime, Func<int, ModuleOutcome, Task> finished)
{
    private readonly List<JobState> _jobs = [.. left];
    private readonly int _parallel = Math.Min(work.Parallel, left.Sum(job => job.RunCount));
    private SafeFileHandle? _temporary;
    private RunnerRequest? _request;
    private TimeSpan _processorTime;
    private TimeSpan _compiled;
    private StepProblem? _problem;
    private bool _isDiskFull;

    /// <summary>The jobs that made the runner end early; none when it did so on its own.</summary>
    public IReadOnlyList<JobState> Blamed { get; private set; } = [];

    /// <summary>Runs the jobs until all are finished or the runner ends.</summary>
    /// <param name="talk">Starts the runner and follows it.</param>
    /// <param name="ownMemory">The bytes of memory the runner needs beside those of the modules' runs.</param>
    /// <param name="cancellationToken">Ends the runner at once.</param>
    /// <returns>Why the runner ended early; null when all jobs are finished.</returns>
    /// <exception cref="IOException">The disk is full, or a file could not be opened.</exception>
    public async Task<StepProblem?> RunAsync(RunnerTalk talk, long ownMemory, CancellationToken cancellationToken)
    {
        var temporaryPath = Path.Combine(work.TemporaryDirectory, Path.GetRandomFileName());
        try
        {
            _temporary = CreateFile(temporaryPath);
            foreach (var job in _jobs)
            {
                job.Start(job.Job.Outputs.Select(output => CreateFile(output.HostPath)));
            }

            // Once each, since the films of one step share their fonts.
            List<RunnerFile> files =
            [
                .. work.Modules.Values.Concat(_jobs.SelectMany(job => job.Job.Inputs).Select(input => input.HostPath)).Distinct()
                    .Select(path => new RunnerFile(path, IsWritten: false)),
                .. _jobs.SelectMany(job => job.Job.Outputs).Select(output => output.HostPath).Append(temporaryPath)
                    .Select(path => new RunnerFile(path, IsWritten: true)),
            ];
            var code = await talk.RunAsync(files, ownMemory + (_parallel * _jobs.Max(job => job.Job.Limits.Memory)), work.IsBackground,
                handles => MakeRequest(files.Zip(handles).ToDictionary(file => file.First.Path, file => file.Second), temporaryPath),
                HandleAsync, cancellationToken).ConfigureAwait(false);
            if (code is not null)
            {
                Stop(ProblemOf(code.Value), [.. left.Where(job => job.GoingCount > 0)]);
            }

            return _isDiskFull ? throw IOErrors.DiskFull() : _problem;
        }
        finally
        {
            _temporary?.Dispose();
            _jobs.ForEach(job => job.CloseOutputs());
        }
    }

    private static SafeFileHandle CreateFile(string path) =>
        File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);

    // A process that lacks memory ends itself or is ended by the system, while one that used what is not its own (an access
    // violation, an illegal instruction or a stack overflow on Windows, SIGILL or SIGSEGV on Linux) was led there by a module.
    private static StepProblem ProblemOf(int exitCode) => unchecked((uint)exitCode) switch
    {
        RunnerExitCodes.NoSandbox => StepProblem.SandboxMissing,
        RunnerExitCodes.NoFile => throw new IOException("The step runner could not open its files."),
        RunnerExitCodes.CodeForbidden => StepProblem.Blocked,
        0xC0000005 or 0xC000001D or 0xC00000FD or 128 + 4 or 128 + 11 or unchecked((uint)RunnerTalk.Untrusted) => StepProblem.ModuleFailed,
        _ => StepProblem.OutOfMemory,
    };

    private RunnerRequest MakeRequest(Dictionary<string, long> handles, string temporaryPath) => _request = new RunnerRequest(
        work.Modules.ToDictionary(module => module.Key, module => handles[module.Value]), handles[temporaryPath], _parallel,
        [
            .. _jobs.Select(job => new RunnerJob(
                [.. job.Job.Inputs.Select(input => new RunnerInput(input.ModulePath, handles[input.HostPath]))],
                [.. job.Job.Outputs.Select(output => new RunnerOutput(output.ModulePath, handles[output.HostPath], output.Limit))],
                job.Job.Stages, job.Job.Limits.Memory, job.Job.Limits.Temporary)),
        ]);

    private async Task<bool> HandleAsync(SandboxedRunner runner, RunnerReport? report)
    {
        ShareProcessorTime(runner);
        if (report is null)
        {
            Watch();
            return _problem is null;
        }

        if (left.Find(job => job == _jobs.ElementAtOrDefault(report.Job)) is not { } job)
        {
            return true;
        }

        switch (report.Kind)
        {
            case RunnerReportKind.Started:
                job.Begin(report.Run);
                break;
            case RunnerReportKind.Ended:
                job.End(report.Run);
                break;
            case RunnerReportKind.Progress:
                job.Advance(report.Fraction);
                break;
            case RunnerReportKind.Log:
                job.Log(report.Text ?? "");
                break;
            case RunnerReportKind.DiskFull:
                _isDiskFull = true;
                return false;
            case RunnerReportKind.Finished:
                job.CloseOutputs();
                _request!.Jobs[report.Job].Outputs.ToList().ForEach(output => runner.Release(output.Handle));
                left.Remove(job);
                await finished(job.Index, job.OutcomeOf(report.Problem, report.MemoryBytes, report.TemporaryBytes)).ConfigureAwait(false);
                return left.Count > 0;
        }

        return true;
    }

    // The runner keeps modules to their limits itself, except for the time, so past any other limit something broke out.
    private void Watch()
    {
        if (left.Find(job => job.IsOverTime) is { } slow)
        {
            Stop(StepProblem.TimedOut, [slow]);
        }
        else if (_compiled > compilingTime)
        {
            Stop(StepProblem.TimedOut, []);
        }
        else if (left.Find(job => job.IsOutputTooLong) is { } loud)
        {
            Stop(StepProblem.ResultDiffers, [loud]);
        }
        else if (RandomAccess.GetLength(_temporary!) > _jobs.Sum(job => job.Job.Limits.Temporary))
        {
            Stop(StepProblem.ModuleFailed, [.. left.Where(job => job.GoingCount > 0)]);
        }
    }

    private void Stop(StepProblem problem, IReadOnlyList<JobState> blamed)
    {
        _problem = problem;
        Blamed = blamed;
    }

    // Only the whole process has a processor time, and waiting takes none, so a run that a game slows down is not told as long.
    private void ShareProcessorTime(SandboxedRunner runner)
    {
        if (runner.ProcessorTime is not { } now)
        {
            return;
        }

        var used = now - _processorTime;
        _processorTime = now;
        if (left.Sum(job => job.GoingCount) is > 0 and var going)
        {
            left.ForEach(job => job.Use(used / going));
        }
        else
        {
            _compiled += used;
        }
    }
}
