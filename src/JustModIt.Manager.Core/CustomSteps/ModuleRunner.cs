using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using Microsoft.Extensions.Logging;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>
/// Runs modules in the step runner, a process of its own inside the system's sandbox. Code that broke out of a module could say
/// anything in the runner's name, so nothing it reports is trusted: its files, processor time and reports are watched from
/// here, and whoever takes a result compares its hash.
/// </summary>
/// <param name="sandbox">Starts the runner.</param>
/// <param name="time">Tells when to look at the runner.</param>
/// <param name="logger">Receives why the runner did not start or ended early.</param>
public sealed partial class ModuleRunner(IRunnerSandbox sandbox, TimeProvider time, ILogger<ModuleRunner> logger) : IModuleRunner
{
    // The runner itself with .NET's heap, what compiling a module takes for each of its bytes, and what stays of that.
    private const long RunnerMemory = 512 << 20;
    private const int CompilingMemoryPerByte = 32;
    private const int CompiledMemoryPerByte = 4;

    private readonly RunnerTalk _talk = new(sandbox, time);

    /// <summary>The processor time that compiling the modules of a call may take, many times what FFmpeg needs; no run counts it.</summary>
    internal TimeSpan CompilingTime { get; init; } = TimeSpan.FromMinutes(10);

    public bool IsAvailable => sandbox.IsAvailable;

    public async Task RunAsync(ModuleWork work, IProgress<ModuleProgress>? progress, Func<int, ModuleOutcome, Task> finished,
        CancellationToken cancellationToken)
    {
        var left = work.Jobs.Select((job, index) => new JobState(index, job, progress)).ToList();
        while (left.Count > 0)
        {
            var session = new RunnerSession(work, left, CompilingTime, finished);
            StepProblem problem;
            try
            {
                if (await session.RunAsync(_talk, MemoryFor(work.Modules.Values), cancellationToken).ConfigureAwait(false) is not { } failure)
                {
                    return;
                }

                problem = failure;
            }
            catch (RunnerBlockedException exception)
            {
                LogBlocked(logger, exception);
                problem = StepProblem.Blocked;
            }

            LogStopped(logger, problem);
            // A runner that ended while no job ran would do so again.
            foreach (var job in session.Blamed.Count > 0 ? session.Blamed : [.. left])
            {
                left.Remove(job);
                await finished(job.Index, job.OutcomeOf(problem)).ConfigureAwait(false);
            }
        }
    }

    public async Task<ModuleInfo> InspectAsync(string path, CancellationToken cancellationToken)
    {
        if ((new FileInfo(path).Length > PackageModule.MaxSize ? ModuleProblem.TooLarge
            : await ReadProblemAsync(path, cancellationToken).ConfigureAwait(false)) is { } problem)
        {
            return new ModuleInfo(problem, null);
        }

        RunnerReport? answer = null;
        await _talk.RunAsync([new RunnerFile(path, IsWritten: false)], MemoryFor([path]), isBackground: false,
            handles => new RunnerRequest(new Dictionary<string, long> { [""] = handles[0] }, Temporary: 0, Parallel: 0, []),
            (runner, report) =>
            {
                answer = report;
                return Task.FromResult(report is null && !(runner.ProcessorTime > CompilingTime));
            }, cancellationToken).ConfigureAwait(false);
        return answer is { Kind: RunnerReportKind.Refused or RunnerReportKind.Ready }
            ? new ModuleInfo(answer.Refusal, answer.Text)
            : throw new IOException("The step runner ended before it told what the module is.");
    }

    // The head of a WebAssembly file tells a module from a component, which has another version.
    private static async Task<ModuleProblem?> ReadProblemAsync(string path, CancellationToken cancellationToken)
    {
        var head = new byte[8];
        var file = SharedFileRead.Open(path, FileShare.Read);
        await using (file.ConfigureAwait(false))
        {
            await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        }

        return !head.AsSpan().StartsWith("\0asm"u8) ? ModuleProblem.NotModule
            : head.AsSpan(4).SequenceEqual<byte>([1, 0, 0, 0]) ? null
            : ModuleProblem.Component;
    }

    // Modules are compiled one after another.
    private static long MemoryFor(IEnumerable<string> modules)
    {
        List<long> sizes = [.. modules.Select(path => new FileInfo(path).Length)];
        return RunnerMemory + (CompilingMemoryPerByte * sizes.DefaultIfEmpty().Max()) + (CompiledMemoryPerByte * sizes.Sum());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The step runner did not start")]
    private static partial void LogBlocked(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The step runner stopped before it was done: {Problem}")]
    private static partial void LogStopped(ILogger logger, StepProblem problem);
}
