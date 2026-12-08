using Geopilot.Api.Contracts;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Pipeline;
using Geopilot.PipelineCore.Pipeline;
using System.Text.Json;

namespace Geopilot.Api;

/// <summary>
/// Provides extension methods for mapping domain models to DTOs.
/// </summary>
internal static class DtoMapperExtensions
{
    /// <summary>
    /// Id of the synthetic preflight step that always leads the reported steps.
    /// </summary>
    internal const string PreflightStepId = "preflight";

    private static readonly LocalizedText PreflightStepName = new(new Dictionary<string, string>
    {
        ["de"] = "Vorbereitung",
        ["en"] = "Preparation",
        ["fr"] = "Préparation",
        ["it"] = "Preparazione",
    });

    /// <summary>
    /// Message shown when preflight fails. <c>{jobId}</c> is replaced with the job id so support can trace the run.
    /// </summary>
    private static readonly LocalizedText PreflightFailedMessageTemplate = new(new Dictionary<string, string>
    {
        ["de"] = "Beim Starten der Verarbeitung ist ein Fehler aufgetreten. Möglicherweise liegt ein Problem mit den hochgeladenen Dateien oder ein Serverfehler vor. Bitte versuchen Sie es später erneut und benachrichtigen Sie den Support, falls das Problem weiterhin besteht. Referenz für den Support: {jobId}.",
        ["en"] = "An error occurred while starting the processing. This may be caused by a problem with the uploaded files or by a server error. Please try again later and notify support if the problem persists. Reference for support: {jobId}.",
        ["fr"] = "Une erreur s'est produite lors du démarrage du traitement. Cela peut être dû à un problème avec les fichiers téléversés ou à une erreur du serveur. Veuillez réessayer plus tard et contacter le support si le problème persiste. Référence pour le support: {jobId}.",
        ["it"] = "Si è verificato un errore durante l'avvio dell'elaborazione. Potrebbe essere dovuto a un problema con i file caricati o a un errore del server. Riprova più tardi e contatta il supporto se il problema persiste. Riferimento per il supporto: {jobId}.",
    });

    /// <summary>
    /// Notice for a pipeline step that failed without a condition message. <c>{jobId}</c> is replaced with the job id,
    /// under which support finds the cause in the protocol.
    /// </summary>
    private static readonly LocalizedText FailureNoticeTemplate = new(new Dictionary<string, string>
    {
        ["de"] = "Bei diesem Schritt ist ein Fehler aufgetreten. Bitte wenden Sie sich an den Support. Referenz für den Support: {jobId}.",
        ["en"] = "An error occurred in this step. Please contact support. Reference for support: {jobId}.",
        ["fr"] = "Une erreur s'est produite lors de cette étape. Veuillez contacter le support. Référence pour le support: {jobId}.",
        ["it"] = "Si è verificato un errore in questo passaggio. Contatta il supporto. Riferimento per il supporto: {jobId}.",
    });

    /// <summary>
    /// Notice for a job that a technical error outside the steps ended. <c>{jobId}</c> is replaced with the job id.
    /// </summary>
    private static readonly LocalizedText TechnicalErrorNoticeTemplate = new(new Dictionary<string, string>
    {
        ["de"] = "Bei der Verarbeitung ist ein technischer Fehler aufgetreten. Bitte wenden Sie sich an den Support. Referenz für den Support: {jobId}.",
        ["en"] = "A technical error occurred during the processing. Please contact support. Reference for support: {jobId}.",
        ["fr"] = "Une erreur technique s'est produite lors du traitement. Veuillez contacter le support. Référence pour le support: {jobId}.",
        ["it"] = "Si è verificato un errore tecnico durante l'elaborazione. Contatta il supporto. Riferimento per il supporto: {jobId}.",
    });

