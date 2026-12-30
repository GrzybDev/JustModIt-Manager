using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Fonts.Inter;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Patching;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Host.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Host.Tests;

/// <summary>
/// Films with subtitles on their way from an author's folder to a player's game, made by the real FFmpeg module, whose file
/// <c>MANAGER_FFMPEG_MODULE</c> names; skips without one.
/// </summary>
[Collection(nameof(CustomStepTests))]
public sealed class FilmStepTests : IDisposable
{
    private static readonly CreatorOptions Options = CustomStepTests.App.CreatorOptions();

    private readonly string _folder = Directory.CreateTempSubdirectory("ExampleApp.Tests.").FullName;
    private readonly string _module = Environment.GetEnvironmentVariable("MANAGER_FFMPEG_MODULE") ?? "";
    private readonly IModuleRunner _runner = AgentPlatform.StepRunner(CustomStepTests.App.Identity, NullLoggerFactory.Instance)!;

    private Task<string> GetModuleAsync(string id, CancellationToken cancellationToken) => Task.FromResult(_module);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private InstalledGame AuthorsGame => new()
    {
        Key = new GameKey(StoreId.Gog, "1100000001"), Name = "Lantern Isle", InstallDirectory = Path.Combine(_folder, "game"), LibraryId = "library", BuildId = "5550001",
    };

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        CustomStepTests.DeleteSandbox();
    }

    [Fact]
    public async Task A_player_s_computer_makes_each_film_once_and_an_uninstall_brings_every_file_back()
    {
        Assert.SkipWhen(_module.Length == 0, "MANAGER_FFMPEG_MODULE does not name the FFmpeg module.");
        CustomStepTests.SkipWithoutRunner(_runner);
        (string, byte[])[] files = [.. (await MakeFilmsAsync()).Zip(["Movies/intro.mp4", "Movies/credits.mp4"], (film, path) => (path, film)), ("Data/lang.txt", "Welcome"u8.ToArray())];
        foreach (var (path, content) in files)
        {
            Write("game", path, content);
        }

        Write("author", "Data/lang.txt", "Witaj"u8);
        Write("author", "subs/intro_pl.srt", "1\n00:00:01,000 --> 00:00:11,000\nZażółć gęślą jaźń\n"u8);
        Write("author", "subs/credits_pl.srt", "1\n00:00:02,000 --> 00:00:09,000\nDziękujemy za grę\n"u8);
        Write("author", "fonts/Inter-Regular.ttf", ReadInter());

        var site = new TestSite(AuthorsGame.Key, _module);
        var players = new CountingRunner(_runner);
        await using var agent = await ComposedAgent.CreateAsync(CustomStepTests.App, (services, options) =>
        {
            site.Connect(services, options);
            services.AddSingleton<IModuleRunner>(players);
        });
        var game = await agent.AddGameAsync(files);
        var before = Snapshot(game);

        site.Publish(await BuildAsync("1.0"));
        var record = await RunAsync(new InstallJobRequest(game.Key, game.Name, site.Project));
        var first = Snapshot(game);
        Changed(before, first).Should().Equal("Data/lang.txt", "Movies/credits.mp4", "Movies/intro.mp4");
        (await agent.Services.GetRequiredService<IInstallEngine>().VerifyAsync(record!.Id, null, Token)).IsIntact.Should().BeTrue();
        players.Jobs.Should().Equal(2);

        // As the store's check of the files does.
        await File.WriteAllBytesAsync(Path.Combine(game.InstallDirectory, "Movies", "intro.mp4"), files[0].Item2, Token);
        record = await RunAsync(new RepairJobRequest(record));
        Changed(first, Snapshot(game)).Should().BeEmpty();
        players.Jobs.Should().Equal([2], "a repair takes the films from the app's cache");

        Write("author", "subs/credits_pl.srt", "1\n00:00:02,000 --> 00:00:09,000\nDziękujemy za wspólną grę\n"u8);
        site.Publish(await BuildAsync("1.1"));
        record = await RunAsync(new UpdateJobRequest(record!));
        Changed(first, Snapshot(game)).Should().Equal("Movies/credits.mp4");
        players.Jobs.Should().Equal([2, 1], "only the changed film is made anew");

        await RunAsync(new UninstallJobRequest(record!));
        Snapshot(game).Should().Equal(before);
        site.Fetched.Should().Equal("release 1", "module", "release 2");

        async Task<InstallRecord?> RunAsync(JobRequest request)
        {
            var result = await agent.RunAsync(request);
            result.Failure.Should().BeNull();
            return result.Installed;
        }
    }

    // Shown a frame later than they are decoded, with a key frame right after a piece begins; in a format that cannot say when a frame
    // shows; and under a name that only the game gives its format.
    [Theory]
    [InlineData("late.mov", "-c:v libx264 -preset veryfast -bf 3 -g 23 -sc_threshold 0 -c:a pcm_s16le -use_editlist 0 -f mov")]
    [InlineData("counted.avi", "-c:v libx264 -preset veryfast -bf 0 -c:a pcm_s16le -f avi")]
    [InlineData("named.emov", "-c:v libvpx-vp9 -deadline realtime -cpu-used 7 -b:v 1M -c:a libopus -f webm")]
    public async Task Every_frame_of_a_film_that_is_hard_to_cut_shows_at_its_time(string film, string encoding)
    {
        Assert.SkipWhen(_module.Length == 0, "MANAGER_FFMPEG_MODULE does not name the FFmpeg module.");
        CustomStepTests.SkipWithoutRunner(_runner);
        var runs = new FilmRuns(_runner, GetModuleAsync, Path.Combine(_folder, "work"));
        var path = Path.Combine(AuthorsGame.InstallDirectory, film);
        Write("game", film, await AskAsync([], [.. FilmArguments.Common, "-filter_complex", "testsrc2=size=320x192:rate=30:duration=21[picture];sine=duration=21:sample_rate=48000:samples_per_frame=960[sound]", "-map", "[picture]", "-map", "[sound]", .. encoding.Split(' ')]));
        Write("author", "notes.txt", "none"u8);
        var facts = FilmFacts.Read((await runs.RunAsync([FilmFacts.RunFor(path)], Token))[0])!;
        var comparer = new FolderComparer(Options);
        var comparison = await comparer.CompareAsync(new ComparisonRequest(await comparer.ListGameAsync(AuthorsGame.InstallDirectory, [], [], Token), Path.Combine(_folder, "author"), []), null, Token);
        var project = new CreatorProject
        {
            Parts =
            [
                new ProjectPart
                {
                    Mode = CreatorMode.Advanced,
                    Steps = [new CustomStep { Items = [new StepItem { Files = new(new Dictionary<string, string> { ["in:video"] = film, ["out:video"] = film }.ToImmutableDictionary()), Runs = FilmArguments.Picture(facts, film, "eq=contrast=1.1") }] }],
                },
            ],
        };
        using var library = new ProjectLibrary(Path.Combine(_folder, "library"), TimeProvider.System);
        var results = new StepResults(Path.Combine(_folder, "steps"), TimeProvider.System);

        var made = (await new StepMaker(_runner, GetModuleAsync, results, library, Path.Combine(_folder, "work")).MakeAsync(Guid.Empty,
            CreatorPlanner.Plan(comparison, project, project.Parts[0], new ProjectVersion(new ProjectGame(AuthorsGame.Key, AuthorsGame.Name)), Options).Plan.Operations, null, Token)).Values.Single();

        var result = Path.Combine(_folder, "made" + Path.GetExtension(film));
        await using (var kept = results.OpenRead(made.Outputs["video"].Sha256))
        await using (var copy = File.Create(result))
        {
            await kept.CopyToAsync(copy, Token);
        }

        (await TimesAsync(path)).Should().HaveCount(630).And.Equal(await TimesAsync(result));

        // When each picture shows, as a player decodes the film.
        async Task<List<string>> TimesAsync(string file)
        {
            var input = "/in/video" + Path.GetExtension(file);
            return [.. Encoding.UTF8.GetString(await AskAsync([new(input, file)], ["-copyts", "-i", input, "-map", "0:v:0", "-f", "framemd5"]))
                .Split('\n').Where(line => line.StartsWith("0,", StringComparison.Ordinal)).Select(line => line.Split(',')[2])];
        }

        async Task<byte[]> AskAsync(ModuleInput[] inputs, string[] arguments)
        {
            var answer = (await runs.RunAsync([new FilmRun(inputs, [.. arguments, FilmRun.OutputPath])], Token))[0];
            return answer.Problem is null ? answer.Output : throw new InvalidOperationException(answer.Log);
        }
    }

    private static SortedDictionary<string, string> Snapshot(InstalledGame game) =>
        new(Directory.EnumerateFiles(game.InstallDirectory, "*", SearchOption.AllDirectories).ToDictionary(
            path => Path.GetRelativePath(game.InstallDirectory, path).Replace('\\', '/'), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))), StringComparer.Ordinal);

    // The game's files alone, without the app's copies of originals.
    private static IEnumerable<string> Changed(SortedDictionary<string, string> before, SortedDictionary<string, string> after) =>
        before.Where(file => !file.Key.StartsWith(Options.HiddenFolderName, StringComparison.Ordinal) && after.GetValueOrDefault(file.Key) != file.Value).Select(file => file.Key);

    // The font the window shows, which Avalonia packs into its library after an index of paths, places and sizes.
    private static byte[] ReadInter()
    {
        using var packed = new BinaryReader(typeof(InterFontCollection).Assembly.GetManifestResourceStream("!AvaloniaResources")!);
        var files = sizeof(int) + packed.ReadInt32();
        packed.ReadInt32();
        for (var left = packed.ReadInt32(); left > 0; left--)
        {
            var (path, place, size) = (packed.ReadString(), packed.ReadInt32(), packed.ReadInt32());
            if (path.EndsWith("/Inter-Regular.ttf", StringComparison.Ordinal))
            {
                packed.BaseStream.Position = files + place;
                return packed.ReadBytes(size);
            }
        }

        throw new InvalidOperationException("The font is not there.");
    }

    // Two films of 12 s at 29.97 frames a second with sound, which differ in size.
    private async Task<IEnumerable<byte[]>> MakeFilmsAsync()
    {
        var made = await new FilmRuns(_runner, GetModuleAsync, Path.Combine(_folder, "work")).RunAsync([.. Enumerable.Range(16, 2).Select(size => new FilmRun([],
        [
            .. FilmArguments.Common, "-filter_complex", $"testsrc2=size={20 * size}x{12 * size}:rate=30000/1001:duration=12[picture];sine=duration=12[sound]", "-map", "[picture]", "-map", "[sound]",
            "-c:v", "libx264", "-preset", "veryfast", "-c:a", "aac", "-f", "mp4", FilmRun.OutputPath,
        ]))], Token);
        return made.Select(film => film.Problem is null ? film.Output : throw new InvalidOperationException(film.Log));
    }

    // What the package creator does for an author, whose computer shares nothing with the player's.
    private async Task<string> BuildAsync(string version)
    {
        var work = Path.Combine(_folder, "work");
        var comparer = new FolderComparer(Options);
        var comparison = await comparer.CompareAsync(new ComparisonRequest(await comparer.ListGameAsync(AuthorsGame.InstallDirectory, [], [], Token), Path.Combine(_folder, "author"), []), null, Token);
        var matched = FilmMatch.Of(comparison, FilmMatch.SubtitleExtensions).Films;
        var runs = new FilmRuns(_runner, GetModuleAsync, work);
        var facts = await runs.RunAsync([.. matched.Select(film => FilmFacts.RunFor(Path.Combine(AuthorsGame.InstallDirectory, film.Film)))], Token);
        var filter = FilmArguments.Subtitles("Inter");
        var project = new CreatorProject
        {
            Metadata = new PackageMetadata { Title = "Lantern Isle", Version = version, Authors = ["Paper Moth"] },
            Parts =
            [
                new ProjectPart
                {
                    Mode = CreatorMode.Advanced,
                    Steps =
                    [
                        new PatchFileStep("Data/lang.txt", "Data/lang.txt"),
                        new CustomStep
                        {
                            Title = "Films with subtitles",
                            Items = [.. matched.Zip(facts, (film, told) => new StepItem
                            {
                                Files = new(new Dictionary<string, string>
                                {
                                    ["in:video"] = film.Film, ["pkg:subtitles"] = film.File, ["pkg:fonts"] = FilmMatch.FontsFolder(comparison)!, ["out:video"] = film.Film,
                                }.ToImmutableDictionary()),
                                Runs = FilmArguments.Picture(FilmFacts.Read(told)!, film.Film, filter),
                            })],
                        },
                    ],
                },
            ],
        };
        var plan = CreatorPlanner.Plan(comparison, project, project.Parts[0], new ProjectVersion(new ProjectGame(AuthorsGame.Key, AuthorsGame.Name)), Options).Plan;
        plan.Findings.Should().BeEmpty();
        var checks = await runs.RunAsync([.. plan.Operations.Select(operation => operation.Item).OfType<PlannedItem>().Select(film => SubtitleCheck.RunFor(film, filter, 12))], Token);
        checks.Select(SubtitleCheck.Read).Should().HaveCount(2).And.OnlyContain(check => check.IsSubtitles && check.IsReadable && check.MissingFonts.Count == 0 && check.MissingLetters.Count == 0);
        using var library = new ProjectLibrary(Path.Combine(_folder, "library"), TimeProvider.System);
        var maker = new StepMaker(_runner, GetModuleAsync, new StepResults(Path.Combine(_folder, "steps"), TimeProvider.System), library, work);
        return (await new ProjectBuilder(new XDelta3Patcher(), Options, library, maker: maker).BuildAsync(new ProjectBuildRequest
        {
            ProjectId = Guid.Empty,
            OutputFolder = Path.Combine(_folder, "packages"),
            Parts = [("", [new BuildVersion(AuthorsGame, plan)])],
            PackageName = (_, _) => $"Lantern Isle v{version}",
            FallbackName = "package",
            ReplaceFiles = _ => Task.FromResult(false),
        }, null, Token)).Single().Package.Path;
    }

    private void Write(string folder, string path, ReadOnlySpan<byte> content)
    {
        var file = Path.Combine(_folder, folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
    }

    /// <summary>Counts the jobs of each call.</summary>
    private sealed class CountingRunner(IModuleRunner runner) : IModuleRunner
    {
        public List<int> Jobs { get; } = [];

        public bool IsAvailable => runner.IsAvailable;

        public Task RunAsync(ModuleWork work, IProgress<ModuleProgress>? progress, Func<int, ModuleOutcome, Task> finished, CancellationToken cancellationToken)
        {
            Jobs.Add(work.Jobs.Count);
            return runner.RunAsync(work, progress, finished, cancellationToken);
        }

        public Task<ModuleInfo> InspectAsync(string path, CancellationToken cancellationToken) => runner.InspectAsync(path, cancellationToken);
    }
}
