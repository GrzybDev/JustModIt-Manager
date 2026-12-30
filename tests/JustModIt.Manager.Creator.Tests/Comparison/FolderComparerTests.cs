using System.Diagnostics;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Tests.TestSupport;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Tests.TestSupport;

namespace JustModIt.Manager.Creator.Tests.Comparison;

public sealed class FolderComparerTests : IDisposable
{
    private readonly Workspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Tells_new_changed_and_identical_files_apart()
    {
        _workspace.Game("data/lang/en.txt", "hello");
        _workspace.Game("data/strings.bin", "0123456789");
        _workspace.Game("data/fonts.bin", "abcdefghij");
        _workspace.Game("readme.txt", "same");
        _workspace.Author("data/lang/xx.txt", "new text");
        _workspace.Author("data/lang/en.txt", "hello, longer");
        _workspace.Author("data/strings.bin", "9876543210");
        _workspace.Author("readme.txt", "same");

        var comparison = await _workspace.CompareAsync();

        comparison.Files.Select(file => (file.Path, file.Difference)).Should().Equal(
            ("data/lang/en.txt", FileDifference.Changed),
            ("data/lang/xx.txt", FileDifference.New),
            ("data/strings.bin", FileDifference.Changed),
            ("readme.txt", FileDifference.Identical));
        comparison.Files[1].Game.Should().BeNull();
        comparison.Files[3].CopyOf.Should().Be("readme.txt");
        comparison.Game.FileCount.Should().Be(4);
    }

    [Fact]
    public async Task Spells_paths_like_the_game()
    {
        _workspace.Game("Data/Lang/Strings.txt", "original");
        _workspace.Author("data/lang/strings.txt", "customized");
        _workspace.Author("data/lang/extra/notes.txt", "notes");

        var comparison = await _workspace.CompareAsync();

        comparison.Files.Select(file => (file.Path, file.AuthorPath)).Should().Equal(
            ("Data/Lang/extra/notes.txt", "data/lang/extra/notes.txt"),
            ("Data/Lang/Strings.txt", "data/lang/strings.txt"));
        comparison.FindAuthorFile("DATA/LANG/STRINGS.TXT")!.Difference.Should().Be(FileDifference.Changed);
    }

    [Fact]
    public async Task A_file_where_the_game_has_a_folder_is_new()
    {
        _workspace.Game("movies/intro.bik", "video");
        _workspace.Author("movies", "not a folder");

        var comparison = await _workspace.CompareAsync();

        comparison.Files.Should().ContainSingle().Which.Difference.Should().Be(FileDifference.New);
    }

    [Fact]
    public async Task Leaves_out_the_apps_and_stores_folders_in_the_game()
    {
        var original = Workspace.Bytes(4096, 1);
        _workspace.Game($"{Workspace.HiddenFolderName}/backups/data.bin", original);
        _workspace.Game(".egstore/Pending/data.bin", original);
        _workspace.Author("data.bin", original);

        var comparison = await _workspace.CompareAsync();

        var file = comparison.Files.Should().ContainSingle().Subject;
        file.Path.Should().Be("data.bin");
        file.CopyOf.Should().BeNull();
        comparison.Game.FileCount.Should().Be(0);
    }

    [Fact]
    public async Task Leaves_out_links_in_the_game_and_the_authors_folder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The links are junctions.");
        var outside = Directory.CreateDirectory(Path.Combine(_workspace.Root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "data.bin"), "outside");
        File.WriteAllText(Path.Combine(outside, "new.txt"), "outside");
        _workspace.Game("data/real.bin", "original");
        _workspace.Author("data/real.bin", "changed");
        CreateJunction(_workspace.GamePath("linked"), outside);
        CreateJunction(_workspace.GamePath("data/linked"), outside);
        CreateJunction(_workspace.AuthorFile("linked"), outside);

        var comparison = await _workspace.CompareAsync();

