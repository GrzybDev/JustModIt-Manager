using System.Text.Json;
using System.Text.Json.Nodes;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Tests.TestSupport;

namespace JustModIt.Manager.Core.Tests.Packages;

public sealed class CustomOperationTests : IDisposable
{
    private const string Removed = "";
    private const string AppModuleHash = "1111111111111111111111111111111111111111111111111111111111111111";

    private static readonly GameKey Game = new(StoreId.Steam, "1000");
    private static readonly byte[] Module = "module"u8.ToArray();

    private static readonly FileContent Original = new(1000, new string('a', 64));
    private static readonly FileContent Film = new(2000, new string('B', 64));
    private static readonly FileContent List = new(30, new string('c', 64));

    private readonly TempDirectory _temp = new();

    private readonly PackageReader _reader = new()
    {
        Supported = PackageCapabilities.Supported.Union(
        [
            PackageCapabilities.ForOperation(PackageCapabilities.Custom), PackageCapabilities.WasiSandbox,
            PackageCapabilities.ForModule("film-tool", AppModuleHash),
        ]).ToHashSet(),
    };

    private string PackagePath => _temp.Combine("example.examplemod");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task A_folder_rule_moves_a_step_s_game_files_and_not_its_package_files()
    {
        Package().Targets(new PackageTarget(Game.Store, Game.StoreGameId, Folders: [new("Movies", "Content/Films"), new("files", "other")]))
            .WriteManifestPackage(PackagePath);

        await using var package = await _reader.OpenAsync(PackagePath, Game, null, Token);

        package.Steps.Should().ContainSingle().Which.Should().BeEquivalentTo(new RunModulesStep("Films with subtitles",
            [new StepFile("film", "Content/Films/intro.mp4", "/in/film.mp4")],
            [
                new StepPayload("/pkg/subtitles.ass", "files/subs/intro.ass", 4),
                new StepPayload("/pkg/fonts/Serif.ttf", "files/fonts/Serif.ttf", 5),
                new StepPayload("/pkg/fonts/more/Sans.ttf", "files/fonts/more/Sans.ttf", 4),
            ],
            [new StepFile("film", "Content/Films/intro.mp4", "/out/film.mp4"), new StepFile("list", "Content/Films/intro.txt", "/out/list.txt")],
            [new PackageModule("tool", TestPackage.Sha256(Module), "files/modules/tool.wasm", Module.Length, "tool")],
            Operation().Runs,
            [
                new CustomResult(Contents(("film", Original)), Contents(("film", Film with { Sha256 = new string('b', 64) }), ("list", List)),
                    new StepMeasure(12.5, 100, 50)),
            ],
            new Dictionary<string, string>
            {
                ["in:film"] = "/in/film.mp4",
                ["pkg:subtitles"] = "/pkg/subtitles.ass",
                ["pkg:fonts"] = "/pkg/fonts",
                ["out:film"] = "/out/film.mp4",
                ["out:list"] = "/out/list.txt",
            }));
    }

    [Fact]
    public async Task A_step_s_package_files_are_read_from_the_package_that_carries_them()
    {
        var first = new TestPackage().Copy("subs/intro.ass", "Base").WriteManifestPackage(_temp.Combine("base.examplemod"));
        Package().WriteManifestPackage(PackagePath);

        await using var composite = await CompositePackage.OpenAsync(_reader, [(first, false, null), (PackagePath, true, null)], Game, Token);

        var step = composite.Steps.OfType<RunModulesStep>().Single();
        (await ReadAsync(composite, step.Payloads[0].Entry)).Should().Be("Subs");
        (await ReadAsync(composite, step.Modules[0].Source!)).Should().Be("module");
    }

