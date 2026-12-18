using Geopilot.Api.Models;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Channels;
using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Api.Contracts;

/// <summary>
/// The execution protocol of one processing job: what ran, on which definition version, for whom, and how
/// it ended. A <see cref="TerminalState"/> of <see langword="null"/> means the outcome is unknown, the
/// instance died while the job ran. The definition snapshot itself is served by its own endpoint.
/// </summary>
/// <param name="JobId">The id of the processing job.</param>
/// <param name="PipelineId">The id of the pipeline that ran.</param>
/// <param name="AppVersion">The application version that executed the run.</param>
/// <param name="MandateId">The mandate the run was started for.</param>
/// <param name="ClientKind">The kind of client that started the run.</param>
/// <param name="ClientReference">The client's own identifier of the delivery a machine delivery attempt belongs to, or <see langword="null"/> when it carried none.</param>
/// <param name="PermissionToDeliver">Whether whoever started the run may deliver to its mandate, regardless of whether its data allow a delivery, decided when it started, or <see langword="null"/> for a run recorded before the protocol kept it.</param>
/// <param name="UploadId">The id of the upload the run processed.</param>
/// <param name="UploadStorageLocation">Where the uploaded files were stored, credential-free.</param>
/// <param name="UploadInitiatedAt">When the upload session was initiated (UTC).</param>
/// <param name="StartedAt">When the job was started (UTC).</param>
/// <param name="ScanState">The outcome of the malware scan.</param>
/// <param name="ScanDetails">Details of a detected threat, when the scan found one.</param>
/// <param name="TerminalState">The state the job ended in, or <see langword="null"/> when the outcome is unknown.</param>
/// <param name="TerminalAt">When the job reached its terminal state (UTC).</param>
/// <param name="FailureReason">Why the run failed or was cancelled, when no step says why: the preflight failed, the job timed out, the host shut down, or creating the pipeline, persisting the downloads or staging the delivery files failed.</param>
/// <param name="DeliveryFailure">Why geopilot last refused or could not create the delivery although the run allowed it, on the web or for a machine delivery.</param>
/// <param name="Files">The manifest of the uploaded files.</param>
/// <param name="StartInputs">The start inputs of the pipeline in the order it declares them, each with the answer the run started with or without one.</param>
/// <param name="Steps">The per-step records, in pipeline order.</param>
/// <param name="ReactionEvents">What happened to the reactions of the delivery the run produced, in the order it happened.</param>
/// <param name="StartedBy">Who started the run, or <see langword="null"/> when it was started without signing in. Who delivered is recorded on the delivery itself.</param>
/// <param name="Mandate">The mandate the run was started for, when it still exists.</param>
/// <param name="Outcome">What became of the run.</param>
/// <param name="ForwardingState">The summed up state of the transfers of its delivery, <see langword="null"/> without delivery, without transfers or once the delivery is deleted.</param>
/// <param name="NotificationState">The summed up state of the notifications of its delivery, <see langword="null"/> without delivery, without notifications or once the delivery is deleted.</param>
/// <param name="Attempts">The attempts of the delivery the run belongs to, newest first and this run among them. A run without <see cref="ClientReference"/> is the only attempt of its delivery.</param>
public record RecordingResponse(
    Guid JobId,
    string PipelineId,
    string AppVersion,
    int? MandateId,
    ClientKind ClientKind,
    string? ClientReference,
    PermissionToDeliver? PermissionToDeliver,
    Guid UploadId,
    string UploadStorageLocation,
    DateTime UploadInitiatedAt,
    DateTime StartedAt,
    ScanState ScanState,
    string? ScanDetails,
    ProcessingState? TerminalState,
    DateTime? TerminalAt,
    string? FailureReason,
    string? DeliveryFailure,
    List<RecordingFileResponse> Files,
    List<RecordingStartInputResponse> StartInputs,
    List<RecordingStepResponse> Steps,
    List<RecordingReactionEventResponse> ReactionEvents,
    RecordingStarter? StartedBy,
    MandateReference? Mandate,
    RecordingOutcome Outcome,
    SummedUpReactionState? ForwardingState,
    SummedUpReactionState? NotificationState,
    List<RecordingSummaryResponse> Attempts);

