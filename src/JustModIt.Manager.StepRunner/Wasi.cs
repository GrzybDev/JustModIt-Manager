using System.Buffers.Binary;
using System.Text;
using Wasmtime;

namespace JustModIt.Manager.StepRunner;

/// <summary>The errors of WASI preview 1 that a module can meet here.</summary>
internal enum Errno
{
    Success = 0,
    BadF = 8,
    Exist = 20,
    FBig = 22,
    Inval = 28,
    IsDir = 31,
    NoEnt = 44,
    NoSpc = 51,
    NotDir = 54,
    NotEmpty = 55,
    NotSup = 58,
    RoFs = 69,
    SPipe = 70,
}

/// <summary>Ends a call with an error that the module gets as its result.</summary>
/// <param name="errno">The error.</param>
internal sealed class WasiException(Errno errno) : Exception(errno.ToString())
{
    public Errno Errno => errno;
}

/// <summary>
/// WASI preview 1 for one run: the job's files, a clock and random numbers that are the same in every run, and nothing else of
/// the computer. What it answers decides a result's bytes, so none of it may change while packages ask for
/// <c>sandbox:wasi@1</c>.
/// </summary>
internal sealed class Wasi : IDisposable
{
    /// <summary>The name under which a module gives away its memory, which the calls read and write.</summary>
    public const string MemoryName = "memory";

    private const string ModuleName = "wasi_snapshot_preview1";
    private const string ExitName = "proc_exit";
    private const ValueKind I = ValueKind.Int32;
    private const ValueKind L = ValueKind.Int64;

    private const byte StreamType = 2;
    private const byte FolderType = 3;
    private const byte FileType = 4;
    private const int RootNumber = 3;

