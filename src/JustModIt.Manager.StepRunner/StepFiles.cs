using System.Text;
using JustModIt.Manager.Core.CustomSteps;
using Microsoft.Win32.SafeHandles;

namespace JustModIt.Manager.StepRunner;

/// <summary>How a module opens a file, by WASI's numbers.</summary>
[Flags]
internal enum OpenFlags
{
    Create = 1,
    Folder = 2,
    New = 4,
    Empty = 8,
}

/// <summary>
/// The files of one job by their full paths, which its runs share: its inputs under <c>/in</c> and <c>/pkg</c>, its outputs
/// under <c>/out</c>, and what modules make themselves under <c>/out</c> and <c>/tmp</c>.
/// </summary>
internal sealed class StepFiles : IDisposable
{
    // A folder has no file.
    private readonly SortedDictionary<string, StepFile?> _entries = new(StringComparer.Ordinal)
    {
        [""] = null,
        ["/in"] = null,
        ["/out"] = null,
        ["/pkg"] = null,
        ["/tmp"] = null,
    };

    private readonly List<InputFile> _inputs = [];
    private readonly Dictionary<string, OutputFile> _outputs;
    private readonly JobBlocks _blocks;

    /// <summary>Lays out the files of a job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="temporary">Holds what its modules write beside their outputs.</param>
    public StepFiles(RunnerJob job, TemporaryFile temporary)
    {
        _blocks = new JobBlocks(temporary, job.TemporaryLimit);
        _outputs = job.Outputs.ToDictionary(output => output.Path, output => new OutputFile(HandleOf(output.Handle), output.Limit));
        foreach (var input in job.Inputs)
        {
            for (var folder = ParentOf(input.Path); folder.Length > 0; folder = ParentOf(folder))
            {
                _entries.TryAdd(folder, null);
            }

            _inputs.Add(new InputFile(HandleOf(input.Handle)));
            _entries.Add(input.Path, _inputs[^1]);
        }
    }

    /// <summary>The most bytes of the temporary file the job held.</summary>
    public long TemporaryBytes => _blocks.Peak;

    /// <summary>Whether a module tried to make an output longer than it may be.</summary>
    public bool IsOutputTooLong => _outputs.Values.Any(output => output.IsTooLong);

    /// <summary>How much of the inputs was read, over their size, from 0 to 1.</summary>
    public double ReadShare => (double)_inputs.Sum(input => input.BytesRead) / Math.Max(1, _inputs.Sum(input => input.Length));

    /// <summary>The number that tells a path's file apart, the same on every computer: the 64-bit FNV-1a of the path.</summary>
    /// <param name="path">The full path.</param>
    public static ulong NumberOf(string path) => Encoding.UTF8.GetBytes(path.Length == 0 ? "/" : path)
        .Aggregate(0xCBF29CE484222325, (hash, value) => unchecked((hash ^ value) * 0x100000001B3));

    /// <summary>The file at a path.</summary>
    /// <param name="path">The full path.</param>
    /// <returns>Null for a folder.</returns>
    public StepFile? Get(string path)
    {
        lock (_entries)
        {
            return _entries.TryGetValue(path, out var file) ? file : throw new WasiException(Errno.NoEnt);
        }
    }

    /// <summary>Opens a file, making it first where the flags say so, or a folder.</summary>
    /// <param name="path">The full path.</param>
    /// <param name="flags">What to do with a file that is or is not there.</param>
    /// <param name="writes">Whether the module wants to write it.</param>
    /// <returns>Null for a folder.</returns>
    public StepFile? Open(string path, OpenFlags flags, bool writes)
    {
        lock (_entries)
        {
            writes |= flags.HasFlag(OpenFlags.Empty);
            if (!_entries.TryGetValue(path, out var file))
            {
                file = flags.HasFlag(OpenFlags.Create) ? Create(path) : throw new WasiException(Errno.NoEnt);
            }
            else if (flags.HasFlag(OpenFlags.New))
            {
                throw new WasiException(Errno.Exist);
            }

            if (file is null ? writes : flags.HasFlag(OpenFlags.Folder))
            {
                throw new WasiException(file is null ? Errno.IsDir : Errno.NotDir);
            }

            if (writes && file!.IsReadOnly)
            {
                throw new WasiException(Errno.RoFs);
            }

            if (flags.HasFlag(OpenFlags.Empty))
            {
                file!.SetLength(0);
            }

            file?.Open();
            return file;
        }
    }

