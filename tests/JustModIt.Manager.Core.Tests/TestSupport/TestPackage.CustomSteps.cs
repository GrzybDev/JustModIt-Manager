using System.Text;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Tests.TestSupport;

/// <summary>The custom steps of a package, run by <see cref="FakeModuleRunner"/>.</summary>
internal sealed partial class TestPackage
{
    /// <summary>What an app that runs custom steps supports.</summary>
    public static readonly IReadOnlySet<string> SupportedWithSteps = PackageCapabilities.Supported
        .Union([PackageCapabilities.ForOperation(PackageCapabilities.Custom), PackageCapabilities.WasiSandbox]).ToHashSet();

    /// <summary>
    /// Makes a file of the game on the player's computer: what a game file held, followed by a text of the package.
    /// </summary>
    /// <param name="path">The game-relative file the step reads.</param>
    /// <param name="original">What the file holds for the step to run.</param>
    /// <param name="added">The text the package carries.</param>
    /// <param name="output">Where the result goes; null for in place of the file.</param>
    /// <param name="result">What the package says the result is; null for what the step makes.</param>
    public TestPackage Make(string path, string original, string added, string? output = null, string? result = null) => Make(
        [new ModuleRun("join", ["{in:film}", "{pkg:added}", "{out:film}"])], [(path, original)], added, output ?? path, result ?? original + added);

    /// <summary>Makes a file of the game on the player's computer from several of its files.</summary>
    /// <param name="runs">What the step runs, its inputs being <c>film</c>, <c>film-2</c> and so on and its text <c>added</c>.</param>
    /// <param name="inputs">The game-relative files the step reads and what they hold for it to run.</param>
    /// <param name="added">The text the package carries.</param>
    /// <param name="output">The game-relative file the result goes to.</param>
    /// <param name="result">What the package says the result is.</param>
    public TestPackage Make(IReadOnlyList<ModuleRun> runs, IReadOnlyList<(string Path, string Original)> inputs, string added, string output,
        string result)
    {
        if (_modules.Count == 0)
        {
            Module("join", FakeModuleRunner.Module);
        }

        var payload = $"{PackageLayout.FilesFolder}steps/{_operations.Count}.txt";
        var names = inputs.Select((_, index) => index == 0 ? "film" : $"film-{index + 1}").ToList();
        return Entry(payload, added).Operation(new CustomOperation
        {
            Title = "Films with subtitles",
            Inputs = names.Zip(inputs).ToDictionary(input => input.First, input => input.Second.Path),
            Payloads = new Dictionary<string, string> { ["added"] = payload },
            Outputs = new Dictionary<string, string> { ["film"] = output },
            Runs = runs,
            Results =
            [
                new CustomResult(names.Zip(inputs).ToDictionary(input => input.First, input => ContentOf(input.Second.Original)),
                    new Dictionary<string, FileContent> { ["film"] = ContentOf(result) }, new StepMeasure(10, 1 << 20, 0)),
            ],
        });
    }

    /// <summary>Names the modules as the app's own instead of carrying them.</summary>
    /// <param name="sha256">The hash the app knows them by.</param>
    public TestPackage AppModules(string sha256)
    {
        List<PackageModule> known = [.. _modules.Select(module => new PackageModule(module.Id, sha256))];
        _entries.RemoveAll(entry => _modules.Exists(module => module.Source == entry.Name));
        _modules.Clear();
        _modules.AddRange(known);
        return this;
    }

    /// <summary>Changes the last custom step.</summary>
    /// <param name="change">Gives the changed step.</param>
    public TestPackage Change(Func<CustomOperation, CustomOperation> change)
    {
        _operations[^1] = change((CustomOperation)_operations[^1]);
        return this;
    }

    /// <summary>What a manifest says of a text's bytes.</summary>
    /// <param name="text">The text.</param>
    public static FileContent ContentOf(string text) => new(Encoding.UTF8.GetByteCount(text), Sha256(Encoding.UTF8.GetBytes(text)));
}
