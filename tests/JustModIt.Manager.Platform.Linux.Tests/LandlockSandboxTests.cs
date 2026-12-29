using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Platform.Linux.Tests;

[SupportedOSPlatform("linux")]
public sealed class LandlockSandboxTests : IDisposable
{
    private const string Shell = "/bin/sh";

    private static readonly string Guard = Path.Combine(AppContext.BaseDirectory, "stepguard");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ExampleApp.Tests", Guid.NewGuid().ToString("N"));

    public LandlockSandboxTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Landlock exists only on Linux.");
        Directory.CreateDirectory(_folder);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Code_in_the_sandbox_reaches_no_file_network_or_program_but_the_files_it_was_given()
    {
        var sandbox = new LandlockSandbox(Guard, await CompileAsync("intruder.c"));
        Assert.SkipUnless(sandbox.IsAvailable, "This kernel has no Landlock.");
        Write("private", "private");
        // Ends by the first signal that reaches it.
        using var other = Process.Start(new ProcessStartInfo("/bin/sleep", "60"))!;
        try
        {
            using var runner = sandbox.Start([new RunnerFile(Write("film", "film"), false), new RunnerFile(Write("made", ""), true)], 1 << 30, false);
            await runner.Input.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"{other.Id} {_folder}\n"), Token);
            await runner.Input.FlushAsync(Token);

            (await new StreamReader(runner.Output).ReadToEndAsync(Token)).Should().Be("environment: none\ndone\n");

            await runner.Process.WaitForExitAsync(Token);
            runner.Process.ExitCode.Should().Be(0);
            other.HasExited.Should().BeFalse();
        }
        finally
        {
            other.Kill();
        }

        File.ReadAllText(PathOf("made")).Should().Be("fi");
        File.ReadAllText(PathOf("private")).Should().Be("private");
        Directory.GetFiles(_folder).Should().HaveCount(4, "nothing was added to the program, its two files and the private one");
    }

    [Fact]
    public async Task Files_arrive_in_their_order_and_a_file_that_does_not_open_ends_the_start()
    {
        var sandbox = new LandlockSandbox(Guard, Shell);
        Assert.SkipUnless(sandbox.IsAvailable, "This kernel has no Landlock.");
        List<RunnerFile> files = [new(Write("one", "1\n"), false), new(Write("two", ""), true), new(Write("three", "3\n"), false)];

        using (var runner = sandbox.Start(files, 1 << 30, isBackground: true))
        {
            await runner.Input.WriteAsync("read a <&3; read b <&5; echo $a$b >&4\n"u8.ToArray(), Token);
            runner.Input.Close();
            await runner.Process.WaitForExitAsync(Token);
            runner.Handles.Should().Equal(3, 4, 5);
        }

        File.ReadAllText(files[1].Path).Should().Be("13\n");
        using var missing = sandbox.Start([new RunnerFile(PathOf("gone"), false)], 1 << 30, false);
        await missing.Process.WaitForExitAsync(Token);
        missing.Process.ExitCode.Should().Be(121);
    }

    [Fact]
    public async Task More_files_than_a_program_can_get_as_arguments_arrive()
    {
        var sandbox = new LandlockSandbox(Guard, Shell);
        Assert.SkipUnless(sandbox.IsAvailable, "This kernel has no Landlock.");
        var film = new RunnerFile(Write(new string('f', 200), "film\n"), false);

        using var runner = sandbox.Start([.. Enumerable.Repeat(film, 15_000), new RunnerFile(Write("made", ""), true)], 1 << 30, isBackground: true);
        await runner.Input.WriteAsync("read a <&9; echo $a; exit 7\n"u8.ToArray(), Token);
        await runner.Input.FlushAsync(Token);

        (await new StreamReader(runner.Output).ReadToEndAsync(Token)).Should().Be("film\n");
        await runner.Process.WaitForExitAsync(Token);
        runner.Process.ExitCode.Should().Be(7);
        runner.Handles[^1].Should().Be(15_003);
    }

    [Theory]
    [InlineData("exit 0", true)]
    [InlineData("exit 120", false)]
    public void A_kernel_without_landlock_is_told_before_anything_starts(string answer, bool isAvailable)
    {
        var guard = Write("stepguard", $"#!/bin/sh\n[ $# -eq 0 ] || touch \"$0.started\"\n{answer}\n");
        File.SetUnixFileMode(guard, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        new LandlockSandbox(guard, Shell).IsAvailable.Should().Be(isAvailable);

        File.Exists(guard + ".started").Should().BeFalse();
    }

    [Fact]
    public void A_guard_that_is_not_there_is_told_as_blocked()
    {
        var sandbox = new LandlockSandbox(PathOf("stepguard"), Shell);

        sandbox.IsAvailable.Should().BeTrue("the kernel is not what is missing");
        sandbox.Invoking(it => it.Start([], 1 << 30, false)).Should().Throw<RunnerBlockedException>();
    }

    private async Task<string> CompileAsync(string source)
    {
        var program = PathOf(Path.GetFileNameWithoutExtension(source));
        try
        {
            using var compiler = Process.Start("cc", ["-o", program, Path.Combine(AppContext.BaseDirectory, "Fixtures", source), "-lpthread"]);
            await compiler.WaitForExitAsync(Token);
            compiler.ExitCode.Should().Be(0);
        }
        catch (Win32Exception)
        {
            Assert.Skip("There is no C compiler.");
        }

        return program;
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    private string Write(string name, string text)
    {
        File.WriteAllText(PathOf(name), text);
        return PathOf(name);
    }
}
