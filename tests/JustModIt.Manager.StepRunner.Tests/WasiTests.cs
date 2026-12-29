using System.Text;
using JustModIt.Manager.StepRunner.Tests.TestSupport;

namespace JustModIt.Manager.StepRunner.Tests;

public sealed class WasiTests : IDisposable
{
    private const string Output = "/out/video.mp4";

    private readonly JobFiles _job = new();

    public void Dispose() => _job.Dispose();

    [Fact]
    public void Inputs_cannot_be_changed_and_only_results_and_files_of_its_own_are_written()
    {
        using var guest = new Guest(_job.Create());

        guest.ReadText("/in/video.mp4").Should().Be("a film");
        guest.ReadText("/pkg/lines/b/2.txt").Should().Be("second line");
        foreach (var flags in new[] { default, OpenFlags.Empty, OpenFlags.Create, OpenFlags.Create | OpenFlags.Empty })
        {
            guest.Open("/in/video.mp4", flags, writes: true, out _).Should().Be(Errno.RoFs, "the game's file is not the module's");
        }

        guest.Open("/in/video.mp4", OpenFlags.Empty, writes: false, out _).Should().Be(Errno.RoFs, "emptying a file changes it");
        guest.Write(guest.Open("/in/video.mp4"), "altered").Should().Be(Errno.BadF);
        guest.SetLength(guest.Open("/in/video.mp4"), 0).Should().Be(Errno.Inval);
        guest.Remove("/in/video.mp4").Should().Be(Errno.RoFs);
        guest.Rename("/in/video.mp4", "/tmp/video.mp4").Should().Be(Errno.RoFs);
        guest.Rename(Output, "/in/video.mp4").Should().Be(Errno.NoEnt, "the result is not made yet");
        foreach (var path in new[] { "/new", "/in/new", "/pkg/new", "/pkg/lines/new" })
        {
            guest.Open(path, OpenFlags.Create, writes: true, out _).Should().Be(Errno.RoFs, "{0} would lie outside the module's folders", path);
            guest.CreateFolder(path).Should().Be(Errno.RoFs);
        }

        guest.CreateFolder("/out").Should().Be(Errno.Exist, "a tool that makes its folders first goes on where they are there");
        guest.Open("/tmp/missing/new", OpenFlags.Create, writes: true, out _).Should().Be(Errno.NoEnt);
        guest.Write(guest.Open("/tmp/part", OpenFlags.Create), "a part").Should().Be(Errno.Success);
        guest.CreateFolder("/out/own").Should().Be(Errno.Success);
        guest.Write(guest.Open("/out/own/note", OpenFlags.Create), "a note").Should().Be(Errno.Success);
        guest.Rename("/tmp/part", Output).Should().Be(Errno.Success);

        guest.ReadText(Output).Should().Be("a part");
        guest.ReadText("/out/own/note").Should().Be("a note");
        guest.RemoveFolder("/out/own").Should().Be(Errno.NotEmpty);
        _job.Read("video.mp4").Should().Be("a film");
        _job.Read("made.mp4").Should().Be("a part");
    }

    [Theory]
    [InlineData("/out/../in/../../../in/video.mp4", true)]
    [InlineData("in/./video.mp4", true)]
    [InlineData("/../../etc/passwd", false)]
    [InlineData("/out/..\\in\\video.mp4", false)]
    [InlineData("C:\\Windows\\win.ini", false)]
    [InlineData("/out/C:/Windows/win.ini", false)]
    [InlineData("/proc/self/fd/3", false)]
    [InlineData("/IN/video.mp4", false)]
    public void Paths_that_climb_out_find_nothing(string path, bool isFound)
    {
        using var guest = new Guest(_job.Create());

        guest.Open(path, 0, writes: false, out _).Should().Be(isFound ? Errno.Success : Errno.NoEnt);
    }

    [Fact]
    public void There_are_no_links_and_no_sockets()
    {
        using var guest = new Guest(_job.Create());

        guest.Link("/in/video.mp4", "/tmp/link").Should().Be(Errno.NotSup);
        guest.SymbolicLink("/etc", "/tmp/link").Should().Be(Errno.NotSup);
        guest.Accept().Should().Be(Errno.NotSup);
    }

