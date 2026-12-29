using System.Collections.Immutable;
using System.Text.Json;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.State;
using JustModIt.Manager.Core.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using static JustModIt.Manager.Core.Tests.TestSupport.TestProjects;

namespace JustModIt.Manager.Core.Tests.State;

public sealed class FailedAttemptsFormatTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Failures_survive_a_round_trip_with_every_detail()
    {
        var locked = new JobFailure(JobFailureReason.FilesLocked)
        {
            Files = ["data/strings.pak"],
            Mismatches = [new MismatchedFile("data/fonts.pak", FileMismatch.Missing), new MismatchedFile("data/strings.pak", FileMismatch.OtherContent)],
            PackageBuildId = "1200",
            GameBuildId = "1300",
            Unconfirmed = UnconfirmedVersion.OtherBuild,
            Processes = ["Viewer"],
            GameState = GameInstallState.Installed,
            StateReason = GameStateReason.None,
            Unavailability = SelectionUnavailability.OtherSystems,
            CatalogueError = CatalogueErrorReason.Timeout,
            RequiredBytes = 2048,
            AvailableBytes = 1024,
            Location = Path.Join("D:", "Games"),
            OtherApp = "OtherApp",
            Step = new StepFailure(StepProblem.OutOfMemory, "intro.mp4"),
        };
        var failures = new FailedAttempts(new ValueDictionary<FailureKey, FailedAttempt>(ImmutableDictionary<FailureKey, FailedAttempt>.Empty
            .Add(new FailureKey(Game, Guid.NewGuid()), new FailedAttempt(JobKind.Update, JobOrigin.Automatic, Now, locked)
            {
                LostPrevious = true,
                ReleaseId = ReleaseTwo,
                PackageFileIds = [FileTwo, VoiceFile],
            })
            .Add(new FailureKey(Game, null), new FailedAttempt(JobKind.Install, JobOrigin.User, Now.AddHours(-1), null))
            .Add(new FailureKey(OtherGame, null), new FailedAttempt(JobKind.Install, JobOrigin.User, Now.AddHours(-2), null))));

        await Store().SaveAsync(failures, TestContext.Current.CancellationToken);

        (await Store().LoadAsync(TestContext.Current.CancellationToken)).Should().Be(failures);
    }

    [Fact]
    public void Reads_the_single_package_that_earlier_versions_kept()
    {
        using var json = JsonDocument.Parse($$"""
            {"games": [{ "game": "steam:1000", "kind": "Update", "at": "2026-09-23T12:00:00+00:00", "packageFileId": "{{FileOne:D}}" }]}
            """);

        FailedAttemptsFormat.Instance.Read(json.RootElement, 1).Failures.Should().ContainSingle().Which.Value.PackageFileIds.Should()
            .Equal(FileOne);
    }

    [Fact]
    public void Entries_that_cannot_be_read_are_left_out()
    {
        using var json = JsonDocument.Parse("""
            {
              "games": [
                { "game": "steam:1000", "kind": "Install", "at": "2026-09-23T12:00:00+00:00", "failure": { "reason": "Offline" } },
                { "game": "not a game", "kind": "Install", "at": "2026-09-23T12:00:00+00:00" },
                { "game": "steam:2000", "kind": "Explode", "at": "2026-09-23T12:00:00+00:00" },
                { "game": "steam:3000", "kind": "Update" },
                "text"
              ]
            }
            """);

        var failures = FailedAttemptsFormat.Instance.Read(json.RootElement, 1);

        failures.Failures.Should().ContainSingle().Which.Value.Failure!.Reason.Should().Be(JobFailureReason.Offline);
    }

    private JsonDocumentStore<FailedAttempts> Store() =>
        new(_directory.Combine("failures.json"), FailedAttemptsFormat.Instance, TimeProvider.System, NullLogger.Instance);
}
