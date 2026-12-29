using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Patching;
using JustModIt.Manager.Core.Tests.TestSupport;

namespace JustModIt.Manager.Core.Tests.Jobs;

public sealed class JobFailuresTests
{
    private static readonly (Exception Exception, JobFailureReason Reason)[] Exceptions =
    [
        (new InstallFailedException(rolledBack: false, new IOException("Stuck.")), JobFailureReason.RollbackIncomplete),
        (new InstallFailedException(rolledBack: true, new InvalidOperationException("Odd.")), JobFailureReason.InstallFailed),
        (new InstallFailedException(rolledBack: true, new UnauthorizedAccessException()), JobFailureReason.AccessDenied),
        (new InstallFailedException(rolledBack: true, SystemErrors.IOException("Full.", windowsError: 112, linuxErrno: 28)), JobFailureReason.NotEnoughSpace),
        (new InstallFailedException(rolledBack: true, SystemErrors.IOException("Quota.", windowsError: 39, linuxErrno: 122)), JobFailureReason.NotEnoughSpace),
        (new InstallFailedException(rolledBack: true, new IOException("Bad sector.")), JobFailureReason.DiskError),
        (new InvalidPackageException(PackageError.UnsupportedFormatVersion), JobFailureReason.AppUpdateRequired),
        (new InvalidPackageException(PackageError.UnsupportedCapability, "repack"), JobFailureReason.AppUpdateRequired),
        (new InvalidPackageException(PackageError.PayloadMismatch), JobFailureReason.InvalidPackage),
        (new PatchException(PatchError.OutputMismatch, "size"), JobFailureReason.InvalidPackage),
        (new PatchException(PatchError.EngineUnavailable, "missing"), JobFailureReason.Unexpected),
        (new CatalogueException(CatalogueErrorReason.NotFound, "Gone."), JobFailureReason.ProjectNotFound),
        (new CatalogueException(CatalogueErrorReason.ReleaseUnavailable, "Hidden."), JobFailureReason.ReleaseUnavailable),
        (new CatalogueException(CatalogueErrorReason.CorruptDownload, "Wrong bytes."), JobFailureReason.DownloadCorrupt),
        (new CatalogueException(CatalogueErrorReason.InsufficientSpace, "Full."), JobFailureReason.NotEnoughSpace),
        (new CatalogueException(CatalogueErrorReason.Maintenance, "Later."), JobFailureReason.Offline),
        (new CatalogueException(CatalogueErrorReason.Forbidden, "No."), JobFailureReason.ServerError),
        (new UnauthorizedAccessException(), JobFailureReason.AccessDenied),
        (new InvalidOperationException(), JobFailureReason.Unexpected),
    ];

