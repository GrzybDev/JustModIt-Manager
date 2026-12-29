using System.Collections.Immutable;
using System.Security.Cryptography;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Tests.TestSupport;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Creator.Steps;

namespace JustModIt.Manager.Creator.Tests.TestSupport;

/// <summary>A game with two films in two stores, an author's subtitles, font and module, and what makes the films of them.</summary>
internal sealed class StepWorkshop : IDisposable
{
    /// <summary>The hash the app knows its FFmpeg by.</summary>
    public const string Ffmpeg = "2f27c020ef22a1368b5d6609ae6db32bb7da54ca805f5dd8c4d32d84881960e3";

    public StepWorkshop()
    {
        Library = new ProjectLibrary(Path.Combine(Steam.Root, "library"), TimeProvider.System);
        Results = new StepResults(Path.Combine(Steam.Root, "steps"), TimeProvider.System);
        foreach (var workspace in new[] { Steam, Gog })
        {
            workspace.Game("Data/intro.mp4", "INTRO");
            workspace.Game("Data/ending.mp4", "ENDING");
        }

        Steam.Author("subs/intro.srt", "[intro's subtitles]");
        Steam.Author("subs/ending.srt", "[ending's subtitles]");
        Steam.Author("fonts/Ember.ttf", "(font)");
        Steam.Author("tools/baker.wasm", FakeModuleRunner.Module);
        Steam.Author("ffmpeg.wasm", FakeModuleRunner.Module);
    }

    /// <summary>Steam's copy of the game, with the author's folder.</summary>
    public Workspace Steam { get; } = new();

    /// <summary>GOG's copy of the game.</summary>
    public Workspace Gog { get; } = new();

    public FakeModuleRunner Runner { get; } = new() { OnRun = FakeFfmpeg.Write };

    public ProjectLibrary Library { get; }

    public StepResults Results { get; }

    /// <summary>Where running steps work.</summary>
    public string Work => Path.Combine(Steam.Root, "work");

    /// <summary>The file each job made, by its path in the sandbox.</summary>
    public IEnumerable<string> Made => Runner.Works.SelectMany(work => work.Jobs).Select(job => job.Outputs[0].ModulePath);

    /// <summary>A film cut into two pieces, its subtitles named after it.</summary>
    /// <param name="name">The film's name.</param>
    public static StepItem Film(string name) => Item(
        [
            new StepRun("ffmpeg", ["{in:video}", "{pkg:subtitles}", "{pkg:fonts}/Ember.ttf", "{segment:index}", "{tmp}/{segment:index}.mp4"], new StepSegments(2, 10)),
            new StepRun("ffmpeg", ["{pkg:parts}", "{out:video}"]),
        ],
        ("in:video", $"Data/{name}.mp4"), ("pkg:subtitles", $"subs/{name}.srt"), ("pkg:fonts", "fonts"), ("out:video", $"Data/{name}.mp4"));

    public static StepItem Item(StepRun[] runs, params (string Variable, string Path)[] files) => new()
    {
        Files = new(files.ToImmutableDictionary(file => file.Variable, file => file.Path)), Runs = [.. runs],
    };

    /// <summary>An advanced project whose own module has its licence and source.</summary>
    /// <param name="steps">Its steps.</param>
    public static CreatorProject Project(params ProjectStep[] steps) =>
        Workspace.Project(new ProjectPart { Mode = CreatorMode.Advanced, Steps = [.. steps] })
            .WithLibraryNotice(new LibraryNotice("tools/baker.wasm", "MIT", "https://code.example.com/baker", "Font Baker"));

    public static FileContent ContentOf(string text) => new(text.Length, Convert.ToHexStringLower(SHA256.HashData(Workspace.Text(text))));

    /// <summary>What makes the files.</summary>
    /// <param name="modules">Gives the file of one of the app's modules; null for the workshop's own.</param>
    public StepMaker Maker(Func<string, string>? modules = null) => new(Runner,
        (id, _) => Task.FromResult((modules ?? (_ => Steam.AuthorFile("ffmpeg.wasm")))(id)), Results, Library, Work);

    public void Dispose()
    {
        Library.Dispose();
        Steam.Dispose();
        Gog.Dispose();
    }
}
