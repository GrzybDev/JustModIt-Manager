using JustModIt.Manager.Core.CustomSteps;
using Microsoft.Win32.SafeHandles;

namespace JustModIt.Manager.StepRunner.Tests.TestSupport;

/// <summary>The files of a job, open as the runner gets them.</summary>
internal sealed class JobFiles : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ExampleApp.Tests.").FullName;
    private readonly List<SafeFileHandle> _handles = [];
    private readonly TemporaryFile _temporary;

    public JobFiles() => _temporary = new TemporaryFile(new SafeFileHandle((nint)Open("temporary", FileAccess.ReadWrite), ownsHandle: false));

    public StepFiles Create(string input = "a film", long outputLimit = 1000, long temporaryLimit = 1 << 20)
    {
        File.WriteAllText(PathOf("video.mp4"), input);
        File.WriteAllText(PathOf("1.txt"), "first line");
        File.WriteAllText(PathOf("2.txt"), "second line");
        return new StepFiles(new RunnerJob(
            [
                new RunnerInput("/in/video.mp4", Open("video.mp4", FileAccess.Read)),
                new RunnerInput("/pkg/lines/b/2.txt", Open("2.txt", FileAccess.Read)),
                new RunnerInput("/pkg/lines/1.txt", Open("1.txt", FileAccess.Read)),
            ],
            [new RunnerOutput("/out/video.mp4", Open("made.mp4", FileAccess.ReadWrite), outputLimit)], [], MemoryLimit: 0, temporaryLimit), _temporary);
    }

    public string Read(string name)
    {
        using var file = new StreamReader(new FileStream(PathOf(name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return file.ReadToEnd();
    }

    public void Dispose()
    {
        _handles.ForEach(handle => handle.Dispose());
        Directory.Delete(_folder, recursive: true);
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    private long Open(string name, FileAccess access)
    {
        _handles.Add(File.OpenHandle(PathOf(name), access == FileAccess.Read ? FileMode.Open : FileMode.OpenOrCreate, access, FileShare.ReadWrite));
        return _handles[^1].DangerousGetHandle();
    }
}
