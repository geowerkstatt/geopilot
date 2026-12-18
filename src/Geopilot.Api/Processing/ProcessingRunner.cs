using Geopilot.Api.FileAccess;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Config;
using Geopilot.Pipeline.Visualization;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geopilot.Api.Processing;

/// <summary>
/// Background worker that consumes pipelines from the <see cref="IProcessingJobStore.ProcessingQueue"/>
/// and runs them, with the answers to their start inputs read from the asset store. A step's user-downloadable files
/// (<see cref="OutputAction.Download"/>) are extracted to the download store, and its visualization configs
/// (<see cref="OutputAction.Visualization"/>) are serialized to JSON in the dedicated visualization store, as soon as
/// that step finishes via <see cref="IPipeline.OnStepCompleted"/>,
/// so they are available while later steps still run and regardless of whether the run ultimately succeeds. Delivery
/// payload files (<see cref="OutputAction.Delivery"/>) are staged once, only when the run finished successfully and
/// delivery is allowed; creating the delivery promotes them into the asset store. They populate
/// <see cref="IPipelineStep.Downloads"/>, <see cref="IPipelineStep.Visualizations"/> and
/// <see cref="IPipelineStep.DeliveryFiles"/> respectively. However a run ends, the runner reports its outcome to
/// <see cref="JobLifecycle"/>, which carries out what follows for the job. A job still in the queue when the host
/// shuts down is reported with <see cref="RunOutcome.ShutDown"/> right away.
/// </summary>
public class ProcessingRunner : BackgroundService
{
    private readonly ILogger<ProcessingRunner> logger;
    private readonly IProcessingJobStore jobStore;
    private readonly JobLifecycle lifecycle;
    private readonly ProcessingOptions processingOptions;
    private readonly IServiceScopeFactory serviceScopeFactory;

    // Internal so tests can pin the wire format the frontend depends on.
    internal static readonly JsonSerializerOptions VisualizationJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessingRunner"/> class.
    /// </summary>
    public ProcessingRunner(
        ILogger<ProcessingRunner> logger,
        IProcessingJobStore jobStore,
        JobLifecycle lifecycle,
        IServiceScopeFactory serviceScopeFactory,
        IOptions<ProcessingOptions> processingOptions)
    {
        ArgumentNullException.ThrowIfNull(processingOptions);

        this.logger = logger;
        this.jobStore = jobStore;
        this.lifecycle = lifecycle;
        this.serviceScopeFactory = serviceScopeFactory;
        this.processingOptions = processingOptions.Value;
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The stopping token only ends the reading of new work. Running jobs get the drain window on top before
        // they are cancelled; with the default of zero that happens the moment the shutdown begins.
        using var drainCts = new CancellationTokenSource();
        using var drainRegistration = stoppingToken.Register(() => drainCts.CancelAfter(processingOptions.ShutdownDrainTimeout));
        var cancellationToken = drainCts.Token;

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = processingOptions.MaxConcurrentJobs,
            CancellationToken = stoppingToken,
        };

