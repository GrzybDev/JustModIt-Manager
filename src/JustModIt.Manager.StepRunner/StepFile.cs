using System.Text;
using JustModIt.Manager.Core.CustomSteps;
using Microsoft.Win32.SafeHandles;

namespace JustModIt.Manager.StepRunner;

/// <summary>A file as the module sees it, or a place for the bytes of one.</summary>
internal abstract class StepFile
{
    public abstract long Length { get; }

    public virtual bool IsReadOnly => false;

    /// <summary>Reads bytes, maybe fewer than asked for, and none only at the end.</summary>
    /// <param name="buffer">Receives the bytes.</param>
    /// <param name="offset">Where in the file they start.</param>
    public abstract int Read(Span<byte> buffer, long offset);

    /// <summary>Writes all the bytes or none.</summary>
    /// <param name="data">The bytes, at least one.</param>
    /// <param name="offset">Where in the file they go, which may lie past its end.</param>
    public abstract void Write(ReadOnlySpan<byte> data, long offset);

    /// <summary>Cuts the file or makes it longer with zeros.</summary>
    /// <param name="length">Its new length.</param>
    public abstract void SetLength(long length);

    /// <summary>Counts a descriptor that has the file open.</summary>
    public virtual void Open()
    {
    }

    /// <summary>Takes back an <see cref="Open"/>.</summary>
    public virtual void Close()
    {
    }

    /// <summary>Where a write ends.</summary>
    /// <param name="offset">Where it starts.</param>
    /// <param name="count">How many bytes it has.</param>
    protected static long EndOf(long offset, int count) =>
        offset <= long.MaxValue - count ? offset + count : throw new WasiException(Errno.FBig);
}

/// <summary>A game or package file, which the module may only read.</summary>
/// <param name="handle">The file.</param>
internal sealed class InputFile(SafeFileHandle handle) : StepFile
{
    // The parts of the file that were read. They only tell progress, so runs that read side by side need no lock.
    private readonly bool[] _read = new bool[1000];

    public override long Length { get; } = RandomAccess.GetLength(handle);

    public override bool IsReadOnly => true;

    /// <summary>How many of its bytes were read at least once, to a thousandth of the file.</summary>
    public long BytesRead => Length * _read.Count(part => part) / _read.Length;

    public override int Read(Span<byte> buffer, long offset)
    {
        var count = RandomAccess.Read(handle, buffer, offset);
        if (count > 0)
        {
            var (first, last) = (offset * _read.Length / Length, (offset + count - 1) * _read.Length / Length);
            Array.Fill(_read, true, (int)first, (int)(last - first) + 1);
        }

        return count;
    }

    public override void Write(ReadOnlySpan<byte> data, long offset) => throw new WasiException(Errno.BadF);

    public override void SetLength(long length) => throw new WasiException(Errno.Inval);
}

/// <summary>
/// A file that a module made, whose bytes lie in the app's file while its path is a declared output's. Whoever has it open goes
/// on with it wherever it is moved and after it was removed.
/// </summary>
/// <param name="blocks">Gives the room for its bytes elsewhere.</param>
/// <param name="output">The declared output it is made as; null for a file of the module's own.</param>
internal sealed class MadeFile(JobBlocks blocks, OutputFile? output) : StepFile
{
    private readonly Lock _gate = new();
    private StepFile _place = (StepFile?)output ?? new OwnFile(blocks);
    private int _users;
    private bool _isRemoved;

    public override long Length => _place.Length;

    public override int Read(Span<byte> buffer, long offset)
    {
        lock (_gate)
        {
            return _place.Read(buffer, offset);
        }
    }

    public override void Write(ReadOnlySpan<byte> data, long offset)
    {
        lock (_gate)
        {
            _place.Write(data, offset);
        }
    }

    public override void SetLength(long length)
    {
        lock (_gate)
        {
            _place.SetLength(length);
        }
    }

    public override void Open()
    {
        lock (_gate)
        {
            _users++;
        }
    }

    public override void Close()
    {
        lock (_gate)
        {
            _users--;
            FreeUnused();
        }
    }

    /// <summary>Follows the file to another path.</summary>
    /// <param name="output">The declared output there; null for any other path.</param>
    public void MoveTo(OutputFile? output)
    {
        lock (_gate)
        {
            if (output is null && _place is OwnFile)
            {
                return;
            }

            StepFile place = (StepFile?)output ?? new OwnFile(blocks);
            var buffer = new byte[TemporaryFile.BlockSize];
            try
            {
                for (long at = 0; _place.Read(buffer, at) is > 0 and var count; at += count)
                {
                    place.Write(buffer.AsSpan(0, count), at);
                }
            }
            catch (WasiException)
            {
                place.SetLength(0);
                throw;
            }

            _place.SetLength(0);
            _place = place;
        }
    }

    /// <summary>Lets go of the bytes, or once nobody has the file open any more.</summary>
    public void Remove()
    {
        lock (_gate)
        {
            if (_users > 0)
            {
                // The next file at this path takes the declared output.
                MoveTo(null);
            }

            _isRemoved = true;
            FreeUnused();
        }
    }

