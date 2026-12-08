using Geopilot.Api.Models;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Channels;
using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Api.Processing;

/// <summary>
/// Writes the execution protocol (<see cref="Recording"/> and children) while a job runs.
///
/// The status of a job is read from the protocol, so each write is as hard as its readers need it.
/// <see cref="RecordJobStartedAsync"/> is hard and throws when the record cannot be written, because a job we
/// cannot account for must not be accepted. The writes the status depends on while the job runs (the passed
/// preflight, the start and the completion of a step) are tried again after a transient database failure, three
/// attempts in all, and then throw <see cref="RecordingUnavailableException"/>: the job cannot go on unrecorded,
/// but nothing is wrong with its data, so it ends cancelled and keeps its upload. Stopping the job (abort, timeout,
/// shutdown) cuts their attempts short with an <see cref="OperationCanceledException"/>. The heartbeat that confirms
/// a run whose end is about to be carried out throws the same way, so a database that is away is not mistaken for a
/// dead run. The writes that follow a run that already ended (the failed preflight, the terminal state, the failed
/// delivery) are tried as often and then only logged; a run whose terminal write failed keeps a null terminal state
/// and reads as "outcome unknown", indistinguishable from a restart victim, which is the honest answer. Every other
/// write is soft, as is any failure that is not transient: it is logged as a warning, because a protocol failure must
/// not tear down a running pipeline.
/// </summary>
public interface IRecorder
{
    /// <summary>
    /// Writes the recording including the definition snapshot and the upload manifest. Hard: an exception
    /// here means no record, and the caller must not start the job.
    /// </summary>
    /// <param name="job">The created job with its pipeline attached.</param>
    /// <param name="mandate">The mandate the job was started for.</param>
    /// <param name="supplier">The user or machine client that started the job, or <see langword="null"/> when it was started anonymously on a public mandate.</param>
    /// <param name="upload">The upload whose files the job processes.</param>
    Task RecordJobStartedAsync(ProcessingJob job, Mandate mandate, Supplier? supplier, UploadInfo upload);

    /// <summary>
    /// Records the outcome of the malware scan and the per-file hashes it computed. Soft.
    /// </summary>
    /// <param name="jobId">The job whose upload was scanned.</param>
    /// <param name="scanResult">The scan outcome.</param>
    Task RecordScanOutcomeAsync(Guid jobId, Services.ScanResult scanResult);

