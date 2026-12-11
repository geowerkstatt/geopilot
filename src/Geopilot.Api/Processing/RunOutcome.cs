using Geopilot.Api.Models;
using Geopilot.Pipeline;

namespace Geopilot.Api.Processing;

/// <summary>
/// How a run ended, as the runner, or the preflight for a job the shutdown ends before its run, reports it to
/// <see cref="JobLifecycle.RunFinishedAsync"/>. The lifecycle derives the job's new state and every consequence of
/// the run from it, so the reporter only states what happened.
/// </summary>
public abstract record RunOutcome
{
    // Private, so only the cases below can derive and the set of outcomes stays closed.
    private RunOutcome()
    {
    }

    /// <summary>
    /// The kind of this outcome, as the execution protocol keeps it.
    /// </summary>
    public abstract RunOutcomeKind Kind { get; }

    /// <summary>
    /// The pipeline ran to its end and reported <paramref name="State"/>. A <see cref="ProcessingState.Failed"/>
    /// here means a step failed, by a condition or by throwing, and the step itself says why, unlike
    /// <see cref="Crashed"/>.
    /// </summary>
    public sealed record Completed(ProcessingState State) : RunOutcome
    {
        /// <inheritdoc/>
        public override RunOutcomeKind Kind => RunOutcomeKind.Completed;
    }

    /// <summary>
    /// The run exceeded the job timeout, whatever state the pipeline reported until then.
    /// </summary>
    public sealed record TimedOut : RunOutcome
    {
        /// <inheritdoc/>
        public override RunOutcomeKind Kind => RunOutcomeKind.TimedOut;
    }

    /// <summary>
    /// The run was cut short because the host shut down. A job whose run had not begun gets it too, reported by the
    /// preflight or by the runner for a job still in the processing queue.
    /// </summary>
    public sealed record ShutDown : RunOutcome
    {
        /// <inheritdoc/>
        public override RunOutcomeKind Kind => RunOutcomeKind.ShutDown;
    }

    /// <summary>
    /// An exception outside the steps aborted the run: persisting the downloads or staging the delivery files failed,
    /// or the pipeline could not be created at the start, which leaves the run without steps.
    /// <paramref name="Reason"/> is the message that goes into the execution protocol.
    /// </summary>
    public sealed record Crashed(string Reason) : RunOutcome
    {
        /// <inheritdoc/>
        public override RunOutcomeKind Kind => RunOutcomeKind.Crashed;
    }

    /// <summary>
    /// The run was cut short because the execution protocol could not record it (see
    /// <see cref="RecordingUnavailableException"/>) or because the instance aborted its job (see
    /// <see cref="JobLifecycle.Abort"/>). Like a timeout, this says nothing about the data.
    /// <paramref name="Reason"/> is the message that goes into the execution protocol.
    /// </summary>
    public sealed record Interrupted(string Reason) : RunOutcome
    {
        /// <inheritdoc/>
        public override RunOutcomeKind Kind => RunOutcomeKind.Interrupted;
    }
}
