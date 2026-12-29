using System.ComponentModel;
using System.Diagnostics;

namespace JustModIt.Manager.Core.Platform;

/// <summary>Starts the step runner with no access to anything but the files it is given.</summary>
public interface IRunnerSandbox
{
    /// <summary>
    /// Whether this system can isolate the runner; the first look may start a program, so it is asked off the UI thread.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>Starts the runner, which waits for its request.</summary>
    /// <param name="files">The files it gets.</param>
    /// <param name="memoryLimit">The bytes of memory the process may have.</param>
    /// <param name="isBackground">Lets every other program go first, not only those in front.</param>
    /// <exception cref="RunnerBlockedException">The system did not start it.</exception>
    /// <exception cref="IOException">A file could not be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">The user may not open a file.</exception>
    SandboxedRunner Start(IReadOnlyList<RunnerFile> files, long memoryLimit, bool isBackground);
}

/// <summary>A file the runner gets open, since it cannot open any itself.</summary>
/// <param name="Path">The file's full path.</param>
/// <param name="IsWritten">Whether the runner may write it as well.</param>
public readonly record struct RunnerFile(string Path, bool IsWritten);

/// <summary>The step runner in its sandbox; disposing it ends it.</summary>
/// <param name="Process">Its process.</param>
/// <param name="Input">Its standard input, whose end makes it exit.</param>
/// <param name="Output">Its standard output.</param>
/// <param name="Handles">The files as the runner knows them, in the order they were given.</param>
/// <param name="Release">
/// Closes the runner's own copy of a file by its handle there, without which nobody else could read or move a finished one on
/// Windows.
/// </param>
/// <param name="Lifetime">What ends the process however this one ends; null where nothing does.</param>
public sealed record SandboxedRunner(Process Process, Stream Input, Stream Output, IReadOnlyList<long> Handles, Action<long> Release,
    IDisposable? Lifetime = null) : IDisposable
{
    /// <summary>The processor time it used so far; null once it has ended.</summary>
    internal TimeSpan? ProcessorTime
    {
        get
        {
            try
            {
                return Process.TotalProcessorTime;
            }
            // The second one tells on Linux of a process whose end .NET has not noticed yet.
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                return null;
            }
        }
    }

    public void Dispose()
    {
        Lifetime?.Dispose();
        Input.Dispose();
        Output.Dispose();
        Process.Dispose();
    }
}

/// <summary>The system, a policy of it or an antivirus kept the step runner from starting.</summary>
/// <param name="message">What was tried.</param>
/// <param name="innerException">What the system said; null when the runner is not there.</param>
public sealed class RunnerBlockedException(string message, Exception? innerException = null) : IOException(message, innerException);
