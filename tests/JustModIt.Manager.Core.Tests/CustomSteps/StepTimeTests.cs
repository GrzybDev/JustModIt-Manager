using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Tests.CustomSteps;

public sealed class StepTimeTests
{
    private static readonly ModuleRun Whole = new("tool", []);
    private static readonly ModuleRun Cut = new("tool", [], new StepSegments(60, 10));

    [Fact]
    public void A_run_that_cannot_be_cut_is_not_told_as_shorter_than_it_is()
    {
        var whole = StepCost.Of(600, [Whole]);
        var cut = StepCost.Of(600, [Cut, Whole]);

        StepTime.Estimate(whole, threads: 64).Should().Be(TimeSpan.FromMinutes(10));
        StepTime.Estimate(whole, threads: 4, slowness: 2.7).Should().Be(TimeSpan.FromMinutes(27));
        StepTime.Estimate(cut, threads: 30).Should().Be(TimeSpan.FromMinutes(1));
        StepTime.Estimate(StepCost.Total([cut, whole]), threads: 64).Should().Be(TimeSpan.FromMinutes(10), "the whole one goes on beside the pieces");
    }

    [Fact]
    public void Limits_leave_room_for_slower_computers_and_runs_leave_room_for_the_player()
    {
        const long Gigabyte = 1L << 30;

        StepLimits.For(new StepMeasure(60_000, 100 << 20, 3 * Gigabyte), [Cut, Whole]).Should()
            .Be(new StepLimits(264 << 20, 4 * Gigabyte, TimeSpan.FromSeconds(20_000)));
        StepLimits.For(new StepMeasure(60, 0, 0), [Whole]).ProcessorTime.Should().Be(TimeSpan.FromMinutes(30));
        StepLimits.RunsAtOnce(200_000_000, threads: 16, 64 * Gigabyte, isBackground: false).Should().Be(14);
        StepLimits.RunsAtOnce(200_000_000, threads: 16, 64 * Gigabyte, isBackground: true).Should().Be(7);
        StepLimits.RunsAtOnce(200_000_000, threads: 16, 4 * Gigabyte, isBackground: false).Should().Be(3);
        StepLimits.RunsAtOnce(200_000_000, threads: 2, 2 * Gigabyte, isBackground: true).Should().Be(1);
    }
}
