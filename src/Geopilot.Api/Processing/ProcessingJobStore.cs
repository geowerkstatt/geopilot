using Geopilot.Api.Exceptions;
using Geopilot.Pipeline;
using Geopilot.PipelineCore.Pipeline;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Geopilot.Api.Processing;

/// <summary>
/// Stores, retrieves and updates <see cref="ProcessingJob"/> instances in memory in a thread-safe manner.
/// </summary>
/// <remarks>
/// Jobs and the processing queue are process-local, so the API has to run as exactly one instance. A second
/// instance does not see the jobs of the first one: a status request routed to the wrong instance answers 404,
/// so jobs appear to vanish at random while their pipeline runs where nobody asks for it. The state is not
/// persisted because a running <see cref="IPipeline"/> owns processor instances and temporary directories that
/// cannot be serialized, so recovery would mean re-running a job from its uploaded files rather than resuming
/// it. Running more than one instance therefore requires a persisted job store and shared file storage first.
/// </remarks>
public class ProcessingJobStore : IProcessingJobStore
{
    private readonly ConcurrentDictionary<Guid, ProcessingJob> jobs = new();

    // Makes checking for an active job of the upload and adding the new one a single step.
    private readonly object createLock = new();

    // Unbounded on purpose: every queued job still holds its upload, so Upload:MaxActiveJobs already caps the queue
    // at initiation, with a clear answer to the client, and a bounded channel would only make enqueueing block.
    private readonly Channel<ProcessingWorkItem> processingQueue = Channel.CreateUnbounded<ProcessingWorkItem>();

    /// <inheritdoc/>
    public ChannelReader<ProcessingWorkItem> ProcessingQueue => processingQueue.Reader;

    /// <inheritdoc/>
    public ProcessingJob? GetJob(Guid jobId) => jobs.TryGetValue(jobId, out var job) ? job : null;

    /// <inheritdoc/>
    public IReadOnlyCollection<Guid> GetJobIds() => jobs.Keys.ToList();

    /// <inheritdoc/>
    public ProcessingJob CreateJob(Guid uploadId, bool mayDeliver, DeliveryIntent? deliveryIntent = null)
    {
        // State changes happen outside the lock, which is safe: they only ever make a job less active, so only
        // two starts at once could admit a second active job.
        // shortcut: one lock and a scan over all jobs, index them by upload if their number ever gets large.
        lock (createLock)
        {
            // A job counts as ended once its terminal state is set, but its upload is only released after the
            // delivery is created and the protocol written. A start in between is accepted and then fails in its
            // preflight; after a cancelled run, the one case where a restart makes sense, nothing is released.
            if (jobs.Values.Any(job => job.UploadId == uploadId && !IsTerminal(job.State)))
                throw new JobAlreadyActiveException(uploadId);

            var newJob = new ProcessingJob(
                Id: Guid.NewGuid(),
                UploadId: uploadId,
                MandateId: null,
                CreatedAt: DateTime.UtcNow)
            {
                MayDeliver = mayDeliver,
                DeliveryIntent = deliveryIntent,
            };

            jobs[newJob.Id] = newJob;
            return newJob;
        }
    }

    /// <inheritdoc/>
    public bool TryMarkAsFailed(Guid jobId) =>
        TryTransition(jobId, HasNotEnded, ProcessingState.Failed);

    /// <inheritdoc/>
    public bool TryMarkAsCancelled(Guid jobId) =>
        TryTransition(jobId, HasNotEnded, ProcessingState.Cancelled);

    /// <inheritdoc/>
    public bool TryPipelineFinished(Guid jobId, ProcessingState pipelineState)
    {
        // A state that is not terminal is a defect at the call site and cannot be caused by a race, so
        // it still throws. What this operation tolerates is a job that moved on, not a wrong argument.
        EnsureStateIsTerminal(pipelineState);

        return TryTransition(jobId, job => CanCompletePipeline(job, pipelineState), pipelineState);
    }

    /// <inheritdoc/>
    public ProcessingJob AttachPipeline(Guid jobId, IPipeline pipeline, int mandateId)
    {
        ArgumentNullException.ThrowIfNull(pipeline);

        return jobs.AddOrUpdate(
            jobId,
            id => throw new ArgumentException($"Job with id <{id}> not found.", nameof(jobId)),
            (id, job) =>
            {
                EnsureJobIsPrePipeline(id, job, "attach pipeline");
                return job with
                {
                    MandateId = mandateId,
                    Pipeline = pipeline,
                };
            });
    }