    /// <summary>
    /// Notice for a job that exceeded <c>Processing:JobTimeout</c>. <c>{jobId}</c> is replaced with the job id.
    /// </summary>
    private static readonly LocalizedText TimeoutNoticeTemplate = new(new Dictionary<string, string>
    {
        ["de"] = "Die Verarbeitung hat die maximale Dauer überschritten und wurde abgebrochen. Bitte wenden Sie sich an den Support. Referenz für den Support: {jobId}.",
        ["en"] = "The processing exceeded the maximum duration and was cancelled. Please contact support. Reference for support: {jobId}.",
        ["fr"] = "Le traitement a dépassé la durée maximale et a été interrompu. Veuillez contacter le support. Référence pour le support: {jobId}.",
        ["it"] = "L'elaborazione ha superato la durata massima ed è stata interrotta. Contatta il supporto. Riferimento per il supporto: {jobId}.",
    });

    /// <summary>
    /// Notice for a job that a shutdown of geopilot ended. It advises to try again: whoever reads it got it from a
    /// running instance. <c>{jobId}</c> is replaced with the job id.
    /// </summary>
    private static readonly LocalizedText ShutdownNoticeTemplate = new(new Dictionary<string, string>
    {
        ["de"] = "Die Verarbeitung wurde wegen Wartungsarbeiten an geopilot abgebrochen. Bitte versuchen Sie es erneut. Referenz für den Support: {jobId}.",
        ["en"] = "The processing was cancelled due to maintenance work on geopilot. Please try again. Reference for support: {jobId}.",
        ["fr"] = "Le traitement a été interrompu en raison de travaux de maintenance sur geopilot. Veuillez réessayer. Référence pour le support: {jobId}.",
        ["it"] = "L'elaborazione è stata interrotta a causa di lavori di manutenzione su geopilot. Riprova. Riferimento per il supporto: {jobId}.",
    });

    /// <summary>
    /// Failure notice of a dead processing, whose result is unknown. <c>{jobId}</c> is replaced with the job id, under
    /// which support finds the run in the protocol.
    /// </summary>
    private static readonly LocalizedText DeadProcessingFailureNoticeTemplate = new(new Dictionary<string, string>
    {
        ["de"] = "Die Verarbeitung wurde unterbrochen, ihr Ergebnis ist unbekannt. Bitte versuchen Sie es erneut. Geschieht das wieder, wenden Sie sich an den Support. Referenz für den Support: {jobId}.",
        ["en"] = "The processing was interrupted and its result is unknown. Please try again. If this happens again, contact support. Reference for support: {jobId}.",
        ["fr"] = "Le traitement a été interrompu et son résultat est inconnu. Veuillez réessayer. Si cela se reproduit, contactez le support. Référence pour le support: {jobId}.",
        ["it"] = "L'elaborazione è stata interrotta e il suo risultato è sconosciuto. Riprova. Se ciò si ripete, contatta il supporto. Riferimento per il supporto: {jobId}.",
    });

    /// <summary>
    /// Maps a <see cref="ProcessingJob"/> to a <see cref="ProcessingJobResponse"/>.
    /// </summary>
    /// <param name="job">The processing job to map.</param>
    /// <param name="buildDownloadUrl">Builds an absolute download URL for a (jobId, fileName) pair.</param>
    /// <param name="buildVisualizationUrl">Builds an absolute visualization-config URL for a (jobId, fileName) pair.</param>
    // shortcut: maps the job a start just created for its 202, a second path beside ToStatusResponse; answer the 202
    // from the start record too once the two can differ, for instance by a field only one of them maps.
    public static ProcessingJobResponse ToResponse(this ProcessingJob job, Func<Guid, string, Uri> buildDownloadUrl, Func<Guid, string, Uri> buildVisualizationUrl)
    {
        var pipelineName = job.Pipeline?.DisplayName ?? LocalizedText.Empty;

        var steps = new List<StepResultResponse> { BuildPreflightStep(job) };
        if (job.Pipeline != null)
        {
            steps.AddRange(job.Pipeline.Steps.Select(step => step.ToResponse(job.Id, buildDownloadUrl, buildVisualizationUrl)));
        }

        return new ProcessingJobResponse(
            job.Id,
            job.State,
            RunOutcome: null,
            FailureNotice: null,
            job.MandateId,
            pipelineName,
            steps);
    }

