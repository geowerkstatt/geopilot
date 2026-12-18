using Geopilot.Pipeline;

namespace Geopilot.Api.Processing;

/// <summary>
/// Represents a processing job, a pipeline run scoped to one set of uploaded files and an optional mandate.
/// The uploaded files stay in the upload storage under <paramref name="UploadId"/> until the job ends, or, when its
/// run was cancelled, until the upload session expires. Retiring the job never releases them.
/// </summary>
public record class ProcessingJob(
    Guid Id,
    Guid UploadId,
    int? MandateId,
    DateTime CreatedAt)
{
    /// <summary>
    /// The pipeline associated with this job. Instantiated when the job is created (before its files are staged)
    /// and started once staging completes, so consumers can render the pipeline's steps while preflight runs.
    /// </summary>
    public IPipeline? Pipeline { get; init; }

    /// <summary>
    /// The lifecycle state of the job.
    /// </summary>
    public ProcessingState State { get; init; } = ProcessingState.Pending;

    /// <summary>
    /// When the job reached its terminal state, or <see langword="null"/> while it is pending or running. The
    /// retention of its downloads and visualizations counts from here, so a job that waited long in the queue
    /// keeps them for the full window.
    /// </summary>
    public DateTime? FinishedAt { get; init; }

    /// <summary>
    /// Whether whoever started the run may deliver to its mandate, regardless of whether its data allow a delivery:
    /// a member of an organisation of the mandate, on a mandate that accepts deliveries. Decided once when the job
    /// starts; a run nobody may deliver is not staged, and its delivery is refused. Creating it still checks the
    /// mandate on its own.
    /// </summary>
    public bool MayDeliver { get; init; }

    /// <summary>
    /// The wish expressed at the start that geopilot creates the delivery itself, or <see langword="null"/> for a
    /// job whose delivery is created by hand, if at all. Only a machine delivery attempt carries one.
    /// </summary>
    public DeliveryIntent? DeliveryIntent { get; init; }

    /// <summary>
    /// The answers to the start inputs of its pipeline, by start input id: the file of an earlier delivery the supplier
    /// chose, checked and bound when the job started. A start input without an answer has no entry.
    /// </summary>
    public IReadOnlyDictionary<string, PreviousDeliveryAsset> StartInputs { get; init; } = new Dictionary<string, PreviousDeliveryAsset>();

    /// <summary>
    /// Why geopilot could not create the delivery of its <see cref="DeliveryIntent"/>, although the run allowed it.
    /// Whether a delivery exists is not kept here: the delivery itself is the record of that.
    /// </summary>
    public string? DeliveryFailure { get; init; }
}
