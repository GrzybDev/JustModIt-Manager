using System.Collections.Concurrent;
using JustModIt.Manager.Core.CustomSteps;

namespace JustModIt.Manager.Core.Tests.TestSupport;

/// <summary>
/// Runs custom steps on the files directly with one tool, which writes its first arguments, files or plain words, one after
/// another into the last; a path it was not given is missing, as in the sandbox.
/// </summary>
internal sealed class FakeModuleRunner : IModuleRunner
{
    /// <summary>The module's file, which the packages of tests carry.</summary>
    public static readonly byte[] Module = "join"u8.ToArray();

    public bool IsAvailable
    {
        get
        {
            Look?.Wait();
            return field;
        }
        set;
    } = true;

    /// <summary>Holds up the look at the sandbox until it is set; null for one that ends at once.</summary>
    public ManualResetEventSlim? Look { get; set; }

    /// <summary>What every job's modules wrote.</summary>
    public string Log { get; set; } = "the module's log";

    /// <summary>What a job's modules wrote; null takes <see cref="Log"/> for every one.</summary>
    public Func<ModuleJob, string>? OnLog { get; set; }

    public ConcurrentQueue<ModuleWork> Works { get; } = new();

    /// <summary>What each job saw, by module path.</summary>
    public ConcurrentQueue<IReadOnlyDictionary<string, string>> Seen { get; } = new();

    /// <summary>Runs before a job; what it returns is the job's problem.</summary>
    public Func<ModuleJob, CancellationToken, Task<StepProblem?>>? OnJob { get; set; }

    /// <summary>Says how far the job is that runs; null while none does whose progress matters.</summary>
    public Action<double>? Report { get; private set; }

    /// <summary>Gives what a run with these arguments writes over these files in the tool's place; null leaves it to the tool.</summary>
    public Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>, string?>? OnRun { get; set; }

    /// <summary>Gives what a job writes into its first output in place of a text, such as a picture; null leaves it to the tool.</summary>
    public Func<ModuleJob, byte[]?>? OnOutput { get; set; }

    /// <summary>Tells what a file is as a module; null takes every file for one the sandbox runs.</summary>
    public Func<string, ModuleInfo>? OnInspect { get; set; }

    /// <summary>Runs once every job of a call has ended and its files were taken.</summary>
    public Action? OnEnd { get; set; }

    public async Task RunAsync(ModuleWork work, IProgress<ModuleProgress>? progress, Func<int, ModuleOutcome, Task> finished,
        CancellationToken cancellationToken)
    {
        Works.Enqueue(work);
        work.Modules.Values.Should().OnlyContain(module => File.ReadAllBytes(module).SequenceEqual(Module));
        foreach (var (index, job) in work.Jobs.Index())
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var output in job.Outputs)
            {
                await File.Create(output.HostPath).DisposeAsync();
            }

            var files = job.Inputs.ToDictionary(input => input.ModulePath, input => File.ReadAllText(input.HostPath));
            Seen.Enqueue(files);
            if (progress is not null)
            {
                Report = fraction => progress.Report(new ModuleProgress(index, fraction));
            }

            var problem = OnJob is { } onJob ? await onJob(job, cancellationToken) : null;
            if (problem is null)
            {
                files = Run(job.Stages.Select(stage => stage.Runs), files);
                job.Outputs.ToList().ForEach(output => File.WriteAllText(output.HostPath, files.GetValueOrDefault(output.ModulePath)));
                if (OnOutput?.Invoke(job) is { } bytes)
                {
                    await File.WriteAllBytesAsync(job.Outputs[0].HostPath, bytes, cancellationToken);
                }
            }

            if (progress is not null)
            {
                Report = null;
                progress.Report(new ModuleProgress(index, 0.5));
                progress.Report(new ModuleProgress(index, 1));
            }

            await finished(index, new ModuleOutcome(problem, OnLog?.Invoke(job) ?? Log, CpuSeconds: 2, MemoryBytes: 3, TemporaryBytes: 4));
        }

        OnEnd?.Invoke();
    }

    public Task<ModuleInfo> InspectAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult(OnInspect?.Invoke(path) ?? new ModuleInfo(Problem: null, Detail: null));

    /// <summary>Runs stages over the texts of files.</summary>
    /// <param name="stages">The arguments of each stage's runs.</param>
    /// <param name="files">What the files hold, by module path.</param>
    /// <returns>The files with those the runs wrote.</returns>
    public Dictionary<string, string> Run(IEnumerable<IReadOnlyList<IReadOnlyList<string>>> stages, IReadOnlyDictionary<string, string> files)
    {
        var all = new Dictionary<string, string>(files);
        foreach (var runs in stages)
        {
            // The runs of a stage may not see each other's files, whose order nothing promises.
            foreach (var (path, content) in runs.Select(args => (args[^1], OnRun?.Invoke(args, all) ?? Join(args))).ToList())
            {
                all[path] = content;
            }
        }

        return all;

        string Join(IReadOnlyList<string> args) =>
            string.Concat(args.SkipLast(1).Select(arg => arg.StartsWith('/') ? all[arg] : arg));
    }
}