    /// <summary>
    /// Records the scan outcome and hashes like <see cref="RecordScanOutcomeAsync"/>, and that the job was queued
    /// for its run. Tried again after a transient failure.
    /// </summary>
    /// <param name="jobId">The job whose preflight passed.</param>
    /// <param name="scanResult">The scan outcome.</param>
    /// <param name="cancellationToken">Stops the preflight, and with it the write and its attempts.</param>
    /// <exception cref="RecordingUnavailableException">If the database stayed unavailable through every attempt.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancellationToken"/> stopped the preflight first.</exception>
    Task RecordPreflightPassedAsync(Guid jobId, Services.ScanResult scanResult, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the run as failed before its pipeline ever ran (preflight failure). Tried again after a transient
    /// failure, then only logged.
    /// </summary>
    /// <param name="jobId">The job whose preflight failed.</param>
    /// <param name="failureReason">Why the preflight failed.</param>
    Task RecordPreflightFailedAsync(Guid jobId, string failureReason);

    /// <summary>
    /// Writes the step row the moment the pipeline reaches the step, so an interrupted run shows which
    /// step was in flight. Tried again after a transient failure.
    /// </summary>
    /// <param name="jobId">The job the step belongs to.</param>
    /// <param name="pipelineStep">The step about to run.</param>
    /// <param name="order">The position of the step within the pipeline, starting at 0.</param>
    /// <param name="cancellationToken">Stops the run, and with it the write and its attempts.</param>
    /// <exception cref="RecordingUnavailableException">If the database stayed unavailable through every attempt.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancellationToken"/> stopped the run first.</exception>
    Task RecordStepStartedAsync(Guid jobId, IPipelineStep pipelineStep, int order, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes what the step's process is given, once the step bound its inputs and before the process runs, so an
    /// interrupted run shows what the step in flight was working on. An uploaded file gets its size, and if the step
    /// took it from the upload itself also its hash, from the manifest. Soft.
    /// </summary>
    /// <param name="jobId">The job the step belongs to.</param>
    /// <param name="pipelineStep">The step about to run its process.</param>
    /// <param name="order">The position of the step within the pipeline, starting at 0.</param>
    /// <param name="inputs">What the process is given, in the order of its parameters.</param>
    Task RecordStepInputsAsync(Guid jobId, IPipelineStep pipelineStep, int order, IReadOnlyList<StepInput> inputs);

    /// <summary>
    /// Appends to the row of a step what its process read from a binding of the host while it ran, after the inputs
    /// it was given. Unlike the other writes for a step it does not create a missing step row, which the start record
    /// creates; without one it logs and writes nothing. Soft.
    /// </summary>
    /// <param name="jobId">The job the step belongs to.</param>
    /// <param name="stepId">The id of the step whose process read the binding.</param>
    /// <param name="input">What the process read, with the origin <see cref="InputOrigin.Binding"/>.</param>
    /// <param name="cancellationToken">Stops the run, and with it the write.</param>
    Task RecordBindingInputAsync(Guid jobId, string stepId, StepInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the step row with its terminal state, timing, messages, condition evaluations and the
    /// artifacts persisted so far. Tried again after a transient failure.
    /// </summary>
    /// <param name="jobId">The job the step belongs to.</param>
    /// <param name="pipelineStep">The completed step.</param>
    /// <param name="order">The position of the step within the pipeline, starting at 0.</param>
    /// <param name="cancellationToken">Stops the run, and with it the write and its attempts.</param>
    /// <exception cref="RecordingUnavailableException">If the database stayed unavailable through every attempt.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancellationToken"/> stopped the run first.</exception>
    Task RecordStepCompletedAsync(Guid jobId, IPipelineStep pipelineStep, int order, CancellationToken cancellationToken = default);

    /// <summary>
    /// Refreshes the heartbeat of the run of a job whose end is about to be carried out, if the run is still alive
    /// by its heartbeat (see <see cref="Liveness.RefreshHeartbeatsAsync"/>). Tried again after a transient failure.
    /// </summary>
    /// <param name="jobId">The job whose run is confirmed.</param>
    /// <param name="cancellationToken">Bounds the write and its pauses.</param>
    /// <returns>Whether the run was refreshed: <see langword="false"/> for a run the database considers dead, and
    /// after a failure that is not transient, which is logged.</returns>
    /// <exception cref="RecordingUnavailableException">If the database stayed unavailable through every attempt.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancellationToken"/> stopped the write first.</exception>
    Task<bool> RecordHeartbeatAsync(Guid jobId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the run's terminal state and run outcome and reconciles every step row: steps that threw or were never
    /// reached get their row here, and delivery artifacts extracted after the last step are added. Tried again
    /// after a transient failure, then only logged.
    /// </summary>
    /// <param name="jobId">The finished job.</param>
    /// <param name="steps">All steps of the pipeline, in pipeline order.</param>
    /// <param name="terminalState">The state the job ended in.</param>
    /// <param name="runOutcome">How the run ended.</param>
    /// <param name="failureReason">Why the run failed or was cancelled, when known.</param>
    /// <param name="cancellationToken">Bounds the write and its pauses; a cancelled write is logged like any other
    /// failed one.</param>
    /// <returns>Whether the terminal state was written.</returns>
    Task<bool> RecordRunFinishedAsync(Guid jobId, IReadOnlyList<IPipelineStep> steps, ProcessingState terminalState, RunOutcomeKind runOutcome, string? failureReason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records why geopilot refused or could not create the delivery of a run, on the web or for a machine delivery,
    /// replacing an earlier reason. Only the recording of a run whose starter may deliver and whose data allow a
    /// delivery, or whose outcome is not recorded yet, keeps it, and only while the run is not dead: a reason would
    /// settle a dead attempt and open it to a delivery. Tried again after a transient failure, then only logged.
    /// </summary>
    /// <param name="jobId">The job whose delivery could not be created.</param>
    /// <param name="reason">Why creating the delivery failed, in fixed messages: never a value of the delivery fields.</param>
    /// <param name="cancellationToken">Bounds the write and its pauses; a cancelled write is logged like any other
    /// failed one.</param>
    /// <returns>Whether the reason was written: <see langword="false"/> for a run that does not keep it, and when the
    /// write failed.</returns>
    Task<bool> RecordDeliveryFailedAsync(Guid jobId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the row of an attempt of a reaction the moment an instance claims it, into the recording its delivery comes
    /// from, so an attempt whose instance stopped shows as running. Soft.
    /// </summary>
    /// <param name="reaction">The claimed reaction.</param>
    /// <param name="config">The configuration the channel of the attempt runs with, secrets masked, or
    /// <see langword="null"/> when the channel is unknown.</param>
    Task RecordReactionAttemptStartedAsync(DeliveryReaction reaction, IReadOnlyDictionary<string, RecordedConfigValue>? config);

    /// <summary>
    /// Completes the row of an attempt with the state the reaction is in now and what the attempt reported, and
    /// writes the row late when its start is missing. Soft.
    /// </summary>
    /// <param name="reaction">The reaction as it was claimed for the attempt.</param>
    /// <param name="config">The configuration the start was given, for a row written late.</param>
    /// <param name="state">The state the reaction is in now, or <see langword="null"/> when the attempt no longer held it.</param>
    /// <param name="message">What the channel reported, or why the attempt failed.</param>
    Task RecordReactionAttemptFinishedAsync(DeliveryReaction reaction, IReadOnlyDictionary<string, RecordedConfigValue>? config, ReactionState? state, LocalizedText message);

    /// <summary>
    /// Writes one row per reaction of a deleted delivery with the state the deletion left it in, so the protocol
    /// shows which reactions had forwarded the delivery by then, and who deleted it. Soft.
    /// </summary>
    /// <param name="deliveryId">The deleted delivery.</param>
    /// <param name="reactions">The reactions of the delivery after the deletion.</param>
    /// <param name="userId">The user who deleted the delivery.</param>
    Task RecordDeliveryDeletedAsync(int deliveryId, IReadOnlyList<DeliveryReaction> reactions, int userId);

    /// <summary>
    /// Writes one row per reaction an administrator reset, and who reset it. The attempts after a reset count from one
    /// again, while the rows of the attempts before it keep their outcome. Soft.
    /// </summary>
    /// <param name="deliveryId">The delivery whose reactions were reset.</param>
    /// <param name="reactions">The reactions the reset made due again.</param>
    /// <param name="userId">The administrator who reset them.</param>
    Task RecordReactionsResetAsync(int deliveryId, IReadOnlyList<DeliveryReaction> reactions, int userId);
}
