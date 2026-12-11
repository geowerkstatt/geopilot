namespace Geopilot.Api.Models;

/// <summary>
/// How the run of a processing job ended, as the execution protocol keeps it, or <c>unknown</c> for a dead processing.
/// <c>shutDown</c> means a shutdown of geopilot ended the job, not its data: the job keeps its upload, and a client may
/// start a new job with it. Persisted as text.
/// </summary>
public enum RunOutcomeKind
{
    /// <summary>
    /// The pipeline ran to its end, also when a condition made the data fail or a step threw. The terminal state
    /// says the result.
    /// </summary>
    Completed,

    /// <summary>The run exceeded the job timeout.</summary>
    TimedOut,

    /// <summary>The host shutdown ended the job, during its run or before it began.</summary>
    ShutDown,

    /// <summary>
    /// An exception outside the steps aborted the run, for instance while persisting the downloads or staging the
    /// delivery files. A pipeline that could not be created at the start ends the run this way as well, without steps.
    /// </summary>
    Crashed,

    /// <summary>
    /// The database was unavailable for too long, during the run or already in the preflight, or the instance
    /// aborted the job.
    /// </summary>
    Interrupted,

    /// <summary>
    /// The processing is dead: no instance works on it any more and its result is unknown, for instance after
    /// geopilot was killed. Derived when the protocol is read, never stored.
    /// </summary>
    Unknown,
}
