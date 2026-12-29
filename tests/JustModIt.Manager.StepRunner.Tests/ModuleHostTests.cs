using JustModIt.Manager.Core.CustomSteps;
using Wasmtime;

namespace JustModIt.Manager.StepRunner.Tests;

public sealed class ModuleHostTests : IDisposable
{
    private const string Start = """(func (export "_start"))""";
    private const string Memory = """(memory (export "memory") 1)""";

    private readonly ModuleHost _host = new();

    public void Dispose() => _host.Dispose();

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

        _host.Run(module, 1 << 20, lines.Add).Should().Be(fault is null);

        lines.Where(line => fault is null || line.Contains(fault, StringComparison.Ordinal)).Should().HaveCount(fault is null ? 0 : 1);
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
