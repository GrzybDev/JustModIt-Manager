using System.Text;
using Microsoft.Win32.SafeHandles;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>What the app knows of a job that the step runner works on.</summary>
/// <param name="index">The job's index in the call.</param>
/// <param name="job">The job.</param>
/// <param name="progress">Receives how far it is; may be null.</param>
internal sealed class JobState(int index, ModuleJob job, IProgress<ModuleProgress>? progress)
{
    private const int MaxLogLength = 64 << 10;

    private readonly StringBuilder _log = new();
    private readonly Dictionary<int, TimeSpan> _going = [];
    private List<SafeFileHandle> _outputs = [];
    private TimeSpan _processorTime;
    private double _fraction;
    private int _ended;

    public int Index => index;

    public ModuleJob Job => job;

    public int RunCount { get; } = job.Stages.Sum(stage => stage.Runs.Count);

    /// <summary>How many of its runs go on.</summary>
    public int GoingCount => _going.Count;

    /// <summary>Whether one of its runs used more processor time than it may.</summary>
    public bool IsOverTime => _going.Values.Any(time => time > job.Limits.ProcessorTime);

    /// <summary>Whether one of its outputs is longer than the runner lets a module make it.</summary>
    public bool IsOutputTooLong =>
        _outputs.Zip(job.Outputs).Any(output => RandomAccess.GetLength(output.First) > output.Second.Limit);

    /// <summary>Forgets an earlier try.</summary>
    /// <param name="outputs">Its outputs, empty, in the job's order.</param>
    public void Start(IEnumerable<SafeFileHandle> outputs)
    {
        _log.Clear();
        _going.Clear();
        _processorTime = TimeSpan.Zero;
        _ended = 0;
        _outputs = [.. outputs];
    }

    /// <summary>Closes its outputs, so others can move them.</summary>
    public void CloseOutputs() => _outputs.ForEach(output => output.Dispose());

    /// <summary>Notes that a run began.</summary>
    /// <param name="run">Its number.</param>
    public void Begin(int run)
    {
        if (_going.Count < RunCount)
        {
            _going[run] = TimeSpan.Zero;
        }
    }

    /// <summary>Notes that a run ended.</summary>
    /// <param name="run">Its number.</param>
    public void End(int run)
    {
        if (_going.Remove(run))
        {
            Advance((double)++_ended / RunCount);
        }
    }

    /// <summary>Adds processor time to each run that goes on.</summary>
    /// <param name="time">The time each used.</param>
    public void Use(TimeSpan time)
    {
        foreach (var run in _going.Keys)
        {
            _going[run] += time;
            _processorTime += time;
        }
    }

    /// <summary>Tells how far the job is, unless it was further already.</summary>
    /// <param name="fraction">From 0 to 1.</param>
    public void Advance(double fraction)
    {
        if (fraction > _fraction)
        {
            _fraction = Math.Min(1, fraction);
            progress?.Report(new ModuleProgress(index, _fraction));
        }
    }

    /// <summary>Adds a line to the log, of which the end is kept.</summary>
    /// <param name="line">The line, whose control characters must not reach a log or the window.</param>
    public void Log(string line)
    {
        _log.Append(string.Concat(line.Select(character => char.IsControl(character) ? ' ' : character))).Append('\n');
        if (_log.Length > MaxLogLength)
        {
            _log.Remove(0, _log.Length - MaxLogLength);
        }
    }

    /// <summary>How the job ended.</summary>
    /// <param name="problem">Why it failed; null when every run ended well.</param>
    /// <param name="memoryBytes">The most memory one run took.</param>
    /// <param name="temporaryBytes">The most bytes of the temporary file it held.</param>
    public ModuleOutcome OutcomeOf(StepProblem? problem, long memoryBytes = 0, long temporaryBytes = 0) =>
        new(problem, _log.ToString(), _processorTime.TotalSeconds, memoryBytes, temporaryBytes);
}
