using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Platform.Linux;
using JustModIt.Manager.Platform.Windows;
using JustModIt.Manager.StepRunner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.StepRunner.Tests;

/// <summary>The runner as the apps ship it, in the system's own sandbox.</summary>
public sealed class SandboxTests : IDisposable
{
    private const string Instance = "ExampleApp.Tests";

    private readonly string _folder = Directory.CreateTempSubdirectory("ExampleApp.Tests.").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        if (OperatingSystem.IsWindows())
        {
            AppContainerSandbox.DeleteProfile(Instance);
        }
    }

    [Fact]
    public async Task Modules_run_and_each_finished_file_can_be_moved_while_others_are_made()
    {
        Dictionary<int, ModuleOutcome> outcomes = [];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        File.WriteAllText(PathOf("ending"), ", the end");
        var limits = new StepLimits(64 << 20, 1 << 20, TimeSpan.FromMinutes(5));
        var film = new ModuleJob([new ModuleInput("/in/ending", PathOf("ending"))], [new ModuleOutput("/out/film", PathOf("film"), 100)],
            [new ModuleStage("tool", [["write", "/tmp/0", "one"], ["write", "/tmp/1", ", two"]]),
                new ModuleStage("tool", [["join", "/out/film", "/tmp/0", "/tmp/1", "/in/ending"]])], limits);

        var running = RunAsync(Sandbox(), [
            new ModuleJob([], [], [new ModuleStage("tool", [["spin"]])], limits),
            film,
            new ModuleJob([], [], [new ModuleStage("tool", [["trap"]])], limits),
            new ModuleJob([], [], [new ModuleStage("tool", [["grow"]])], limits),
        ], async (job, outcome) =>
        {
            outcomes.Add(job, outcome);
            if (job == 1)
            {
                File.Move(PathOf("film"), PathOf("moved"));
            }

            await (outcomes.Count == 3 ? stop.CancelAsync() : Task.CompletedTask);
        }, stop.Token);

        await running.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>("the first job never ends by itself");
        File.ReadAllText(PathOf("moved")).Should().Be("one, two, the end");
        outcomes.Should().HaveCount(3).And.ContainKeys(1, 2, 3);
        (outcomes[1].Problem, outcomes[2].Problem, outcomes[3].Problem).Should().Be((null, StepProblem.ModuleFailed, StepProblem.OutOfMemory));
        outcomes[2].Log.Should().Contain("unreachable", "a trap ends its module and not the runner");
    }

    [Fact]
    public async Task A_module_that_wants_more_memory_than_the_process_may_have_costs_only_its_own_job()
    {
        const long processLimit = 900L << 20;
        Dictionary<int, ModuleOutcome> outcomes = [];
        var limits = new StepLimits(StepLimits.MaxBytes, 1 << 20, TimeSpan.FromMinutes(5));

        await RunAsync(new LimitedSandbox(Sandbox(), processLimit), [
            new ModuleJob([], [], [new ModuleStage("tool", [["grow"]])], limits),
            new ModuleJob([], [new ModuleOutput("/out/film", PathOf("film"), 100)], [new ModuleStage("tool", [["write", "/out/film", "made"]])], limits),
        ], (job, outcome) =>
        {
            outcomes.Add(job, outcome);
            return Task.CompletedTask;
        }, Token);

        outcomes[0].Problem.Should().NotBeNull();
        outcomes[0].MemoryBytes.Should().BeLessThan(processLimit);
        outcomes[1].Problem.Should().BeNull();
        File.ReadAllText(PathOf("film")).Should().Be("made");
    }

    private static IRunnerSandbox Sandbox()
    {
        var folder = RepositoryFiles.PathOf("native", "bin", OperatingSystem.IsWindows() ? "win-x64" : "linux-x64");
        var runner = Path.Combine(folder, OperatingSystem.IsWindows() ? "steprunner.exe" : "steprunner");
        Assert.SkipUnless(File.Exists(runner), "The step runner is not built; building an app builds it.");
        IRunnerSandbox sandbox = OperatingSystem.IsWindows() ? new AppContainerSandbox(Instance, runner)
            : OperatingSystem.IsLinux() ? new LandlockSandbox(Path.Combine(folder, "stepguard"), runner)
            : throw new PlatformNotSupportedException();
        Assert.SkipUnless(sandbox.IsAvailable, "This kernel has no Landlock.");
        return sandbox;
    }

    private Task RunAsync(IRunnerSandbox sandbox, IReadOnlyList<ModuleJob> jobs, Func<int, ModuleOutcome, Task> finished, CancellationToken token)
    {
        File.WriteAllBytes(PathOf("tool.wasm"), TestModules.Tool);
        return new ModuleRunner(sandbox, TimeProvider.System, NullLogger<ModuleRunner>.Instance).RunAsync(
            new ModuleWork(new Dictionary<string, string> { ["tool"] = PathOf("tool.wasm") }, jobs, Parallel: 2, IsBackground: true, _folder),
            progress: null, finished, token);
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    private sealed class LimitedSandbox(IRunnerSandbox sandbox, long limit) : IRunnerSandbox
    {
        public bool IsAvailable => sandbox.IsAvailable;

        public SandboxedRunner Start(IReadOnlyList<RunnerFile> files, long memoryLimit, bool isBackground) => sandbox.Start(files, limit, isBackground);
    }
}