    private static readonly Dictionary<string, (ValueKind[] Parameters, Call Call)> Calls = new()
    {
        ["args_sizes_get"] = ([I, I], (wasi, call) =>
        {
            call.Put(0, wasi._args.Length);
            call.Put(1, wasi._args.Sum(arg => arg.Length));
        }),
        ["args_get"] = ([I, I], (wasi, call) => wasi.GetArguments(call)),
        ["environ_sizes_get"] = ([I, I], (_, call) =>
        {
            call.Put(0, 0);
            call.Put(1, 0);
        }),
        ["environ_get"] = ([I, I], (_, _) => { }),
        ["clock_res_get"] = ([I, I], (_, call) => call.Put(1, 1000L)),
        // Every look moves the clock by a microsecond, so a module that waits for time to pass still ends.
        ["clock_time_get"] = ([I, L, I], (wasi, call) => call.Put(2, wasi._now += 1000)),
        ["random_get"] = ([I, I], (wasi, call) => wasi.FillRandom(call.Bytes(0, call.Int(1)))),
        ["poll_oneoff"] = ([I, I, I, I], (wasi, call) => wasi.Poll(call)),
        ["sched_yield"] = ([], (_, _) => { }),

        // The one folder a module is given to start from is the root, whose name is one character long.
        ["fd_prestat_get"] = ([I, I], (_, call) => call.Put(1, call.Int(0) == RootNumber ? 1L << 32 : throw new WasiException(Errno.BadF))),
        ["fd_prestat_dir_name"] = ([I, I, I], (_, call) => call.Bytes(1, 1)[0] = (byte)'/'),
        ["fd_fdstat_get"] = ([I, I], (wasi, call) => GetDescriptor(wasi.Find(call), call.Bytes(1, 24))),
        ["fd_fdstat_set_flags"] = ([I, I], (wasi, call) => wasi.Find(call).Appends = (call.Int(1) & 1) != 0),
        ["fd_fdstat_set_rights"] = ([I, L, L], (wasi, call) => wasi.Find(call)),
        ["fd_filestat_get"] = ([I, I], (wasi, call) => GetFile(wasi.Find(call).Path, wasi.Find(call).File, call.Bytes(1, 64))),
        ["fd_filestat_set_size"] = ([I, L], (wasi, call) => wasi.FindFile(call).SetLength(call.Place(1))),
        ["fd_filestat_set_times"] = ([I, L, L, I], (wasi, call) => wasi.Find(call)),
        ["fd_advise"] = ([I, L, L, I], (wasi, call) => wasi.Find(call)),
        ["fd_allocate"] = ([I, L, L], (_, _) => throw new WasiException(Errno.NotSup)),
        ["fd_sync"] = ([I], (wasi, call) => wasi.Find(call)),
        ["fd_datasync"] = ([I], (wasi, call) => wasi.Find(call)),
        ["fd_read"] = ([I, I, I, I], (wasi, call) => wasi.Read(call, null, 3)),
        ["fd_pread"] = ([I, I, I, L, I], (wasi, call) => wasi.Read(call, call.Place(3), 4)),
        ["fd_write"] = ([I, I, I, I], (wasi, call) => wasi.Write(call, null, 3)),
        ["fd_pwrite"] = ([I, I, I, L, I], (wasi, call) => wasi.Write(call, call.Place(3), 4)),
        ["fd_seek"] = ([I, L, I, I], (wasi, call) => wasi.Seek(call)),
        ["fd_tell"] = ([I, I], (wasi, call) => call.Put(1, wasi.Find(call).Offset)),
        ["fd_readdir"] = ([I, I, I, L, I], (wasi, call) => wasi.ReadFolder(call)),
        ["fd_renumber"] = ([I, I], (wasi, call) => wasi.Renumber(call)),
        ["fd_close"] = ([I], (wasi, call) => wasi.Close(call.Int(0))),

        ["path_open"] = ([I, I, I, I, I, L, L, I, I], (wasi, call) => wasi.Open(call)),
        ["path_filestat_get"] = ([I, I, I, I, I], (wasi, call) =>
        {
            var path = wasi.PathOf(call, 0, 2);
            GetFile(path, wasi._files.Get(path), call.Bytes(4, 64));
        }),
        ["path_filestat_set_times"] = ([I, I, I, I, L, L, I], (wasi, call) => wasi._files.Get(wasi.PathOf(call, 0, 2))),
        ["path_create_directory"] = ([I, I, I], (wasi, call) => wasi._files.CreateFolder(wasi.PathOf(call, 0, 1))),
        ["path_remove_directory"] = ([I, I, I], (wasi, call) => wasi._files.Remove(wasi.PathOf(call, 0, 1), isFolder: true)),
        ["path_unlink_file"] = ([I, I, I], (wasi, call) => wasi._files.Remove(wasi.PathOf(call, 0, 1), isFolder: false)),
        ["path_rename"] = ([I, I, I, I, I, I], (wasi, call) => wasi._files.Rename(wasi.PathOf(call, 0, 1), wasi.PathOf(call, 3, 4))),
        ["path_link"] = ([I, I, I, I, I, I, I], (_, _) => throw new WasiException(Errno.NotSup)),
        ["path_symlink"] = ([I, I, I, I, I], (_, _) => throw new WasiException(Errno.NotSup)),
        // There are no links, and this is what reading anything else as one gives.
        ["path_readlink"] = ([I, I, I, I, I, I], (wasi, call) =>
        {
            wasi._files.Get(wasi.PathOf(call, 0, 1));
            throw new WasiException(Errno.Inval);
        }),

        ["proc_raise"] = ([I], (_, _) => throw new WasiException(Errno.NotSup)),
        ["sock_accept"] = ([I, I, I], (_, _) => throw new WasiException(Errno.NotSup)),
        ["sock_recv"] = ([I, I, I, I, I, I], (_, _) => throw new WasiException(Errno.NotSup)),
        ["sock_send"] = ([I, I, I, I, I], (_, _) => throw new WasiException(Errno.NotSup)),
        ["sock_shutdown"] = ([I, I], (_, _) => throw new WasiException(Errno.NotSup)),
    };

    private readonly StepFiles _files;
    private readonly byte[][] _args;
    private readonly LogFile _log;
    private readonly Dictionary<int, Descriptor> _open;
    private long _now = 1_700_000_000_000_000_000;
    private ulong _random = 0x9E3779B97F4A7C15;