/// <summary>
/// One uploaded file of the run.
/// </summary>
/// <param name="FileName">The original file name as uploaded.</param>
/// <param name="StorageKey">The storage key relative to the run's storage location.</param>
/// <param name="DeclaredSize">The file size in bytes as declared and verified by the preflight.</param>
/// <param name="Sha256">The SHA-256 of the content as lowercase hex, when the file was scanned.</param>
public record RecordingFileResponse(
    string FileName,
    string StorageKey,
    long DeclaredSize,
    string? Sha256);

/// <summary>
/// One start input of the pipeline with the answer the run started with: a file of an earlier delivery, or nothing.
/// </summary>
/// <param name="StartInputId">The id of the start input in the pipeline definition.</param>
/// <param name="DeliveryId">The id of the delivery whose file was chosen, or <see langword="null"/> without an answer. It stays when the delivery is deleted.</param>
/// <param name="AssetId">The id of the asset of the chosen file, or <see langword="null"/> without an answer.</param>
/// <param name="FileName">The original name of the chosen file, or <see langword="null"/> without an answer.</param>
/// <param name="Sha256">The SHA-256 of the chosen file as lowercase hex, computed when its delivery was created, or <see langword="null"/> without an answer.</param>
public record RecordingStartInputResponse(
    string StartInputId,
    int? DeliveryId,
    int? AssetId,
    string? FileName,
    string? Sha256);

/// <summary>
/// The protocol record of one pipeline step.
/// </summary>
/// <param name="StepId">The step id from the pipeline definition.</param>
/// <param name="DisplayName">The step's localized display name.</param>
/// <param name="ProcessImplementation">The fully qualified type name of the process implementation.</param>
/// <param name="ProcessAssemblyName">The assembly the implementation came from.</param>
/// <param name="ProcessAssemblyVersion">The version of that assembly.</param>
/// <param name="State">The recorded state of the step.</param>
/// <param name="StartedAt">When the pipeline reached the step (UTC).</param>
/// <param name="FinishedAt">When the step finished (UTC).</param>
/// <param name="ErrorMessage">The message of the exception that failed or cancelled the step.</param>
/// <param name="StatusMessage">The localized status message the process emitted.</param>
/// <param name="ConditionMessage">The localized message of the conditions that determined the state.</param>
/// <param name="Inputs">What the step's process was given when it started, in the order of its parameters; empty for a step that ran no process.</param>
/// <param name="Conditions">The evaluation result of every checked condition, matching or not.</param>
/// <param name="Artifacts">The artifacts the step produced, by name.</param>
public record RecordingStepResponse(
    string StepId,
    LocalizedText DisplayName,
    string ProcessImplementation,
    string? ProcessAssemblyName,
    string? ProcessAssemblyVersion,
    StepState State,
    DateTime? StartedAt,
    DateTime? FinishedAt,
    string? ErrorMessage,
    LocalizedText? StatusMessage,
    LocalizedText? ConditionMessage,
    List<RecordingInputResponse> Inputs,
    List<RecordingConditionResponse> Conditions,
    List<RecordingArtifactResponse> Artifacts);

/// <summary>
/// One value a step's process was given: an element bound to a parameter of its run method, a file the process
/// configuration supplied to its constructor, or what it read from a binding while it ran, after the others.
/// </summary>
/// <param name="Parameter">The name of the run method parameter, or of the constructor parameter for a configured file or a binding.</param>
/// <param name="Origin">Where the value comes from.</param>
/// <param name="Reference">The referenced output as <c>stepId.Property</c>, for a resource or a configured file its path below the resources directory, for a binding its key, for a start input its id.</param>
/// <param name="Kind">Whether the input is a value, a file, or a reference to a step that was skipped or to a start input without an answer, which contributes nothing.</param>
/// <param name="Value">For a value its text, formatted with the invariant culture and cut after 500 characters; for a binding its entries as JSON, uncut.</param>
/// <param name="FileName">For a file its original name.</param>
/// <param name="Size">For a file its size in bytes, when known.</param>
/// <param name="Sha256">The SHA-256 of a file as lowercase hex: for an upload when it was scanned, for a resource or a configured file always, for the file of a start input the one its answer states. Files of an earlier step carry none.</param>
/// <param name="FromUpload">For a file whether it is an uploaded file passed on unchanged.</param>
public record RecordingInputResponse(
    string Parameter,
    InputOrigin Origin,
    string? Reference,
    InputKind Kind,
    string? Value,
    string? FileName,
    long? Size,
    string? Sha256,
    bool? FromUpload);