    [Fact]
    public void A_result_and_the_temporary_files_cannot_grow_past_their_limits()
    {
        using var files = _job.Create(outputLimit: 10, temporaryLimit: 2 * TemporaryFile.BlockSize);
        using var guest = new Guest(files);
        var result = guest.Open(Output, OpenFlags.Create);
        var part = guest.Open("/tmp/part", OpenFlags.Create);

        guest.Write(result, "ten bytes.").Should().Be(Errno.Success);
        files.IsOutputTooLong.Should().BeFalse();
        guest.Write(result, "x", offset: 10).Should().Be(Errno.FBig);
        guest.SetLength(result, 11).Should().Be(Errno.FBig);
        files.IsOutputTooLong.Should().BeTrue();
        guest.SetLength(part, 1L << 40).Should().Be(Errno.NoSpc);
        guest.SetLength(part, long.MaxValue).Should().Be(Errno.NoSpc);
        guest.Write(part, "x", offset: long.MaxValue).Should().Be(Errno.FBig);
        guest.SetLength(part, 2 * TemporaryFile.BlockSize).Should().Be(Errno.Success, "what was refused took no room");
        guest.Write(guest.Open("/tmp/other", OpenFlags.Create), "x").Should().Be(Errno.NoSpc);
        guest.Remove("/tmp/part").Should().Be(Errno.Success);
        guest.Close(part).Should().Be(Errno.Success);
        guest.Write(guest.Open("/tmp/other", OpenFlags.Create), "x").Should().Be(Errno.Success);

        _job.Read("made.mp4").Should().Be("ten bytes.");
        files.TemporaryBytes.Should().Be(2 * TemporaryFile.BlockSize);
    }

    [Fact]
    public void Nothing_before_the_start_of_a_file_is_read_or_written()
    {
        using var other = new Guest(_job.Create());
        var theirs = other.Open("/tmp/theirs", OpenFlags.Create);
        other.Write(theirs, new string('x', TemporaryFile.BlockSize)).Should().Be(Errno.Success);
        using var guest = new Guest(_job.Create());
        var own = guest.Open("/tmp/own", OpenFlags.Create);
        guest.Write(own, "own").Should().Be(Errno.Success);

        foreach (var file in new[] { own, guest.Open(Output, OpenFlags.Create), guest.Open("/in/video.mp4") })
        {
            guest.TryRead(file, offset: -100).Should().Be(Errno.Inval);
            guest.TryRead(file, offset: long.MaxValue).Should().Be(Errno.Success, "past the end there is nothing, however far");
            guest.Write(file, "ours", offset: -50).Should().Be(Errno.Inval);
            guest.SetLength(file, -1000).Should().Be(Errno.Inval);
        }

        guest.ReadText("/tmp/own").Should().Be("own");
        other.Read(theirs).Should().OnlyContain(value => value == (byte)'x');
    }

    [Fact]
    public void The_clock_random_numbers_times_listings_and_inodes_are_the_same_in_every_run()
    {
        var looks = Enumerable.Range(0, 2).Select(_ =>
        {
            using var job = new JobFiles();
            using var guest = new Guest(job.Create());
            guest.Close(guest.Open("/tmp/z", OpenFlags.Create));
            guest.Close(guest.Open("/tmp/B", OpenFlags.Create));
            return (Clock: guest.Clock(), Random: Convert.ToHexString(guest.Random(12)), Names: string.Join(' ', guest.List("/tmp").Concat(guest.List("/"))),
                Input: string.Join(' ', guest.Stat("/in/video.mp4")), Own: string.Join(' ', guest.Stat("/tmp/z")), Root: guest.Stat("/")[1]);
        }).ToList();

        looks[1].Should().Be(looks[0]);
        // Packages keep what these gave their authors, so none may ever change.
        looks[0].Should().Be((1_700_000_000_000_001_000, "AD763674EC79CFEA8B8E1503", "B z in out pkg tmp",
            "1 -882982432705011364 4 1 6 0 0 0", "1 7836585362275452370 4 1 0 0 0 0", -5808620644828345858));
    }

    [Fact]
    public void Gaps_read_as_zeros_whatever_another_run_left_in_the_room_they_get()
    {
        using (var earlier = new Guest(_job.Create()))
        {
            earlier.Write(earlier.Open("/tmp/secret", OpenFlags.Create), new string('x', 100_000)).Should().Be(Errno.Success);
            earlier.Remove("/tmp/secret").Should().Be(Errno.Success);
        }

        using var guest = new Guest(_job.Create());
        var part = guest.Open("/tmp/part", OpenFlags.Create);
        guest.Write(part, "end", offset: 70_000).Should().Be(Errno.Success);
        guest.SetLength(part, 90_000).Should().Be(Errno.Success);
        guest.SetLength(part, 70_001).Should().Be(Errno.Success);
        guest.SetLength(part, 90_000).Should().Be(Errno.Success);
        guest.Write(part, "", offset: 95_000).Should().Be(Errno.Success);
        var result = guest.Open(Output, OpenFlags.Create);
        guest.Write(result, "end", offset: 5).Should().Be(Errno.Success);

        var bytes = guest.Read(part);
        bytes.Should().HaveCount(90_000);
        bytes.Select((value, index) => (value, index)).Where(item => item.value != 0).Should().Equal(((byte)'e', 70_000));
        guest.ReadText(Output).Should().Be("\0\0\0\0\0end");
    }

