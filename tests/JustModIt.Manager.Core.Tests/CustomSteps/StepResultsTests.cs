using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace JustModIt.Manager.Core.Tests.CustomSteps;

public sealed class StepResultsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Results_of_installs_stay_and_the_others_go_a_week_after_their_last_use()
    {
        var results = new StepResults(_temp.Path, _time);
        var installed = await AddAsync(results, "installed film");
        var used = await AddAsync(results, "film of a job that failed");
        var unused = await AddAsync(results, "film of a job that was cancelled");
        _time.Advance(TimeSpan.FromDays(4));
        await results.OpenRead(used.Sha256).DisposeAsync();
        _time.Advance(TimeSpan.FromDays(4));

        await results.PruneAsync(new HashSet<string> { installed.Sha256 }, Token);

        new[] { installed, used, unused }.Select(results.Has).Should().Equal(true, true, false);
    }

    [Fact]
    public async Task Clearing_keeps_only_what_installs_list_and_drops_the_app_s_modules()
    {
        var results = new StepResults(_temp.Path, _time);
        var installed = await AddAsync(results, "installed film");
        var other = await AddAsync(results, "film of a job that failed");
        var module = _temp.Write("modules/" + new string('a', 64), "module");

        await results.ClearAsync(new HashSet<string> { installed.Sha256 }, Token);

        (results.Has(installed), results.Has(other), File.Exists(module)).Should().Be((true, false, false));
    }

    [Theory]
    [InlineData(35, true)]
    [InlineData(25, false)]
    public async Task Past_the_limit_the_longest_unused_go_first_also_those_of_installs(long limit, bool keepsLongestUnused)
    {
        var results = new StepResults(_temp.Path, _time, limit);
        List<FileContent> films = [];
        foreach (var name in new[] { "film one..", "film two..", "film three", "film four." })
        {
            films.Add(await AddAsync(results, name));
            _time.Advance(TimeSpan.FromDays(3));
        }

        await results.PruneAsync(new HashSet<string> { films[0].Sha256, films[2].Sha256 }, Token);

        films.Select(results.Has).Should().Equal([keepsLongestUnused, false, true, true], "the second belongs to no install and is over a week old");
    }

    [Theory]
    [InlineData("MZ and the rest of a program", StepProblem.ModuleFailed)]
    [InlineData("\u007fELF and the rest of a program", StepProblem.ModuleFailed)]
    [InlineData("#!/bin/sh", StepProblem.ModuleFailed)]
    [InlineData("a film, altered.", StepProblem.ResultDiffers)]
    [InlineData("", StepProblem.ResultDiffers)]
    public async Task A_file_that_starts_like_a_program_or_holds_other_bytes_never_enters(string made, StepProblem problem)
    {
        var results = new StepResults(_temp.Path, _time);
        var content = TestPackage.ContentOf(problem == StepProblem.ResultDiffers ? "a film as it was" : made);

        (await results.AddAsync(_temp.Write("work/film.mp4", made), content, Token)).Should().Be(problem);

        results.Has(content).Should().BeFalse();
        _temp.Files().Should().Equal(Path.Combine("work", "film.mp4"));
    }

    private async Task<FileContent> AddAsync(StepResults results, string text)
    {
        var content = TestPackage.ContentOf(text);
        (await results.AddAsync(_temp.Write("work/film.mp4", text), content, Token)).Should().BeNull();
        return content;
    }
}
