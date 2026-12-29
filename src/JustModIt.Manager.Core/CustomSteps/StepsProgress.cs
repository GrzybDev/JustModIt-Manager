using JustModIt.Manager.Core.Jobs;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>Turns how far each custom step is into the job's progress: the file it makes, how much is done and the time left.</summary>
internal sealed class StepsProgress
{
    private readonly JobContext _job;
    private readonly List<PendingStep> _steps;
    private readonly TimeSpan _estimate;
    private readonly StepsPace _pace;

    /// <summary>Starts with the estimate for all steps.</summary>
    /// <param name="job">The job that shows the progress.</param>
    /// <param name="steps">The steps it runs.</param>
    /// <param name="time">Measures the pace.</param>
    public StepsProgress(JobContext job, IEnumerable<PendingStep> steps, TimeProvider time)
    {
        _job = job;
        _steps = [.. steps];
        _estimate = StepTime.Estimate(
            StepCost.Total([.. _steps.Select(step => StepCost.Of(step.Result.Measured.CpuSeconds, step.Step.Runs))]), Environment.ProcessorCount);
        _pace = new StepsPace([.. _steps.Select(step => Math.Max(1, step.Result.Measured.CpuSeconds))], time);
        Report();
    }

    /// <summary>Notes how far a step is; one that is not made in this go counts as done.</summary>
    /// <param name="step">The step.</param>
    /// <param name="fraction">From 0 to 1.</param>
    public void Report(PendingStep step, double fraction)
    {
        _pace.Report(_steps.FindIndex(item => ReferenceEquals(item, step)), fraction);
        Report();
    }

    private void Report()
    {
        var current = _steps[_pace.Current];
        _job.ReportStep(new StepProgress(current.File, 1 + _steps.Take(_pace.Current).Sum(step => step.Step.Outputs.Count),
            _steps.Sum(step => step.Step.Outputs.Count), current.Step.Title), _pace.Fraction, _pace.TimeLeft ?? _estimate * (1 - _pace.Fraction));
    }
}