    /// <summary>Gives back its room in the temporary file once the job is finished.</summary>
    public void GiveBack()
    {
        if (_place is OwnFile)
        {
            _place.SetLength(0);
        }
    }

    private void FreeUnused()
    {
        if (_isRemoved && _users == 0)
        {
            _place.SetLength(0);
        }
    }
}

/// <summary>The app's file for a declared output.</summary>
/// <param name="handle">The file, empty at first.</param>
/// <param name="limit">The most bytes it may have.</param>
internal sealed class OutputFile(SafeFileHandle handle, long limit) : StepFile
{
    private long _length;

    public override long Length => _length;

    /// <summary>Whether the module tried to write more than the limit allows.</summary>
    public bool IsTooLong { get; private set; }

    public override int Read(Span<byte> buffer, long offset) => RandomAccess.Read(handle, buffer, offset);

    public override void Write(ReadOnlySpan<byte> data, long offset)
    {
        var end = EndOf(offset, data.Length);
        Reserve(end);
        RandomAccess.Write(handle, data, offset);
        _length = Math.Max(_length, end);
    }

    public override void SetLength(long length)
    {
        Reserve(length);
        RandomAccess.SetLength(handle, length);
        _length = length;
    }

    private void Reserve(long length)
    {
        if (length > limit)
        {
            IsTooLong = true;
            throw new WasiException(Errno.FBig);
        }
    }
}

/// <summary>Room in the temporary file for one file of the module's own, which goes with the job.</summary>
/// <param name="blocks">Gives the room.</param>
internal sealed class OwnFile(JobBlocks blocks) : StepFile
{
    private static readonly byte[] Zeros = new byte[TemporaryFile.BlockSize];

    private readonly List<long> _blocks = [];
    private long _length;

    public override long Length => _length;

    public override int Read(Span<byte> buffer, long offset)
    {
        var (block, within) = Math.DivRem(offset, TemporaryFile.BlockSize);
        var count = (int)Math.Min(buffer.Length, Math.Min(_length - offset, TemporaryFile.BlockSize - within));
        return count <= 0 ? 0 : RandomAccess.Read(blocks.Handle, buffer[..count], _blocks[(int)block] + within);
    }

    public override void Write(ReadOnlySpan<byte> data, long offset)
    {
        var length = Math.Max(_length, EndOf(offset, data.Length));
        Reserve(length);
        FillGap(offset);
        Put(data, offset);
        _length = length;
    }

    public override void SetLength(long length)
    {
        Reserve(length);
        FillGap(length);
        _length = length;
    }

    // Blocks come with an earlier file's bytes, which depend on what ran beside this module, so no gap may show them.
    private void FillGap(long end)
    {
        for (var at = _length; at < end;)
        {
            var count = (int)Math.Min(end - at, Zeros.Length);
            Put(Zeros.AsSpan(0, count), at);
            at += count;
        }
    }

    private void Put(ReadOnlySpan<byte> data, long offset)
    {
        while (!data.IsEmpty)
        {
            var (block, within) = Math.DivRem(offset, TemporaryFile.BlockSize);
            var part = data[..(int)Math.Min(data.Length, TemporaryFile.BlockSize - within)];
            RandomAccess.Write(blocks.Handle, part, _blocks[(int)block] + within);
            data = data[part.Length..];
            offset += part.Length;
        }
    }

    private void Reserve(long length)
    {
        var count = length == 0 ? 0 : ((length - 1) / TemporaryFile.BlockSize) + 1;
        if (count > _blocks.Count)
        {
            _blocks.AddRange(blocks.Take(count - _blocks.Count));
        }
        else if (count < _blocks.Count)
        {
            blocks.Return(_blocks[(int)count..]);
            _blocks.RemoveRange((int)count, _blocks.Count - (int)count);
        }
    }
}

/// <summary>What the module writes to its two outputs, line by line.</summary>
/// <param name="write">Receives each line.</param>
internal sealed class LogFile(Action<string> write) : StepFile
{
    private const int MaxLineLength = 4096;

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _line = new();

    public override long Length => 0;

    public override int Read(Span<byte> buffer, long offset) => 0;

    public override void Write(ReadOnlySpan<byte> data, long offset)
    {
        var characters = new char[Encoding.UTF8.GetMaxCharCount(data.Length)];
        foreach (var character in characters.AsSpan(0, _decoder.GetChars(data, characters, flush: false)))
        {
            if (character is '\n' or '\r')
            {
                Flush();
            }
            else if (_line.Length < MaxLineLength)
            {
                _line.Append(character);
            }
        }
    }

    public override void SetLength(long length) => throw new WasiException(Errno.Inval);

    /// <summary>Writes the last line, which no line break ended.</summary>
    public void Flush()
    {
        if (_line.Length > 0)
        {
            write(_line.ToString());
            _line.Clear();
        }
    }
}
