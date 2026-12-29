using System.Text;
using Wasmtime;

namespace JustModIt.Manager.StepRunner.Tests.TestSupport;

/// <summary>A module that passes on what the test calls, so a test can do to the sandbox whatever a module could.</summary>
internal sealed class Guest : IDisposable
{
    // Where in the module's memory a call's texts, its data and its results lie.
    private const int Text = 0x1000;
    private const int OtherText = 0x2000;
    private const int Data = 0x10000;
    private const int DataSize = 0x20000;
    private const int Vector = 0x100;
    private const int Result = 0x200;
    private const int Root = 3;

    private static readonly (string Name, string Parameters)[] Calls =
    [
        ("clock_time_get", "i32 i64 i32"),
        ("random_get", "i32 i32"),
        ("poll_oneoff", "i32 i32 i32 i32"),
        ("fd_close", "i32"),
        ("fd_filestat_get", "i32 i32"),
        ("fd_filestat_set_size", "i32 i64"),
        ("fd_pread", "i32 i32 i32 i64 i32"),
        ("fd_pwrite", "i32 i32 i32 i64 i32"),
        ("fd_readdir", "i32 i32 i32 i64 i32"),
        ("path_create_directory", "i32 i32 i32"),
        ("path_filestat_get", "i32 i32 i32 i32 i32"),
        ("path_link", "i32 i32 i32 i32 i32 i32 i32"),
        ("path_open", "i32 i32 i32 i32 i32 i64 i64 i32 i32"),
        ("path_remove_directory", "i32 i32 i32"),
        ("path_rename", "i32 i32 i32 i32 i32 i32"),
        ("path_symlink", "i32 i32 i32 i32 i32"),
        ("path_unlink_file", "i32 i32 i32"),
        ("sock_accept", "i32 i32 i32"),
    ];

    private static readonly byte[] Bytes = Module.ConvertText($"""
        (module
          {string.Join('\n', Calls.Select(call => $"""(import "wasi_snapshot_preview1" "{call.Name}" (func ${call.Name} (param {call.Parameters}) (result i32)))"""))}
          (memory (export "memory") 8)
          (func (export "_start"))
          {string.Join('\n', Calls.Select(call => $"""
              (func (export "{call.Name}") (param {call.Parameters}) (result i32)
                {string.Join(' ', call.Parameters.Split(' ').Select((_, index) => $"(local.get {index})"))} (call ${call.Name}))
              """))})
        """);

    private readonly Engine _engine = new();
    private readonly Module _module;
    private readonly Linker _linker;
    private readonly Store _store;
    private readonly Wasi _wasi;
    private readonly Instance _instance;
    private readonly Memory _memory;

    public Guest(StepFiles files)
    {
        _module = Module.FromBytes(_engine, "guest", Bytes);
        _linker = new Linker(_engine);
        _store = new Store(_engine);
        _wasi = new Wasi(files, [], _ => { });
        _wasi.Define(_linker);
        _instance = _linker.Instantiate(_store, _module);
        _memory = _instance.GetMemory(Wasi.MemoryName)!;
    }

    public void Dispose()
    {
        _wasi.Dispose();
        _store.Dispose();
        _linker.Dispose();
        _module.Dispose();
        _engine.Dispose();
    }

    public Errno Open(string path, OpenFlags flags, bool writes, out int file)
    {
        const long write = 1 << 6;
        var errno = Call("path_open", Root, 0, Text, Put(Text, path), (int)flags, writes ? write : 0, 0L, 0, Result);
        file = _memory.ReadInt32(Result);
        return errno;
    }

    /// <summary>Opens a file that has to open.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="flags">What to do with a file that is or is not there; without any the file is only read.</param>
    public int Open(string path, OpenFlags flags = 0)
    {
        Open(path, flags, writes: flags != 0, out var file).Should().Be(Errno.Success, "{0} opens", path);
        return file;
    }

    public Errno Close(int file) => Call("fd_close", file);

    public Errno Write(int file, string text, long offset = 0)
    {
        _memory.WriteInt32(Vector, Data);
        _memory.WriteInt32(Vector + 4, Put(Data, text));
        return Call("fd_pwrite", file, Vector, 1, offset, Result);
    }

