using System.Text.RegularExpressions;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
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
        if (module.Imports.FirstOrDefault(import => !Wasi.Has(import)) is { } missing)
        {
            throw new ModuleRefusedException(ModuleProblem.MissingImport, missing.ToString());
        }

        return module.Exports.Any(export => export is FunctionExport { Name: StartName })
            && module.Exports.Any(export => export is MemoryExport { Name: Wasi.MemoryName })
                ? module
                : throw new ModuleRefusedException(ModuleProblem.Library, null);
    }

    /// <summary>Runs a module to its end, on a thread with a stack of <see cref="ThreadStackSize"/>.</summary>
    /// <param name="module">The module.</param>
    /// <param name="wasi">What it sees.</param>
    /// <param name="memoryLimit">The bytes of memory it may have.</param>
    /// <param name="memoryBytes">Receives the bytes of memory it had in the end.</param>
    /// <returns>Whether it ended well; the log tells why it did not.</returns>
    /// <exception cref="IOException">The disk is full.</exception>
    public bool Run(Module module, Wasi wasi, long memoryLimit, out long memoryBytes)
    {
        const int pageSize = 64 << 10;
        using var store = new Store(_engine);
        store.SetLimits(memorySize: memoryLimit, instances: 1, memories: 1);
        using var linker = new Linker(_engine);
        wasi.Define(linker);
        // A module that starts with more than it may have is not even made.
        memoryBytes = module.Exports.OfType<MemoryExport>().Sum(memory => memory.Minimum * pageSize);
        Memory? memory = null;
        try
        {
            var instance = linker.Instantiate(store, module);
            memory = instance.GetMemory(Wasi.MemoryName);
            instance.GetFunction(StartName)!.Invoke();
            return true;
        }
        catch (WasmtimeException exception)
        {
            if (exception.InnerException is IOException inner && IOErrors.IsDiskFull(inner))
            {
                throw inner;
            }

            if (wasi.ExitCode is null)
            {
                wasi.Log(exception.Message);
            }

            return wasi.ExitCode == 0;
        }
        finally
        {
            memoryBytes = memory?.GetLength() ?? memoryBytes;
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