    /// <summary>Lays out what one run sees.</summary>
    /// <param name="files">The job's files.</param>
    /// <param name="args">The run's arguments, without a program name.</param>
    /// <param name="log">Receives each line the module writes to its two outputs.</param>
    public Wasi(StepFiles files, IReadOnlyList<string> args, Action<string> log)
    {
        _files = files;
        _args = [.. args.Prepend("step").Select(arg => Encoding.UTF8.GetBytes(arg + "\0"))];
        _log = new LogFile(log);
        _open = new Dictionary<int, Descriptor>
        {
            [0] = new("", _log),
            [1] = new("", _log),
            [2] = new("", _log),
            [RootNumber] = new("", null),
        };
    }

    private delegate void Call(Wasi wasi, Arguments call);

    /// <summary>The code the module ended itself with; null while it has not.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>Whether the sandbox has what a module imports.</summary>
    /// <param name="import">The import.</param>
    public static bool Has(Import import) =>
        import is FunctionImport { ModuleName: ModuleName, Name: var name } && (name == ExitName || Calls.ContainsKey(name));

    /// <summary>Offers the calls to a module.</summary>
    /// <param name="linker">Links the module's imports.</param>
    public void Define(Linker linker)
    {
        foreach (var (name, (parameters, call)) in Calls)
        {
            linker.DefineFunction(ModuleName, name, (caller, arguments, results) =>
            {
                var errno = Errno.Success;
                try
                {
                    call(this, new Arguments(caller.GetMemory(MemoryName)!, arguments));
                }
                catch (WasiException exception)
                {
                    errno = exception.Errno;
                }

                results[0] = (int)errno;
            }, parameters, [I]);
        }

        linker.DefineFunction(ModuleName, ExitName, (_, arguments, _) =>
        {
            ExitCode = arguments[0].AsInt32();
            // Nothing else leaves the module.
            throw new OperationCanceledException();
        }, [I], []);
    }

    /// <summary>Adds lines of the runner's own to the log.</summary>
    /// <param name="text">The lines.</param>
    public void Log(string text)
    {
        _log.Flush();
        _log.Write(Encoding.UTF8.GetBytes(text), 0);
        _log.Flush();
    }

    /// <summary>Closes what the module left open.</summary>
    public void Dispose()
    {
        _log.Flush();
        foreach (var descriptor in _open.Values)
        {
            descriptor.File?.Close();
        }
    }

    // The types of a descriptor tell a module what it can do with it; every right is there, since the files refuse by themselves.
    private static void GetDescriptor(Descriptor descriptor, Span<byte> result)
    {
        const ulong allRights = (1UL << 30) - 1;
        const ulong readAndWrite = (1UL << 1) | (1UL << 6);
        result.Clear();
        result[0] = TypeOf(descriptor.File);
        result[2] = descriptor.Appends ? (byte)1 : (byte)0;
        // Without the rights to seek and tell, the outputs count as a terminal, whose lines are written as they end.
        BinaryPrimitives.WriteUInt64LittleEndian(result[8..], descriptor.File is LogFile ? readAndWrite : allRights);
        BinaryPrimitives.WriteUInt64LittleEndian(result[16..], allRights);
    }

    // Times stay 0, so a module that writes a file's time into its result gives the same bytes everywhere.
    private static void GetFile(string path, StepFile? file, Span<byte> result)
    {
        result.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(result, 1);
        BinaryPrimitives.WriteUInt64LittleEndian(result[8..], file is LogFile ? 0 : StepFiles.NumberOf(path));
        result[16] = TypeOf(file);
        BinaryPrimitives.WriteUInt64LittleEndian(result[24..], 1);
        BinaryPrimitives.WriteInt64LittleEndian(result[32..], file?.Length ?? 0);
    }

    private static byte TypeOf(StepFile? file) => file switch
    {
        LogFile => StreamType,
        null => FolderType,
        _ => FileType,
    };

    private void GetArguments(Arguments call)
    {
        var (pointer, address) = (call.Address(0), call.Address(1));
        foreach (var arg in _args)
        {
            call.Memory.WriteInt32(pointer, (int)address);
            arg.CopyTo(call.Memory.GetSpan(address, arg.Length));
            pointer += sizeof(int);
            address += (uint)arg.Length;
        }
    }

