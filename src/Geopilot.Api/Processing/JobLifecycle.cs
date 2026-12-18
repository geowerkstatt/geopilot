using Geopilot.Api.Contracts;
using Geopilot.Api.Exceptions;
using Geopilot.Api.Models;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Config;
using Geopilot.Pipeline.Ilitools;
using Geopilot.Pipeline.Process;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;

namespace Geopilot.Api.Processing;

/// <summary>
/// The only writer of a processing job's state. Callers report what happened to a job (it was started, its
/// preflight passed, failed or was interrupted, its run finished, its retention ran out) and the lifecycle carries
/// out every consequence: the state change, the execution protocol, the disposal of the pipeline, the release of the
/// upload and the machine delivery. Which of them an outcome triggers is decided by <see cref="Decide"/>; what
/// follows every event happens without asking.
/// </summary>
public class JobLifecycle
{
    /// <summary>
    /// Why a job is aborted whose run the database no longer considers alive.
    /// </summary>
    internal const string HeartbeatLost = "heartbeat lost";

    private readonly ILogger<JobLifecycle> logger;
    private readonly IProcessingJobStore jobStore;
    private readonly IPipelineFactory pipelineFactory;
    private readonly ChannelWriter<PreflightRequest> preflightQueue;
    private readonly ProcessingOptions processingOptions;
    private readonly RefMappingOptions refMappingOptions;
    private readonly IServiceScopeFactory serviceScopeFactory;

    private readonly ConcurrentDictionary<Guid, HeldJob> heldJobs = new();

    private sealed class HeldJob : IDisposable
    {
        private readonly CancellationTokenSource abort = new();
        private string? reason;

        public CancellationToken Token => abort.Token;

        public string? Reason => Volatile.Read(ref reason);

        public void Abort(string abortReason)
        {
            Interlocked.CompareExchange(ref reason, abortReason, null);
            try
            {
                // The token turns cancelled at once, its callbacks run on the thread pool: one that blocks or throws,
                // such as the cancel request of a database command, must not hold up the heartbeat that aborts.
                _ = abort.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // The job was released meanwhile, so there is nothing left to abort.
            }
        }

        public void Dispose() => abort.Dispose();
    }

    /// <summary>
    /// The time the protocol writes at the end of a job may take: unbounded, but five seconds once the host shuts down,
    /// also when the shutdown begins while they run, so a slow database does not use up the time for stopping.
    /// </summary>
    private sealed class ProtocolBudget : IDisposable
    {
        // shortcut: fixed budget, derive it from the remaining shutdown time if 5 s turns out wrong.
        private static readonly TimeSpan AfterShutdown = TimeSpan.FromSeconds(5);

        private readonly CancellationTokenSource source = new();
        private readonly CancellationTokenRegistration registration;

        public ProtocolBudget(CancellationToken shutdown) =>
            registration = shutdown.Register(() => source.CancelAfter(AfterShutdown));

        public CancellationToken Token => source.Token;

        // The registration first: disposing it waits for a callback that still uses the source.
        public void Dispose()
        {
            registration.Dispose();
            source.Dispose();
        }
    }

    /// <summary>
    /// The jobs this instance still holds: from the moment <see cref="StartAsync"/> has recorded the start until their
    /// end has been carried out (<see cref="RunFinishedAsync"/>, <see cref="PreflightFailedAsync"/> or
    /// <see cref="PreflightInterruptedAsync"/>). A snapshot.
    /// </summary>
    public IReadOnlyCollection<Guid> HeldJobIds => heldJobs.Keys.ToArray();

    /// <summary>
    /// The token that is cancelled when <see cref="Abort"/> is called for the job, or <see cref="CancellationToken.None"/>
    /// for a job this instance does not hold.
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <returns>The abort token of the job.</returns>
    public CancellationToken AbortTokenOf(Guid jobId) =>
        heldJobs.TryGetValue(jobId, out var held) ? held.Token : CancellationToken.None;

    /// <summary>
    /// The reason given to <see cref="Abort"/> for the job, or <see langword="null"/> if it was not aborted or is not held.
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <returns>The reason, if any.</returns>
    public string? AbortReasonOf(Guid jobId) =>
        heldJobs.TryGetValue(jobId, out var held) ? held.Reason : null;

    /// <summary>
    /// Cancels the abort token of each held job in the list and remembers the reason (the first one, if a job is
    /// aborted twice). Jobs that are not held are ignored.
    /// </summary>
    /// <param name="jobIds">The jobs to abort.</param>
    /// <param name="reason">Why they are aborted.</param>
    public void Abort(IEnumerable<Guid> jobIds, string reason)
    {
        ArgumentNullException.ThrowIfNull(jobIds);
        ArgumentNullException.ThrowIfNull(reason);

        foreach (var jobId in jobIds)
        {
            if (heldJobs.TryGetValue(jobId, out var held))
                held.Abort(reason);
        }
    }