        comparison.Files.Select(file => file.Path).Should().Equal("data/real.bin");
        comparison.Game.FileCount.Should().Be(1);
    }

    [Fact]
    public async Task Prefers_a_source_with_the_same_name_then_in_the_same_folder()
    {
        var video = Workspace.Bytes(4096, 1);
        _workspace.Game("movies/intro.bik", video);
        _workspace.Game("backup/intro.bik", video);
        _workspace.Game("extras/credits.bik", video);
        _workspace.Author("movies/intro_xx.bik", video);
        _workspace.Author("videos/credits.bik", video);

        var comparison = await _workspace.CompareAsync();

        comparison.FindAuthorFile("movies/intro_xx.bik")!.RenameFrom.Should().Be("movies/intro.bik");
        comparison.FindAuthorFile("videos/credits.bik")!.RenameFrom.Should().Be("extras/credits.bik");
    }

    [Fact]
    public async Task Proposes_each_game_file_for_one_rename_only()
    {
        var content = Workspace.Bytes(4096, 1);
        _workspace.Game("data/pack.bin", content);
        _workspace.Author("data/pack_old.bin", content);
        _workspace.Author("other/pack.bin", content);

        var comparison = await _workspace.CompareAsync();

        comparison.FindAuthorFile("other/pack.bin")!.RenameFrom.Should().Be("data/pack.bin");
        comparison.FindAuthorFile("data/pack_old.bin")!.RenameFrom.Should().BeNull();
        comparison.FindAuthorFile("data/pack_old.bin")!.CopyOf.Should().Be("data/pack.bin");
    }

    [Fact]
    public async Task A_copy_of_a_file_the_author_keeps_unchanged_is_no_rename()
    {
        var content = Workspace.Bytes(4096, 1);
        _workspace.Game("data/pack.bin", content);
        _workspace.Author("data/pack.bin", content);
        _workspace.Author("data/pack_copy.bin", content);

        var comparison = await _workspace.CompareAsync();

        var copy = comparison.FindAuthorFile("data/pack_copy.bin")!;
        copy.CopyOf.Should().Be("data/pack.bin");
        copy.RenameFrom.Should().BeNull();
    }

    [Fact]
    public async Task Ignores_small_files_that_match_by_chance()
    {
        _workspace.Game("config/default.ini", "[x]");
        _workspace.Author("config/mine.ini", "[x]");

        var comparison = await _workspace.CompareAsync();

        comparison.Files.Should().ContainSingle().Which.CopyOf.Should().BeNull();
    }

    [Fact]
    public async Task Lists_files_removed_from_a_folder_the_author_copied_whole()
    {
        _workspace.Game("movies/a.bik", "a");
        _workspace.Game("movies/b.bik", "b");
        _workspace.Game("movies/c.bik", "c");
        _workspace.Game("movies/d.bik", "d");
        _workspace.Game("data/one.bin", "1");
        _workspace.Game("data/two.bin", "2");
        _workspace.Author("movies/a.bik", "a");
        _workspace.Author("movies/b.bik", "b, customized");
        _workspace.Author("movies/c.bik", "c");
        _workspace.Author("data/one.bin", "1, customized");

        var comparison = await _workspace.CompareAsync();

        comparison.Files.Where(file => file.Difference == FileDifference.Missing).Select(file => file.Path)
            .Should().Equal("movies/d.bik");
    }

    [Fact]
    public async Task With_the_stores_list_only_the_files_it_names_count_as_the_games()
    {
        var engine = new string('e', 2048);
        _workspace.Shipped("bin/Engine.dll", engine);
        _workspace.Shipped("data/a.bin", "a");
        _workspace.Shipped("data/b.bin", "b");
        _workspace.Shipped("data/c.bin", "c");
        _workspace.Game("bin/engine_o.dll", engine);
        _workspace.Game("Cache/12/Frame", "made for this screen");
        _workspace.Game("data/dump.tmp", new string('d', 3000));
        _workspace.Game("mods/Tool.cfg", "the author's settings");
        _workspace.Author("bin/engine.dll", "a proxy");
        _workspace.Author("bin/engine_o.dll", engine);
        _workspace.Author("cache/12/frame", "the author's frame");
        _workspace.Author("data/a.bin", "a");
        _workspace.Author("data/b.bin", "b");
        _workspace.Author("data/c.bin", "c");
        _workspace.Author("extras/dump.bin", new string('d', 3000));
        _workspace.Author("mods/tool.cfg", "the author's settings");
        var reports = new List<CompareProgress>();

        var comparison = await _workspace.CompareAsync(progress: new Core.InlineProgress<CompareProgress>(reports.Add));

        comparison.Files.Select(file => (file.Path, file.Difference, file.IsUnlisted, file.CopyOf, file.RenameFrom)).Should().Equal(
            ("bin/Engine.dll", FileDifference.Changed, false, null, null),
            ("bin/engine_o.dll", FileDifference.New, true, "bin/Engine.dll", "bin/Engine.dll"),
            ("Cache/12/Frame", FileDifference.New, true, null, null),
            ("data/a.bin", FileDifference.Identical, false, "data/a.bin", null),
            ("data/b.bin", FileDifference.Identical, false, "data/b.bin", null),
            ("data/c.bin", FileDifference.Identical, false, "data/c.bin", null),
            ("extras/dump.bin", FileDifference.New, false, null, null),
            ("mods/Tool.cfg", FileDifference.Identical, true, null, null));
        comparison.Files.Where(file => file.RepeatsUnlisted).Should().ContainSingle().Which.Path.Should().Be("mods/Tool.cfg");
        comparison.Game.FileCount.Should().Be(4);
        (reports[^2].BytesDone, reports[^2].BytesTotal).Should().Be(((4 * 2048) + 3 + (2 * 21), (4 * 2048) + 3 + (2 * 21)),
            "a file the store ships is told by the author's alone, and only a changed one has the game's read too");
    }

    [Fact]
    public async Task With_the_stores_list_a_file_is_told_by_what_the_store_ships_whatever_lies_here()
    {
        string engine = new('e', 2048), proxy = new('p', 1500), font = new('f', 1200);
        // Copied into the game by hand: the author's strings, a proxy library with the original beside it, and a font.
        _workspace.Shipped("data/strings.bin", "original strings");
        _workspace.Game("data/strings.bin", "customized strings");
        _workspace.Shipped("bin/engine.dll", engine);
        _workspace.Game("bin/engine.dll", proxy);
        _workspace.Game("bin/engine_o.dll", engine);
        _workspace.Shipped("fonts/main.ttf", "the game's font");
        _workspace.Game("fonts/main.ttf", font);
        var dated = _workspace.Shipped("data/dated.bin", "0123456789");
        var date = File.GetLastWriteTimeUtc(dated);
        File.SetLastWriteTimeUtc(_workspace.Game("data/dated.bin", "9876543210"), date);
        _workspace.Shipped("data/kept.bin", "as the store ships it");
        _workspace.Shipped("data/restored.bin", "original");
        _workspace.Game("data/restored.bin", "changed by a mod");
        File.Delete(_workspace.Shipped("data/gone.bin", "gone"));
        File.Delete(_workspace.Shipped("data/gone too.bin", "gone too"));
        _workspace.Shipped("user/profile.ini", "", flags: 1);
        _workspace.Game("user/profile.ini", "a player's profile");
        _workspace.Shipped("user/settings.ini", "", flags: 2);
        _workspace.Game("user/settings.ini", "a player's settings");
        _workspace.Author("data/strings.bin", "customized strings");
        _workspace.Author("bin/engine.dll", proxy);
        _workspace.Author("bin/engine_o.dll", engine);
        _workspace.Author("fonts/main.ttf", font);
        _workspace.Author("fonts/added.ttf", font);
        _workspace.Author("data/dated.bin", "5555555555");
        _workspace.Author("data/kept.bin", "customized");
        _workspace.Author("data/restored.bin", "original");
        _workspace.Author("data/gone.bin", "customized");
        _workspace.Author("data/gone too.bin", "gone too");
        _workspace.Author("user/profile.ini", "a player's profile");
        _workspace.Author("user/settings.ini", "customized");
        var reports = new List<CompareProgress>();

        var comparison = await _workspace.CompareAsync(progress: new Core.InlineProgress<CompareProgress>(reports.Add));

        comparison.Files.Select(file => (file.Path, file.Difference, file.GameContent, file.CopyOf, file.RenameFrom)).Should().Equal(
            ("bin/engine.dll", FileDifference.Changed, GameContent.Altered, null, null),
            ("bin/engine_o.dll", FileDifference.New, GameContent.Unknown, "bin/engine.dll", "bin/engine.dll"),
            ("data/dated.bin", FileDifference.Changed, GameContent.Altered, null, null),
            ("data/gone too.bin", FileDifference.Identical, GameContent.Unknown, "data/gone too.bin", null),
            ("data/gone.bin", FileDifference.New, GameContent.Unknown, null, null),
            ("data/kept.bin", FileDifference.Changed, GameContent.Original, null, null),
            ("data/restored.bin", FileDifference.Identical, GameContent.Unknown, "data/restored.bin", null),
            ("data/strings.bin", FileDifference.Changed, GameContent.Altered, null, null),
            ("fonts/added.ttf", FileDifference.New, GameContent.Unknown, null, null),
            ("fonts/main.ttf", FileDifference.Changed, GameContent.Altered, null, null),
            ("user/profile.ini", FileDifference.Identical, GameContent.Unknown, "user/profile.ini", null),
            ("user/settings.ini", FileDifference.Changed, GameContent.Unknown, null, null));
        reports.Select(report => report.BytesDone).Should().BeInAscendingOrder();
        reports[^2].BytesDone.Should().Be(reports[^2].BytesTotal, "the total ends as what was really read");
    }

    [Fact]
    public async Task With_a_list_that_names_no_sizes_an_original_set_aside_is_known_by_its_content()
    {
        using var gog = new Workspace { IsFromGog = true };
        string engine = new('e', 2048), proxy = new('p', 1500), font = new('f', 1200);
        gog.Shipped("bin/engine.dll", engine);
        gog.Shipped("fonts/main.ttf", font);
        gog.Game("bin/engine.dll", proxy);
        gog.Game("bin/engine_o.dll", engine);
        gog.Author("bin/engine.dll", proxy);
        gog.Author("bin/engine_o.dll", engine);
        gog.Author("fonts/copy.ttf", font);
        gog.Author("fonts/main.ttf", font);
        gog.Author("fonts/mine.ttf", new string('m', 1200));
        var reports = new List<CompareProgress>();

        var comparison = await gog.CompareAsync(progress: new Core.InlineProgress<CompareProgress>(reports.Add));

        comparison.Files.Select(file => (file.Path, file.Difference, file.CopyOf, file.RenameFrom)).Should().Equal(
            ("bin/engine.dll", FileDifference.Changed, null, null),
            ("bin/engine_o.dll", FileDifference.New, "bin/engine.dll", "bin/engine.dll"),
            ("fonts/copy.ttf", FileDifference.New, "fonts/main.ttf", null),
            ("fonts/main.ttf", FileDifference.Identical, "fonts/main.ttf", null),
            ("fonts/mine.ttf", FileDifference.New, null, null));
        reports.Select(report => report.BytesDone).Should().BeInAscendingOrder();
        reports[^2].BytesDone.Should().Be(reports[^2].BytesTotal);
    }

    [Fact]
    public async Task Another_version_holding_the_authors_files_by_hand_leaves_none_of_them_out()
    {
        using var other = new Workspace();
        _workspace.Shipped("data/strings.bin", "original strings");
        other.Shipped("data/strings.bin", "original strings of the other version");
        other.Game("data/strings.bin", "customized strings");
        other.Shipped("data/voices.bin", "voices of the other version");
        other.Game("data/voices.bin", "customized voices");
        _workspace.Author("data/strings.bin", "customized strings");
        _workspace.Author("data/voices.bin", "voices of the other version");

        var comparison = await _workspace.CompareAsync(other: other);

        comparison.Files.Select(file => (file.Path, file.Difference)).Should().Equal(
            ("data/strings.bin", FileDifference.Changed), ("data/voices.bin", FileDifference.Identical));
    }

    [Fact]
    public async Task A_comparison_is_out_of_date_once_the_store_puts_an_original_back_or_its_list_comes()
    {
        var token = TestContext.Current.CancellationToken;
        _workspace.Shipped("data/strings.bin", "original strings");
        _workspace.Game("data/strings.bin", "changed by a mod");
        _workspace.Author("data/strings.bin", "customized strings");
        using var files = new HangingFileSystem(PhysicalFileSystem.Instance);
        var time = new CountingTimeProvider();
        var comparer = new FolderComparer(Workspace.Options, files, new LibraryAccess(time, files));
        async Task<FolderComparison> CompareAsync(IReadOnlyList<string> lists) => await comparer.CompareAsync(
            new ComparisonRequest(await comparer.ListGameAsync(_workspace.GameDirectory, lists, [], token), _workspace.AuthorDirectory, []), progress: null, token);
        var compared = await CompareAsync(_workspace.FileLists);
        var unlisted = await CompareAsync([Path.Combine(_workspace.Root, "1001_2.manifest")]);
        Task<bool> ChangedAsync(FolderComparison comparison, IReadOnlyList<string> lists) =>
            comparer.HasGameChangedAsync(comparison, [.. comparison.Files.Where(file => file.GameContent == GameContent.Altered).Select(file => file.Path)], lists, token);

        (await ChangedAsync(compared, _workspace.FileLists)).Should().BeFalse();
        (await ChangedAsync(unlisted, [Path.Combine(_workspace.Root, "1001_2.manifest")])).Should().BeFalse();
        (await ChangedAsync(unlisted, _workspace.FileLists)).Should().BeTrue();

        File.SetLastWriteTimeUtc(_workspace.Game("data/strings.bin", "original strings"), new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        (await ChangedAsync(compared, _workspace.FileLists)).Should().BeTrue();
        files.Hang(_workspace.GamePath("data/strings.bin"));
        var asking = ChangedAsync(compared, _workspace.FileLists);
        await files.RunOutOfTimeAsync(time);
        (await asking).Should().BeFalse("the game's drive does not answer");
    }

    [Fact]
    public async Task Points_out_a_file_the_author_put_at_the_top_instead_of_its_game_folder()
    {
        var video = Workspace.Bytes(4096, 1);
        _workspace.Game("data/lang/strings.txt", "original");
        _workspace.Game("movies/intro.bik", video);
        _workspace.Game("a/config.ini", "a");
        _workspace.Game("b/config.ini", "b");
        _workspace.Author("strings.txt", "customized");
        _workspace.Author("intro.bik", video);
        _workspace.Author("config.ini", "mine");
        _workspace.Author("extra/strings.txt", "nested");

        var comparison = await _workspace.CompareAsync();

        comparison.FindAuthorFile("strings.txt")!.ExpectedFolder.Should().Be("data/lang");
        comparison.FindAuthorFile("intro.bik")!.Should().Match<ComparedFile>(file =>
            file.ExpectedFolder == "movies" && file.RenameFrom == null && file.CopyOf == "movies/intro.bik");
        comparison.FindAuthorFile("config.ini")!.ExpectedFolder.Should().BeNull();
        comparison.FindAuthorFile("extra/strings.txt")!.ExpectedFolder.Should().BeNull();
    }

    [Fact]
    public async Task Refuses_missing_and_nested_folders()
    {
        Directory.Delete(_workspace.AuthorDirectory);
        var missing = () => _workspace.CompareAsync();
        (await missing.Should().ThrowAsync<CreatorBlockedException>()).Which.Blocks.Should()
            .ContainSingle().Which.Reason.Should().Be(CreatorBlockReason.AuthorFolderMissing);

        var comparer = new FolderComparer(Workspace.Options);
        var listed = await comparer.ListGameAsync(_workspace.GameDirectory, [], [], TestContext.Current.CancellationToken);
        var nested = () => comparer.CompareAsync(
            new ComparisonRequest(listed, Directory.CreateDirectory(_workspace.GamePath("mine")).FullName, []),
            progress: null, TestContext.Current.CancellationToken);
        (await nested.Should().ThrowAsync<CreatorBlockedException>()).Which.Blocks.Should()
            .ContainSingle().Which.Reason.Should().Be(CreatorBlockReason.FoldersOverlap);
    }

    [Fact]
    public async Task Refuses_a_game_that_holds_an_install()
    {
        _workspace.Author("data.txt", "text");
        var install = new ExistingInstall(Guid.NewGuid(), _workspace.GameDirectory);
        var elsewhere = new ExistingInstall(Guid.NewGuid(), Path.Combine(_workspace.Root, "other-game"));

        var compare = () => _workspace.CompareAsync([install, elsewhere]);

        var block = (await compare.Should().ThrowAsync<CreatorBlockedException>()).Which.Blocks.Should().ContainSingle().Subject;
        block.Reason.Should().Be(CreatorBlockReason.GameHasInstall);
        block.InstallId.Should().Be(install.RecordId);
    }

    [Fact]
    public async Task Refuses_a_game_another_app_manages_but_not_one_this_app_marked()
    {
        _workspace.Author("data.txt", "text");
        _workspace.MarkGameFolder(".other-app", "OtherApp");

        var compare = () => _workspace.CompareAsync();

        var block = (await compare.Should().ThrowAsync<CreatorBlockedException>()).Which.Blocks.Should().ContainSingle().Subject;
        block.Reason.Should().Be(CreatorBlockReason.GameManagedByOtherApp);
        block.App.Should().Be("OtherApp");
        Path.GetFileName(block.Path).Should().Be(".other-app");

        Directory.Delete(_workspace.GamePath(".other-app"), recursive: true);
        _workspace.MarkGameFolder(Workspace.HiddenFolderName, Workspace.InstanceName);
        (await _workspace.CompareAsync()).Game.FileCount.Should().Be(0, "the app's own folder holds no game files");
    }

    [Fact]
    public async Task Reports_progress_up_to_every_byte_hashed()
    {
        var content = Workspace.Bytes(4096, 1);
        _workspace.Game("same.bin", content);
        _workspace.Game("source.bin", Workspace.Bytes(2048, 2));
        _workspace.Author("same.bin", content);
        _workspace.Author("moved.bin", Workspace.Bytes(2048, 2));
        var reports = new List<CompareProgress>();

        await _workspace.CompareAsync(progress: new Core.InlineProgress<CompareProgress>(reports.Add));

        reports.Select(report => report.BytesDone).Should().BeInAscendingOrder();
        reports[^1].BytesDone.Should().Be(reports[^1].BytesTotal);
        reports[^1].BytesTotal.Should().Be((2 * 4096) + (2 * 2048));
        reports[^1].FilesDone.Should().Be(2);
    }

    [Fact]
    public async Task Skips_a_game_file_it_cannot_read_while_searching_for_copies()
    {
        var content = Workspace.Bytes(4096, 1);
        var locked = _workspace.Game("data/locked.bin", content);
        _workspace.Author("data/copy.bin", content);
        await using var holder = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var comparison = await _workspace.CompareAsync();

        comparison.Files.Should().ContainSingle().Which.CopyOf.Should().BeNull();
    }

    [Fact]
    public async Task Stops_hashing_when_the_author_cancels()
    {
        _workspace.Game("data/pack.bin", Workspace.Bytes(3 * 1024 * 1024, 1));
        _workspace.Author("data/pack.bin", Workspace.Bytes(3 * 1024 * 1024, 2));
        using var cancellation = new CancellationTokenSource();
        var reports = new List<CompareProgress>();
        var progress = new Core.InlineProgress<CompareProgress>(report =>
        {
            reports.Add(report);
            if (report.BytesDone > 0)
            {
                // Cancel would run the rest of the test here, inside the read that has to close the file.
                _ = cancellation.CancelAsync();
            }
        });

        var compare = () => _workspace.CompareAsync(progress: progress, cancellationToken: cancellation.Token);

        await compare.Should().ThrowAsync<OperationCanceledException>();
        reports[^1].BytesDone.Should().BeLessThan(reports[^1].BytesTotal);
    }

    [Theory]
    [InlineData("Ember Isles_Data/strings.bin")]
    [InlineData("EmberIsles_Data/strings.bin")]
    public async Task A_version_s_own_folder_reads_in_either_layout(string authorPath)
    {
        _workspace.Game("EmberIsles_Data/strings.bin", "original");
        _workspace.Author(authorPath, "customized");

        var comparison = await _workspace.CompareAsync(layout: new FolderLayout([new FolderRename("Ember Isles_Data", "EmberIsles_Data")]));

        var file = comparison.Files.Should().ContainSingle().Subject;
        file.Should().Match<ComparedFile>(found => found.Path == "Ember Isles_Data/strings.bin" && found.AuthorPath == authorPath
            && found.Difference == FileDifference.Changed);
        var part = new ProjectPart { Mode = CreatorMode.Advanced, Steps = [new PatchFileStep("Ember Isles_Data/strings.bin", file.Path)] };
        var plan = CreatorPlanner.Plan(comparison, Workspace.Project(part), part, Workspace.Version, Workspace.Options).Plan;
        plan.Findings.Should().BeEmpty();
        plan.Operations[0].SourceFile!.FullPath.Should().Be(comparison.AuthorFullPath(authorPath));
        plan.Operations[0].Original!.FullPath.Should().Be(Path.Combine(comparison.GameDirectory, "EmberIsles_Data", "strings.bin"));
    }

    [Fact]
    public async Task A_folder_made_on_one_version_gives_the_other_the_same_plan_and_none_of_its_game_files()
    {
        using var other = new Workspace();
        byte[] library = Workspace.Bytes(8192, 1), data = Workspace.Bytes(4096, 2), program = Workspace.Bytes(4096, 3), only = Workspace.Bytes(2048, 4);
        _workspace.Game("data/lang.dll", library);
        other.Game("data/lang.dll", Workspace.Bytes(8192, 5));
        _workspace.Game("data/core.dat", data);
        other.Game("data/core.dat", Workspace.Bytes(5000, 6));
        _workspace.Game("LanternIsle.exe", program);
        other.Game("LanternIsle.exe", Workspace.Bytes(4096, 7));
        _workspace.Game("only here.dat", only);
        _workspace.Author("data/lang.dll", Workspace.Bytes(8192, 8));
        _workspace.Author("data/lang_o.dll", library);
        _workspace.Author("data/core.dat", data);
        _workspace.Author("LanternIsle.exe", program);
        _workspace.Author("only here.dat", only);

        FolderComparison[] comparisons =
        [
            await _workspace.CompareAsync(other: other),
            await other.CompareAsync(authorDirectory: _workspace.AuthorDirectory, other: _workspace),
        ];

        comparisons.Should().AllSatisfy(comparison =>
        {
            var plan = CreatorPlanner.Plan(comparison, Workspace.Project(), new ProjectPart(), Workspace.Version, Workspace.Options).Plan;
            plan.Operations.Select(operation => (operation.Kind, operation.From, operation.Path)).Should().Equal(
                (OperationKind.Rename, "data/lang.dll", "data/lang_o.dll"),
                (OperationKind.Copy, null, "data/lang.dll"));
            plan.CanBuild.Should().BeTrue();
        });
    }

    [Fact]
    public async Task A_copy_of_a_file_only_another_version_has_is_refused_rather_than_carried()
    {
        using var other = new Workspace();
        var only = Workspace.Bytes(2048, 1);
        other.Game("data/only here.pak", only);
        _workspace.Author("data/only here copy.pak", only);

        var plan = CreatorPlanner.Plan(await _workspace.CompareAsync(other: other), Workspace.Project(), new ProjectPart(), Workspace.Version, Workspace.Options).Plan;

        plan.Findings.Should().ContainSingle(finding => finding.Kind == FindingKind.CopyOfGameFile).Which.RelatedPath.Should().Be("data/only here.pak");
        plan.CanBuild.Should().BeFalse();
    }

    [Theory]
    [InlineData("customized", "customized")]
    [InlineData("original", "customized")]
    public async Task Two_files_that_are_one_path_of_the_project_keep_the_plan_from_building(string inVersionLayout, string inProjectLayout)
    {
        _workspace.Game("EmberIsles_Data/strings.bin", "original");
        _workspace.Author("EmberIsles_Data/strings.bin", inVersionLayout);
        _workspace.Author("Ember Isles_Data/strings.bin", inProjectLayout);

        var comparison = await _workspace.CompareAsync(layout: new FolderLayout([new FolderRename("Ember Isles_Data", "EmberIsles_Data")]));
        var plan = CreatorPlanner.Plan(comparison, Workspace.Project(), new ProjectPart(), Workspace.Version, Workspace.Options).Plan;

        var finding = plan.Findings.Should().ContainSingle(found => found.Kind == FindingKind.AuthorFilesOnOnePath).Subject;
        new[] { finding.Path, finding.RelatedPath }.Should().BeEquivalentTo("EmberIsles_Data/strings.bin", "Ember Isles_Data/strings.bin");
        plan.CanBuild.Should().BeFalse();
    }

    [Fact]
    public async Task A_second_comparison_of_a_pass_counts_only_the_bytes_still_to_hash()
    {
        using var other = new Workspace();
        var content = Workspace.Bytes(4096, 1);
        _workspace.Game("same.bin", content);
        other.Game("same.bin", Workspace.Bytes(4096, 2));
        _workspace.Author("same.bin", content);
        var token = TestContext.Current.CancellationToken;
        var comparer = new FolderComparer(Workspace.Options);
        await comparer.CompareAsync(new ComparisonRequest(await comparer.ListGameAsync(_workspace.GameDirectory, [], [], token), _workspace.AuthorDirectory, []), progress: null, token);
        var reports = new List<CompareProgress>();

        await comparer.CompareAsync(new ComparisonRequest(await comparer.ListGameAsync(other.GameDirectory, [], [], token), _workspace.AuthorDirectory, []),
            new Core.InlineProgress<CompareProgress>(reports.Add), token);

        (reports[^2].BytesDone, reports[^2].BytesTotal).Should().Be((4096, 4096), "the bar reaches its end by hashing, not only at the finish");
    }

    [Fact]
    public async Task A_comparison_on_a_drive_that_does_not_answer_ends_instead_of_hanging()
    {
        _workspace.Game("data/strings.bin", "original");
        _workspace.Author("data/strings.bin", "customized");
        var token = TestContext.Current.CancellationToken;
        using var files = new HangingFileSystem(PhysicalFileSystem.Instance);
        var time = new CountingTimeProvider();
        var comparer = new FolderComparer(Workspace.Options, files, new LibraryAccess(time, files));

        files.Hang(_workspace.GamePath("data"));
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        var listing = comparer.ListGameAsync(_workspace.GameDirectory, [], [], stopping.Token);
        await Eventually.HoldsAsync(() => files.Blocked > 0, "the listing reaches the folder that hangs");
        await stopping.CancelAsync();
        await ((Func<Task>)(() => listing)).Should().ThrowAsync<OperationCanceledException>("a stop ends a listing, which has no time limit");
        files.Blocked.Should().Be(1);
        files.Answer(_workspace.GamePath("data"));

        var listed = await comparer.ListGameAsync(_workspace.GameDirectory, [], [], token);
        files.Hang(_workspace.AuthorDirectory);
        var comparing = comparer.CompareAsync(new ComparisonRequest(listed, _workspace.AuthorDirectory, []), progress: null, token);
        await files.RunOutOfTimeAsync(time);
        (await ((Func<Task>)(() => comparing)).Should().ThrowAsync<CreatorBlockedException>()).Which.Blocks.Should().ContainSingle()
            .Which.Reason.Should().Be(CreatorBlockReason.AuthorFolderUnavailable, "the folder may come back with its drive");
    }

    [Fact]
    public async Task The_stores_files_and_the_others_are_told_apart_in_the_projects_layout()
    {
        _workspace.Shipped("EmberIsles_Data/strings.bin", "original");
        _workspace.Game("EmberIsles_Data/strings.bin", "customized strings");
        _workspace.Game("EmberIsles_Data/cache/frame", "made for this screen");
        _workspace.Author("Ember Isles_Data/cache/frame", "the author's frame");
        _workspace.Author("Ember Isles_Data/strings.bin", "customized strings");

        var comparison = await _workspace.CompareAsync(layout: new FolderLayout([new FolderRename("Ember Isles_Data", "EmberIsles_Data")]));

        comparison.Files.Select(file => (file.Path, file.Difference, file.IsUnlisted, file.GameContent)).Should().Equal(
            ("Ember Isles_Data/cache/frame", FileDifference.New, true, GameContent.Unknown),
            ("Ember Isles_Data/strings.bin", FileDifference.Changed, false, GameContent.Altered));
    }

    [Fact]
    public async Task A_file_the_store_does_not_ship_here_but_ships_with_another_version_is_no_work_of_the_authors()
    {
        using var other = new Workspace();
        other.Shipped("data/voices.bin", "voices of the other version");
        _workspace.Shipped("game.exe", "program");
        _workspace.Game("data/voices.bin", "voices of the other version");
        _workspace.Author("data/voices.bin", "voices of the other version");

        var comparison = await _workspace.CompareAsync(other: other);

        comparison.Files.Should().ContainSingle().Which.Should().Match<ComparedFile>(file =>
            file.Difference == FileDifference.Identical && file.CopyOf == "data/voices.bin" && !file.RepeatsUnlisted);
    }

    [Fact]
    public async Task A_list_on_a_drive_that_does_not_answer_leaves_every_file_the_games()
    {
        _workspace.Shipped("game.exe", "program");
        _workspace.Game("cache/frame", "made for this screen");
        using var files = new HangingFileSystem(PhysicalFileSystem.Instance);
        var time = new CountingTimeProvider();
        files.Hang(_workspace.FileLists[0]);

        var listing = new FolderComparer(Workspace.Options, files, new LibraryAccess(time, files))
            .ListGameAsync(_workspace.GameDirectory, _workspace.FileLists, [], TestContext.Current.CancellationToken);
        await files.RunOutOfTimeAsync(time);
        var listed = await listing;

        (listed.StoreFiles, listed.FileCount).Should().Be((null, 2));
    }

    [Fact]
    public async Task Another_part_s_subfolder_is_not_compared()
    {
        _workspace.Author("data/strings.txt", "customized");
        _workspace.Author("addon/data/extra.txt", "the add-on's");
        _workspace.Author("addons/notes.txt", "notes");

        var comparison = await _workspace.CompareAsync(skipped: [_workspace.AuthorFile("addon")]);

        comparison.Files.Select(file => file.Path).Should().Equal("addons/notes.txt", "data/strings.txt");
    }

    private static void CreateJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", Path.GetFullPath(link), target },
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.SkipWhen(process.ExitCode != 0, "Junctions cannot be created on this machine.");
    }
}