/// <summary>
/// The evaluation result of one step condition.
/// </summary>
/// <param name="ConditionId">The stable identifier from the pipeline definition, when configured.</param>
/// <param name="Phase">The phase the condition was evaluated in.</param>
/// <param name="Kind">The effect a match has on the step.</param>
/// <param name="Expression">The evaluated boolean expression.</param>
/// <param name="Matched">Whether the expression evaluated to true.</param>
/// <param name="EvaluatedValues">The values the expression referenced, rendered per parameter name.</param>
public record RecordingConditionResponse(
    string? ConditionId,
    ConditionPhase Phase,
    ConditionKind Kind,
    string Expression,
    bool Matched,
    Dictionary<string, string?>? EvaluatedValues);

/// <summary>
/// One artifact a step produced.
/// </summary>
/// <param name="Kind">What the artifact is.</param>
/// <param name="OriginalFileName">The human-readable original file name.</param>
/// <param name="PersistedFileName">The file name it was persisted under.</param>
/// <param name="FromUpload">For a delivery file: whether it entered the pipeline as an upload.</param>
public record RecordingArtifactResponse(
    ArtifactKind Kind,
    string OriginalFileName,
    string PersistedFileName,
    bool? FromUpload);

/// <summary>
/// Something that happened to a reaction of the delivery the run produced. An attempt with the state
/// <see cref="ReactionState.Running"/> and no <see cref="FinishedAt"/> whose instance has stopped never reported back:
/// its outcome is unknown.
/// </summary>
/// <param name="DeliveryId">The id of the delivery the reaction belongs to.</param>
/// <param name="ReactionId">The id of the reaction in its set.</param>
/// <param name="ReactionDisplayName">The name of the reaction in the pipeline definition as it is now, or <see langword="null"/> when the definition no longer has the reaction.</param>
/// <param name="ReactionKind">Whether the reaction forwards the delivery or reports on it.</param>
/// <param name="Implementation">The channel that runs the reaction.</param>
/// <param name="Event">What happened.</param>
/// <param name="Attempt">The number of the attempt.</param>
/// <param name="OccurredAt">When it happened (UTC); for an attempt, when it started.</param>
/// <param name="FinishedAt">When the attempt reported back (UTC).</param>
/// <param name="State">The state of the reaction afterwards, or <see langword="null"/> when the attempt no longer held its reaction once it reported.</param>
/// <param name="Message">What the channel reported, or why the attempt failed.</param>
/// <param name="UserId">The user who caused the event, such as the one who deleted the delivery, or <see langword="null"/> when the application did.</param>
/// <param name="AppVersion">For an attempt the version of the application that ran it, or <see langword="null"/> for an attempt recorded before the protocol kept it.</param>
/// <param name="Config">For an attempt the configuration its channel ran with, per parameter, or <see langword="null"/> when the channel is unknown or the attempt was recorded before the protocol kept it.</param>
public record RecordingReactionEventResponse(
    int DeliveryId,
    string ReactionId,
    LocalizedText? ReactionDisplayName,
    ReactionKind ReactionKind,
    string Implementation,
    ReactionEvent Event,
    int? Attempt,
    DateTime OccurredAt,
    DateTime? FinishedAt,
    ReactionState? State,
    LocalizedText? Message,
    int? UserId,
    string? AppVersion,
    Dictionary<string, RecordingConfigValueResponse>? Config);

/// <summary>
/// The value of one channel parameter as an attempt ran with it.
/// </summary>
/// <param name="Value">The value as configured, not converted: a text, a number, a switch or a list. A secret that is set reads <c>**********</c>, a resource file is the path below the resources directory.</param>
/// <param name="Origin">Where the value came from: the base configuration of the installation, the pipeline definition or the mandate.</param>
/// <param name="Sha256">For a resource file the SHA-256 of its content when the attempt started, as lowercase hex; <see langword="null"/> when the file is missing or lies outside the resources directory, and for any other parameter.</param>
public record RecordingConfigValueResponse(
    object? Value,
    ConfigOrigin Origin,
    string? Sha256);