    [Fact]
    public async Task A_step_for_another_store_is_checked_but_does_not_run()
    {
        Package().Only(StoreId.Gog).Delete("old.txt").WriteManifestPackage(PackagePath);
        var broken = _temp.Combine("broken.examplemod");
        Package(Operation() with { Runs = [] }).Only(StoreId.Gog).Delete("old.txt").WriteManifestPackage(broken);

        await using var package = await _reader.OpenAsync(PackagePath, Game, null, Token);
        var open = () => _reader.OpenAsync(broken, Game, null, Token);

        package.Steps.Should().Equal(new DeleteStep("old.txt"));
        (await open.Should().ThrowAsync<InvalidPackageException>()).Which.Error.Should().Be(PackageError.InvalidManifest);
    }

    [Theory]
    [InlineData("film-tool", "0000000000000000000000000000000000000000000000000000000000000000", "module:film-tool")]
    [InlineData("other-tool", AppModuleHash, "module:other-tool")]
    [InlineData("film-tool", AppModuleHash, null)]
    public async Task A_module_the_app_does_not_know_needs_a_newer_app(string id, string sha256, string? missing)
    {
        WriteChanged("modules/0", $$"""{ "id": "{{id}}", "sha256": "{{sha256}}" }""",
            "operations/0/runs", $$"""[ { "module": "{{id}}", "args": [] } ]""");

        var refusal = await RefusalAsync();

        refusal?.Error.Should().Be(PackageError.UnsupportedCapability);
        refusal?.Detail.Should().Be(missing);
        (refusal is null).Should().Be(missing is null);
    }

