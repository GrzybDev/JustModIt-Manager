using System.Diagnostics;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.StepRunner.Tests.TestSupport;

/// <summary>Starts the runner without isolating it, as a managed program whose files it inherits open.</summary>
internal sealed class OpenSandbox : IRunnerSandbox
{
    public bool IsAvailable => true;

    public string Runner { get; init; } =
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "steprunner.exe" : "steprunner");

    /// <summary>What the first runner is said to write in place of its own words; null for these.</summary>
    public Stream? Script { get; init; }

    /// <summary>What a runner that ends at once ends with; null for one that works.</summary>
    public int? ExitCode { get; init; }

    /// <summary>The files the last runner got.</summary>
    public IReadOnlyList<RunnerFile> Files { get; private set; } = [];

    /// <summary>The runners started, by their processes' ids.</summary>
    public List<int> Started { get; } = [];

    public SandboxedRunner Start(IReadOnlyList<RunnerFile> files, long memoryLimit, bool isBackground)
    {
        if (!File.Exists(Runner))
        {
            throw new RunnerBlockedException($"{Runner} is not there.");
        }

        Files = files;
        var handles = files.Select(file => File.OpenHandle(file.Path, FileMode.Open, file.IsWritten ? FileAccess.ReadWrite : FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete | FileShare.Inheritable)).ToList();
        var (program, arguments) = ExitCode is not { } code ? (Runner, "")
            : OperatingSystem.IsWindows() ? ("cmd.exe", $"/d /c exit {code}") : ("/bin/sh", $"-c \"exit {code}\"");
        var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        var output = Started.Count == 0 && Script is not null ? Script : process.StandardOutput.BaseStream;
        Started.Add(process.Id);
        List<long> values = [.. handles.Select(handle => (long)handle.DangerousGetHandle())];
        handles.ForEach(handle => handle.Dispose());
        return new SandboxedRunner(process, process.StandardInput.BaseStream, output, values, _ => { });
    }
}