    [Fact]
    public void Maps_what_stopped_a_job_to_a_reason()
    {
        foreach (var (exception, reason) in Exceptions)
        {
            JobFailures.From(exception).Reason.Should().Be(reason, $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    [Fact]
    public void A_running_game_comes_first_with_each_process_once()
    {
        var failure = JobFailures.FromIssues([
            new MissingFileIssue("data/strings.pak"),
            new GameRunningIssue("ExampleGame"),
            new GameRunningIssue("examplegame"),
            new GameNotReadyIssue(GameInstallState.Updating, GameStateReason.StoreBusy),
        ]);

        failure.Reason.Should().Be(JobFailureReason.GameRunning);
        failure.Processes.Should().Equal("ExampleGame");
    }

    [Fact]
    public void A_game_that_is_not_ready_carries_its_state()
    {
        JobFailures.FromIssues([new FileLockedIssue("a", ["Viewer"]), new GameNotReadyIssue(GameInstallState.Broken, GameStateReason.FilesMissing)])
            .Should().BeEquivalentTo(new JobFailure(JobFailureReason.GameNotReady)
            {
                GameState = GameInstallState.Broken,
                StateReason = GameStateReason.FilesMissing,
            });
    }

    [Fact]
    public void Files_of_another_version_come_before_files_in_use_and_say_how_each_differs_and_which_builds_meet()
    {
        var failure = JobFailures.FromIssues([
                new FileLockedIssue("bin/game.exe", ["Viewer"]),
                new FileMismatchIssue("data/strings.pak", AlreadyPatched: false),
                new FileMismatchIssue("data/applied.pak", AlreadyPatched: true),
                new MissingFileIssue("data/fonts.pak"),
                new PathConflictIssue("movies"),
                new FileMismatchIssue("data/audio.pak", AlreadyPatched: false),
            ],
            [new SlowBackupCopyWarning(1), new OtherGameBuildWarning("1200", "1300")]);

        failure.Should().Be(new JobFailure(JobFailureReason.UnsupportedGameVersion)
        {
            Mismatches =
            [
                new MismatchedFile("data/fonts.pak", FileMismatch.Missing),
                new MismatchedFile("movies", FileMismatch.Layout),
                new MismatchedFile("data/audio.pak", FileMismatch.OtherContent),
                new MismatchedFile("data/strings.pak", FileMismatch.OtherContent),
            ],
            PackageBuildId = "1200",
            GameBuildId = "1300",
        });
    }

    [Fact]
    public void A_package_already_applied_by_hand_is_told_apart()
    {
        JobFailures.FromIssues([new FileMismatchIssue("data/strings.pak", AlreadyPatched: true)])
            .Should().BeEquivalentTo(new JobFailure(JobFailureReason.AlreadyApplied) { Files = ["data/strings.pak"] });
    }

    [Fact]
    public void Locked_files_name_the_files_and_the_programs_holding_them()
    {
        var failure = JobFailures.FromIssues([new FileLockedIssue("a.pak", ["Viewer", "Editor"]), new FileLockedIssue("b.pak", ["Viewer"])]);

        failure.Reason.Should().Be(JobFailureReason.FilesLocked);
        failure.Files.Should().Equal("a.pak", "b.pak");
        failure.Processes.Should().Equal("Viewer", "Editor");
    }

    [Fact]
    public void Missing_space_names_the_sizes_and_the_place_whether_the_download_or_the_install_found_it()
    {
        var full = new CatalogueException(CatalogueErrorReason.InsufficientSpace, "Full.")
        {
            RequiredBytes = 2048,
            AvailableBytes = 1024,
            Location = @"D:\Downloads",
        };

        JobFailures.From(full).Should().BeEquivalentTo(new JobFailure(JobFailureReason.NotEnoughSpace)
        {
            CatalogueError = CatalogueErrorReason.InsufficientSpace,
            RequiredBytes = 2048,
            AvailableBytes = 1024,
            Location = @"D:\Downloads",
        });
        JobFailures.FromIssues([new NotEnoughSpaceIssue("D:\\Games", 2048, 1024)])
            .Should().BeEquivalentTo(new JobFailure(JobFailureReason.NotEnoughSpace)
            {
                RequiredBytes = 2048,
                AvailableBytes = 1024,
                Location = "D:\\Games",
            });
    }

    [Fact]
    public void An_unavailable_backup_folder_names_the_folder()
    {
        JobFailures.FromIssues([new FileLockedIssue("a.pak", []), new BackupFolderUnavailableIssue("E:\\Backups")])
            .Should().BeEquivalentTo(new JobFailure(JobFailureReason.BackupFolderUnavailable) { Location = "E:\\Backups" });
    }

    [Fact]
    public void A_game_another_app_manages_names_the_app_and_its_folder()
    {
        JobFailures.FromIssues([new FileLockedIssue("a.pak", []), new GameManagedByOtherAppIssue("OtherApp", @"D:\Games\Example\.other-app")])
            .Should().BeEquivalentTo(new JobFailure(JobFailureReason.ManagedByOtherApp)
            {
                OtherApp = "OtherApp",
                Location = @"D:\Games\Example\.other-app",
            });
    }

    [Fact]
    public void Files_an_earlier_uninstall_left_for_the_software_name_their_paths()
    {
        JobFailures.FromIssues([new FileLockedIssue("a.pak", []), new KeptFileIssue("tool/list.dat", Guid.NewGuid())])
            .Should().BeEquivalentTo(new JobFailure(JobFailureReason.KeptFilesPending) { Files = ["tool/list.dat"] });
    }

    [Fact]
    public void A_package_for_another_game_comes_before_the_files_it_does_not_fit()
    {
        JobFailures.FromIssues([
            new MissingFileIssue("data/fonts.pak"),
            new FileOwnedByOtherInstallIssue("readme.txt", Guid.NewGuid()),
            new OtherGameIssue([new PackageTarget(StoreId.Steam, "3000")]),
        ]).Reason.Should().Be(JobFailureReason.OtherGame);
    }

    [Fact]
    public void Every_kind_of_install_issue_has_a_reason_of_its_own()
    {
        var issues = typeof(InstallIssue).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(InstallIssue)) && !type.IsAbstract)
            .ToList();

        issues.Should().NotBeEmpty();
        foreach (var type in issues)
        {
            JobFailures.FromIssues([Example(type)]).Reason.Should().NotBe(JobFailureReason.Unexpected, $"{type.Name} needs a reason");
        }
    }

    private static InstallIssue Example(Type type) => type.Name switch
    {
        nameof(GameFolderMissingIssue) => new GameFolderMissingIssue("folder"),
        nameof(GameBusyIssue) => new GameBusyIssue(),
        nameof(GameRunningIssue) => new GameRunningIssue("ExampleGame"),
        nameof(GameNotReadyIssue) => new GameNotReadyIssue(GameInstallState.Updating, GameStateReason.StoreBusy),
        nameof(GameNotInstalledIssue) => new GameNotInstalledIssue(),
        nameof(RecoveryPendingIssue) => new RecoveryPendingIssue(Guid.NewGuid()),
        nameof(InstallNotFoundIssue) => new InstallNotFoundIssue(Guid.NewGuid()),
        nameof(UnreadableInstallIssue) => new UnreadableInstallIssue(Guid.NewGuid()),
        nameof(FileOwnedByOtherInstallIssue) => new FileOwnedByOtherInstallIssue("a.pak", Guid.NewGuid()),
        nameof(KeptFileIssue) => new KeptFileIssue("tool/list.dat", Guid.NewGuid()),
        nameof(GameManagedByOtherAppIssue) => new GameManagedByOtherAppIssue("OtherApp", "folder"),
        nameof(UnsafePathIssue) => new UnsafePathIssue("../a"),
        nameof(PathConflictIssue) => new PathConflictIssue("a"),
        nameof(GameCaseTwinsIssue) => new GameCaseTwinsIssue("a"),
        nameof(MissingFileIssue) => new MissingFileIssue("a"),
        nameof(NewerAppRequiredIssue) => new NewerAppRequiredIssue(PackageError.UnsupportedCapability) { Part = 1 },
        nameof(FileMismatchIssue) => new FileMismatchIssue("a", AlreadyPatched: false),
        nameof(OtherGameIssue) => new OtherGameIssue([new PackageTarget(StoreId.Steam, "3000")]),
        nameof(FileLockedIssue) => new FileLockedIssue("a", []),
        nameof(PermissionRequiredIssue) => new PermissionRequiredIssue("a"),
        nameof(NotEnoughSpaceIssue) => new NotEnoughSpaceIssue("folder", 2, 1),
        nameof(BackupFolderUnavailableIssue) => new BackupFolderUnavailableIssue("folder"),
        nameof(OriginalsMissingIssue) => new OriginalsMissingIssue(["a.pak"]),
        nameof(StepFailedIssue) => new StepFailedIssue(new StepFailure(StepProblem.TimedOut, "intro.mp4")),
        nameof(UnconfirmedVersionIssue) => new UnconfirmedVersionIssue(UnconfirmedVersion.OtherStore),
        _ => throw new InvalidOperationException($"{type.Name} needs an example here."),
    };
}
