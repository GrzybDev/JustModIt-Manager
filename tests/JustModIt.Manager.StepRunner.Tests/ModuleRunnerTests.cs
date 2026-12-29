using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using JustModIt.Manager.Core;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.StepRunner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Wasmtime;

namespace JustModIt.Manager.StepRunner.Tests;

// A runner started at the same moment by another test would inherit the files of this one's and hold them open.
[Collection(nameof(OpenSandbox))]
public sealed class ModuleRunnerTests : IDisposable
{
    private static readonly StepLimits Limits = new(64 << 20, 1 << 20, TimeSpan.FromMinutes(5));

    private readonly string _folder = Directory.CreateTempSubdirectory("ExampleApp.Tests.").FullName;
    private readonly Dictionary<int, ModuleOutcome> _outcomes = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_stage_waits_for_the_one_before_and_no_job_waits_for_another()
    {
        List<ModuleProgress> progress = [];
        var sandbox = new OpenSandbox();
        ModuleInput[] ending = [new("/in/ending", Write("ending", "."))];

        await RunAsync(
        [
            Job("film", [["write", "/tmp/0", "one, "], ["write", "/tmp/1", "two, "], ["late write", "/tmp/2", "three"]],
                [["join", "/out/film", "/tmp/0", "/tmp/1", "/tmp/2", "/in/ending"]]) with { Inputs = ending },
            Job("other film", [["join", "/out/film", "/in/ending"]]) with { Inputs = ending },
        ], sandbox, new InlineProgress<ModuleProgress>(progress.Add));

        _outcomes.Values.Should().HaveCount(2).And.OnlyContain(outcome => outcome.Problem == null);
        Read("film").Should().Be("one, two, three.");
        Read("other film").Should().Be(".");
        sandbox.Files.Select(file => Path.GetFileName(file.Path)).SkipLast(1).Should().Equal(["tool.wasm", "ending", "film", "other film"],
            "both jobs read one file, and the last is the temporary one");
        progress.Where(step => step.Job == 0).Select(step => step.Fraction).Should().Equal(0.25, 0.5, 0.75, 1);
        _outcomes[0].TemporaryBytes.Should().Be(3 * TemporaryFile.BlockSize);
        _outcomes[0].MemoryBytes.Should().Be(2 << 16);
    }

    [Fact]
    public async Task A_job_that_fails_tells_why_and_the_others_are_made()
    {
        await RunAsync(
        [
            Job("a", [["print", "about to fail"]], [["trap"], ["write", "/out/film", "never"]]),
            Job("b", [["grow"]]),
            Job("c", [["write", "/out/film", "more than its ten bytes"]]) with { Outputs = [new ModuleOutput("/out/film", PathOf("c"), 10)] },
            Job("d", [["join", "/out/film", "/in/missing"]]),
            Job("e", [["write", "/out/film", "made"]]),
        ], parallel: 1);

        _outcomes.OrderBy(outcome => outcome.Key).Select(outcome => outcome.Value.Problem).Should()
            .Equal(StepProblem.ModuleFailed, StepProblem.OutOfMemory, StepProblem.ResultDiffers, StepProblem.ModuleFailed, null);
        _outcomes[0].Log.Should().StartWith("about to fail\n").And.Contain("wasm `unreachable` instruction executed");
        Read("a").Should().BeEmpty();
        Read("c").Should().BeEmpty();
        Read("e").Should().Be("made");
    }

    [Fact]
    public async Task A_finished_output_can_be_moved_while_other_jobs_still_run()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var running = RunAsync([Job("endless", [["spin"]]), Job("film", [["write", "/out/film", "made"]])], onFinished: async job =>
        {
            File.Move(PathOf("film"), PathOf("moved"));
            await stop.CancelAsync();
        }, cancellationToken: stop.Token);

