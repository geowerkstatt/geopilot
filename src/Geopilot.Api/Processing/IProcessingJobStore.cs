using Geopilot.Pipeline;
using Geopilot.PipelineCore.Pipeline;
using System.Threading.Channels;

namespace Geopilot.Api.Processing;

/// <summary>
/// Managed store for <see cref="ProcessingJob"/> instances. Provides create, read and update operations.
/// Implementations must be thread safe.
/// </summary>
public interface IProcessingJobStore
{
    /// <summary>
    /// Channel reader for the processing queue. Yields <see cref="ProcessingWorkItem"/> instances (a pipeline plus
    /// its staged files) ready for execution. The job's lifecycle state is reflected on the pipeline itself;
    /// consumers do not need to report a result back.
    /// </summary>
    ChannelReader<ProcessingWorkItem> ProcessingQueue { get; }

    /// <summary>
    /// Retrieves a <see cref="ProcessingJob"/> by its id.
    /// </summary>
    /// <param name="jobId">The id of the processing job.</param>
    /// <returns>The job, or <see langword="null"/> when no job with the specified id exists.</returns>
    ProcessingJob? GetJob(Guid jobId);

    /// <summary>
    /// Returns the ids of all known jobs. Used by the cleanup service, which cannot rely on a job
    /// leaving a directory behind: an uploaded file is only fetched once a step reads it.
    /// </summary>
    IReadOnlyCollection<Guid> GetJobIds();

    /// <summary>
    /// Creates and stores a new <see cref="ProcessingJob"/> for the specified upload. Whether the upload may get a job
    /// is not checked here: <see cref="JobLifecycle.StartAsync"/> refuses an upload whose run is still alive, on
    /// whichever instance.
    /// </summary>
    /// <param name="uploadId">The upload whose files the job processes.</param>
    /// <param name="mayDeliver">Whether whoever started the run may deliver to its mandate, see <see cref="ProcessingJob.MayDeliver"/>.</param>
    /// <param name="deliveryIntent">The wish that geopilot creates the delivery itself, see
    /// <see cref="ProcessingJob.DeliveryIntent"/>; <see langword="null"/> for a job without one.</param>
    /// <param name="startInputs">The checked answers to the start inputs of its pipeline, see
    /// <see cref="ProcessingJob.StartInputs"/>; <see langword="null"/> for a job without answers.</param>
    ProcessingJob CreateJob(Guid uploadId, bool mayDeliver, DeliveryIntent? deliveryIntent = null, IReadOnlyDictionary<string, PreviousDeliveryAsset>? startInputs = null);

    /// <summary>
    /// Marks the job as failed (e.g. a preflight failure before a pipeline could be created) and reports
    /// whether it happened, instead of throwing when the transition is not allowed. There is no throwing
    /// counterpart: a job is only ever marked as failed by a caller that is already handling a failure, and
    /// such a caller cannot afford a second exception, because it escapes to the hosting background service
    /// and stops the host instead of recording the failure.
    /// </summary>
    /// <param name="jobId">The job to mark as failed.</param>
    /// <returns><see langword="true"/> when the job was marked as failed; <see langword="false"/> when it is
    /// unknown or already in a terminal state, in which case it is left untouched.</returns>
    bool TryMarkAsFailed(Guid jobId);

    /// <summary>
    /// Marks the job as cancelled (e.g. a preflight the execution protocol could not record) and reports whether it
    /// happened, instead of throwing when the transition is not allowed, for the reason given on
    /// <see cref="TryMarkAsFailed"/>.
    /// </summary>
    /// <param name="jobId">The job to mark as cancelled.</param>
    /// <returns><see langword="true"/> when the job was marked as cancelled; <see langword="false"/> when it is
    /// unknown or already in a terminal state, in which case it is left untouched.</returns>
    bool TryMarkAsCancelled(Guid jobId);

    /// <summary>
    /// Transitions the running job to the terminal state its pipeline ended in and reports whether it happened,
    /// instead of throwing when the transition is not allowed, for the reason given on
    /// <see cref="TryMarkAsFailed"/>. A job that is still pending can only move to
    /// <see cref="ProcessingState.Cancelled"/>, which is how a host shutdown ends it before its run began. The
    /// caller has to pass a state it already knows to be terminal: that argument check still throws, because a
    /// wrong state is a defect at the call site.
    /// </summary>
    /// <param name="jobId">The job whose pipeline has finished.</param>
    /// <param name="pipelineState">
    /// The terminal state the pipeline ended in. Must be one of <see cref="ProcessingState.Success"/>,
    /// <see cref="ProcessingState.Warning"/>, <see cref="ProcessingState.DeliveryRestriction"/>,
    /// <see cref="ProcessingState.Failed"/>, or <see cref="ProcessingState.Cancelled"/>.
    /// </param>
    /// <returns><see langword="true"/> when the job was transitioned; <see langword="false"/> when it is
    /// unknown or the transition is not allowed, in which case it is left untouched.</returns>
    /// <exception cref="ArgumentOutOfRangeException">If <paramref name="pipelineState"/> is not a terminal
    /// state, which is a defect at the call site rather than a job that moved on.</exception>
    bool TryPipelineFinished(Guid jobId, ProcessingState pipelineState);

    /// <summary>
    /// Associates the given <paramref name="pipeline"/> with the job at creation time, without queuing it.
    /// The pipeline is started only later via <see cref="EnqueueForProcessing"/>, once its files have been staged.
    /// </summary>
    /// <exception cref="ArgumentException">If no job with the <paramref name="jobId"/> was found, or <paramref name="pipeline"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">If the job already has a pipeline or has been marked failed.</exception>
    ProcessingJob AttachPipeline(Guid jobId, IPipeline pipeline, int mandateId);

    /// <summary>
    /// Queues the job's already-attached pipeline for execution together with its staged <paramref name="files"/> and
    /// the answers to its start inputs, transitioning the job to <see cref="ProcessingState.Running"/>.
    /// </summary>
    /// <exception cref="ArgumentException">If no job with the <paramref name="jobId"/> was found, or <paramref name="files"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">If no pipeline is attached or the job is no longer pending.</exception>
    ProcessingJob EnqueueForProcessing(Guid jobId, IReadOnlyList<IPipelineFile> files);

    /// <summary>
    /// Records why geopilot could not create the delivery of the job's <see cref="ProcessingJob.DeliveryIntent"/>. A job
    /// that is gone was retired meanwhile, and nobody is left to read the reason, so it is ignored.
    /// </summary>
    /// <param name="jobId">The job whose delivery could not be created.</param>
    /// <param name="reason">The one sentence the caller of the machine delivery gets to read.</param>
    void RecordDeliveryFailure(Guid jobId, string reason);

    /// <summary>
    /// Removes the job from the store. Its pipeline is left alone: whoever ends a job disposes it, exactly once.
    /// </summary>
    bool RemoveJob(Guid jobId);
}