    private void ReleaseHold(Guid jobId)
    {
        if (heldJobs.TryRemove(jobId, out var held))
            held.Dispose();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="JobLifecycle"/> class.
    /// </summary>
    public JobLifecycle(
        ILogger<JobLifecycle> logger,
        IProcessingJobStore jobStore,
        IPipelineFactory pipelineFactory,
        ChannelWriter<PreflightRequest> preflightQueue,
        IServiceScopeFactory serviceScopeFactory,
        IOptions<ProcessingOptions> processingOptions,
        IOptions<RefMappingOptions> refMappingOptions)
    {
        ArgumentNullException.ThrowIfNull(processingOptions);
        ArgumentNullException.ThrowIfNull(refMappingOptions);

        this.logger = logger;
        this.jobStore = jobStore;
        this.pipelineFactory = pipelineFactory;
        this.preflightQueue = preflightQueue;
        this.serviceScopeFactory = serviceScopeFactory;
        this.processingOptions = processingOptions.Value;
        this.refMappingOptions = refMappingOptions.Value;
    }

    /// <summary>
    /// Starts a job for an upload against a mandate the caller has checked: checks the answers to the start inputs of
    /// its pipeline, creates the job with them, instantiates its pipeline with what the host binds to the processing
    /// (the reference data mapping, where the installation maintains it, read only once a step asks for it, see
    /// <see cref="CreateJobBindings"/>), attaches it, records the start in the execution protocol and hands the job to
    /// the preflight. From the lock
    /// on the upload to the start record it is one transaction, so of two starts of the same upload, on whichever
    /// instances, the later one finds the run of the earlier. A start that fails once the job exists leaves no job
    /// behind: it is removed again and its pipeline disposed, while the upload stays for another start.
    /// <para>
    /// A pipeline that cannot be created is a technical error of the processing, not of the start: the processing
    /// ends right away as <see cref="ProcessingState.Failed"/> with <see cref="RunOutcomeKind.Crashed"/>, without
    /// steps, and only its protocol is left, which holds the cause. Its end is recorded in the transaction of the start,
    /// and its upload is released as after any crash once both are committed.
    /// </para>
    /// </summary>
    /// <param name="upload">The upload whose files the job processes.</param>
    /// <param name="mandate">The mandate the upload is processed against.</param>
    /// <param name="pipelineId">The pipeline of the mandate, which the caller has checked to be set.</param>
    /// <param name="supplier">Who starts the job, or <see langword="null"/> for an anonymous start.</param>
    /// <param name="mayDeliver">Whether whoever started the run may deliver to its mandate, see <see cref="ProcessingJob.MayDeliver"/>.</param>
    /// <param name="deliveryFields">The delivery fields of a machine delivery, which geopilot then creates itself
    /// once the run allows it (see <see cref="ProcessingJob.DeliveryIntent"/>); <see langword="null"/> for a start
    /// whose delivery is created by hand, if at all.</param>
    /// <param name="startInputAnswers">The answers to the start inputs of the pipeline, by start input id. Each is
    /// checked against the rule of the type of its start input and bound to the job (see
    /// <see cref="ProcessingJob.StartInputs"/>).</param>
    /// <returns>The pending job with its pipeline attached, or the failed job without one when its pipeline could not
    /// be created.</returns>
    /// <exception cref="ArgumentException">If <paramref name="deliveryFields"/> come without a
    /// <paramref name="supplier"/> to create the delivery for, or the upload no longer exists.</exception>
    /// <exception cref="InvalidOperationException">If <paramref name="pipelineId"/> is not in the pipeline
    /// definition, or an answer to a start input is refused. Nothing was created then.</exception>
    /// <exception cref="JobAlreadyActiveException">If a run of the upload is still alive (see <see cref="Liveness"/>),
    /// on whichever instance. Nothing was created then.</exception>
    /// <exception cref="DbUpdateException">If the end of a job whose pipeline could not be created could not be
    /// recorded. Nothing was created then.</exception>
    /// <remarks>
    /// Whatever writing the start record throws is rethrown: accepting a job is a promise, and without the record
    /// nothing could account for it (see <see cref="IRecorder"/>).
    /// </remarks>
    public async Task<ProcessingJob> StartAsync(UploadInfo upload, Mandate mandate, string pipelineId, Supplier? supplier, bool mayDeliver, DeliveryFields? deliveryFields, IReadOnlyDictionary<string, StartInputAnswerRequest> startInputAnswers)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(mandate);
        ArgumentNullException.ThrowIfNull(startInputAnswers);

        // The start can tell this up front, so it refuses the mandate instead of accepting a processing that cannot run.
        var pipelineConfig = pipelineFactory.Pipelines.Find(pipeline => pipeline.Id == pipelineId)
            ?? throw new InvalidOperationException($"The pipeline <{pipelineId}> of mandate <{mandate.Id}> is not in the pipeline definition.");

        // Bound to the job when it is created, so its run cannot end before the intent is known. The key is the one
        // the mandate carries, not the one a request spelled, so every route echoes the same value.
        var deliveryIntent = deliveryFields is null
            ? null
            : new DeliveryIntent(
                supplier ?? throw new ArgumentException("A delivery can only be created for a known supplier.", nameof(supplier)),
                mandate.Key ?? string.Empty,
                deliveryFields);

        // Bound to the job like the intent, so the run reads exactly the files checked here.
        var startInputs = await CheckStartInputAnswersAsync(pipelineConfig, mandate, supplier, startInputAnswers);

        var job = jobStore.CreateJob(upload.Id, mayDeliver, deliveryIntent, startInputs);
        IPipeline? pipeline = null;
        RunOutcome.Crashed? creationFailure = null;
        ProcessingJob startedJob;
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<Context>();

            // A transaction the context already has, as in the tests, is joined instead.
            await using var transaction = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync() : null;
            await LockUploadForStartAsync(scope.ServiceProvider, context, upload.Id);

            // Instantiated up front (without files), so the status response can render the pipeline's steps
            // while preflight runs. The pipeline is started once preflight passes.
            (pipeline, creationFailure) = CreatePipeline(pipelineId, job.Id);
            startedJob = pipeline is null ? job : jobStore.AttachPipeline(job.Id, pipeline, mandate.Id);

            // Not through CarryOutAsync, which would swallow the failure: the record must exist before anything
            // can crash the job.
            var recorder = scope.ServiceProvider.GetRequiredService<IRecorder>();
            await recorder.RecordJobStartedAsync(startedJob, mandate, supplier, upload);

            // In the transaction the run lives for sure, so its end needs no heartbeat to confirm it, and a failed end
            // fails the start. Not an InvalidOperationException, which the web start answers with 400.
            if (creationFailure is not null
                && !await recorder.RecordRunFinishedAsync(job.Id, [], Decide(creationFailure).State, creationFailure.Kind, DescribeFailure(creationFailure)))
                throw new DbUpdateException($"The end of job <{job.Id}>, whose pipeline could not be created, could not be recorded.");

            if (transaction is not null)
                await transaction.CommitAsync();
        }
        catch
        {
            jobStore.RemoveJob(job.Id);
            DisposePipeline(job.Id, pipeline);
            throw;
        }