    private void FillRandom(Span<byte> bytes)
    {
        foreach (ref var value in bytes)
        {
            _random ^= _random << 13;
            _random ^= _random >> 7;
            _random ^= _random << 17;
            value = (byte)_random;
        }
    }

    // Files are always ready, and a wait moves the clock to its end instead of taking any time.
    private void Poll(Arguments call)
    {
        const int wantedSize = 48;
        const int readySize = 32;
        const byte clock = 0;
        var count = call.Int(2);
        for (var index = 0; index < count; index++)
        {
            var wanted = call.Memory.GetSpan(call.Address(0) + ((long)index * wantedSize), wantedSize);
            var ready = call.Memory.GetSpan(call.Address(1) + ((long)index * readySize), readySize);
            ready.Clear();
            wanted[..8].CopyTo(ready);
            ready[10] = wanted[8];
            if (wanted[8] == clock)
            {
                var timeout = BinaryPrimitives.ReadInt64LittleEndian(wanted[24..]);
                var isAbsolute = (wanted[40] & 1) != 0;
                _now = Math.Max(_now, isAbsolute ? timeout : _now + timeout);
            }
        }

        call.Put(3, count);
    }

    private Descriptor Find(Arguments call) => Find(call.Int(0));

    private Descriptor Find(int number) => _open.GetValueOrDefault(number) ?? throw new WasiException(Errno.BadF);

    private StepFile FindFile(Arguments call) => Find(call).File ?? throw new WasiException(Errno.IsDir);

    // Paths are taken apart by their text alone, so ".." at the root stays there and nothing leads out.
    private string PathOf(Arguments call, int descriptor, int pointer)
    {
        var start = Find(call.Int(descriptor));
        if (start.File is not null)
        {
            throw new WasiException(Errno.NotDir);
        }

        var parts = new List<string>();
        foreach (var part in $"{start.Path}/{Encoding.UTF8.GetString(call.Bytes(pointer, call.Int(pointer + 1)))}".Split('/'))
        {
            if (part == "..")
            {
                parts.RemoveRange(Math.Max(0, parts.Count - 1), Math.Min(1, parts.Count));
            }
            else if (part is not ("" or "."))
            {
                parts.Add(part);
            }
        }

        return string.Concat(parts.Select(part => $"/{part}"));
    }

    private void Open(Arguments call)
    {
        const long writeRight = 1 << 6;
        var path = PathOf(call, 0, 2);
        var file = _files.Open(path, (OpenFlags)call.Int(4), writes: (call.Long(5) & writeRight) != 0);
        var number = RootNumber + 1;
        while (_open.ContainsKey(number))
        {
            number++;
        }

        _open[number] = new Descriptor(path, file) { Appends = (call.Int(7) & 1) != 0 };
        call.Put(8, number);
    }

    private void Close(int number)
    {
        Find(number).File?.Close();
        _open.Remove(number);
    }

    private void Renumber(Arguments call)
    {
        var (from, to) = (call.Int(0), call.Int(1));
        var descriptor = Find(from);
        if (from != to)
        {
            Close(to);
            _open.Remove(from);
            _open[to] = descriptor;
        }
    }

    private void Read(Arguments call, long? offset, int result)
    {
        var descriptor = Find(call);
        var file = FindFile(call);
        var start = offset ?? descriptor.Offset;
        long total = 0;
        for (var index = 0; index < call.Int(2); index++)
        {
            var buffer = call.Vector(1, index);
            int count;
            do
            {
                // Systems differ in what they say to a read far past the end.
                count = buffer.IsEmpty || start + total >= file.Length ? 0 : file.Read(buffer, start + total);
                buffer = buffer[count..];
                total += count;
            }
            while (count > 0);

            if (!buffer.IsEmpty)
            {
                break;
            }
        }

        if (offset is null)
        {
            descriptor.Offset += total;
        }

        call.Put(result, (int)total);
    }