    /// <summary>
    /// Maps the protocol <see cref="Recording"/> of a run, loaded with its steps and artifacts, to the same
    /// <see cref="ProcessingJobResponse"/> the in-memory job yields, so any instance can answer for the run. A dead
    /// processing without a terminal state is reported as cancelled with the run outcome unknown.
    /// </summary>
    /// <param name="report">The run to map, and whether it is dead.</param>
    /// <param name="buildDownloadUrl">Builds an absolute download URL for a (jobId, fileName) pair.</param>
    /// <param name="buildVisualizationUrl">Builds an absolute visualization-config URL for a (jobId, fileName) pair.</param>
    public static ProcessingJobResponse ToStatusResponse(this ReportableRun report, Func<Guid, string, Uri> buildDownloadUrl, Func<Guid, string, Uri> buildVisualizationUrl)
    {
        var run = report.Run;

        // A dead processing with a terminal state died on the way to its delivery and keeps its end.
        var diedBeforeItsEnd = report.IsDead && run.TerminalState is null;
        var state = diedBeforeItsEnd ? ProcessingState.Cancelled : run.TerminalState ?? (run.QueuedAt is null ? ProcessingState.Pending : ProcessingState.Running);
        var runOutcome = diedBeforeItsEnd ? RunOutcomeKind.Unknown : run.RunOutcome;

        var preflightState = DerivePreflightState(state, run.QueuedAt is not null, run.Steps.Any(s => s.StartedAt is not null));
        var steps = new List<StepResultResponse> { BuildPreflightStep(run.JobId, preflightState) };
        steps.AddRange(run.Steps.OrderBy(s => s.Order).Select(step => step.ToStatusResponse(run.JobId, diedBeforeItsEnd, buildDownloadUrl, buildVisualizationUrl)));

        return new ProcessingJobResponse(
            run.JobId,
            state,
            runOutcome,
            FailureNoticeFor(runOutcome, run.JobId),
            run.MandateId,
            run.PipelineDisplayName ?? LocalizedText.Empty,
            steps);
    }

    /// <summary>
    /// Prepares a <see cref="ProcessingJobResponse"/> for showing progress: while the job runs, a finished step is
    /// reported as running until its successor has started or been skipped, and the last one until the job has
    /// ended. A running job thus always shows a running step, also while it waits for a free processing slot,
    /// between two steps and while it stages the delivery files. Only for display, the step states of the job
    /// itself stay untouched.
    /// </summary>
    public static ProcessingJobResponse WithRunningStepWhileJobRuns(this ProcessingJobResponse response)
    {
        if (response.State is not (ProcessingState.Pending or ProcessingState.Running))
            return response;

        var steps = response.Steps;
        return response with
        {
            Steps = steps.Select((step, index) =>
            {
                var isFinished = step.State is not (StepState.Pending or StepState.Running);
                var successor = steps.ElementAtOrDefault(index + 1);
                var hasSuccessorStarted = successor is not null && successor.State != StepState.Pending;
                return isFinished && !hasSuccessorStarted ? step with { State = StepState.Running } : step;
            }).ToList(),
        };
    }

    /// <summary>
    /// Builds the synthetic preflight step that always leads the reported steps. When preflight failed a
    /// generic status message is attached so the user sees that preparation, not a pipeline step, failed.
    /// </summary>
    private static StepResultResponse BuildPreflightStep(ProcessingJob job) => BuildPreflightStep(job.Id, DerivePreflightState(job));

    private static StepResultResponse BuildPreflightStep(Guid jobId, StepState state)
    {
        // The preflight's own text already names the job id, so it gets no failure notice.
        var statusMessage = state == StepState.Error ? PreflightFailedMessageTemplate.WithJobId(jobId) : null;

        return new StepResultResponse(
            PreflightStepId,
            PreflightStepName,
            state,
            statusMessage,
            ConditionMessage: null,
            FailureNotice: null,
            Downloads: new List<StepDownload>(),
            Deliveries: new List<string>(),
            Visualizations: new List<StepVisualizationResponse>());
    }