    /// <summary>Makes a folder.</summary>
    /// <param name="path">Its full path.</param>
    public void CreateFolder(string path)
    {
        lock (_entries)
        {
            if (_entries.ContainsKey(path))
            {
                throw new WasiException(Errno.Exist);
            }

            EnsureCanHold(path);
            _entries.Add(path, null);
        }
    }

    /// <summary>Removes a file, or an empty folder.</summary>
    /// <param name="path">The full path.</param>
    /// <param name="isFolder">Which of the two the module wants to remove.</param>
    public void Remove(string path, bool isFolder)
    {
        lock (_entries)
        {
            var file = Get(path);
            EnsureCanHold(path);
            if (isFolder != file is null)
            {
                throw new WasiException(isFolder ? Errno.NotDir : Errno.IsDir);
            }

            if (isFolder && ChildrenOf(path).Any())
            {
                throw new WasiException(Errno.NotEmpty);
            }

            (file as MadeFile)?.Remove();
            _entries.Remove(path);
        }
    }

    /// <summary>Renames a file, taking the place of one that is there.</summary>
    /// <param name="from">Its full path.</param>
    /// <param name="to">Its new full path.</param>
    public void Rename(string from, string to)
    {
        lock (_entries)
        {
            var file = Get(from) ?? throw new WasiException(Errno.NotSup);
            EnsureCanHold(from);
            EnsureCanHold(to);
            if (from == to)
            {
                return;
            }

            if (_entries.TryGetValue(to, out var target))
            {
                (target as MadeFile ?? throw new WasiException(Errno.IsDir)).Remove();
                _entries.Remove(to);
            }

            var made = (MadeFile)file;
            made.MoveTo(_outputs.GetValueOrDefault(to));
            _entries.Add(to, made);
            _entries.Remove(from);
        }
    }

    /// <summary>What a folder holds, in ordinal order of the names.</summary>
    /// <param name="path">The folder's full path.</param>
    public IReadOnlyList<(string Name, bool IsFolder)> List(string path)
    {
        lock (_entries)
        {
            return [.. ChildrenOf(path)];
        }
    }

    /// <summary>Gives back the room of every file the modules made themselves.</summary>
    public void Dispose()
    {
        foreach (var file in _entries.Values.OfType<MadeFile>())
        {
            file.GiveBack();
        }
    }

    private static SafeFileHandle HandleOf(long handle) => new((nint)handle, ownsHandle: false);

    private static string ParentOf(string path) => path[..path.LastIndexOf('/')];

    private IEnumerable<(string, bool)> ChildrenOf(string path) => _entries
        .Where(entry => entry.Key.Length > path.Length && ParentOf(entry.Key) == path)
        .Select(entry => (entry.Key[(path.Length + 1)..], entry.Value is null));

    private MadeFile Create(string path)
    {
        EnsureCanHold(path);
        var file = new MadeFile(_blocks, _outputs.GetValueOrDefault(path));
        _entries.Add(path, file);
        return file;
    }

    // Only the folders for results and temporary files take anything, and only in a folder that is there.
    private void EnsureCanHold(string path)
    {
        if (!path.StartsWith("/out/", StringComparison.Ordinal) && !path.StartsWith("/tmp/", StringComparison.Ordinal))
        {
            throw new WasiException(Errno.RoFs);
        }

        if (Get(ParentOf(path)) is not null)
        {
            throw new WasiException(Errno.NotDir);
        }
    }
}