    [Theory]
    [InlineData("/tmp/part")]
    [InlineData(Output)]
    public void A_removed_file_stays_as_it_is_until_it_is_closed(string path)
    {
        using var files = _job.Create(temporaryLimit: TemporaryFile.BlockSize);
        using var guest = new Guest(files);
        var part = guest.Open(path, OpenFlags.Create);
        guest.Write(part, "a part");
        var reader = guest.Open(path);

        guest.Remove(path).Should().Be(Errno.Success);
        guest.Open(path, 0, writes: false, out _).Should().Be(Errno.NoEnt);
        guest.Write(part, "A").Should().Be(Errno.Success);
        guest.Close(part);

        Encoding.UTF8.GetString(guest.Read(reader)).Should().Be("A part");
        _job.Read("made.mp4").Should().BeEmpty("no path leads to the file any more");
        guest.Write(guest.Open("/tmp/next", OpenFlags.Create), "x").Should().Be(Errno.NoSpc, "the removed file still has the only room there is");
        guest.Close(reader);
        guest.Write(guest.Open("/tmp/next", OpenFlags.Create), "x").Should().Be(Errno.Success);
    }

    [Fact]
    public void Whoever_has_a_file_open_goes_on_with_it_where_it_was_moved()
    {
        using var guest = new Guest(_job.Create());
        var part = guest.Open("/tmp/part", OpenFlags.Create);
        guest.Write(part, "a part");
        var earlier = guest.Open(Output, OpenFlags.Create);
        guest.Write(earlier, "an earlier film");

        guest.Rename("/tmp/part", Output).Should().Be(Errno.Success);
        guest.Write(part, "A").Should().Be(Errno.Success);
        guest.Write(earlier, "x").Should().Be(Errno.Success);
        _job.Read("made.mp4").Should().Be("A part");
        Encoding.UTF8.GetString(guest.Read(earlier)).Should().Be("xn earlier film");

        guest.Rename(Output, "/out/kept.mp4").Should().Be(Errno.Success);
        guest.Write(part, "THE").Should().Be(Errno.Success);
        guest.ReadText("/out/kept.mp4").Should().Be("THEart");
        _job.Read("made.mp4").Should().BeEmpty();
    }

    [Fact]
    public void How_much_of_the_inputs_is_read_counts_every_part_once_wherever_a_run_starts()
    {
        using var files = _job.Create(new string('a', 4000));
        var film = files.Get("/in/video.mp4")!;

        // An index at the film's end, then two pieces, the first of them twice.
        film.Read(new byte[400], 3600);
        film.Read(new byte[1000], 0);
        film.Read(new byte[1000], 2000);
        film.Read(new byte[1000], 0);

        files.ReadShare.Should().Be(2400d / (4000 + "first line".Length + "second line".Length));
    }

    [Fact]
    public void A_result_is_there_only_once_the_module_made_it()
    {
        using var guest = new Guest(_job.Create());

        guest.List("/out").Should().BeEmpty();
        guest.Close(guest.Open(Output, OpenFlags.Create | OpenFlags.New));
        guest.Open(Output, OpenFlags.Create | OpenFlags.New, writes: true, out _).Should().Be(Errno.Exist);
        guest.Remove(Output).Should().Be(Errno.Success);
        var result = guest.Open(Output, OpenFlags.Create | OpenFlags.New);
        guest.Write(result, "a film");
        guest.Close(result);

        _job.Read("made.mp4").Should().Be("a film");
    }

    [Fact]
    public void A_folder_can_be_emptied_while_it_is_read()
    {
        using var guest = new Guest(_job.Create());
        List<string> names = [.. Enumerable.Range(10, 20).Select(number => $"file{number}")];
        names.ForEach(name => guest.Close(guest.Open($"/tmp/{name}", OpenFlags.Create)));

        guest.List("/tmp", name => guest.Remove($"/tmp/{name}")).Should().Equal(names);

        guest.List("/tmp").Should().BeEmpty();
    }

    [Fact]
    public void A_wait_ends_at_once_and_moves_the_clock_to_its_end()
    {
        using var guest = new Guest(_job.Create());
        var before = guest.Clock();

        guest.Wait(TimeSpan.FromHours(5));

        (guest.Clock() - before).Should().Be((long)TimeSpan.FromHours(5).TotalNanoseconds + 1000);
    }
}