    /// <summary>
    /// Derives the preflight step's state from the job's lifecycle. Preflight runs while the job is still
    /// pending and succeeds once the pipeline has been started (the job left the pending state). A failure
    /// counts as a preflight failure only when the pipeline never started; a failure that occurs once the
    /// pipeline is running is attributed to the pipeline itself, so preflight is reported as succeeded.
    /// </summary>
    private static StepState DerivePreflightState(ProcessingJob job) => job.State switch
    {
        ProcessingState.Pending => StepState.Running,
        ProcessingState.Running => StepState.Success,
        ProcessingState.Success => StepState.Success,
        ProcessingState.Warning => StepState.Success,
        ProcessingState.DeliveryRestriction => StepState.Success,
        ProcessingState.Cancelled => StepState.Success,
        ProcessingState.Failed => job.Pipeline is null || job.Pipeline.State == ProcessingState.Pending
            ? StepState.Error
            : StepState.Success,
        _ => StepState.Pending,
    };

    // The protocol has no pipeline state, so a failure counts as a preflight failure when no step ever started, and a
    // cancellation as the preflight's when the run never reached the queue.
    private static StepState DerivePreflightState(ProcessingState state, bool queued, bool anyStepStarted) => state switch
    {
        ProcessingState.Failed when !anyStepStarted => StepState.Error,
        ProcessingState.Cancelled when !queued => StepState.Cancelled,
        ProcessingState.Pending => StepState.Running,
        _ => StepState.Success,
    };

    private static StepResultResponse ToStatusResponse(this RecordingStep step, Guid jobId, bool runDiedBeforeItsEnd, Func<Guid, string, Uri> buildDownloadUrl, Func<Guid, string, Uri> buildVisualizationUrl)
    {
        var artifacts = step.Artifacts.OrderBy(a => a.Id).ToList();

        // No instance carries the running step of a dead processing on.
        var state = runDiedBeforeItsEnd && step.State == StepState.Running ? StepState.Cancelled : step.State;

        return new StepResultResponse(
            step.StepId,
            step.DisplayName,
            state,
            step.StatusMessage,
            step.ConditionMessage,
            FailureNoticeFor(state, step.ConditionMessage, jobId),
            artifacts.Where(a => a.Kind == ArtifactKind.Download)
                .Select(a => new StepDownload(a.OriginalFileName, buildDownloadUrl(jobId, a.PersistedFileName)))
                .ToList(),
            artifacts.Where(a => a.Kind == ArtifactKind.Delivery)
                .Select(a => a.PersistedFileName)
                .ToList(),
            artifacts.Where(a => a.Kind == ArtifactKind.Visualization)
                .Select(a => new StepVisualizationResponse(a.OriginalFileName, buildVisualizationUrl(jobId, a.PersistedFileName)))
                .ToList());
    }

    /// <summary>
    /// Maps a single <see cref="IPipelineStep"/> to a <see cref="StepResultResponse"/>.
    /// </summary>
    private static StepResultResponse ToResponse(this IPipelineStep step, Guid jobId, Func<Guid, string, Uri> buildDownloadUrl, Func<Guid, string, Uri> buildVisualizationUrl)
    {
        var downloads = step.Downloads
            .Select(pd => new StepDownload(
                pd.OriginalFileName,
                buildDownloadUrl(jobId, pd.PersistedFileName)))
            .ToList();

        var deliveries = step.DeliveryFiles
            .Select(df => df.PersistedFileName)
            .ToList();

        var visualizations = step.Visualizations
            .Select(v => new StepVisualizationResponse(
                v.OriginalFileName,
                buildVisualizationUrl(jobId, v.PersistedFileName)))
            .ToList();

        return new StepResultResponse(
            step.Id,
            step.DisplayName,
            step.State,
            step.StatusMessage,
            step.ConditionMessage,
            FailureNoticeFor(step.State, step.ConditionMessage, jobId),
            downloads,
            deliveries,
            visualizations);
    }

