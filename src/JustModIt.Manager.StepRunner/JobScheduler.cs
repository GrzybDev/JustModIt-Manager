using JustModIt.Manager.Core.CustomSteps;
using Wasmtime;

namespace JustModIt.Manager.StepRunner;

/// <summary>
/// Runs jobs side by side on a few threads. Whatever thread is free takes the first job's next run, so a film is finished, and
/// its pieces let go of their room, before the next one needs it.
/// </summary>
/// <param name="host">Runs the modules.</param>
/// <param name="modules">The compiled modules by what stages call them; a stage whose module is not there fails.</param>
/// <param name="jobs">The jobs, in their order.</param>
/// <param name="report">Tells the app; called from any thread.</param>
internal sealed class JobScheduler(ModuleHost host, IReadOnlyDictionary<string, Module> modules, IReadOnlyList<JobRun> jobs,
    Action<RunnerReport> report)
{
    // A module asks for more memory in steps, so one that ran out of it ends a little below its limit.
    private const long NearMemoryLimit = 16 << 20;

    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();

    /// <summary>Runs every job to its end.</summary>
    /// <param name="parallel">How many runs may go on at once.</param>
    public void Run(int parallel)
    {
        var threads = Enumerable.Range(0, parallel).Select(_ => new Thread(Work, ModuleHost.ThreadStackSize)).ToList();
        threads.ForEach(thread => thread.Start());
        foreach (var thread in threads)
        {
            while (!thread.Join(ProgressInterval))
            {
                foreach (var job in jobs)
                {
                    SendLog(job);
                    report(new RunnerReport(RunnerReportKind.Progress, job.Index, Fraction: job.Fraction));
                }
            }
        }
    }

    private void Work()
    {
        while (Take() is var (job, stage, run))
        {
            report(new RunnerReport(RunnerReportKind.Started, job.Index, run));
            var (problem, memoryBytes) = RunModule(job, stage, run);
            SendLog(job);
            report(new RunnerReport(RunnerReportKind.Ended, job.Index, run));
            bool isFinished;
            lock (_gate)
            {
                isFinished = job.End(problem, memoryBytes);
                Monitor.PulseAll(_gate);
            }

            if (isFinished)
            {
                job.Files.Dispose();
                report(new RunnerReport(RunnerReportKind.Finished, job.Index, Problem: job.Problem, MemoryBytes: job.MemoryBytes,
                    TemporaryBytes: job.Files.TemporaryBytes));
            }
        }
    }

    private void SendLog(JobRun job) => job.Log.Send(line => report(new RunnerReport(RunnerReportKind.Log, job.Index, Text: line)));

    private (JobRun Job, ModuleStage Stage, int Run)? Take()
    {
        lock (_gate)
        {
            while (!jobs.All(job => job.IsFinished))
            {
                if (jobs.FirstOrDefault(job => job.HasNext) is { } next)
                {
                    return (next, next.Stage, next.Start());
                }

                Monitor.Wait(_gate);
            }

            return null;
        }
    }

    private (StepProblem? Problem, long MemoryBytes) RunModule(JobRun job, ModuleStage stage, int run)
    {
        if (!modules.TryGetValue(stage.Module, out var module))
        {
            return (StepProblem.ModuleFailed, 0);
        }

        using var wasi = new Wasi(job.Files, stage.Runs[run], job.Log.Add);
        try
        {
            var endedWell = host.Run(module, wasi, job.MemoryLimit, out var memoryBytes);
            return (endedWell ? null
                : job.Files.IsOutputTooLong ? StepProblem.ResultDiffers
                : memoryBytes > job.MemoryLimit - NearMemoryLimit ? StepProblem.OutOfMemory
                : StepProblem.ModuleFailed, memoryBytes);
        }
        catch (IOException)
        {
            report(new RunnerReport(RunnerReportKind.DiskFull, job.Index));
            return (StepProblem.ModuleFailed, 0);
        }
    }
}

/// <summary>A job on its way through its stages; the scheduler's lock guards what changes.</summary>
/// <param name="index">The job's index in the request.</param>
/// <param name="job">The job.</param>
/// <param name="files">What its modules see.</param>
internal sealed class JobRun(int index, RunnerJob job, StepFiles files)
{
    private int _stage;
    private int _next;
    private int _going;

    public int Index => index;

    public StepFiles Files => files;

    /// <summary>What its modules wrote that the app does not know yet.</summary>
    public LogEnd Log { get; } = new();

    public long MemoryLimit => job.MemoryLimit;

    /// <summary>How far the job is by what was read, from 0 to 1: its first stage reads the inputs, and the others go on with what that made.</summary>
    public double Fraction => files.ReadShare * job.Stages[0].Runs.Count / job.Stages.Sum(stage => stage.Runs.Count);

    /// <summary>Why the job failed, which keeps its other runs from starting.</summary>
    public StepProblem? Problem { get; private set; }

    /// <summary>The most memory one run had.</summary>
    public long MemoryBytes { get; private set; }

    public ModuleStage Stage => job.Stages[_stage];

    public bool HasNext => Problem is null && _stage < job.Stages.Count && _next < Stage.Runs.Count;

    /// <summary>Whether no run goes on or will.</summary>
    public bool IsFinished => _going == 0 && !HasNext;

    /// <summary>Takes the stage's next run.</summary>
    /// <returns>Its number within the stage.</returns>
    public int Start()
    {
        _going++;
        return _next++;
    }

    /// <summary>Notes the end of a run, the last of which lets the next stage begin.</summary>
    /// <param name="problem">Why it failed; null when it ended well.</param>
    /// <param name="memoryBytes">The memory it had.</param>
    /// <returns>Whether the job is finished with it.</returns>
    public bool End(StepProblem? problem, long memoryBytes)
    {
        Problem ??= problem;
        MemoryBytes = Math.Max(MemoryBytes, memoryBytes);
        if (--_going == 0 && !HasNext && Problem is null)
        {
            _stage++;
            _next = 0;
        }

        return IsFinished;
    }
}

/// <summary>The end of a log, so a module that writes without a pause keeps neither the app nor the pipe to it busy.</summary>
internal sealed class LogEnd
{
    // The app keeps no more of a job's log either, and reading a line costs it more than the line's characters.
    private const int MaxLength = 64 << 10;
    private const int LineCost = 64;

    private readonly Queue<string> _lines = new();
    private int _length;

    /// <summary>Adds a line, for which the oldest ones may go.</summary>
    /// <param name="line">The line.</param>
    public void Add(string line)
    {
        lock (_lines)
        {
            _lines.Enqueue(line);
            for (_length += line.Length + LineCost; _length > MaxLength;)
            {
                _length -= _lines.Dequeue().Length + LineCost;
            }
        }
    }

    /// <summary>Hands the lines on, in their order.</summary>
    /// <param name="send">Receives each line.</param>
    public void Send(Action<string> send)
    {
        lock (_lines)
        {
            while (_lines.TryDequeue(out var line))
            {
                send(line);
            }

            _length = 0;
        }
    }
}
