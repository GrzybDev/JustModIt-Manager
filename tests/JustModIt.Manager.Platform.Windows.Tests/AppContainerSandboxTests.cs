using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using JustModIt.Manager.Core.Platform;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace JustModIt.Manager.Platform.Windows.Tests;

[SupportedOSPlatform("windows")]
public sealed class AppContainerSandboxTests : IDisposable
{
    private const string Instance = "ExampleApp.PlatformTests";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ExampleApp.Tests", Guid.NewGuid().ToString("N"));

    // Windows' shell takes the runner's place, since it does what its input says.
    private readonly AppContainerSandbox _sandbox = new(Instance, Environment.GetEnvironmentVariable("ComSpec") ?? "");

    private readonly List<SandboxedRunner> _started = [];

    public AppContainerSandboxTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        Directory.CreateDirectory(_folder);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var runner in _started)
        {
            runner.Process.Kill();
            runner.Process.WaitForExit();
            runner.Dispose();
        }

        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }

        AppContainerSandbox.DeleteProfile(Instance);
    }

    [Fact]
    public async Task A_program_in_the_sandbox_reaches_no_file_and_no_other_program()
    {
        var film = Write("film", "a film");
        var runner = Start(new RunnerFile(film, false));
        string[] commands =
        [
            "echo works",
            // The very file it was given, which it may only use as it got it.
            $"type \"{film}\"",
            $"dir \"{_folder}\"",
            $"echo x> \"{PathOf("new")}\"",
            $"move \"{film}\" \"{PathOf("moved")}\"",
            @"%SystemRoot%\System32\where.exe cmd",
            "set USERNAME",
        ];

        // The shell repeats what it reads, so what each command did shows in lines of numbers alone. Not every Windows lets a container
        // open NUL to hide the rest.
        await runner.Input.WriteAsync(Encoding.ASCII.GetBytes(string.Concat(commands.Select((command, index) =>
            $"({command}) && echo(&& echo {index}\r\n")) + "exit 7\r\n"), Token);
        await runner.Input.FlushAsync(Token);
        var output = await new StreamReader(runner.Output).ReadToEndAsync(Token);
        await runner.Process.WaitForExitAsync(Token);

        output.Split("\r\n").Where(line => line.Length == 1).Should().Equal("0");
        runner.Process.ExitCode.Should().Be(7);
        File.ReadAllText(film).Should().Be("a film");
        Directory.GetFiles(_folder).Should().Equal(film);
    }

    [Fact]
    public async Task A_program_in_the_sandbox_reaches_no_network()
    {
        var program = Path.Combine(Environment.SystemDirectory, "ftp.exe");
        Assert.SkipUnless(File.Exists(program), "This Windows has no ftp.exe.");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // An address that belongs to nobody: a program that may ask for it waits 21 seconds for an answer.
        var outside = await StartAsync("192.0.2.1");
        await StartAsync("127.0.0.1");
        using var free = Process.Start(new ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        await SayAsync(free.StandardInput.BaseStream, "127.0.0.1");

        using var client = await listener.AcceptTcpClientAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Token);
        await outside.Process.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(18), Token);
        await Task.Delay(TimeSpan.FromSeconds(1), Token);
        listener.Pending().Should().BeFalse("only the program outside the sandbox connects");
        free.Kill();

        async Task<SandboxedRunner> StartAsync(string address)
        {
            _started.Add(new AppContainerSandbox(Instance, program).Start([], 1 << 30, isBackground: false));
            await SayAsync(_started[^1].Input, address);
            return _started[^1];
        }

        async Task SayAsync(Stream input, string address)
        {
            await input.WriteAsync(Encoding.ASCII.GetBytes($"open {address} {port}\r\nquit\r\n"), Token);
            await input.FlushAsync(Token);
        }
    }

    [Fact]
    public void Files_arrive_open_in_their_order_with_the_right_to_read_or_write_and_a_released_one_can_be_moved()
    {
        List<RunnerFile> files = [new(Write("one", "1"), false), new(Write("two", ""), true), new(Write("three", "3"), false)];
        var runner = Start([.. files]);

        runner.Process.PriorityClass.Should().Be(ProcessPriorityClass.Idle);
        var opened = runner.Handles.Select(handle => Take(runner.Process, handle)).ToList();
        opened.Select(file => (Read(file), CanWrite(file))).Should().Equal(("1", false), ("", true), ("3", false));
        opened.ForEach(file => file.Dispose());
        FluentActions.Invoking(() => File.Move(files[1].Path, PathOf("moved"))).Should().Throw<IOException>("the runner has it open");
        runner.Release(runner.Handles[1]);

        File.Move(files[1].Path, PathOf("moved"));
        File.ReadAllText(PathOf("moved")).Should().Be("x");
        runner.Process.HasExited.Should().BeFalse();
    }

    [Fact]
    public async Task The_runner_ends_with_the_app_and_one_that_is_not_there_or_a_missing_file_is_told()
    {
        var film = Write("film", "a film");
        var runner = Start(new RunnerFile(film, false));

        // The job's handle is the app's alone, so whatever ends the app closes it.
        runner.Lifetime!.Dispose();
        await runner.Process.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

        FluentActions.Invoking(() => new AppContainerSandbox(Instance, PathOf("steprunner.exe")).Start([], 1 << 30, false))
            .Should().Throw<RunnerBlockedException>();
        FluentActions.Invoking(() => _sandbox.Start([new RunnerFile(PathOf("gone"), false)], 1 << 30, false)).Should().Throw<FileNotFoundException>();
    }

    // The runner's own handle, as code in it would use it.
    private static SafeFileHandle Take(Process process, long handle)
    {
        using var current = Process.GetCurrentProcess();
        using var file = new SafeFileHandle((nint)handle, ownsHandle: false);
        PInvoke.DuplicateHandle(process.SafeHandle, file, current.SafeHandle, out var copy, 0, false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS)
            .Value.Should().NotBe(0);
        return copy;
    }

    private static string Read(SafeFileHandle file)
    {
        var bytes = new byte[10];
        return Encoding.ASCII.GetString(bytes, 0, RandomAccess.Read(file, bytes, 0));
    }

    private static bool CanWrite(SafeFileHandle file)
    {
        try
        {
            RandomAccess.Write(file, "x"u8, 0);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private SandboxedRunner Start(params RunnerFile[] files)
    {
        _started.Add(_sandbox.Start(files, 1 << 30, isBackground: true));
        return _started[^1];
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    private string Write(string name, string text)
    {
        File.WriteAllText(PathOf(name), text);
        return PathOf(name);
    }
}