    /// <summary>
    /// The failure notice of a step that ended in <see cref="StepState.Error"/> without a condition message: it
    /// threw, or a fail condition without a message matched. The supplier learns nothing else about the cause,
    /// which stays in the protocol.
    /// </summary>
    private static LocalizedText? FailureNoticeFor(StepState state, LocalizedText? conditionMessage, Guid jobId)
        => state == StepState.Error && conditionMessage is null ? FailureNoticeTemplate.WithJobId(jobId) : null;

    /// <summary>
    /// The failure notice of a job that did not end at a step. It derives from the run outcome alone, so the text of
    /// an exception never reaches it. A completed run gets none: its steps report the result themselves.
    /// </summary>
    private static LocalizedText? FailureNoticeFor(RunOutcomeKind? runOutcome, Guid jobId) => runOutcome switch
    {
        RunOutcomeKind.Crashed or RunOutcomeKind.Interrupted => TechnicalErrorNoticeTemplate.WithJobId(jobId),
        RunOutcomeKind.TimedOut => TimeoutNoticeTemplate.WithJobId(jobId),
        RunOutcomeKind.ShutDown => ShutdownNoticeTemplate.WithJobId(jobId),
        RunOutcomeKind.Unknown => DeadProcessingFailureNoticeTemplate.WithJobId(jobId),
        _ => null,
    };

    private static LocalizedText WithJobId(this LocalizedText template, Guid jobId)
        => template.Map(text => text.Replace("{jobId}", jobId.ToString(), StringComparison.Ordinal));

    /// <summary>
    /// Maps the <see cref="Mandate"/> entries to <see cref="MandateSummary"/>.
    /// </summary>
    /// <param name="mandates">The mandates to map.</param>
    /// <param name="deliverableMandateIds">The ids of the mandates the caller may deliver to.</param>
    public static IQueryable<MandateSummary> ToSummaries(this IQueryable<Mandate> mandates, IQueryable<int> deliverableMandateIds)
    {
        return mandates.Select(m => new MandateSummary(
            m.Id,
            m.Key,
            m.Name,
            m.Description,
            deliverableMandateIds.Contains(m.Id),
            m.EvaluatePrecursorDelivery,
            m.EvaluatePartial,
            m.EvaluateComment,
            m.MetadataFields));
    }

    /// <summary>
    /// Maps the <see cref="Delivery"/> entries to <see cref="DeliverySummary"/>.
    /// </summary>
    public static IQueryable<DeliverySummary> ToSummaries(this IQueryable<Delivery> deliveries)
    {
        return deliveries.Select(d => new DeliverySummary(d.Id, d.Date));
    }

