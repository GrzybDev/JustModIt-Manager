using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>The processor time that making files takes, by the author's measurement.</summary>
/// <param name="CpuSeconds">The time of all runs together.</param>
/// <param name="LongestSeconds">The time of the longest run, which no number of threads shortens.</param>
public readonly record struct StepCost(double CpuSeconds, double LongestSeconds)
{
    /// <summary>The cost of one custom operation, whose time its pieces share.</summary>
    /// <param name="cpuSeconds">The processor time of all its runs.</param>
    /// <param name="runs">Its runs.</param>
    public static StepCost Of(double cpuSeconds, IEnumerable<ModuleRun> runs) =>
        new(cpuSeconds, cpuSeconds / Math.Max(1, runs.Sum(run => run.Segments?.Count ?? 0)));

    /// <summary>The cost of several operations made in one go.</summary>
    /// <param name="costs">The cost of each.</param>
    public static StepCost Total(IReadOnlyCollection<StepCost> costs) =>
        new(costs.Sum(cost => cost.CpuSeconds), costs.Select(cost => cost.LongestSeconds).DefaultIfEmpty().Max());
}

/// <summary>Tells how long making files takes.</summary>
public static class StepTime
{
    // Threads share cores and memory and some stay free, so a computer does the work of about a third of them.
    private const double SharingFactor = 3;

    /// <summary>The time making files takes on a computer, an estimate until the work itself shows its pace.</summary>
    /// <param name="cost">What it took the author's computer.</param>
    /// <param name="threads">How many threads the computer's processor has.</param>
    /// <param name="slowness">How many times longer a run that has the processor to itself takes there.</param>
    public static TimeSpan Estimate(StepCost cost, int threads, double slowness = 1) =>
        TimeSpan.FromSeconds(Math.Max(cost.CpuSeconds * SharingFactor / threads, cost.LongestSeconds * slowness));
}

/// <summary>What each run of a job may take before it is stopped.</summary>
/// <param name="Memory">The bytes of memory a run may have.</param>
/// <param name="Temporary">The bytes the job's runs may have in their temporary folder together.</param>
/// <param name="ProcessorTime">The processor time a run may use, so a game played meanwhile, which slows it down, never ends it.</param>
public sealed record StepLimits(long Memory, long Temporary, TimeSpan ProcessorTime)
{
    /// <summary>The most memory a module can have at all, and the most bytes its temporary folder may take.</summary>
    public const long MaxBytes = 4L << 30;

    private const long SpareBytes = 64 << 20;
    private const long RunnerBytesPerRun = 100_000_000;
    private const double TimesTheAuthors = 20;

    private static readonly TimeSpan ShortestProcessorTime = TimeSpan.FromMinutes(30);

    /// <summary>The limits for players, with room above what the author's computer needed.</summary>
    /// <param name="measured">What the operation took there.</param>
    /// <param name="runs">The operation's runs, whose pieces share its time.</param>
    public static StepLimits For(StepMeasure measured, IEnumerable<ModuleRun> runs) =>
        new(WithRoom(measured.MemoryBytes), WithRoom(measured.TemporaryBytes),
            TimeSpan.FromSeconds(Math.Max(ShortestProcessorTime.TotalSeconds, TimesTheAuthors * StepCost.Of(measured.CpuSeconds, runs).LongestSeconds)));

    /// <summary>The most bytes a file may have for players while it is made, since some tools reserve room and cut the file at the end.</summary>
    /// <param name="size">The finished file's size.</param>
    public static long ForOutput(long size) => (2 * size) + SpareBytes;

    /// <summary>How many runs may go on at once on this computer, so it stays usable and no run lacks memory.</summary>
    /// <param name="memoryBytes">The most memory one run takes.</param>
    /// <param name="isBackground">The work was not asked for by the player, so it leaves half of that free.</param>
    public static int RunsAtOnce(long memoryBytes, bool isBackground) =>
        RunsAtOnce(memoryBytes, Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, isBackground);

    /// <summary>How many runs may go on at once on a computer.</summary>
    /// <param name="memoryBytes">The most memory one run takes.</param>
    /// <param name="threads">How many threads the computer's processor has.</param>
    /// <param name="computerMemory">The computer's memory in bytes.</param>
    /// <param name="isBackground">The work leaves half of that free.</param>
    internal static int RunsAtOnce(long memoryBytes, int threads, long computerMemory, bool isBackground)
    {
        var byMemory = ((computerMemory / 2) - (1L << 30)) / (memoryBytes + RunnerBytesPerRun);
        return (int)Math.Max(1, Math.Min(threads - 2, byMemory) / (isBackground ? 2 : 1));
    }

    private static long WithRoom(long bytes) => Math.Min(MaxBytes, (2 * Math.Min(bytes, MaxBytes)) + SpareBytes);
}
