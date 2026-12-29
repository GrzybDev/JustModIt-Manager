namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>How far steps that go on side by side are together, and how long the rest takes at their pace.</summary>
/// <param name="weights">How much of the work each step is, in any unit.</param>
/// <param name="time">Measures the pace.</param>
public sealed class StepsPace(IReadOnlyList<double> weights, TimeProvider time)
{
    // Before that, the pace says more about the start of the modules than about the work.
    private const double SettledFraction = 0.03;
    private static readonly TimeSpan SettlingTime = TimeSpan.FromSeconds(15);

    private readonly double[] _done = new double[weights.Count];
    private readonly long _started = time.GetTimestamp();

    /// <summary>The first unfinished step, which stands for all that go on; the last one once all are finished.</summary>
    public int Current => Array.FindIndex(_done, done => done < 1) is >= 0 and var unfinished ? unfinished : _done.Length - 1;

    /// <summary>How much of the work is done, from 0 to 1.</summary>
    public double Fraction => _done.Zip(weights, (done, weight) => done * weight).Sum() / weights.Sum();

    /// <summary>How long the rest takes; null while the work has not shown its pace yet.</summary>
    public TimeSpan? TimeLeft => time.GetElapsedTime(_started) is var elapsed && elapsed >= SettlingTime && Fraction is >= SettledFraction and var done
        ? elapsed * ((1 - done) / done) : null;

    /// <summary>Notes how far a step is.</summary>
    /// <param name="step">Its place among the weights.</param>
    /// <param name="fraction">From 0 to 1.</param>
    public void Report(int step, double fraction) => _done[step] = fraction;
}
