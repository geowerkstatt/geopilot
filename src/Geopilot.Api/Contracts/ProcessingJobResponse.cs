using Geopilot.Api.Models;
using Geopilot.Pipeline;
using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Api.Contracts;

/// <summary>
/// The DTO for a processing job.
/// </summary>
/// <param name="JobId">The unique id of the processing job.</param>
/// <param name="State">The aggregated state of the underlying processing pipeline.</param>
/// <param name="RunOutcome">How the run ended, from the execution protocol. <see langword="null"/> while the job runs,
/// after a failed preflight and for a job that ended before geopilot recorded it. <c>shutDown</c> means a shutdown of
/// geopilot ended the job, not its data, and a client may start a new job with the same upload. <c>unknown</c> means the
/// processing is dead: no instance works on it any more and its result is unknown; the state is then <c>cancelled</c>.</param>
/// <param name="FailureNotice">Why the processing ended without a result of its steps: a fixed text with the job id as
/// the reference for support, never the text of an exception. So far only a dead processing has one, with the run
/// outcome <c>unknown</c>; otherwise <see langword="null"/>.</param>
/// <param name="MandateId">The id of the mandate the job is running for, or <see langword="null"/> if no mandate has been associated yet.</param>
/// <param name="PipelineName">The localized display name of the pipeline. Empty if no pipeline has been associated yet.</param>
/// <param name="Steps">The result of each pipeline step, in execution order.</param>
public record ProcessingJobResponse(
    Guid JobId,
    ProcessingState State,
    RunOutcomeKind? RunOutcome,
    LocalizedText? FailureNotice,
    int? MandateId,
    LocalizedText PipelineName,
    IList<StepResultResponse> Steps);