    public static TheoryData<string, string, PackageError?> MistakesAndLimits => new()
    {
        { "modules", "{}", PackageError.InvalidManifest },
        { "requires", """[ "op:custom" ]""", PackageError.InvalidManifest },
        { "requires", """[ "op:custom", "sandbox:wasi@2" ]""", PackageError.UnsupportedCapability },
        { "modules/0", "null", PackageError.InvalidManifest },
        { "modules/0/id", "\"Tool\"", PackageError.InvalidManifest },
        { "modules/0/id", $"\"{new string('t', 33)}\"", PackageError.InvalidManifest },
        { "modules/1", $$"""{ "id": "tool", "sha256": "{{AppModuleHash}}" }""", PackageError.InvalidManifest },
        { "modules/0/sha256", "\"abc\"", PackageError.InvalidManifest },
        { "modules/0/source", "\"tool.wasm\"", PackageError.InvalidPath },
        { "modules/0/source", "\"files/modules/gone.wasm\"", PackageError.MissingPayload },
        { "modules/0/size", "5", PackageError.PayloadMismatch },
        { "modules/0/size", Removed, PackageError.PayloadMismatch },
        { "modules/0/notice", "\"Another\"", PackageError.InvalidManifest },
        { "modules/0/notice", Removed, PackageError.InvalidManifest },
        { "operations/0/title", Text(CustomOperation.MaxTitleLength), null },
        { "operations/0/title", Text(CustomOperation.MaxTitleLength + 1), PackageError.InvalidManifest },
        { "operations/0/inputs", Removed, PackageError.InvalidManifest },
        { "operations/0/inputs/film", "null", PackageError.InvalidManifest },
        { "operations/0/inputs/film", "\"../intro.mp4\"", PackageError.InvalidPath },
        { "operations/0/inputs/film", "\"Tool/List.dat\"", PackageError.InvalidManifest },
        { "operations/0/payloads/a.b", "\"files/subs/intro.ass\"", PackageError.InvalidManifest },
        { "operations/0/payloads/subtitles", "\"patches/intro.ass\"", PackageError.InvalidPath },
        { "operations/0/payloads/subtitles", "\"files/subs/gone.ass\"", PackageError.MissingPayload },
        { "operations/0/payloads/fonts", "\"files/gone/\"", PackageError.MissingPayload },
        { "operations/0/payloads/fonts", "\"files/../fonts/\"", PackageError.InvalidPath },
        { "operations/0/payloads", Names(62, "files/subs/intro.ass"), PackageError.InvalidManifest },
        { "operations/0/payloads", Names(42, "files/many/"), PackageError.InvalidManifest },
        { "operations/0/outputs", "{}", PackageError.InvalidManifest },
        { "operations/0/outputs/list", "\"C:/intro.txt\"", PackageError.InvalidPath },
        { "operations/0/outputs/list", "\"movies/INTRO.mp4\"", PackageError.InvalidManifest },
        { "operations/0/outputs/list", "\"tool/list.dat\"", null },
        { "operations/0/outputs/list", "\"Movies/Player.EXE\"", PackageError.InvalidPath },
        { "operations/0/outputs/list", "\"Movies/libplayer.so.1.2\"", PackageError.InvalidPath },
        { "targets/0/folders", """[ { "package": "Movies/intro.txt", "game": "Movies/player.exe" } ]""", PackageError.InvalidPath },
        { "operations/0/runs", "[]", PackageError.InvalidManifest },
        { "operations/0/runs", Runs(CustomOperation.MaxRuns), null },
        { "operations/0/runs", Runs(CustomOperation.MaxRuns + 1), PackageError.InvalidManifest },
        { "operations/0/runs/1/module", "\"other\"", PackageError.InvalidManifest },
        { "operations/0/runs/0/segments/count", "0", PackageError.InvalidManifest },
        { "operations/0/runs/0/segments/count", "10000", null },
        { "operations/0/runs/0/segments/count", "10001", PackageError.InvalidManifest },
        { "operations/0/runs/0/segments/length", "0", PackageError.InvalidManifest },
        { "operations/0/runs/0/segments/length", "10.0015", PackageError.InvalidManifest },
        { "operations/0/runs/0/segments/length", "1000000", null },
        { "operations/0/runs/0/segments/length", "1000000.001", PackageError.InvalidManifest },
        { "operations/0/runs/0/args", Args(ModuleRun.MaxArgs + 1, 1), PackageError.InvalidManifest },
        { "operations/0/runs/0/args", Args(1, ModuleRun.MaxArgLength + 1), PackageError.InvalidManifest },
        { "operations/0/runs/1/args", Args(ModuleRun.MaxArgs, ModuleRun.MaxArgLength), null },
        { "operations/0/runs/0/args", "[ null ]", PackageError.InvalidManifest },
        // Ten thousand pieces, whose arguments get longer as their variables are filled in.
        { "operations/0/runs/0", Pieces(string.Concat(Enumerable.Repeat("{in:film}", 17))), null },
        { "operations/0/runs/0", Pieces(string.Concat(Enumerable.Repeat("{in:film}", 18))), PackageError.InvalidManifest },
        { "operations/0/runs/0", Pieces(string.Concat(Enumerable.Repeat("{segment:end}", 14))), PackageError.InvalidManifest },
        { "operations/0/runs/1/args/0", "\"{in:movie}\"", PackageError.InvalidManifest },
        { "operations/0/runs/1/args/0", "\"{pkg:film}\"", PackageError.InvalidManifest },
        { "operations/0/runs/1/args/0", "\"{out:movie}\"", PackageError.InvalidManifest },
        { "operations/0/runs/1/args/0", "\"{segment:index}\"", PackageError.InvalidManifest },
        { "operations/0/runs/0/args/0", "\"{segment:middle}\"", PackageError.InvalidManifest },
        { "operations/0/results", "[]", PackageError.InvalidManifest },
        { "operations/0/results", Results(CustomOperation.MaxResults), null },
        { "operations/0/results", Results(CustomOperation.MaxResults + 1), PackageError.InvalidManifest },
        { "operations/0/results/1", Result(1000), PackageError.InvalidManifest },
        { "operations/0/results/0/inputs/other", """{ "size": 1, "sha256": "00" }""", PackageError.InvalidManifest },
        { "operations/0/results/0/outputs/list", Removed, PackageError.InvalidManifest },
        { "operations/0/results/0/outputs/list/size", "-1", PackageError.InvalidManifest },
        { "operations/0/results/0/outputs/list/size", "1099511627776", null },
        { "operations/0/results/0/outputs/list/size", "1099511627777", PackageError.InvalidManifest },
        { "operations/0/results/0/outputs/list/sha256", "\"abc\"", PackageError.InvalidManifest },
        { "operations/0/results/0/measured", Removed, PackageError.InvalidManifest },
        { "operations/0/results/0/measured/memoryBytes", Removed, PackageError.InvalidManifest },
        { "operations/0/results/0/measured/memoryBytes", "1099511627777", PackageError.InvalidManifest },
        { "operations/0/results/0/measured/temporaryBytes", "1099511627777", PackageError.InvalidManifest },
        { "operations/0/results/0/measured/cpuSeconds", "-1", PackageError.InvalidManifest },
        { "operations/0/results/0/measured/cpuSeconds", "1000000", null },
        { "operations/0/results/0/measured/cpuSeconds", "1e300", PackageError.InvalidManifest },
    };

