using System.Text.Json;
using JustModIt.Manager.Core.CustomSteps;
using Microsoft.Win32.SafeHandles;
using Wasmtime;

namespace JustModIt.Manager.StepRunner;

/// <summary>
/// Runs WebAssembly modules for the app, which starts this program without any right of its own: it reads one request, works
/// only on the files the app opened for it and tells how it goes, until its input ends.
/// </summary>
internal static class Program
{
    private static readonly Stream Output = Console.OpenStandardOutput();

    private static int Main()
    {
        using var input = new StreamReader(Console.OpenStandardInput());
        if (input.ReadLine() is not { } line || JsonSerializer.Deserialize(line, RunnerJsonContext.Default.RunnerRequest) is not { } request)
        {
            return 0;
        }

        // The app keeps its end open while it waits, so however the app goes, this process goes with it.
        var watch = new Thread(() =>
        {
            input.ReadToEnd();
            Environment.Exit(0);
        }) { IsBackground = true };
        using var host = new ModuleHost();
        watch.Start();
        var modules = new Dictionary<string, Module>(StringComparer.Ordinal);
        foreach (var (name, handle) in request.Modules)
        {
            try
            {
                modules.Add(name, host.Compile(Read(handle)));
            }
            catch (ModuleRefusedException exception)
            {
                Report(new RunnerReport(RunnerReportKind.Refused, Text: exception.Detail, Refusal: exception.Problem));
                foreach (var (index, _) in request.Jobs.Index().Where(item => item.Item.Stages.Any(stage => stage.Module == name)))
                {
                    Report(new RunnerReport(RunnerReportKind.Log, index, Text: exception.Message));
                }
            }
            catch (WasmtimeException)
            {
                return RunnerExitCodes.CodeForbidden;
            }
        }

        Report(new RunnerReport(RunnerReportKind.Ready));
        var temporary = new TemporaryFile(new SafeFileHandle((nint)request.Temporary, ownsHandle: false));
        List<JobRun> jobs = [.. request.Jobs.Select((job, index) => new JobRun(index, job, new StepFiles(job, temporary)))];
        new JobScheduler(host, modules, jobs, Report).Run(request.Parallel);
        watch.Join();
        return 0;
    }

    private static byte[] Read(long handle)
    {
        using var file = new FileStream(new SafeFileHandle((nint)handle, ownsHandle: false), FileAccess.Read, bufferSize: 0);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static void Report(RunnerReport report)
    {
        byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(report, RunnerJsonContext.Default.RunnerReport), (byte)'\n'];
        lock (Output)
        {
            Output.Write(line);
        }
    }
}
