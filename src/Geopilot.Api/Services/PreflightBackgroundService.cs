using Geopilot.Api.Exceptions;
using Geopilot.Api.Processing;
using Geopilot.Pipeline;
using Npgsql;
using System.Threading.Channels;

namespace Geopilot.Api.Services;

/// <summary>
/// Background worker that processes upload preflight checks.
/// Reads <see cref="PreflightRequest"/> messages from the channel and runs
/// verify, scan and queue for processing for each job. The uploaded files stay in the upload storage;
/// each one is fetched the first time a step reads it. A host shutdown ends the job whose preflight it cuts short
/// and every job still queued with <see cref="RunOutcome.ShutDown"/>, as it ends a run.
/// </summary>
public class PreflightBackgroundService : BackgroundService
{
    /// <summary>
    /// Why a preflight is interrupted when the database fails while it reads the upload.
    /// </summary>
    internal const string UploadUnreadable = "The upload could not be read: the database was unavailable.";

    private readonly ChannelReader<PreflightRequest> preflightQueue;
    private readonly IServiceScopeFactory serviceScopeFactory;
    private readonly ILogger<PreflightBackgroundService> logger;
    private readonly JobLifecycle lifecycle;

    /// <summary>
    /// Initializes a new instance of the <see cref="PreflightBackgroundService"/> class.
    /// </summary>
    public PreflightBackgroundService(
        ChannelReader<PreflightRequest> preflightQueue,
        IServiceScopeFactory serviceScopeFactory,
        ILogger<PreflightBackgroundService> logger,
        JobLifecycle lifecycle)
    {
        this.preflightQueue = preflightQueue;
        this.serviceScopeFactory = serviceScopeFactory;
        this.logger = logger;
        this.lifecycle = lifecycle;
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var endedByShutdown = new List<PreflightRequest>();
        try
        {
            await foreach (var request in preflightQueue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ProcessRequestAsync(request, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    endedByShutdown.Add(request);
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The shutdown ended the wait for the next request.
        }

        // No preflight begins once the host shuts down, so the queued requests end together with the one it cut short.
        while (preflightQueue.TryRead(out var request))
            endedByShutdown.Add(request);

        await Task.WhenAll(endedByShutdown.Select(request => EndByShutdownAsync(request, stoppingToken)));
    }

    /// <summary>
    /// Processes a single preflight request: runs the checks and queues the job for processing. A host shutdown that
    /// cuts it short ends in an <see cref="OperationCanceledException"/> and leaves the job pending for
    /// <see cref="ExecuteAsync"/> to end.
    /// </summary>
    internal async Task ProcessRequestAsync(PreflightRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        using var scope = serviceScopeFactory.CreateScope();
        var jobStore = scope.ServiceProvider.GetRequiredService<IProcessingJobStore>();
        var orchestrationService = scope.ServiceProvider.GetRequiredService<IUploadOrchestrationService>();

        var job = jobStore.GetJob(request.JobId);
        if (job == null || job.State != ProcessingState.Pending)
        {
            logger.LogWarning("Skipping preflight for job <{JobId}>: job is null or no longer pending.", request.JobId);
            return;
        }

        // Taken once: the lifecycle disposes its source when it lets go of the job.
        var abortToken = lifecycle.AbortTokenOf(request.JobId);
        using var preflightCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, abortToken);

        ScanResult? scanResult = null;
        try
        {
            // A job aborted while it waited in the queue is not checked any more.
            abortToken.ThrowIfCancellationRequested();

            scanResult = await orchestrationService.RunPreflightChecksAsync(request.UploadId, preflightCts.Token);

            // Nothing is transferred here: each file is fetched from the upload storage the first time a step
            // reads it, so the job starts without waiting for the whole upload.
            var pipelineFiles = await orchestrationService.RegisterJobFilesAsync(request.UploadId, request.JobId, preflightCts.Token);
            await lifecycle.PreflightPassedAsync(request.JobId, scanResult, pipelineFiles, preflightCts.Token);

            logger.LogInformation("Preflight complete for job <{JobId}>. Pipeline queued.", request.JobId);
        }
        catch (Exception ex) when (abortToken.IsCancellationRequested)
        {
            // Ahead of every other case, whatever the preflight found meanwhile: another instance may already
            // process the same upload again, so the job keeps it.
            var reason = lifecycle.AbortReasonOf(request.JobId) ?? "aborted";
            logger.LogError(ex, "Preflight for job <{JobId}> was aborted: {Reason}.", request.JobId, reason);
            await lifecycle.PreflightInterruptedAsync(request.JobId, reason, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Host shutdown: nothing is wrong with the upload, so the preflight must not fail the job.
            throw;
        }
        catch (RecordingUnavailableException ex)
        {
            // The database interrupted the preflight, not the upload, so the job keeps it for another start.
            logger.LogError(ex, "Preflight for job <{JobId}> was interrupted because the execution protocol could not record it.", request.JobId);
            await lifecycle.PreflightInterruptedAsync(request.JobId, ex.Message, cancellationToken);
        }
        catch (Exception ex) when (Recorder.IsTransient(ex) && IsCausedByTheDatabase(ex))
        {
            // Reading the upload failed on the database, not on the upload, so the job keeps it as well.
            logger.LogError(ex, "Preflight for job <{JobId}> was interrupted because the database failed while the upload was read.", request.JobId);
            await lifecycle.PreflightInterruptedAsync(request.JobId, UploadUnreadable, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Preflight failed for job <{JobId}>.", request.JobId);

            var failureReason = ex is UploadPreflightException preflightException
                ? $"{preflightException.FailureReason}: {preflightException.Message}"
                : ex.Message;

            await lifecycle.PreflightFailedAsync(request.JobId, failureReason, scanResult ?? (ex as UploadPreflightException)?.ScanResult, cancellationToken);
        }
    }

    // A timeout of the upload storage or the scan is not the database's, so it still fails the preflight.
    private static bool IsCausedByTheDatabase(Exception? exception) =>
        exception is not null && (exception is NpgsqlException || IsCausedByTheDatabase(exception.InnerException));

    /// <summary>
    /// Ends the job of a request whose preflight the host shutdown cut short or never let begin, the way the shutdown
    /// ends a run: <see cref="ProcessingState.Cancelled"/>, with its upload kept for another start.
    /// </summary>
    private async Task EndByShutdownAsync(PreflightRequest request, CancellationToken stoppingToken)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<IProcessingJobStore>().GetJob(request.JobId);
        if (job is not { State: ProcessingState.Pending, Pipeline: { } pipeline })
        {
            logger.LogWarning("Not ending job <{JobId}> for the host shutdown: job is null, no longer pending or has no pipeline.", request.JobId);
            return;
        }

        logger.LogInformation("Preflight for job <{JobId}> cancelled due to host shutdown.", request.JobId);
        await lifecycle.RunFinishedAsync(pipeline, new RunOutcome.ShutDown(), stoppingToken);
    }
}