    [Theory]
    [MemberData(nameof(MistakesAndLimits))]
    public async Task A_custom_step_is_refused_for_each_mistake_and_opens_at_each_limit(string field, string json, PackageError? error)
    {
        WriteChanged(field, json);

        (await RefusalAsync())?.Error.Should().Be(error, "{0} is {1}", field, json);
        (await RefusalAsync() is null).Should().Be(error is null);
    }

    [Fact]
    public async Task Modules_larger_than_the_sandbox_can_compile_are_refused()
    {
        Package().Module("large", new byte[PackageModule.MaxSize + 1]).WriteManifestPackage(PackagePath);
        var together = _temp.Combine("together.examplemod");
        Package().Module("one", new byte[PackageModule.MaxSize]).Module("two", new byte[PackageModule.MaxSize]).WriteManifestPackage(together);

        (await RefusalAsync())!.Detail.Should().Be("files/modules/large.wasm");
        (await RefusalAsync(together))!.Detail.Should().Be("modules", "the package's own small module makes them one too many");
    }

    [Fact]
    public void Arguments_take_the_files_and_the_times_of_every_piece_and_keep_other_braces()
    {
        var run = new ModuleRun("tool",
            ["trim={segment:start}:{segment:end},drawtext=%{pts}{In:film}{{tmp}}{in:film", "{segment:length}", "{tmp}/{segment:index}{in:film}", "{segment:seek}"],
            new StepSegments(36, 10.010m));
        var paths = new Dictionary<string, string> { ["in:film"] = StepArguments.PathOf("in:film", "Movies/v1.5/intro.mp4") };

        var pieces = StepArguments.Expand(run, paths);

        pieces.Should().HaveCount(36);
        pieces[0].Should().Equal("trim=0:10.01,drawtext=%{pts}{In:film}{/tmp}{in:film", "10.01", "/tmp/0/in/film.mp4", "0");
        pieces[3].Should().Equal("trim=30.03:40.04,drawtext=%{pts}{In:film}{/tmp}{in:film", "10.01", "/tmp/3/in/film.mp4", "29.03");
        pieces[35][0].Should().StartWith("trim=350.35:360.36,");
        StepArguments.LengthOf(run, paths).Should().BeInRange(pieces.Sum(piece => piece.Sum(arg => arg.Length + 1)), 10_000);
        StepArguments.Unknown(run with { Segments = null }, new Dictionary<string, string>()).Should()
            .Equal("segment:start", "segment:end", "segment:length", "segment:index", "in:film", "segment:seek");
    }

    private static TestPackage Package(CustomOperation? operation = null) => new TestPackage()
        .Module("tool", Module)
        .Entry("files/subs/intro.ass", "Subs").Entry("files/fonts/Serif.ttf", "Serif").Entry("files/fonts/more/Sans.ttf", "Sans")
        .Operation(operation ?? Operation());

