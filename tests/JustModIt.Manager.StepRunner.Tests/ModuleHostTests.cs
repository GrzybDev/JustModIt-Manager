using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.StepRunner.Tests.TestSupport;
using Wasmtime;

namespace JustModIt.Manager.StepRunner.Tests;

public sealed class ModuleHostTests : IDisposable
{
    private const string Start = """(func (export "_start"))""";
    private const string Memory = """(memory (export "memory") 1)""";

    private readonly ModuleHost _host = new();
    private readonly JobFiles _job = new();

    public void Dispose()
    {
        _host.Dispose();
        _job.Dispose();
    }

    [Theory]
    [InlineData(Start, null)]
    // The parts of WebAssembly that compilers use for speed, exceptions and tail calls.
    [InlineData("""(tag $e) (func (export "_start") (block $b (try_table (catch_all $b) (throw $e))) (return_call $x)) (func $x)""", null)]
    [InlineData("""(func (export "_start") (drop (i32x4.relaxed_trunc_f32x4_s (v128.const f32x4 1 2 3 4))))""", null)]
    [InlineData("""(func (export "_start") (unreachable))""", "wasm `unreachable` instruction executed")]
    [InlineData("""(func (export "_start") (drop (i32.load (i32.const 0x7fffffff))))""", "out of bounds memory access")]
    [InlineData("""(func $f (export "_start") (call $f))""", "call stack exhausted")]
    public void A_module_that_only_ends_ends_well_and_a_fault_in_one_is_told_and_harms_nothing_else(string text, string? fault)
    {
        List<string> lines = [];
        using var module = _host.Compile(Module.ConvertText($"(module {text} {Memory})"));
        using var wasi = new Wasi(_job.Create(), [], lines.Add);

        _host.Run(module, wasi, 1 << 20, out var memoryBytes).Should().Be(fault is null);

        lines.Where(line => fault is null || line.Contains(fault, StringComparison.Ordinal)).Should().HaveCount(fault is null ? 0 : 1);
        memoryBytes.Should().Be(1 << 16);
    }

    // Packages keep what these gave their authors, so none may ever change; processors differ in the first two by themselves.
    [Theory]
    [InlineData("a number that is none", "(f64.store (i32.const 64) (f64.div (f64.load (i32.const 0)) (f64.load (i32.const 0))))", 0x7FF8000000000000)]
    [InlineData("a number too large to round", "(v128.store (i32.const 64) (i32x4.relaxed_trunc_f32x4_s (v128.load (i32.const 16))))", 0x000000007FFFFFFF)]
    [InlineData("the program's name", "(drop (call $args_get (i32.const 128) (i32.const 64)))", 0x0000000070657473)]
    public void What_a_module_computes_and_what_it_is_called_are_the_same_on_every_computer(string what, string code, long bits)
    {
        using var module = _host.Compile(Module.ConvertText($$"""
            (module
              (import "wasi_snapshot_preview1" "args_get" (func $args_get (param i32 i32) (result i32)))
              (import "wasi_snapshot_preview1" "proc_exit" (func $proc_exit (param i32)))
              {{Memory}} (data (i32.const 16) "\00\00\80\7f\00\00\c0\7f")
              (func (export "_start") {{code}}
                (call $proc_exit (i64.ne (i64.load (i32.const 64)) (i64.const {{bits}})))))
            """));
        using var wasi = new Wasi(_job.Create(), [], _ => { });

        _host.Run(module, wasi, 1 << 20, out _).Should().BeTrue("{0} is as it was", what);
    }

    [Theory]
    [InlineData($"""(import "env" "log" (func)) {Start} {Memory}""", ModuleProblem.MissingImport, "env.log")]
    [InlineData($"""(import "wasi_unstable" "fd_close" (func (param i32) (result i32))) {Start} {Memory}""", ModuleProblem.MissingImport, "wasi_unstable.fd_close")]
    [InlineData($"""{Memory} (func (export "run"))""", ModuleProblem.Library, null)]
    [InlineData(Start, ModuleProblem.Library, null)]
    [InlineData($"""{Start} (memory (export "memory") 1 2 shared)""", ModuleProblem.Threads, null)]
    [InlineData($"""{Memory} (func (export "_start") (drop (i32.atomic.load (i32.const 0))))""", ModuleProblem.Threads, null)]
    [InlineData($"""{Start} (memory (export "memory") i64 1)""", ModuleProblem.MissingImport, "memory64")]
    [InlineData($"""{Start} {Memory} (memory 1)""", ModuleProblem.MissingImport, "multiple memories")]
    [InlineData($"""{Memory} (func (export "_start") (drop (i32.const 1)) (drop))""", ModuleProblem.NotModule, null)]
    public void A_module_the_sandbox_cannot_run_is_refused_with_what_it_needs(string text, ModuleProblem problem, string? detail)
    {
        var bytes = Module.ConvertText($"(module {text})");

        _host.Invoking(host => host.Compile(bytes)).Should().Throw<ModuleRefusedException>()
            .Which.Should().BeEquivalentTo(new { Problem = problem, Detail = detail });
    }
}
