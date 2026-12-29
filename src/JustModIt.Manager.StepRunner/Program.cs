using System.Text.Json;
using JustModIt.Manager.Core.CustomSteps;
using Microsoft.Win32.SafeHandles;
using Wasmtime;

namespace JustModIt.Manager.StepRunner;

/// <summary>
/// Runs WebAssembly modules for the app, which starts this program without any right of its own: it reads one request and tells
/// what the modules are that the app opened for it.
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

        using var host = new ModuleHost();
        foreach (var handle in request.Modules.Values)
        {
            try
            {
                host.Compile(Read(handle)).Dispose();
            }
            catch (ModuleRefusedException exception)
            {
                Report(new RunnerReport(RunnerReportKind.Refused, Text: exception.Detail, Refusal: exception.Problem));
            }
            catch (WasmtimeException)
            {
                return RunnerExitCodes.CodeForbidden;
            }
        }

        Report(new RunnerReport(RunnerReportKind.Ready));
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
        Output.Write([.. JsonSerializer.SerializeToUtf8Bytes(report, RunnerJsonContext.Default.RunnerReport), (byte)'\n']);
    }
}
