using System.Text.RegularExpressions;
using JustModIt.Manager.Core.CustomSteps;
using Wasmtime;

namespace JustModIt.Manager.StepRunner;

/// <summary>
/// Compiles modules and runs them. Every setting that a result's bytes can depend on is named here, so a later Wasmtime
/// changes none by a new default.
/// </summary>
internal sealed partial class ModuleHost : IDisposable
{
    private const int ModuleStackSize = 1 << 20;

    /// <summary>The stack of a thread that runs a module.</summary>
    public const int ThreadStackSize = 4 * ModuleStackSize;

    private const string StartName = "_start";
    private const string MemoryName = "memory";

    private readonly Engine _engine = new(new Config()
        .WithSIMD(true).WithRelaxedSIMD(enable: true, deterministic: true)
        .WithBulkMemory(true).WithMultiValue(true).WithReferenceTypes(true).WithTailCalls(true).WithExceptions(true)
        .WithWasmThreads(false).WithMemory64(false).WithMultiMemory(false).WithFunctionReferences(false).WithGc(false)
        .WithWideArithmetic(false).WithBranchHinting(false).WithComponentModel(false)
        .WithCompilerStrategy(CompilerStrategy.Cranelift).WithOptimizationLevel(OptimizationLevel.Speed)
        .WithCraneliftNaNCanonicalization(true).WithMaximumStackSize(ModuleStackSize));

    /// <summary>Compiles a module.</summary>
    /// <param name="bytes">The <c>.wasm</c> file.</param>
    /// <exception cref="ModuleRefusedException">The sandbox cannot run it.</exception>
    /// <exception cref="WasmtimeException">The system does not let this process make code.</exception>
    public Module Compile(byte[] bytes)
    {
        if (Module.Validate(_engine, bytes) is { } error)
        {
            throw MissingFeature().Match(error) is not { Success: true, Groups: [_, var feature] }
                ? new ModuleRefusedException(ModuleProblem.NotModule, null)
                : feature.Value == "threads"
                    ? new ModuleRefusedException(ModuleProblem.Threads, null)
                    : new ModuleRefusedException(ModuleProblem.MissingImport, feature.Value);
        }

        var module = Module.FromBytes(_engine, "step", bytes);
        if (module.Imports is [var missing, ..])
        {
            throw new ModuleRefusedException(ModuleProblem.MissingImport, missing.ToString());
        }

        return module.Exports.Any(export => export is FunctionExport { Name: StartName })
            && module.Exports.Any(export => export is MemoryExport { Name: MemoryName })
                ? module
                : throw new ModuleRefusedException(ModuleProblem.Library, null);
    }

    /// <summary>Runs a module to its end, on a thread with a stack of <see cref="ThreadStackSize"/>.</summary>
    /// <param name="module">The module.</param>
    /// <param name="memoryLimit">The bytes of memory it may have.</param>
    /// <param name="log">Receives why it did not end well.</param>
    /// <returns>Whether it ended well.</returns>
    public bool Run(Module module, long memoryLimit, Action<string> log)
    {
        using var store = new Store(_engine);
        store.SetLimits(memorySize: memoryLimit, instances: 1, memories: 1);
        using var linker = new Linker(_engine);
        try
        {
            linker.Instantiate(store, module).GetFunction(StartName)!.Invoke();
            return true;
        }
        catch (WasmtimeException exception)
        {
            log(exception.Message);
            return false;
        }
    }

    public void Dispose() => _engine.Dispose();

    // What Wasmtime says of a module that uses a part of WebAssembly that is switched off above.
    [GeneratedRegex(@"^(.+?)(?: support is not enabled| must be enabled| not supported without|(?<=^multiple memories) \()")]
    private static partial Regex MissingFeature();
}

/// <summary>A module that the sandbox cannot run.</summary>
/// <param name="problem">Why not.</param>
/// <param name="detail">What it needs, for <see cref="ModuleProblem.MissingImport"/>.</param>
internal sealed class ModuleRefusedException(ModuleProblem problem, string? detail) : Exception($"{problem} {detail}")
{
    public ModuleProblem Problem => problem;

    public string? Detail => detail;
}
