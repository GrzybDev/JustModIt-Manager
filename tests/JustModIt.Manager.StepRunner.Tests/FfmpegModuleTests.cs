using System.Security.Cryptography;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.StepRunner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.StepRunner.Tests;

/// <summary>Runs the real FFmpeg module, whose file <c>MANAGER_FFMPEG_MODULE</c> names; skips without one.</summary>
[Collection(nameof(OpenSandbox))]
public sealed class FfmpegModuleTests : IDisposable
{
    private static readonly string[] Quiet = ["-hide_banner", "-nostats", "-loglevel", "warning", "-y"];

    private readonly string _folder = Directory.CreateTempSubdirectory("ExampleApp.Tests.").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task A_film_cut_into_pieces_and_joined_has_the_same_bytes_on_every_computer(int parallel)
    {
        var path = Environment.GetEnvironmentVariable("MANAGER_FFMPEG_MODULE") ?? "";
        Assert.SkipWhen(path.Length == 0, "MANAGER_FFMPEG_MODULE does not name the FFmpeg module.");
        var token = TestContext.Current.CancellationToken;
        Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path, token))).Should().Be(ModuleCatalogue.Newest("ffmpeg").Sha256);
        var parts = Path.Combine(_folder, "parts.txt");
        await File.WriteAllTextAsync(parts, string.Concat(Enumerable.Range(0, 3).Select(piece => $"file /tmp/{piece}.mp4\ninpoint 0\nduration 10.01\n")), token);
        var film = Path.Combine(_folder, "film.mp4");
        // The module makes the film as well, 24 s at 29.97 frames a second with sound.
        ModuleRun[] runs =
        [
            new("ffmpeg",
            [
                .. Quiet, "-filter_complex", "testsrc2=size=320x180:rate=30000/1001:duration=24[picture];sine=duration=24[sound]", "-map", "[picture]",
                "-map", "[sound]", "-c:v", "libx264", "-preset", "veryfast", "-c:a", "aac", "{in:video}",
            ]),
            new("ffmpeg",
            [
                .. Quiet, "-seek_timestamp", "1", "-ss", "{segment:seek}", "-copyts", "-start_at_zero", "-i", "{in:video}", "-map", "0:v:0",
                "-vf", "trim=start={segment:start}:end={segment:end},eq=contrast=1.1,setpts=PTS-{segment:start}/TB",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-enc_time_base", "-1", "-fps_mode", "passthrough",
                "-movie_timescale", "90000", "{tmp}/{segment:index}.mp4",
            ], new StepSegments(3, 10.01m)),
            new("ffmpeg",
            [
                .. Quiet, "-f", "concat", "-safe", "0", "-i", "{pkg:parts}", "-i", "{in:video}", "-map", "0:v", "-map", "1:a?", "-map", "1:s?",
                "-map_metadata", "1", "-map_chapters", "1", "-disposition:v", "default", "-c", "copy", "-movie_timescale", "90000", "-movflags", "+faststart", "{out:video}",
            ]),
        ];
        var paths = new Dictionary<string, string> { ["in:video"] = "/tmp/film.mp4", ["pkg:parts"] = "/pkg/parts.txt", ["out:video"] = "/out/film.mp4" };
        var job = new ModuleJob([new ModuleInput("/pkg/parts.txt", parts)], [new ModuleOutput("/out/film.mp4", film, 1 << 26)],
            [.. runs.Select(run => new ModuleStage("ffmpeg", StepArguments.Expand(run, paths)))],
            new StepLimits(1 << 30, 1 << 28, TimeSpan.FromMinutes(10)));

        ModuleOutcome? made = null;
        await new ModuleRunner(new OpenSandbox(), TimeProvider.System, NullLogger<ModuleRunner>.Instance).RunAsync(
            new ModuleWork(new Dictionary<string, string> { ["ffmpeg"] = path }, [job], parallel, IsBackground: false, _folder), progress: null,
            (_, outcome) =>
            {
                made = outcome;
                return Task.CompletedTask;
            }, token);

        made.Should().BeEquivalentTo(new { Problem = (StepProblem?)null, Log = "" });
        Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(film, token))).Should()
            .Be("e1cf9cd29efbad8168c1b8da49bb221cb38bf9f8067bdd5d28c733c1a3822092");
    }
}