        await running.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
        Read("moved").Should().Be("made");
        _outcomes.Keys.Should().Equal(1);
    }

    [Fact]
    public async Task A_finished_file_that_the_caller_cannot_use_ends_the_other_jobs()
    {
        var sandbox = new OpenSandbox();

        var running = () => RunAsync([Job("endless", [["spin"]]), Job("film", [["write", "/out/film", "made"]])], sandbox,
            onFinished: _ => throw new InvalidDataException("not the film"));

        await running.Should().ThrowAsync<InvalidDataException>();
        IsRunning(sandbox.Started.Single()).Should().BeFalse();
    }

    [Fact]
    public async Task The_runner_ends_with_a_cancel_and_with_the_program_that_started_it()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var sandbox = new OpenSandbox();
        var progress = new InlineProgress<ModuleProgress>(_ => stop.Cancel());

        await FluentActions.Awaiting(() => RunAsync([Job("film", [["print", "x"]], [["spin"]])], sandbox, progress, cancellationToken: stop.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        IsRunning(sandbox.Started.Single()).Should().BeFalse();
        // What is left of a program that ends in any way is the end of its pipes.
        using var orphan = sandbox.Start([new RunnerFile(PathOf("tool.wasm"), false), new RunnerFile(Write("temporary", ""), true)], 0, false);
        await JsonSerializer.SerializeAsync(orphan.Input, new RunnerRequest(new Dictionary<string, long> { ["tool"] = orphan.Handles[0] },
            orphan.Handles[1], 1, [new RunnerJob([], [], [new ModuleStage("tool", [["spin"]])], 1 << 20, 0)]),
            RunnerJsonContext.Default.RunnerRequest, Token);
        await orphan.Input.WriteAsync("\n"u8.ToArray(), Token);
        await orphan.Input.FlushAsync(Token);
        using (var reports = new StreamReader(orphan.Output, leaveOpen: true))
        {
            while (await reports.ReadLineAsync(Token) is { } line && !line.Contains("Started", StringComparison.Ordinal))
            {
            }
        }

        orphan.Input.Close();
        await orphan.Process.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
    }

    [Fact]
    public async Task A_run_past_its_processor_time_ends_its_job_and_the_others_are_made()
    {
        var sandbox = new OpenSandbox();

        await RunAsync([Job("endless", [["spin"]]) with { Limits = Limits with { ProcessorTime = TimeSpan.FromSeconds(1) } },
            Job("film", [["write", "/out/film", "made"]])], sandbox, parallel: 1);

        _outcomes[0].Problem.Should().Be(StepProblem.TimedOut);
        _outcomes[0].CpuSeconds.Should().BeInRange(1, 10);
        _outcomes[1].Problem.Should().BeNull();
        Read("film").Should().Be("made");
        sandbox.Started.Should().HaveCount(2).And.OnlyContain(id => !IsRunning(id));
    }

    [Fact]
    public async Task Compiling_a_module_may_not_take_for_ever_either()
    {
        // Small, but the compiler goes over every local again for each of the loops.
        const int loops = 2000;
        var module = Write("slow.wasm", Module.ConvertText($$"""
            (module (memory (export "memory") 1) (func (export "_start") (local {{string.Concat(Enumerable.Repeat("i32 ", 200))}})
              {{string.Concat(Enumerable.Range(0, loops).Select(loop => $"(loop (local.set {loop % 200} (i32.add (local.get {(loop + 1) % 200}) (local.get {loop * 7 % 200})))"))}}
              {{string.Concat(Enumerable.Range(0, loops).Select(loop => $"(br_if 0 (local.get {loop % 200})))"))}}))
            """));
        var sandbox = new OpenSandbox();
        var runner = new ModuleRunner(sandbox, TimeProvider.System, NullLogger<ModuleRunner>.Instance) { CompilingTime = TimeSpan.FromSeconds(1) };

        await runner.RunAsync(new ModuleWork(new Dictionary<string, string> { ["tool"] = module }, [Job(PathOf("film"), [["spin"]])], 1, false, _folder),
            null, (job, outcome) =>
            {
                _outcomes.Add(job, outcome);
                return Task.CompletedTask;
            }, Token);
        var inspect = () => runner.InspectAsync(module, Token);

        _outcomes[0].Problem.Should().Be(StepProblem.TimedOut);
        await inspect.Should().ThrowAsync<IOException>();
        sandbox.Started.Should().HaveCount(2).And.OnlyContain(id => !IsRunning(id));
    }

    [Fact]
    public async Task A_job_tells_how_much_its_first_stage_read_of_the_inputs()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var told = 0d;

        var running = RunAsync([Job("film", [["read", "/in/film"]], [["print", "joined"]]) with { Inputs = [new ModuleInput("/in/film", Write("in", new byte[16384]))] }],
            progress: new InlineProgress<ModuleProgress>(progress =>
            {
                told = progress.Fraction;
                stop.Cancel();
            }), cancellationToken: stop.Token);

        await running.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
        told.Should().Be(0.125);
    }

    [Fact]
    public async Task A_run_that_gets_no_processor_time_may_take_as_long_as_it_needs()
    {
        var script = new Pipe();
        var time = new FakeTimeProvider();
        var sandbox = new OpenSandbox { Script = script.Reader.AsStream() };
        // The runner is done at once and then waits, while its words are those of one that has not come far.
        var running = RunAsync([Job("film", [["print", "x"]]) with { Limits = Limits with { ProcessorTime = TimeSpan.FromMilliseconds(300) } }],
            sandbox, time: time);
        await Eventually.HoldsAsync(() => sandbox.Started.Count == 1);
        await Task.Delay(TimeSpan.FromSeconds(1), Token);

        await SayAsync(script, new RunnerReport(RunnerReportKind.Started));
        for (var hour = 0; hour < 10; hour++)
        {
            await Eventually.SettleAsync();
            time.Advance(TimeSpan.FromHours(1));
        }

        await SayAsync(script, new RunnerReport(RunnerReportKind.Finished));
        await running;
        _outcomes[0].Problem.Should().BeNull();
    }

    [Theory]
    [InlineData("a report without an end", StepProblem.ModuleFailed)]
    [InlineData("a report that is none", StepProblem.ModuleFailed)]
    [InlineData("an output that is too long", StepProblem.ResultDiffers)]
    [InlineData("a temporary file that is too long", StepProblem.ModuleFailed)]
    [InlineData("a kill", StepProblem.OutOfMemory)]
    public async Task A_runner_that_breaks_out_or_is_ended_costs_the_jobs_that_ran_and_no_other(string fault, StepProblem problem)
    {
        var script = new Pipe();
        var sandbox = new OpenSandbox { Script = script.Reader.AsStream() };
        var running = RunAsync([Job("a", [["spin"]]), Job("b", [["write", "/out/film", "made"]])], sandbox);
        await SayAsync(script, new RunnerReport(RunnerReportKind.Started));
        await SayAsync(script, new RunnerReport(RunnerReportKind.Log, Text: "seen"));
        await Eventually.HoldsAsync(() => sandbox.Started.Count == 1);

        switch (fault)
        {
            case "a report without an end":
                await script.Writer.WriteAsync(Encoding.UTF8.GetBytes($$"""{"kind":"Log","text":"{{new string('x', 70_000)}}"""), Token);
                break;
            case "a report that is none":
                await script.Writer.WriteAsync("spam\n"u8.ToArray(), Token);
                break;
            case "a kill":
                await Eventually.SettleAsync();
                Process.GetProcessById(sandbox.Started[0]).Kill();
                break;
            default:
                var path = fault.Contains("output", StringComparison.Ordinal) ? PathOf("a")
                    : Directory.EnumerateFiles(Path.Combine(_folder, "work")).Single();
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    file.SetLength(3 << 20);
                }

                break;
        }

        await running;
        _outcomes[0].Problem.Should().Be(problem);
        _outcomes[1].Problem.Should().BeNull();
        Read("b").Should().Be("made");
    }

    [Theory]
    [InlineData(120, 120, StepProblem.SandboxMissing)]
    [InlineData(121, 121, null)]
    [InlineData(122, 122, StepProblem.Blocked)]
    [InlineData(unchecked((int)0xC0000005), 139, StepProblem.ModuleFailed)]
    [InlineData(unchecked((int)0xC000001D), 132, StepProblem.ModuleFailed)]
    [InlineData(unchecked((int)0xC00000FD), 139, StepProblem.ModuleFailed)]
    [InlineData(unchecked((int)0xE0434352), 134, StepProblem.OutOfMemory)]
    public async Task How_a_runner_ends_tells_what_was_wrong(int onWindows, int onLinux, StepProblem? problem)
    {
        var script = new Pipe();
        await SayAsync(script, new RunnerReport(RunnerReportKind.Started));
        await script.Writer.CompleteAsync();
        var sandbox = new OpenSandbox { Script = script.Reader.AsStream(), ExitCode = OperatingSystem.IsWindows() ? onWindows : onLinux };

        var run = () => RunAsync([Job("film", [["spin"]])], sandbox);

        if (problem is null)
        {
            (await run.Should().ThrowAsync<IOException>()).Which.Message.Should().Be("The step runner could not open its files.");
            return;
        }

        await run();
        _outcomes[0].Problem.Should().Be(problem);
    }

    [Fact]
    public async Task A_full_disk_ends_the_call_with_the_error_of_one()
    {
        var script = new Pipe();
        await SayAsync(script, new RunnerReport(RunnerReportKind.DiskFull));

        var run = () => RunAsync([Job("film", [["spin"]])], new OpenSandbox { Script = script.Reader.AsStream() });

        IOErrors.IsDiskFull((await run.Should().ThrowAsync<IOException>()).Which).Should().BeTrue();
        _outcomes.Should().BeEmpty("no module is to blame");
    }

    [Fact]
    public async Task Reports_without_a_pause_do_not_keep_the_app_from_looking_at_the_runner()
    {
        var sandbox = new OpenSandbox { Script = new Flood() };

        var looking = new RunnerTalk(sandbox, TimeProvider.System).RunAsync([], 0, false, _ => new RunnerRequest(new Dictionary<string, long>(), 0, 0, []),
            (_, report) => Task.FromResult(report is not null), Token);

        (await looking.WaitAsync(TimeSpan.FromSeconds(20), Token)).Should().BeNull("the look is what ended it");
    }

    [Fact]
    public async Task Control_characters_do_not_reach_the_log_and_only_its_end_is_kept()
    {
        await RunAsync([Job("film", [.. Enumerable.Range(0, 30).Select(line => (string[])["print", $"{line} \u001b[31m\u0007{new string('.', 3000)}"])])]);

        _outcomes[0].Log.Should().HaveLength(64 << 10).And.EndWith(".\n").And.NotContain("\u001b").And.NotContain("\u0007").And.Contain(" [31m ");
    }

    [Fact]
    public async Task A_missing_runner_is_told_as_blocked()
    {
        await RunAsync([Job("film", [["spin"]])], new OpenSandbox { Runner = PathOf("steprunner") });
        _outcomes[0].Problem.Should().Be(StepProblem.Blocked);
    }

    [Theory]
    [InlineData("""(func (export "_start")) (memory (export "memory") 1)""", null, null)]
    [InlineData("""(import "env" "log" (func)) (func (export "_start")) (memory (export "memory") 1)""", ModuleProblem.MissingImport, "env.log")]
    public async Task What_a_module_is_shows_without_running_it(string text, ModuleProblem? problem, string? detail)
    {
        var info = await Runner(new OpenSandbox()).InspectAsync(Write("own.wasm", Module.ConvertText($"(module {text})")), Token);

        info.Should().Be(new ModuleInfo(problem, detail));
    }

    [Fact]
    public async Task What_is_no_module_shows_without_the_runner()
    {
        var runner = Runner(new OpenSandbox { Runner = PathOf("steprunner") });

        (await runner.InspectAsync(Write("text.wasm", "plain text"), Token)).Problem.Should().Be(ModuleProblem.NotModule);
        (await runner.InspectAsync(Write("part.wasm", "\0asm\u000d\0\u0001\0"), Token)).Problem.Should().Be(ModuleProblem.Component);
        (await runner.InspectAsync(Write("large.wasm", new byte[PackageModule.MaxSize + 1]), Token)).Problem.Should().Be(ModuleProblem.TooLarge);
    }

    private static ModuleRunner Runner(OpenSandbox sandbox, TimeProvider? time = null) =>
        new(sandbox, time ?? TimeProvider.System, NullLogger<ModuleRunner>.Instance);

    private static bool IsRunning(int id) => Process.GetProcesses().Any(process => process.Id == id && process.ProcessName == "steprunner");

    private static async Task SayAsync(Pipe script, RunnerReport report) => await script.Writer.WriteAsync(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(report, RunnerJsonContext.Default.RunnerReport) + "\n"), Token);

    private static ModuleJob Job(string output, params string[][][] stages) => new([], [new ModuleOutput("/out/film", output, 1000)],
        [.. stages.Select(runs => new ModuleStage("tool", runs))], Limits);

    private Task RunAsync(IReadOnlyList<ModuleJob> jobs, OpenSandbox? sandbox = null, IProgress<ModuleProgress>? progress = null,
        Func<int, Task>? onFinished = null, int parallel = 2, TimeProvider? time = null, CancellationToken? cancellationToken = null)
    {
        var modules = new Dictionary<string, string> { ["tool"] = Write("tool.wasm", TestModules.Tool) };
        jobs = [.. jobs.Select(job => job with { Outputs = [.. job.Outputs.Select(output => output with { HostPath = PathOf(output.HostPath) })] })];
        var work = Directory.CreateDirectory(PathOf("work")).FullName;
        return Runner(sandbox ?? new OpenSandbox(), time).RunAsync(
            new ModuleWork(modules, jobs, parallel, IsBackground: false, work), progress, async (job, outcome) =>
            {
                _outcomes.Add(job, outcome);
                await (onFinished?.Invoke(job) ?? Task.CompletedTask);
            }, cancellationToken ?? Token).WaitAsync(TimeSpan.FromMinutes(1), Token);
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    private string Read(string name) => File.ReadAllText(PathOf(name));

    private string Write(string name, string text) => Write(name, Encoding.UTF8.GetBytes(text));

    private string Write(string name, byte[] bytes)
    {
        File.WriteAllBytes(PathOf(name), bytes);
        return PathOf(name);
    }

    /// <summary>Says the same without an end, and has it at hand whenever it is asked.</summary>
    private sealed class Flood() : MemoryStream("""{"kind":"Log","text":"spam"}"""u8.ToArray().Append((byte)'\n').ToArray())
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Position %= Length;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