        // The body ignores the token Parallel.ForEachAsync hands it: that one is cancelled as soon as reading the
        // queue stops, while ForEachAsync still awaits the bodies in flight, which is what gives them the window.
        await Parallel.ForEachAsync(jobStore.ProcessingQueue.ReadAllAsync(stoppingToken), parallelOptions, async (workItem, _) =>
        {
            var pipeline = workItem.Pipeline;

            // Taken once: the lifecycle disposes its source when it lets go of the job at the end of RunFinishedAsync.
            var abortToken = lifecycle.AbortTokenOf(pipeline.JobId);
            using var timeoutCts = new CancellationTokenSource(processingOptions.JobTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token, abortToken);

            // Record each step in the execution protocol the moment it is reached, so an interrupted
            // run shows which step was in flight.
            pipeline.OnStepStarted = (step, stepCancellationToken)
                => RecordProtocolAsync(pipeline.JobId, recorder => recorder.RecordStepStartedAsync(pipeline.JobId, step, pipeline.Steps.IndexOf(step), stepCancellationToken), stepCancellationToken);

            // Record what a step's process is given before it runs, so an interrupted run shows what the step in
            // flight was working on.
            pipeline.OnStepInputsBound = (step, inputs, stepCancellationToken)
                => RecordProtocolAsync(pipeline.JobId, recorder => recorder.RecordStepInputsAsync(pipeline.JobId, step, pipeline.Steps.IndexOf(step), inputs), stepCancellationToken);

            // Persist each step's downloadable files the moment the step finishes, so the supplier can
            // download them while later steps run (and so they survive a later step failing or timing out).
            // Recorded afterwards, so the protocol sees the persisted artifact names.
            pipeline.OnStepCompleted = async (step, stepResult, stepCancellationToken) =>
            {
                await ExtractStepDownloadsAsync(pipeline.JobId, step, stepResult, stepCancellationToken);
                await RecordProtocolAsync(pipeline.JobId, recorder => recorder.RecordStepCompletedAsync(pipeline.JobId, step, pipeline.Steps.IndexOf(step), stepCancellationToken), stepCancellationToken);
            };

            // The outcome is collected per branch and reported once below. A hard kill leaves the run without
            // terminal state on purpose: that is how restart victims stay countable.
            RunOutcome outcome;
            try
            {
                // A job aborted while it waited for a free slot does not start.
                abortToken.ThrowIfCancellationRequested();

                var startInputs = await ToStartInputAnswersAsync(workItem.StartInputs, linkedCts.Token);
                var pipelineContext = await pipeline.Run(workItem.Files, startInputs, linkedCts.Token);

                // Stage the delivery payload only when the run is deliverable and somebody may deliver it, by the
                // same rules the creation applies to the job (DeliveryCreationService). The job only turns
                // deliverable once RunFinishedAsync below sets its state, so a creation never promotes a partial
                // staging. It goes to the staging store, not the asset store: the asset directory holds deliveries
                // only, and creating one promotes the staged files once it is saved (DeliveryCreationService.CreateAsync).
                if (pipeline.State.IsDeliverable() && workItem.MayDeliver)
                    await ExtractDeliveryFilesAsync(pipeline, pipelineContext, linkedCts.Token);

                // Also when the abort came too late for the run to notice it.
                abortToken.ThrowIfCancellationRequested();
                outcome = new RunOutcome.Completed(pipeline.State);
            }
            catch (Exception ex) when (abortToken.IsCancellationRequested)
            {
                // Ahead of every other case, whatever the run did meanwhile: another instance may already process the
                // same upload again, so the job ends like after a timeout and keeps its upload.
                var reason = lifecycle.AbortReasonOf(pipeline.JobId) ?? "aborted";
                logger.LogError(ex, "Pipeline <{Pipeline}> of job <{JobId}> was aborted: {Reason}.", pipeline.Id, pipeline.JobId, reason);
                outcome = new RunOutcome.Interrupted(reason);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The timeout can hit a step or the delivery staging, so the pipeline may still report Success;
                // the job ends Cancelled either way, which keeps a partial staging undeliverable. Downloads of
                // steps finished before the timeout were already persisted by the per-step callback.
                logger.LogError("Pipeline <{Pipeline}> timed out after {Timeout}.", pipeline.Id, processingOptions.JobTimeout);
                outcome = new RunOutcome.TimedOut();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Host shutdown. The protocol write in RunFinishedAsync is best effort: it distinguishes a graceful
                // stop (Cancelled, "host shutdown") from a hard kill (no terminal state at all).
                logger.LogInformation("Pipeline <{Pipeline}> cancelled due to host shutdown.", pipeline.Id);
                outcome = new RunOutcome.ShutDown();
            }
            catch (RecordingUnavailableException ex)
            {
                // Ahead of the step check: the database interrupted the run, whatever state its steps were left in.
                logger.LogError(ex, "Pipeline <{Pipeline}> was interrupted because the execution protocol could not record it.", pipeline.Id);
                outcome = new RunOutcome.Interrupted(ex.Message);
            }
            catch (Exception) when (StepThrew(pipeline))
            {
                outcome = new RunOutcome.Completed(ProcessingState.Failed);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error while running pipeline <{Pipeline}>.", pipeline.Id);
                outcome = new RunOutcome.Crashed(ex.Message);
            }

            // On the shutdown token, not the linked one: the job timeout bounds the run, and what follows starts
            // once the run is over, so a nearly exhausted timeout must not cut the creation short. It never
            // throws, which matters here: an exception escaping the body of a Parallel.ForEachAsync stops the
            // queue from draining and, by default, the host.
            await lifecycle.RunFinishedAsync(pipeline, outcome, cancellationToken);
        });
    }

    /// <summary>
    /// Begins the drain window and ends the jobs still waiting in the processing queue right away, because none of
    /// them starts in the window. Then waits for the running jobs.
    /// </summary>
    /// <param name="cancellationToken">Signals that the host no longer waits for the running jobs.</param>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // The base cancels the stopping token before it waits, so the loop no longer takes jobs from the queue.
        var drained = base.StopAsync(cancellationToken);
        await EndQueuedJobsAsync();
        await drained;
    }

    /// <summary>
    /// Ends every job in the processing queue the way a host shutdown ends a run, all at once, so together they take
    /// no longer than one protocol write.
    /// </summary>
    private async Task EndQueuedJobsAsync()
    {
        var queued = new List<ProcessingWorkItem>();
        while (jobStore.ProcessingQueue.TryRead(out var workItem))
            queued.Add(workItem);

        // A cancelled token tells the lifecycle that the host shuts down, which limits each protocol write to its budget.
        var shutdown = new CancellationToken(canceled: true);
        await Task.WhenAll(queued.Select(workItem => lifecycle.RunFinishedAsync(workItem.Pipeline, new RunOutcome.ShutDown(), shutdown)));
    }

    /// <summary>
    /// The answers to the start inputs a job was started with, as the pipeline takes them: each opens the chosen file in
    /// the directory of its delivery in the asset store, only once a step reads it.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, StartInputAnswer>> ToStartInputAnswersAsync(IReadOnlyDictionary<string, PreviousDeliveryAsset> startInputs, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<string, StartInputAnswer>();
        foreach (var (startInputId, asset) in startInputs)
        {
            var size = await TryGetSizeAsync(asset, cancellationToken);

            // shortcut: the hash from the creation of the delivery is recorded, not checked on read, as for forwarding
            // and uploads; the asset store would have to check it for everybody who reads delivered files.
            answers[startInputId] = new StartInputFileAnswer(asset.FileName, _ => Task.FromResult(OpenAsset(asset)), size, asset.Sha256);
        }

        return answers;
    }

    /// <summary>
    /// The size of the file of an earlier delivery chosen as the answer to a start input, or <see langword="null"/> once
    /// it was deleted with its delivery. Measured before the run, so a deletion must not fail it: only the step that
    /// reads the file fails.
    /// </summary>
    private async Task<long?> TryGetSizeAsync(PreviousDeliveryAsset asset, CancellationToken cancellationToken)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var assetFileStore = scope.ServiceProvider.GetRequiredService<IAssetFileStore>();
        try
        {
            return await assetFileStore.GetSizeAsync(asset.DeliveryJobId, asset.StoredFileName, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens the file of an earlier delivery chosen as the answer to a start input. A file deleted since the start, with
    /// its delivery, fails the step that reads it.
    /// </summary>
    private Stream OpenAsset(PreviousDeliveryAsset asset)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var assetFileStore = scope.ServiceProvider.GetRequiredService<IAssetFileStore>();
        if (!assetFileStore.Exists(asset.DeliveryJobId, asset.StoredFileName))
            throw new FileNotFoundException($"The file <{asset.FileName}> of delivery <{asset.DeliveryId}>, chosen at the start, no longer exists.");

        return assetFileStore.OpenFile(asset.DeliveryJobId, asset.StoredFileName);
    }

    /// <summary>
    /// Whether a step ended the run by throwing. Such a step has logged the exception and keeps it as its error
    /// message, so the run failed in that step rather than crashed. A step failed by a condition has no error message,
    /// so an exception thrown while persisting its downloads still counts as a crash.
    /// </summary>
    private static bool StepThrew(IPipeline pipeline)
        => pipeline.Steps.Any(step => step.State == StepState.Error && step.ErrorMessage is not null);

    /// <summary>
    /// Persists a single step's outputs the moment it finishes, via <see cref="IPipeline.OnStepCompleted"/>,
    /// so they become available before later steps run. Files tagged <see cref="OutputAction.Download"/> are
    /// copied to the download store and recorded on <see cref="IPipelineStep.Downloads"/>; objects tagged
    /// <see cref="OutputAction.Visualization"/> are serialized to JSON in the visualization store and recorded
    /// on <see cref="IPipelineStep.Visualizations"/>.
    /// </summary>
    internal async Task ExtractStepDownloadsAsync(Guid jobId, IPipelineStep step, StepResult stepResult, CancellationToken cancellationToken = default)
    {
        // A skipped or pre-failed step produces no process result
        if (stepResult.Result is null)
            return;

        using var scope = serviceScopeFactory.CreateScope();
        var downloadFileStore = scope.ServiceProvider.GetRequiredService<IDownloadFileStore>();
        var visualizationFileStore = scope.ServiceProvider.GetRequiredService<IVisualizationFileStore>();

        // Names are deterministic per step so they're readable on disk; collisions within the same store get a
        // numeric suffix to avoid silent overwrites. Downloads and visualizations live in separate stores and
        // track their used names independently.
        var stepIdPrefix = step.Id.SanitizeFileName();
        var usedDownloadNames = new HashSet<string>(StringComparer.Ordinal);
        var usedVisualizationNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var outputAction in step.OutputActions)
        {
            // PipelineStep fails a step whose Download or Visualization value is missing or mistyped, unless a
            // fail condition ended it first. Such a value is skipped here.
            var data = stepResult.ExtractProperty(outputAction.Property);

            if (outputAction.Actions.Contains(OutputAction.Download))
            {
                foreach (var transferFile in ResolveFiles(data))
                {
                    var fileName = MakeUniqueStepFileName(stepIdPrefix, transferFile.OriginalFileName, usedDownloadNames);
                    await CopyToAsync(downloadFileStore, jobId, fileName, transferFile, cancellationToken);
                    step.AddDownload(new PersistedFile(transferFile.OriginalFileName, fileName));
                }
            }

            if (outputAction.Actions.Contains(OutputAction.Visualization) && data is IVisualization)
            {
                // The visualization output value is the config object itself (not a file): serialize it to JSON
                // in the dedicated visualization store. The frontend fetches it and renders the component the
                // config's own type discriminator selects.
                var originalFileName = $"{outputAction.Property}.json";
                var fileName = MakeUniqueStepFileName(stepIdPrefix, originalFileName, usedVisualizationNames);
                SerializeVisualization(visualizationFileStore, jobId, fileName, data);
                step.AddVisualization(new StepVisualization(originalFileName, fileName));
            }
        }
    }

    /// <summary>
    /// Stages the delivery payload files (<see cref="OutputAction.Delivery"/>) of every completed step in the
    /// staging store, from where creating the delivery promotes them into the asset store, and records them on
    /// <see cref="IPipelineStep.DeliveryFiles"/>. Only called for a successfully
    /// completed, deliverable run (gated in <see cref="ExecuteAsync"/>). A delivery file keeps its original name,
    /// without the step prefix downloads carry, because the names of a delivery are often agreed with the data
    /// supplier. The names are unique across the whole delivery, since all of its files share one directory: in the
    /// order of the steps and their outputs, the first file keeps its name and every further one gets a counter.
    /// Each delivery file's origin is traced back via <see cref="PipelineExtensions.UnwrapOrigin"/>
    /// so a file that entered as an upload can be told apart from one produced by a step.
    /// </summary>
    internal async Task ExtractDeliveryFilesAsync(IPipeline pipeline, PipelineContext context, CancellationToken cancellationToken = default)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var stagingFileStore = scope.ServiceProvider.GetRequiredService<IAssetStagingFileStore>();

        // Case-insensitive, because File.pdf and file.pdf address the same file on Windows and macOS.
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var step in pipeline.Steps)
        {
            if (!context.StepResults.TryGetValue(step.Id, out var stepResult))
                continue;

            foreach (var outputAction in step.OutputActions)
            {
                if (!outputAction.Actions.Contains(OutputAction.Delivery))
                    continue;

                var data = stepResult.ExtractProperty(outputAction.Property);

                foreach (var deliveryFile in ResolveFiles(data))
                {
                    var fileName = MakeUniqueDeliveryFileName(step.Id, deliveryFile.OriginalFileName, usedNames);
                    await CopyToAsync(stagingFileStore, pipeline.JobId, fileName, deliveryFile, cancellationToken);
                    var fromUpload = context.Upload.Contains(deliveryFile.UnwrapOrigin(), ReferenceEqualityComparer.Instance);

                    step.AddDeliveryFile(new PersistedFile(deliveryFile.OriginalFileName, fileName, fromUpload));
                }
            }
        }
    }

    /// <summary>
    /// Runs one protocol write against a fresh scope. The recorder swallows its own write failures;
    /// this additionally guards scope creation and resolution, because a protocol problem must never
    /// tear down the running pipeline. Only a <see cref="RecordingUnavailableException"/> of a write the
    /// status depends on gets through: it leaves the pipeline and interrupts the run. So does the cancellation of a
    /// write once <paramref name="cancellationToken"/> stops the run, so that no further step starts.
    /// </summary>
    private async Task RecordProtocolAsync(Guid jobId, Func<IRecorder, Task> record, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var recorder = scope.ServiceProvider.GetRequiredService<IRecorder>();
            await record(recorder);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not RecordingUnavailableException)
        {
            logger.LogWarning(ex, "Writing the execution protocol for job <{JobId}> failed; the job continues.", jobId);
        }
    }

    private static IEnumerable<IPipelineFile> ResolveFiles(object? data) => data switch
    {
        IEnumerable<IPipelineFile> files => files,
        IPipelineFile singleFile => [singleFile],
        _ => [],
    };

    private string MakeUniqueDeliveryFileName(string stepId, string originalFileName, HashSet<string> usedNames)
    {
        var fileName = OriginalFileNaming.MakeUnique(originalFileName, usedNames);
        if (fileName != originalFileName.SanitizeFileName())
        {
            logger.LogWarning(
                "Duplicate delivery filename <{Original}> in step <{Step}>. Persisting as <{Final}>.",
                originalFileName,
                stepId,
                fileName);
        }

        return fileName;
    }

    private string MakeUniqueStepFileName(string stepIdPrefix, string originalFileName, HashSet<string> usedNames)
    {
        var baseName = $"{stepIdPrefix}_{originalFileName.SanitizeFileName()}";
        if (usedNames.Add(baseName))
            return baseName;

        var stem = Path.GetFileNameWithoutExtension(baseName);
        var extension = Path.GetExtension(baseName);
        for (var counter = 2; counter < int.MaxValue; counter++)
        {
            var candidate = $"{stem}_{counter}{extension}";
            if (usedNames.Add(candidate))
            {
                logger.LogWarning(
                    "Duplicate output filename in step <{Step}>: <{Original}>. Persisting as <{Final}>.",
                    stepIdPrefix,
                    originalFileName,
                    candidate);
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"Could not generate a unique on-disk name for <{originalFileName}> in step <{stepIdPrefix}>.");
    }

    private static void SerializeVisualization(IJobFileStore store, Guid jobId, string fileName, object? data)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(data, VisualizationJsonOptions);
        using var outStream = store.CreateFile(jobId, fileName);
        outStream.Write(json);
    }

    /// <summary>
    /// Copies a step output into a job file store. The source may still have to be fetched from remote
    /// storage (a matcher passes an uploaded file through unchanged, so a matcher output tagged for
    /// download or delivery can trigger the very first fetch here), which is why the job's token has to
    /// reach this far: the caller is awaited inside <see cref="IPipeline.Run(IReadOnlyList{IPipelineFile}, CancellationToken)"/>, so a fetch that cannot
    /// be cancelled would outlive both the job timeout and a host shutdown.
    /// </summary>
    private static async Task CopyToAsync(IJobFileStore store, Guid jobId, string fileName, IPipelineFile source, CancellationToken cancellationToken)
    {
        using var outStream = store.CreateFile(jobId, fileName);
        using var inStream = await source.OpenReadAsync(cancellationToken);
        await inStream.CopyToAsync(outStream, cancellationToken);
    }
}