    private static CustomOperation Operation() => new()
    {
        Title = "Films with subtitles",
        Inputs = new Dictionary<string, string> { ["film"] = "Movies/intro.mp4" },
        Payloads = new Dictionary<string, string> { ["subtitles"] = "files/subs/intro.ass", ["fonts"] = "files/fonts/" },
        Outputs = new Dictionary<string, string> { ["film"] = "Movies/intro.mp4", ["list"] = "Movies/intro.txt" },
        Runs =
        [
            new ModuleRun("tool", ["{in:film}", "{pkg:subtitles}", "{pkg:fonts}", "{tmp}/{segment:index}.mp4"], new StepSegments(3, 10.01m)),
            new ModuleRun("tool", ["%{pts}", "{out:film}", "{out:list}"]),
        ],
        Results = [new CustomResult(Contents(("film", Original)), Contents(("film", Film), ("list", List)), new StepMeasure(12.5, 100, 50))],
    };

    private static Dictionary<string, FileContent> Contents(params (string Name, FileContent Content)[] files) =>
        files.ToDictionary(file => file.Name, file => file.Content);

    private static string Text(int length) => $"\"{new string('t', length)}\"";

    private static string Names(int count, string source) =>
        $"{{ {string.Join(", ", Enumerable.Range(0, count).Select(index => $"\"p{index}\": \"{source}\""))} }}";

    private static string Runs(int count) => $"[ {string.Join(", ", Enumerable.Repeat("""{ "module": "tool", "args": [] }""", count))} ]";

    private static string Args(int count, int length) => $"[ {string.Join(", ", Enumerable.Repeat(Text(length), count))} ]";

    private static string Pieces(string arg) => $$"""{ "module": "tool", "segments": { "count": 10000, "length": 10 }, "args": [ "{{arg}}" ] }""";

    private static string Results(int count) => $"[ {string.Join(", ", Enumerable.Range(1000, count).Select(Result))} ]";

    private static string Result(int originalSize) => JsonSerializer.Serialize(
        Operation().Results[0] with { Inputs = Contents(("film", Original with { Size = originalSize })) }, PackageJsonContext.Default.CustomResult);

    // Changes fields of a package that opens as it is, each named by its place in the manifest.
    private void WriteChanged(params string[] fieldsAndValues)
    {
        var package = Package().Declare("tool/list.dat").Targets(new PackageTarget(Game.Store, Game.StoreGameId))
            .Requires("op:custom", PackageCapabilities.WasiSandbox, PackageCapabilities.RuntimeFiles, PackageCapabilities.TargetFolders);
        for (var file = 0; file < 100; file++)
        {
            package.Entry($"files/many/{file}.txt", "x");
        }

        var manifest = JsonNode.Parse(JsonSerializer.Serialize(package.Manifest(), PackageJsonContext.Default.PackageManifest))!;
        foreach (var change in fieldsAndValues.Chunk(2))
        {
            var place = change[0].Split('/');
            var owner = place[..^1].Aggregate(manifest, (node, name) => node is JsonArray list ? list[int.Parse(name, null)]! : node[name]!);
            var value = change[1] == Removed ? null : JsonNode.Parse(change[1]);
            switch (owner)
            {
                case JsonArray list when int.Parse(place[^1], null) is var index && index == list.Count:
                    list.Add(value);
                    break;
                case JsonArray list:
                    list[int.Parse(place[^1], null)] = value;
                    break;
                case JsonObject fields when change[1] == Removed:
                    fields.Remove(place[^1]).Should().BeTrue();
                    break;
                default:
                    owner[place[^1]] = value;
                    break;
            }
        }

        package.RawManifest(manifest.ToJsonString()).WriteManifestPackage(PackagePath);
    }

    private async Task<InvalidPackageException?> RefusalAsync(string? path = null)
    {
        try
        {
            await using var package = await _reader.OpenAsync(path ?? PackagePath, Game, null, Token);
            return null;
        }
        catch (InvalidPackageException refusal)
        {
            return refusal;
        }
    }

    private static async Task<string> ReadAsync(CompositePackage package, string entry)
    {
        using var reader = new StreamReader(await package.OpenEntryAsync(entry, Token));
        return await reader.ReadToEndAsync(Token);
    }
}
