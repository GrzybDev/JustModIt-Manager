using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Platform.Linux;

/// <summary>
/// Starts the step runner through <c>stepguard</c>, a small program that takes every right but the files it opens from itself with
/// Landlock and seccomp and then becomes the runner. The runner stays a process of the app's, so stopping the agent's unit ends it.
/// </summary>
/// <param name="guard">The full path of <c>stepguard</c>.</param>
/// <param name="runner">The step runner's full path.</param>
[SupportedOSPlatform("linux")]
public sealed class LandlockSandbox(string guard, string runner) : IRunnerSandbox
{
    // How far the runner stands back, below other programs or below all of them.
    private const int BelowNormal = 10;
    private const int Lowest = 19;

    private const int FirstDescriptor = 3;

    private readonly Lazy<bool> _isAvailable = new(() => KernelCan(guard));

    public bool IsAvailable => _isAvailable.Value;

    public SandboxedRunner Start(IReadOnlyList<RunnerFile> files, long memoryLimit, bool isBackground)
    {
        var list = Encoding.UTF8.GetBytes(string.Concat(files.Select(file => $"{(file.IsWritten ? 'w' : 'r')}{file.Path}\0")));
        var start = new ProcessStartInfo(guard,
        [
            runner,
            (isBackground ? Lowest : BelowNormal).ToString(CultureInfo.InvariantCulture),
            memoryLimit.ToString(CultureInfo.InvariantCulture),
            list.Length.ToString(CultureInfo.InvariantCulture),
        ])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = "/",
        };
        // Nothing in the runner needs the user's environment, which may hold secrets of other programs.
        start.Environment.Clear();
        try
        {
            var process = Process.Start(start)!;
            // The guard opens the files in their order, and a file nobody holds exclusively needs no release.
            var started = new SandboxedRunner(process, process.StandardInput.BaseStream, process.StandardOutput.BaseStream,
                [.. files.Select((_, index) => (long)FirstDescriptor + index)], _ => { });
            Send(list, started.Input);
            return started;
        }
        catch (Win32Exception exception)
        {
            throw new RunnerBlockedException($"{guard} did not start", exception);
        }
    }

    private static void Send(byte[] list, Stream input)
    {
        try
        {
            input.Write(list);
            input.Flush();
        }
        // A guard that ended before it read the list tells why with its exit code.
        catch (IOException)
        {
        }
    }

    private static bool KernelCan(string guard)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(guard) { RedirectStandardError = true })!;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        // Without the guard nobody knows what the kernel can, and the start then tells that it is not there.
        catch (Win32Exception)
        {
            return true;
        }
    }
}