    /// <inheritdoc/>
    public ProcessingJob EnqueueForProcessing(Guid jobId, IReadOnlyList<IPipelineFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var updatedJob = jobs.AddOrUpdate(
            jobId,
            id => throw new ArgumentException($"Job with id <{id}> not found.", nameof(jobId)),
            (id, job) =>
            {
                if (job.Pipeline == null)
                    throw new InvalidOperationException($"Cannot enqueue job <{id}> because no pipeline has been attached.");
                if (job.State != ProcessingState.Pending)
                    throw new InvalidOperationException($"Cannot enqueue job <{id}> because it is in state <{job.State}>.");

                return job with { State = ProcessingState.Running };
            });

        // A job left in Running without a work item would never run and never end, so a refused write must surface.
        if (!processingQueue.Writer.TryWrite(new ProcessingWorkItem(updatedJob.Pipeline!, files, updatedJob.MayDeliver)))
            throw new InvalidOperationException($"Job <{jobId}> could not be queued for processing.");

        return updatedJob;
    }

    /// <inheritdoc/>
    public void RecordDeliveryFailure(Guid jobId, string reason)
        => TryUpdate(jobId, job => job with { DeliveryFailure = reason });

    /// <inheritdoc/>
    public bool RemoveJob(Guid jobId) => jobs.TryRemove(jobId, out _);

    private static bool IsTerminal(ProcessingState state) =>
        state is ProcessingState.Success or ProcessingState.Warning or ProcessingState.DeliveryRestriction
            or ProcessingState.Failed or ProcessingState.Cancelled;

    private static void EnsureStateIsTerminal(ProcessingState pipelineState)
    {
        if (!IsTerminal(pipelineState))
        {
            throw new ArgumentOutOfRangeException(
                nameof(pipelineState),
                pipelineState,
                "Pipeline must have finished in a terminal state.");
        }
    }

    private static bool HasNotEnded(ProcessingJob job) =>
        job.State is ProcessingState.Pending or ProcessingState.Running;

    // A pending job only ends Cancelled: a host shutdown ended it before its run began.
    private static bool CanCompletePipeline(ProcessingJob job, ProcessingState pipelineState) =>
        job.State == ProcessingState.Running || (job.State == ProcessingState.Pending && pipelineState == ProcessingState.Cancelled);

    /// <summary>
    /// Applies the terminal <paramref name="newState"/> when <paramref name="isAllowed"/> accepts the job's
    /// current state, and stamps <see cref="ProcessingJob.FinishedAt"/> with it. Retries against the freshly read
    /// job whenever a concurrent write wins the compare-and-swap. Reports the outcome rather than throwing, so a
    /// caller that is already handling a failure cannot make it worse.
    /// </summary>
    private bool TryTransition(Guid jobId, Func<ProcessingJob, bool> isAllowed, ProcessingState newState)
        => TryUpdate(jobId, job => isAllowed(job) ? job with { State = newState, FinishedAt = DateTime.UtcNow } : null);

    /// <summary>
    /// Applies <paramref name="update"/> to the job, retrying against the freshly read job whenever a concurrent write
    /// wins the compare-and-swap. An update that returns <see langword="null"/> leaves the job untouched.
    /// </summary>
    private bool TryUpdate(Guid jobId, Func<ProcessingJob, ProcessingJob?> update)
    {
        while (jobs.TryGetValue(jobId, out var currentJob))
        {
            if (update(currentJob) is not { } updated)
                return false;

            if (jobs.TryUpdate(jobId, updated, currentJob))
                return true;
        }

        return false;
    }

    private static void EnsureJobIsPrePipeline(Guid jobId, ProcessingJob job, string operation)
    {
        if (job.Pipeline != null)
            throw new InvalidOperationException($"Cannot {operation} for job <{jobId}> because a pipeline has already been associated.");
        if (job.State == ProcessingState.Failed)
            throw new InvalidOperationException($"Cannot {operation} for job <{jobId}> because the job has been marked as failed.");
    }
}