    /// <summary>
    /// Maps a <see cref="Recording"/> including its children to a <see cref="RecordingResponse"/>.
    /// The definition snapshot is deliberately not part of the response; it is served by its own endpoint.
    /// </summary>
    public static RecordingResponse ToResponse(this Recording run, RecordingOutcome outcome, SummedUpReactionState? forwardingState, SummedUpReactionState? notificationState, List<RecordingSummaryResponse> attempts, IReadOnlyDictionary<string, LocalizedText> reactionDisplayNames)
    {
        return new RecordingResponse(
            run.JobId,
            run.PipelineId,
            run.AppVersion,
            run.MandateId,
            run.ClientKind,
            run.ClientReference,
            run.PermissionToDeliver,
            run.UploadId,
            run.UploadStorageLocation,
            run.UploadInitiatedAt,
            run.StartedAt,
            run.ScanState,
            run.ScanDetails,
            run.TerminalState,
            run.TerminalAt,
            run.FailureReason,
            run.DeliveryFailure,
            run.Files
                .OrderBy(file => file.Id)
                .Select(file => new RecordingFileResponse(file.FileName, file.StorageKey, file.DeclaredSize, file.Sha256))
                .ToList(),
            run.Steps
                .OrderBy(step => step.Order)
                .Select(step => step.ToResponse())
                .ToList(),
            run.ReactionEvents
                .OrderBy(reactionEvent => reactionEvent.OccurredAt)
                .ThenBy(reactionEvent => reactionEvent.Id)
                .Select(reactionEvent => new RecordingReactionEventResponse(
                    reactionEvent.DeliveryId,
                    reactionEvent.ReactionId,
                    reactionDisplayNames.GetValueOrDefault(reactionEvent.ReactionId),
                    reactionEvent.ReactionKind,
                    reactionEvent.Implementation,
                    reactionEvent.Event,
                    reactionEvent.Attempt,
                    reactionEvent.OccurredAt,
                    reactionEvent.FinishedAt,
                    reactionEvent.State,
                    reactionEvent.Message,
                    reactionEvent.UserId,
                    reactionEvent.AppVersion,
                    reactionEvent.Config?.ToDictionary(entry => entry.Key, entry => new RecordingConfigValueResponse(entry.Value.Value, entry.Value.Origin, entry.Value.Sha256))))
                .ToList(),
            run.ToStarter(),
            run.ToMandateReference(),
            outcome,
            forwardingState,
            notificationState,
            attempts);
    }

    /// <summary>
    /// Names who started the <paramref name="run"/>, from its loaded <see cref="Recording.User"/> or
    /// <see cref="Recording.MachineClient"/>; <see langword="null"/> when it was started without signing in.
    /// </summary>
    internal static RecordingStarter? ToStarter(this Recording run)
    {
        if (run.User is not null)
            return new RecordingStarter(run.User.Id, null, run.User.FullName);

        if (run.MachineClient is not null)
            return new RecordingStarter(null, run.MachineClient.Id, run.MachineClient.Name);

        return null;
    }

    /// <summary>
    /// Points at the loaded <see cref="Recording.Mandate"/> of the <paramref name="run"/>, if any.
    /// </summary>
    internal static MandateReference? ToMandateReference(this Recording run) =>
        run.Mandate is null ? null : new MandateReference(run.Mandate.Id, run.Mandate.Name);

    private static Dictionary<string, string?>? DeserializeEvaluatedValues(string? evaluatedValues) =>
        evaluatedValues is null ? null : JsonSerializer.Deserialize<Dictionary<string, string?>>(evaluatedValues);

    private static RecordingStepResponse ToResponse(this RecordingStep step)
    {
        return new RecordingStepResponse(
            step.StepId,
            step.DisplayName,
            step.ProcessImplementation,
            step.ProcessAssemblyName,
            step.ProcessAssemblyVersion,
            step.State,
            step.StartedAt,
            step.FinishedAt,
            step.ErrorMessage,
            step.StatusMessage,
            step.ConditionMessage,
            step.Inputs
                .OrderBy(input => input.Id)
                .Select(input => new RecordingInputResponse(
                    input.Parameter,
                    input.Origin,
                    input.Reference,
                    input.Kind,
                    input.Value,
                    input.FileName,
                    input.Size,
                    input.Sha256,
                    input.FromUpload))
                .ToList(),
            step.Conditions
                .OrderBy(condition => condition.Id)
                .Select(condition => new RecordingConditionResponse(
                    condition.ConditionId,
                    condition.Phase,
                    condition.Kind,
                    condition.Expression,
                    condition.Matched,
                    DeserializeEvaluatedValues(condition.EvaluatedValues)))
                .ToList(),
            step.Artifacts
                .OrderBy(artifact => artifact.Id)
                .Select(artifact => new RecordingArtifactResponse(
                    artifact.Kind,
                    artifact.OriginalFileName,
                    artifact.PersistedFileName,
                    artifact.FromUpload))
                .ToList());
    }
}