    private void Write(Arguments call, long? offset, int result)
    {
        var descriptor = Find(call);
        var file = FindFile(call);
        var start = offset ?? (descriptor.Appends ? file.Length : descriptor.Offset);
        long total = 0;
        for (var index = 0; index < call.Int(2); index++)
        {
            var data = call.Vector(1, index);
            if (!data.IsEmpty)
            {
                file.Write(data, start + total);
                total += data.Length;
            }
        }

        if (offset is null)
        {
            descriptor.Offset = start + total;
        }

        call.Put(result, (int)total);
    }

    private void Seek(Arguments call)
    {
        var descriptor = Find(call);
        var file = FindFile(call);
        var target = file is LogFile
            ? throw new WasiException(Errno.SPipe)
            : call.Long(1) + call.Int(2) switch
            {
                0 => 0,
                1 => descriptor.Offset,
                _ => file.Length,
            };
        descriptor.Offset = target >= 0 ? target : throw new WasiException(Errno.Inval);
        call.Put(3, target);
    }

    private void ReadFolder(Arguments call)
    {
        const int headSize = 24;
        var descriptor = Find(call);
        if (descriptor.File is not null)
        {
            throw new WasiException(Errno.NotDir);
        }

        // A module may remove files while it goes through a folder, which must not make it miss any.
        var next = call.Long(3);
        if (next == 0 || descriptor.Listing is null)
        {
            descriptor.Listing = _files.List(descriptor.Path);
        }

        var left = call.Bytes(1, call.Int(2));
        foreach (var (name, isFolder) in descriptor.Listing.Skip((int)Math.Min(next, int.MaxValue)))
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            var entry = new byte[headSize + bytes.Length];
            BinaryPrimitives.WriteInt64LittleEndian(entry, ++next);
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(8), StepFiles.NumberOf($"{descriptor.Path}/{name}"));
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(16), bytes.Length);
            entry[20] = isFolder ? FolderType : FileType;
            bytes.CopyTo(entry, headSize);
            // An entry cut short tells the module to ask again with more room.
            var part = Math.Min(entry.Length, left.Length);
            entry.AsSpan(0, part).CopyTo(left);
            left = left[part..];
            if (left.IsEmpty)
            {
                break;
            }
        }

        call.Put(4, call.Int(2) - left.Length);
    }

    /// <summary>What a descriptor of the module stands for.</summary>
    /// <param name="path">The full path it was opened by.</param>
    /// <param name="file">The file; null for a folder.</param>
    private sealed class Descriptor(string path, StepFile? file)
    {
        public string Path => path;

        public StepFile? File => file;

        public long Offset { get; set; }

        public bool Appends { get; set; }

        public IReadOnlyList<(string Name, bool IsFolder)>? Listing { get; set; }
    }

    /// <summary>The arguments of one call, most of which are addresses in the module's memory.</summary>
    /// <param name="memory">The module's memory.</param>
    /// <param name="values">The arguments.</param>
    private readonly ref struct Arguments(Memory memory, ReadOnlySpan<ValueBox> values)
    {
        private readonly ReadOnlySpan<ValueBox> _values = values;

        public Memory Memory => memory;

        public int Int(int index) => _values[index].AsInt32();

        public long Long(int index) => _values[index].AsInt64();

        /// <summary>An argument that is a place in a file or a length, before whose start the bytes of other files may lie.</summary>
        /// <param name="index">The argument.</param>
        public long Place(int index) => Long(index) is >= 0 and var place ? place : throw new WasiException(Errno.Inval);

        public uint Address(int index) => (uint)Int(index);

        public Span<byte> Bytes(int index, int length) => memory.GetSpan(Address(index), length);

        /// <summary>One of the buffers in a list of them.</summary>
        /// <param name="index">The argument that holds the list's address.</param>
        /// <param name="number">The buffer's number in the list.</param>
        public Span<byte> Vector(int index, int number)
        {
            var vector = Address(index) + (8L * number);
            return memory.GetSpan((uint)memory.ReadInt32(vector), memory.ReadInt32(vector + 4));
        }

        public void Put(int index, int value) => memory.WriteInt32(Address(index), value);

        public void Put(int index, long value) => memory.WriteInt64(Address(index), value);
    }
}