        if (creationFailure is not null)
            return await EndWithoutPipelineAsync(job, creationFailure);

        // Only now, with the first heartbeat written: the heartbeat aborts a held job whose run it cannot find alive.
        heldJobs[job.Id] = new HeldJob();
        await preflightQueue.WriteAsync(new PreflightRequest(job.Id, upload.Id));
        return startedJob;
    }

    /// <summary>
    /// Checks each answer to a start input against the rule of the type of the start input and returns the files the
    /// answers choose, by start input id. A missing asset is refused with the same message as one the supplier may not
    /// choose, so the answer does not reveal which assets exist.
    /// </summary>
    /// <exception cref="InvalidOperationException">If an answer names a start input the pipeline does not declare or
    /// one whose type takes no answer at the start, names no asset, or names an asset the supplier may not choose,
    /// which is every asset for an anonymous start and a machine client.</exception>
    private async Task<IReadOnlyDictionary<string, PreviousDeliveryAsset>> CheckStartInputAnswersAsync(PipelineConfig pipelineConfig, Mandate mandate, Supplier? supplier, IReadOnlyDictionary<string, StartInputAnswerRequest> startInputAnswers)
    {
        var startInputs = new Dictionary<string, PreviousDeliveryAsset>();
        if (startInputAnswers.Count == 0)
            return startInputs;

        using var scope = serviceScopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<Context>();
        foreach (var (startInputId, answer) in startInputAnswers)
        {
            var startInput = pipelineConfig.StartInputs?.Find(declared => declared.Id == startInputId)
                ?? throw new InvalidOperationException($"The pipeline of mandate <{mandate.Id}> declares no start input <{startInputId}>.");

            // Only a type with a rule here takes an answer, so a new type is refused until it gets its own rule.
            if (startInput.Type != StartInputType.PreviousDeliveryAssetSelect)
                throw new InvalidOperationException($"The start input <{startInputId}> takes no answer at the start.");

            // The JSON of a request can hold null for an answer.
            if (answer?.AssetId is not int assetId)
                throw new InvalidOperationException($"The answer to start input <{startInputId}> names no asset.");

            var selectable = await context.LoadSelectablePreviousDeliveryAssetsAsync(mandate.Id, supplier, startInput.Config, assetId, CancellationToken.None);
            if (selectable.Count == 0)
                throw new InvalidOperationException($"The asset <{assetId}> cannot be chosen for start input <{startInputId}>.");

            startInputs[startInputId] = selectable[0];
        }

        return startInputs;
    }

    /// <summary>
    /// Creates the pipeline of a job, or the crash that ends the job when it cannot be created. The crash carries the
    /// message of the actual cause, also where the constructor of a processor threw and reflection wrapped its exception.
    /// </summary>
    private (IPipeline? Pipeline, RunOutcome.Crashed? Failure) CreatePipeline(string pipelineId, Guid jobId)
    {
        try
        {
            return (pipelineFactory.CreatePipeline(pipelineId, jobId, CreateJobBindings(jobId)), null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The pipeline <{Pipeline}> of job <{JobId}> could not be created.", pipelineId, jobId);
            var cause = ex;
            while (cause is TargetInvocationException { InnerException: { } inner })
                cause = inner;

            return (null, new RunOutcome.Crashed($"The pipeline <{pipelineId}> could not be created: {cause.Message}"));
        }
    }

    /// <summary>
    /// Ends a job whose pipeline could not be created, once its start and its end are committed: the execution
    /// protocol is all that is left of the job, and its upload is released as <see cref="Decide"/> says for a crash.
    /// </summary>
    private async Task<ProcessingJob> EndWithoutPipelineAsync(ProcessingJob job, RunOutcome.Crashed crash)
    {
        var decision = Decide(crash);
        jobStore.RemoveJob(job.Id);

        if (decision.ReleaseUpload)
            await ReleaseUploadAsync(job.Id, job.UploadId);

        return job with { State = decision.State, FinishedAt = DateTime.UtcNow };
    }

    /// <summary>
    /// Locks the upload for the transaction of a start, so a second start of it waits for the first on whichever
    /// instance, and refuses the start while a run of the upload is alive. A dead or settled run does not hold its upload.
    /// </summary>
    /// <exception cref="ArgumentException">If the upload no longer exists.</exception>
    /// <exception cref="JobAlreadyActiveException">If a run of the upload is alive.</exception>
    private static async Task LockUploadForStartAsync(IServiceProvider services, Context context, Guid uploadId)
    {
        if (!await services.GetRequiredService<IUploadStore>().LockUploadAsync(uploadId))
            throw new ArgumentException($"Upload with id <{uploadId}> not found.", nameof(uploadId));

        if (await context.Recordings.Where(r => r.UploadId == uploadId).WhereAlive(context.Deliveries.IgnoreQueryFilters()).AnyAsync())
            throw new JobAlreadyActiveException(uploadId);
    }

    /// <summary>
    /// What the host binds to a processing that starts now: the reference data mapping, where the installation
    /// maintains it. Nothing is read yet. The first step that asks for the mapping reads it, and every later step of
    /// the processing gets the same entries, also when one changes in between.
    /// </summary>
    /// <param name="jobId">The job of the processing.</param>
    internal PipelineJobBindings CreateJobBindings(Guid jobId)
    {
        if (!refMappingOptions.Enabled)
            return PipelineJobBindings.None;

        var entries = new Lazy<Task<IReadOnlyList<RefMappingEntry>>>(ReadRefMappingsAsync);
        return PipelineJobBindings.None.With<IRefMappings>(parameter =>
            new StepRefMappings(cancellationToken => entries.Value.WaitAsync(cancellationToken), jobId, parameter, serviceScopeFactory, logger));
    }

    // Without the token of a step, so a step that gives up waiting does not fail the steps after it.
    private async Task<IReadOnlyList<RefMappingEntry>> ReadRefMappingsAsync()
    {
        using var scope = serviceScopeFactory.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Context>().RefMappings
            .AsNoTracking()
            .OrderBy(entry => entry.Id)
            .Select(entry => new RefMappingEntry(entry.Scope, entry.RefDataUris, entry.Comment))
            .ToListAsync();
    }

    /// <summary>
    /// Reports that the pipeline of a job stopped running, however it ended, or that a host shutdown ended the job
    /// before its run began (<see cref="RunOutcome.ShutDown"/>), and carries out every consequence: the job's
    /// terminal state, the machine delivery (not for a job that was aborted), the execution protocol, the disposal
    /// of the pipeline and, as <see cref="Decide"/> says, the release of the upload. A job aborted by then ends
    /// <see cref="RunOutcome.Interrupted"/> with the reason of the abort, whatever its run reported. A run the
    /// database no longer considers alive ends like an aborted one and stays dead (see <see cref="ConfirmRunAsync"/>),
    /// and a run whose terminal state could not be written keeps its upload, as does an attempt for which neither its
    /// delivery nor the reason it failed could be written. Apart from its argument checks it never throws: each
    /// consequence is guarded on its own, because the caller is the processing or the preflight loop, which an
    /// escaping exception would stop.
    /// </summary>
    /// <param name="pipeline">The pipeline whose run ended. It is disposed here.</param>
    /// <param name="runOutcome">How the run ended.</param>
    /// <param name="cancellationToken">Signals a host shutdown: it cuts the machine delivery short and limits the
    /// protocol writes to a short budget.</param>
    public async Task RunFinishedAsync(IPipeline pipeline, RunOutcome runOutcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(runOutcome);

        var jobId = pipeline.JobId;
        try
        {
            var job = jobStore.GetJob(jobId);
            using var protocolBudget = new ProtocolBudget(cancellationToken);
            var runAlive = await ConfirmRunAsync(jobId, protocolBudget.Token);

            // An abort after the run's last check ends it all the same, also while the run still lives, so the attempt
            // of an aborted job settles as cancelled instead of waiting for a delivery it never gets.
            var abortReason = AbortReasonOf(jobId);
            var outcome = runAlive && abortReason is null ? runOutcome : new RunOutcome.Interrupted(abortReason ?? HeartbeatLost);
            var decision = Decide(outcome);

            if (!jobStore.TryPipelineFinished(jobId, decision.State))
                logger.LogWarning("Job <{JobId}> did not successfully transition to <{State}>: it is unknown or has already ended.", jobId, decision.State);

            // The terminal state goes first: the delivery gate reads it from the protocol.
            var recorded = false;
            if (runAlive)
                await RecordProtocolAsync(jobId, async recorder => recorded = await recorder.RecordRunFinishedAsync(jobId, pipeline.Steps, decision.State, outcome.Kind, DescribeFailure(outcome), protocolBudget.Token));

            // Not for a job aborted meanwhile, whose upload another instance may already process again. An attempt
            // nobody may deliver needs no delivery to settle (see Liveness).
            var settled = true;
            if (recorded && decision.State.IsDeliverable() && job?.DeliveryIntent is { } deliveryIntent && AbortReasonOf(jobId) is null)
                settled = await CreateDeliveryAsync(jobId, deliveryIntent, cancellationToken) || !job.MayDeliver;

            DisposePipeline(jobId, pipeline);

            // Without its terminal state the run reads dead soon, and so does an attempt without its delivery or the
            // reason it failed, so its upload stays for another start.
            if (recorded && settled && decision.ReleaseUpload)
                await ReleaseUploadAsync(jobId, job?.UploadId);
        }
        finally
        {
            ReleaseHold(jobId);
        }
    }

    /// <summary>
    /// Reports that the preflight of a pending job passed: records the scan outcome in the execution protocol and
    /// queues the job for its run, which turns it <see cref="ProcessingState.Running"/>.
    /// </summary>
    /// <param name="jobId">The job whose preflight passed.</param>
    /// <param name="scanResult">The outcome of the scan.</param>
    /// <param name="pipelineFiles">The uploaded files the run reads, registered but not fetched yet.</param>
    /// <param name="cancellationToken">Stops the preflight while the outcome is recorded.</param>
    /// <exception cref="ArgumentException">If the job is unknown.</exception>
    /// <exception cref="InvalidOperationException">If the job is no longer pending or cannot be queued. The
    /// preflight reports such a job through <see cref="PreflightFailedAsync"/>, so it does not stay pending
    /// unnoticed.</exception>
    /// <exception cref="RecordingUnavailableException">If the execution protocol could not record that the preflight
    /// passed. The job is not queued then, and the preflight reports it through
    /// <see cref="PreflightInterruptedAsync"/>.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancellationToken"/> stopped the preflight
    /// before the outcome was recorded. The job is not queued then.</exception>
    public async Task PreflightPassedAsync(Guid jobId, ScanResult scanResult, IReadOnlyList<IPipelineFile> pipelineFiles, CancellationToken cancellationToken = default)
    {
        // Not through RecordProtocolAsync, which would swallow the failure: the status of the job is read from this
        // record, so a job the protocol cannot hold must not be queued.
        using var scope = serviceScopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IRecorder>().RecordPreflightPassedAsync(jobId, scanResult, cancellationToken);

        jobStore.EnqueueForProcessing(jobId, pipelineFiles);
    }

    /// <summary>
    /// Reports that the preflight of a job failed and carries out what always follows: the failure, and the scan
    /// outcome if a scan ran, go into the execution protocol, the job turns <see cref="ProcessingState.Failed"/>,
    /// its pipeline is disposed and its upload released right away, unless the job was aborted. A run the database no
    /// longer considers alive ends like an interrupted preflight instead and stays dead (see
    /// <see cref="ConfirmRunAsync"/>). Never throws, because the caller is the preflight loop.
    /// </summary>
    /// <param name="jobId">The job whose preflight failed.</param>
    /// <param name="failureReason">Why the preflight failed, as written to the execution protocol.</param>
    /// <param name="scanResult">The outcome of the scan if one ran, otherwise <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals a host shutdown: it limits the confirmation of the run to a short budget.</param>
    public async Task PreflightFailedAsync(Guid jobId, string failureReason, ScanResult? scanResult, CancellationToken cancellationToken)
    {
        try
        {
            var job = jobStore.GetJob(jobId);
            using var protocolBudget = new ProtocolBudget(cancellationToken);
            var runAlive = await ConfirmRunAsync(jobId, protocolBudget.Token);

            await RecordProtocolAsync(jobId, async recorder =>
            {
                if (scanResult is not null)
                    await recorder.RecordScanOutcomeAsync(jobId, scanResult);

                if (runAlive)
                    await recorder.RecordPreflightFailedAsync(jobId, failureReason);
            });

            var marked = runAlive ? jobStore.TryMarkAsFailed(jobId) : jobStore.TryMarkAsCancelled(jobId);
            if (!marked)
                logger.LogWarning("Job <{JobId}> was not marked as ended: it is unknown or already in a terminal state.", jobId);

            // The pipeline was instantiated up front but never queued, so no run will dispose it.
            DisposePipeline(jobId, job?.Pipeline);

            if (runAlive)
                await ReleaseUploadAsync(jobId, job?.UploadId);
        }
        finally
        {
            ReleaseHold(jobId);
        }
    }

    /// <summary>
    /// Reports that the preflight of a job was interrupted because the database failed it (the upload could not be read,
    /// or the execution protocol could not record that the preflight passed, see
    /// <see cref="RecordingUnavailableException"/>), and carries out what follows. Nothing is wrong with the upload, so
    /// the job ends like after a timeout: the protocol gets its terminal state as far as the database
    /// allows and the run is still alive (see <see cref="ConfirmRunAsync"/>), the job turns
    /// <see cref="ProcessingState.Cancelled"/>, its pipeline is disposed, and its upload stays for another start until
    /// the age-based sweep in UploadCleanupService collects it. Never throws, because the caller is the preflight loop.
    /// </summary>
    /// <param name="jobId">The job whose preflight was interrupted.</param>
    /// <param name="reason">Why, as written to the execution protocol.</param>
    /// <param name="cancellationToken">Signals a host shutdown: it limits the protocol writes to a short budget.</param>
    public async Task PreflightInterruptedAsync(Guid jobId, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var job = jobStore.GetJob(jobId);
            using var protocolBudget = new ProtocolBudget(cancellationToken);

            if (await ConfirmRunAsync(jobId, protocolBudget.Token))
                await RecordProtocolAsync(jobId, recorder => recorder.RecordRunFinishedAsync(jobId, job?.Pipeline?.Steps ?? [], ProcessingState.Cancelled, RunOutcomeKind.Interrupted, reason, protocolBudget.Token));

            if (!jobStore.TryMarkAsCancelled(jobId))
                logger.LogWarning("Job <{JobId}> was not marked as cancelled: it is unknown or already in a terminal state.", jobId);

            // The pipeline was instantiated up front but never queued, so no run will dispose it.
            DisposePipeline(jobId, job?.Pipeline);
        }
        finally
        {
            ReleaseHold(jobId);
        }
    }

    /// <summary>
    /// Confirms the run of a job whose end is about to be carried out with one more heartbeat, which only a run that is
    /// still alive gets. Otherwise the job is aborted: an instance that stood still for longer than
    /// <see cref="Liveness.DeadAfter"/>, a frozen container for instance, must neither revive a run the others consider
    /// dead nor release an upload another instance may already process again. A database that is unavailable is not
    /// taken for a dead run, so a short outage does not discard the result of a healthy run: the heartbeat is tried
    /// again until the job is aborted, which the heartbeat service does once <see cref="Liveness.AbortAfter"/> has
    /// passed without a write, or until <paramref name="cancellationToken"/> ends the wait.
    /// </summary>
    /// <returns>Whether the run is still alive; <see langword="false"/> also when the wait for the database ended.</returns>
    private async Task<bool> ConfirmRunAsync(Guid jobId, CancellationToken cancellationToken)
    {
        // Checked between the rounds only: a job aborted before its end must still get its terminal state, if it lives.
        var abortToken = AbortTokenOf(jobId);
        while (true)
        {
            try
            {
                using var scope = serviceScopeFactory.CreateScope();
                if (await scope.ServiceProvider.GetRequiredService<IRecorder>().RecordHeartbeatAsync(jobId, cancellationToken))
                    return true;

                break;
            }
            catch (RecordingUnavailableException ex) when (!abortToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // Each round already tried three times, with the pauses of the recorder.
                logger.LogWarning(ex, "The run of job <{JobId}> could not be confirmed while the database is unavailable; trying again.", jobId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not confirm the run of job <{JobId}>.", jobId);
                break;
            }
        }

        logger.LogError("The run of job <{JobId}> could not be confirmed alive; aborting the job, which keeps its upload and records no end.", jobId);
        Abort([jobId], HeartbeatLost);
        return false;
    }

    /// <summary>
    /// Retires a job whose retention has run out by removing it from the store. Neither its pipeline nor its
    /// upload is touched: the pipeline was disposed when the job ended (the cleanup never retires a job that is
    /// still pending or running, or whose pipeline has an abandoned process), and the upload was released then too,
    /// or is kept on purpose until its upload session expires (a cancelled run, see <see cref="Decide"/>). An unknown
    /// job is fine, because the cleanup also retires directories left behind by a restart.
    /// </summary>
    /// <param name="jobId">The job to retire.</param>
    public void Retire(Guid jobId) => jobStore.RemoveJob(jobId);

    /// <summary>
    /// Creates the delivery of a job whose start carried a <see cref="DeliveryIntent"/>, on the caller's behalf.
    /// Nothing else answers that caller, who polls the attempt, so a refusal or an error is recorded on the job and in
    /// the execution protocol instead of only being logged.
    /// </summary>
    /// <returns>Whether the attempt has its answer in the database: the delivery exists, the reason it was not created
    /// is recorded, or the data allow none.</returns>
    private async Task<bool> CreateDeliveryAsync(Guid jobId, DeliveryIntent deliveryIntent, CancellationToken cancellationToken)
    {
        var answered = false;
        await CarryOutAsync(jobId, "create the delivery", LogLevel.Warning, async services =>
        {
            DeliveryCreationResult result;
            try
            {
                result = await services.GetRequiredService<IDeliveryCreationService>()
                    .CreateAsync(jobId, deliveryIntent.Fields, deliveryIntent.Supplier, cancellationToken);
            }
            catch (Exception ex)
            {
                // Otherwise the attempt would report a delivery in progress until the job is retired.
                answered = await RecordDeliveryFailureAsync(jobId, DeliveryCreationResult.UnexpectedFailureDescription);
                logger.LogError(ex, "Creating the delivery for job <{JobId}> failed unexpectedly.", jobId);
                return;
            }

            switch (result.Status)
            {
                case DeliveryCreationStatus.Created:
                    answered = true;
                    logger.LogInformation("Created delivery <{DeliveryId}> for job <{JobId}>.", result.DeliveryId, jobId);
                    break;

                case DeliveryCreationStatus.AlreadyDelivered:
                    answered = true;
                    logger.LogInformation("Job <{JobId}> was already delivered as <{DeliveryId}>, so the attempt adopts it.", jobId, result.DeliveryId);
                    break;

                case DeliveryCreationStatus.JobNotDeliverable:
                    // Data that did not pass: the run's own state already says so, and the attempt reports it as
                    // rejected rather than as a failed creation.
                    answered = true;
                    logger.LogInformation("Job <{JobId}> did not allow a delivery, so none was created.", jobId);
                    break;

                default:
                    answered = await RecordDeliveryFailureAsync(jobId, result.DescribeFailure());
                    logger.LogWarning("Could not create the delivery for job <{JobId}>: {Status}.", jobId, result.Status);
                    break;
            }
        });
        return answered;
    }

    /// <summary>
    /// Records why geopilot could not create the delivery: on the job, for the caller polling the attempt, and in the
    /// execution protocol, which keeps it beyond the job's retention. The protocol write takes a scope of its own,
    /// so it does not save along whatever the failed creation left in its database context.
    /// </summary>
    /// <returns>Whether the execution protocol kept the reason.</returns>
    private async Task<bool> RecordDeliveryFailureAsync(Guid jobId, string reason)
    {
        jobStore.RecordDeliveryFailure(jobId, reason);
        var recorded = false;
        await RecordProtocolAsync(jobId, async recorder => recorded = await recorder.RecordDeliveryFailedAsync(jobId, reason));
        return recorded;
    }

    /// <summary>
    /// Runs one protocol write. The recorder swallows its own write failures; the guard additionally covers
    /// resolving it.
    /// </summary>
    private Task RecordProtocolAsync(Guid jobId, Func<IRecorder, Task> record) =>
        CarryOutAsync(jobId, "write the execution protocol", LogLevel.Warning, services => record(services.GetRequiredService<IRecorder>()));

    /// <summary>
    /// Carries out one consequence against a fresh scope, because the services behind it depend on the scoped
    /// database context. Logs a failure instead of throwing, so it neither skips the consequences after it nor
    /// reaches the loop that reported the event.
    /// </summary>
    private async Task CarryOutAsync(Guid jobId, string consequence, LogLevel failureLevel, Func<IServiceProvider, Task> carryOut)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            await carryOut(scope.ServiceProvider);
        }
        catch (Exception ex)
        {
            logger.Log(failureLevel, ex, "Could not {Consequence} for job <{JobId}>.", consequence, jobId);
        }
    }

    /// <summary>
    /// Disposes the pipeline of a job that ended. It frees process-owned resources (e.g. HttpClient) right away.
    /// Pipeline state, step states, status-message dictionaries and PersistedDownloads survive disposal; what goes
    /// is the pipeline's temp directory, including the uploaded files fetched into it during the run. A process its
    /// step stopped waiting for keeps both until it ends (see <see cref="IPipeline.HasAbandonedProcess"/>). Guarded
    /// like every other consequence.
    /// </summary>
    private void DisposePipeline(Guid jobId, IPipeline? pipeline)
    {
        try
        {
            pipeline?.Dispose();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to dispose the pipeline of job <{JobId}>.", jobId);
        }
    }

    /// <summary>
    /// The failure reason the execution protocol records for an outcome, or <see langword="null"/> when the
    /// pipeline ran to its end.
    /// </summary>
    private string? DescribeFailure(RunOutcome runOutcome) => runOutcome switch
    {
        RunOutcome.TimedOut => $"Job timed out after {processingOptions.JobTimeout}.",
        RunOutcome.ShutDown => "host shutdown",
        RunOutcome.Crashed crashed => crashed.Reason,
        RunOutcome.Interrupted interrupted => interrupted.Reason,
        RunOutcome.Completed { State: ProcessingState.Pending or ProcessingState.Running } completed => $"The pipeline returned in the non-terminal state <{completed.State}>.",
        _ => null,
    };

    /// <summary>
    /// Releases the uploaded files of the job. Only a known job carries the upload id. The release is a network
    /// call to the upload storage; the age-based sweep in UploadCleanupService picks up whatever it leaves behind.
    /// A job that was aborted (<see cref="Abort"/>) keeps its upload whatever its outcome, even when the abort came
    /// after the outcome: another instance may already process the same upload again.
    /// </summary>
    private async Task ReleaseUploadAsync(Guid jobId, Guid? uploadId)
    {
        if (uploadId is not { } id || AbortReasonOf(jobId) is not null)
            return;

        await CarryOutAsync(jobId, "release the upload", LogLevel.Error, services =>
            services.GetRequiredService<IUploadOrchestrationService>().ReleaseUploadAsync(id));
    }

    /// <summary>
    /// Decides what an outcome means for its job. A run that failed or was restricted by its own logic, a
    /// crashing process included, would end the same way a second time, so its upload goes right away. So does
    /// the upload of a deliverable run, whose delivery files are staged by now. A run that was
    /// <see cref="ProcessingState.Cancelled"/> (job timeout, host shutdown, interrupted because the execution
    /// protocol could not record it or the job was aborted) says nothing about the data, so its upload stays for a
    /// second start until the age-based sweep in UploadCleanupService collects it. A preflight that failed always
    /// releases its upload right away (<see cref="PreflightFailedAsync"/>) and an interrupted one always keeps it
    /// (<see cref="PreflightInterruptedAsync"/>), so neither needs a decision. An aborted job keeps its upload in any
    /// case (see <see cref="ReleaseUploadAsync"/>).
    /// </summary>
    internal static JobDecision Decide(RunOutcome runOutcome) => runOutcome switch
    {
        RunOutcome.Completed(ProcessingState.Success) => new JobDecision(ProcessingState.Success, ReleaseUpload: true),

        RunOutcome.Completed(ProcessingState.Warning) => new JobDecision(ProcessingState.Warning, ReleaseUpload: true),

        RunOutcome.Completed(ProcessingState.DeliveryRestriction) => new JobDecision(ProcessingState.DeliveryRestriction, ReleaseUpload: true),

        RunOutcome.Completed(ProcessingState.Failed) => new JobDecision(ProcessingState.Failed, ReleaseUpload: true),

        RunOutcome.Completed(ProcessingState.Cancelled) or RunOutcome.TimedOut or RunOutcome.ShutDown or RunOutcome.Interrupted => new JobDecision(ProcessingState.Cancelled, ReleaseUpload: false),

        // A pipeline that returns without a terminal state is a defect in our code, so it ends like a crash.
        RunOutcome.Crashed or RunOutcome.Completed(ProcessingState.Pending or ProcessingState.Running) => new JobDecision(ProcessingState.Failed, ReleaseUpload: true),

        _ => throw new ArgumentOutOfRangeException(nameof(runOutcome), runOutcome, "Unknown run outcome."),
    };
}

/// <summary>
/// The consequences a <see cref="RunOutcome"/> has for its job. <paramref name="State"/> is the state the job
/// moves to. <paramref name="ReleaseUpload"/> says whether the uploaded files are released right away; otherwise
/// they stay until the upload session expires, so a cancelled run can be started again.
/// </summary>
/// <remarks>
/// Only what differs between outcomes is listed. Disposing the pipeline and writing the execution protocol
/// happen for every outcome, so the job lifecycle carries them out without asking.
/// </remarks>
internal sealed record JobDecision(ProcessingState State, bool ReleaseUpload);
