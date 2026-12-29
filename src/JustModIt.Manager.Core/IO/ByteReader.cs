using System.Buffers.Binary;

namespace JustModIt.Manager.Core.IO;

/// <summary>
/// Reads another program's binary data in turn, taking every length it names only from the bytes left, so data cut short or
/// damaged throws no more than <see cref="InvalidDataException"/>.
/// </summary>
/// <param name="data">The bytes to read.</param>
internal ref struct ByteReader(ReadOnlySpan<byte> data)
{
    private const string CutShort = "The data is cut short.";

    private ReadOnlySpan<byte> _rest = data;

    public readonly bool IsAtEnd => _rest.IsEmpty;

    /// <summary>Takes the next bytes.</summary>
    /// <param name="length">How many.</param>
    public ReadOnlySpan<byte> Take(ulong length)
    {
        if (length > (ulong)_rest.Length)
        {
            throw new InvalidDataException(CutShort);
        }

        var taken = _rest[..(int)length];
        _rest = _rest[(int)length..];
        return taken;
    }

    /// <summary>Takes a text up to its terminating zero, which it passes over.</summary>
    public ReadOnlySpan<byte> TakeText()
    {
        var length = _rest.IndexOf((byte)0);
        return length >= 0 ? Take((ulong)length + 1)[..length] : throw new InvalidDataException(CutShort);
    }

    /// <summary>Reads four bytes, the lowest first.</summary>
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    /// <summary>Reads a number written in groups of seven bits, the lowest first, each byte but the last marked as followed.</summary>
    public ulong ReadVarInt()
    {
        var value = 0UL;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var next = Take(1)[0];
            value |= (ulong)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return value;
            }
        }

        throw new InvalidDataException("A number is longer than 64 bits.");
    }
}
