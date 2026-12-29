using Microsoft.Win32.SafeHandles;

namespace JustModIt.Manager.StepRunner;

/// <summary>The one file that holds whatever the modules of all jobs write beside their declared outputs, handed out in blocks.</summary>
/// <param name="handle">The file.</param>
internal sealed class TemporaryFile(SafeFileHandle handle)
{
    public const int BlockSize = 64 << 10;

    private readonly Stack<long> _free = [];
    private long _end;

    public SafeFileHandle Handle => handle;

    /// <summary>Gives a block, which may still hold what an earlier file left in it.</summary>
    /// <returns>Where in the file it starts.</returns>
    public long Take()
    {
        lock (_free)
        {
            if (_free.TryPop(out var block))
            {
                return block;
            }

            _end += BlockSize;
            return _end - BlockSize;
        }
    }

    /// <summary>Takes a block back.</summary>
    /// <param name="block">Where in the file it starts.</param>
    public void Return(long block)
    {
        lock (_free)
        {
            _free.Push(block);
        }
    }
}

/// <summary>The part of the temporary file that one job holds.</summary>
/// <param name="file">The temporary file.</param>
/// <param name="limit">The most bytes the job may hold.</param>
internal sealed class JobBlocks(TemporaryFile file, long limit)
{
    private readonly Lock _gate = new();
    private long _held;

    /// <summary>The most bytes the job held.</summary>
    public long Peak { get; private set; }

    public SafeFileHandle Handle => file.Handle;

    /// <summary>Takes blocks, all of them or none; see <see cref="TemporaryFile.Take"/>.</summary>
    /// <param name="count">How many.</param>
    /// <returns>Where in the temporary file each starts.</returns>
    /// <exception cref="WasiException">The job may not hold that many.</exception>
    public IReadOnlyList<long> Take(long count)
    {
        lock (_gate)
        {
            if (count > (limit - _held) / TemporaryFile.BlockSize)
            {
                throw new WasiException(Errno.NoSpc);
            }

            _held += count * TemporaryFile.BlockSize;
            Peak = Math.Max(Peak, _held);
        }

        return [.. Enumerable.Range(0, (int)count).Select(_ => file.Take())];
    }

    /// <summary>Takes blocks back.</summary>
    /// <param name="blocks">Where in the temporary file each starts.</param>
    public void Return(IReadOnlyList<long> blocks)
    {
        lock (_gate)
        {
            _held -= (long)blocks.Count * TemporaryFile.BlockSize;
        }

        foreach (var block in blocks)
        {
            file.Return(block);
        }
    }
}