    public byte[] Read(int file)
    {
        TryRead(file, offset: 0).Should().Be(Errno.Success);
        return _memory.GetSpan(Data, _memory.ReadInt32(Result)).ToArray();
    }

    public Errno TryRead(int file, long offset)
    {
        _memory.WriteInt32(Vector, Data);
        _memory.WriteInt32(Vector + 4, DataSize);
        return Call("fd_pread", file, Vector, 1, offset, Result);
    }

    public string ReadText(string path)
    {
        var file = Open(path);
        var text = Encoding.UTF8.GetString(Read(file));
        Close(file);
        return text;
    }

    public Errno SetLength(int file, long length) => Call("fd_filestat_set_size", file, length);

    /// <summary>What a path stands for: device, inode, type, links, size and three times, as WASI lays them out.</summary>
    /// <param name="path">The path.</param>
    public long[] Stat(string path)
    {
        Call("path_filestat_get", Root, 0, Text, Put(Text, path), Result).Should().Be(Errno.Success);
        return [.. Enumerable.Range(0, 8).Select(index => _memory.ReadInt64(Result + (index * 8)))];
    }

    public Errno CreateFolder(string path) => Call("path_create_directory", Root, Text, Put(Text, path));

    public Errno RemoveFolder(string path) => Call("path_remove_directory", Root, Text, Put(Text, path));

    public Errno Remove(string path) => Call("path_unlink_file", Root, Text, Put(Text, path));

    public Errno Rename(string from, string to) => Call("path_rename", Root, Text, Put(Text, from), Root, OtherText, Put(OtherText, to));

    public Errno Link(string from, string to) => Call("path_link", Root, 0, Text, Put(Text, from), Root, OtherText, Put(OtherText, to));

    public Errno SymbolicLink(string target, string path) => Call("path_symlink", Text, Put(Text, target), Root, OtherText, Put(OtherText, path));

    public Errno Accept() => Call("sock_accept", Root, 0, Result);

    public long Clock()
    {
        Call("clock_time_get", 0, 0L, Result);
        return _memory.ReadInt64(Result);
    }

    /// <summary>Waits on the module's clock.</summary>
    /// <param name="time">How long.</param>
    public void Wait(TimeSpan time)
    {
        _memory.GetSpan(Data, 48).Clear();
        _memory.WriteInt64(Data + 24, (long)time.TotalNanoseconds);
        Call("poll_oneoff", Data, Data + 48, 1, Result).Should().Be(Errno.Success);
    }

    public byte[] Random(int count)
    {
        Call("random_get", Data, count);
        return _memory.GetSpan(Data, count).ToArray();
    }

    /// <summary>The names in a folder, read a few at a time as modules do.</summary>
    /// <param name="path">The folder.</param>
    /// <param name="onName">Called with each name before the next ones are read.</param>
    public List<string> List(string path, Action<string>? onName = null)
    {
        const int size = 64;
        var folder = Open(path);
        List<string> names = [];
        while (true)
        {
            Call("fd_readdir", folder, Data, size, (long)names.Count, Result).Should().Be(Errno.Success);
            var entries = _memory.GetSpan(Data, _memory.ReadInt32(Result)).ToArray();
            if (entries.Length < 24)
            {
                return names;
            }

            // The last entry may be cut short, which asking for it again makes whole.
            for (var at = 0; at + 24 <= entries.Length && at + 24 + BitConverter.ToInt32(entries, at + 16) <= entries.Length;)
            {
                var length = BitConverter.ToInt32(entries, at + 16);
                names.Add(Encoding.UTF8.GetString(entries, at + 24, length));
                onName?.Invoke(names[^1]);
                at += 24 + length;
            }
        }
    }

    private int Put(int address, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        bytes.CopyTo(_memory.GetSpan(address, bytes.Length));
        return bytes.Length;
    }

    private Errno Call(string name, params ValueBox[] arguments) => (Errno)(int)_instance.GetFunction(name)!.Invoke(arguments)!;
}
