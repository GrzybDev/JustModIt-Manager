using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>One conversation with the step runner, from its start to its end.</summary>
/// <param name="sandbox">Starts the runner.</param>
/// <param name="time">Tells when to look at the runner.</param>
internal sealed class RunnerTalk(IRunnerSandbox sandbox, TimeProvider time)
{
    /// <summary>What <see cref="RunAsync"/> gives for a runner that broke the rules of its reports.</summary>
    public const int Untrusted = int.MinValue;

    private const int MaxReportLength = 64 << 10;

    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);

    // Another program that this one started at the same moment may hold the runner's output open after its end.
    private static readonly TimeSpan LastReportsTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Starts the runner, hands it a request and follows its reports. The runner has ended when this returns.</summary>
    /// <param name="files">The files it gets.</param>
    /// <param name="memoryLimit">The bytes of memory the process may have.</param>
    /// <param name="isBackground">Lets every other program go first.</param>
    /// <param name="request">Makes the request of the files' handles, in the order of <paramref name="files"/>.</param>
    /// <param name="handle">
    /// Takes each report, and null once a second, and tells whether to go on; the runner is ended when it says no.
    /// </param>
    /// <param name="cancellationToken">Ends the runner at once.</param>
    /// <returns>The code the runner ended itself with, or <see cref="Untrusted"/>; null when it was ended.</returns>
    public async Task<int?> RunAsync(IReadOnlyList<RunnerFile> files, long memoryLimit, bool isBackground,
        Func<IReadOnlyList<long>, RunnerRequest> request, Func<SandboxedRunner, RunnerReport?, Task<bool>> handle,
        CancellationToken cancellationToken)
    {
        using var runner = await Task.Run(() => sandbox.Start(files, memoryLimit, isBackground), cancellationToken).ConfigureAwait(false);
        using var cancelling = cancellationToken.Register(() => runner.Process.Kill());
        var exit = runner.Process.WaitForExitAsync(CancellationToken.None);
        int? code = null;
        try
        {
            if (!await SendAsync(runner.Input, request(runner.Handles)).ConfigureAwait(false)
                || await FollowAsync(runner, exit, handle).ConfigureAwait(false))
            {
                await Task.WhenAny(exit, Task.Delay(LastReportsTimeout, time, CancellationToken.None)).ConfigureAwait(false);
                code = exit.IsCompleted ? runner.Process.ExitCode : Untrusted;
            }
        }
        finally
        {
            runner.Process.Kill();
            await exit.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return code;
    }

    // A runner that ended before it read its request tells why with its exit code.
    private static async Task<bool> SendAsync(Stream input, RunnerRequest request)
    {
        try
        {
            await JsonSerializer.SerializeAsync(input, request, RunnerJsonContext.Default.RunnerRequest).ConfigureAwait(false);
            await input.WriteAsync("\n"u8.ToArray()).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // Returns false when the handler wants no more, true when the runner has no more to say.
    private async Task<bool> FollowAsync(SandboxedRunner runner, Task exit, Func<SandboxedRunner, RunnerReport?, Task<bool>> handle)
    {
        var reader = PipeReader.Create(runner.Output);
        var reading = ReadAsync(reader);
        var tick = Task.Delay(WatchInterval, time, CancellationToken.None);
        while (true)
        {
            // The tick comes first, or a flood of reports would keep anyone from looking.
            var next = await Task.WhenAny(tick, reading, exit).ConfigureAwait(false);
            if (next == tick)
            {
                tick = Task.Delay(WatchInterval, time, CancellationToken.None);
                if (!await handle(runner, null).ConfigureAwait(false))
                {
                    return false;
                }

                continue;
            }

            if (next == exit)
            {
                await Task.WhenAny(reading, Task.Delay(LastReportsTimeout, time, CancellationToken.None)).ConfigureAwait(false);
            }

            if (!reading.IsCompleted || await reading.ConfigureAwait(false) is not { } report)
            {
                return true;
            }

            if (!await handle(runner, report).ConfigureAwait(false))
            {
                return false;
            }

            reading = ReadAsync(reader);
        }
    }

    // Gives null at the end of the output and for whatever is no report.
    private static async Task<RunnerReport?> ReadAsync(PipeReader reader)
    {
        try
        {
            while (true)
            {
                var result = await reader.ReadAsync().ConfigureAwait(false);
                var end = result.Buffer.PositionOf((byte)'\n');
                var line = end is { } position ? result.Buffer.Slice(0, position) : result.Buffer;
                if (line.Length > MaxReportLength || (end is null && result.IsCompleted))
                {
                    return null;
                }

                if (end is not null)
                {
                    var report = Parse(line);
                    reader.AdvanceTo(result.Buffer.GetPosition(1, end.Value));
                    return report;
                }

                reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return null;
        }
    }

    private static RunnerReport? Parse(ReadOnlySequence<byte> line)
    {
        var reader = new Utf8JsonReader(line);
        return JsonSerializer.Deserialize(ref reader, RunnerJsonContext.Default.RunnerReport);
    }
}
