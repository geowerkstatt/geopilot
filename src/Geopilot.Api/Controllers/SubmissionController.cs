using Geopilot.Api.Authorization;
using Geopilot.Api.Contracts;
using Geopilot.Api.Enums;
using Geopilot.Api.Exceptions;
using Geopilot.Api.FileAccess;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Swashbuckle.AspNetCore.Annotations;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Geopilot.Api.Controllers;

/// <summary>
/// Machine based delivery: one call hands geopilot a mandate, the delivery details and the data, and the
/// attempt is then polled until it is delivered or refused. The resource exists only where the installation
/// offers the capability (<c>MachineDelivery:Enabled</c>).
/// </summary>
[ApiController]
[Route("api/v{version:apiVersion}/[controller]")]
public class SubmissionController : ControllerBase
{
    /// <summary>
    /// What a single form field of the multipart form may take. The fields carry a mandate key, a flag, an id
    /// and a comment; without a bound of their own they would be read into memory up to the whole job size,
    /// which is dimensioned for file content.
    /// </summary>
    private const int MaxFormFieldBytes = 8 * 1024;

    /// <summary>
    /// What a caller refused for want of capacity is told to wait. Deliberately a constant: the queue is not
    /// observable from here, and a made-up estimate would be worse than a plain "not now".
    /// </summary>
    private const int RetryAfterSeconds = 60;

    private readonly ILogger<SubmissionController> logger;
    private readonly Context context;
    private readonly IMandateService mandateService;
    private readonly IProcessingService processingService;
    private readonly IUploadStore uploadStore;
    private readonly IUploadStorage uploadStorage;
    private readonly IUploadOrchestrationService uploadOrchestration;
    private readonly IDownloadFileStore downloadFileStore;
    private readonly IContentTypeProvider contentTypeProvider;
    private readonly UploadOptions uploadOptions;
    private readonly TimeSpan jobRetention;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubmissionController"/> class.
    /// </summary>
    public SubmissionController(
        ILogger<SubmissionController> logger,
        Context context,
        IMandateService mandateService,
        IProcessingService processingService,
        IUploadStore uploadStore,
        IUploadStorage uploadStorage,
        IUploadOrchestrationService uploadOrchestration,
        IDownloadFileStore downloadFileStore,
        IContentTypeProvider contentTypeProvider,
        IOptions<UploadOptions> uploadOptions,
        IOptions<ProcessingOptions> processingOptions)
    {
        ArgumentNullException.ThrowIfNull(uploadOptions);
        ArgumentNullException.ThrowIfNull(processingOptions);

        this.logger = logger;
        this.context = context;
        this.mandateService = mandateService;
        this.processingService = processingService;
        this.uploadStore = uploadStore;
        this.uploadStorage = uploadStorage;
        this.uploadOrchestration = uploadOrchestration;
        this.downloadFileStore = downloadFileStore;
        this.contentTypeProvider = contentTypeProvider;
        this.uploadOptions = uploadOptions.Value;
        jobRetention = processingOptions.Value.JobRetention;
    }

    /// <summary>
    /// Starts a machine delivery for files that were uploaded beforehand. This is the form an installation
    /// expects that keeps its uploads outside the API, where the client obtains the upload and its URLs first.
    /// </summary>
    /// <param name="request">The mandate, the upload and the delivery details.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [Authorize(Policy = GeopilotPolicies.Supplier)]
    [HttpPost]
    [SwaggerResponse(StatusCodes.Status202Accepted, "The attempt was accepted and is being processed, or already failed because its processing could not be started.", typeof(SubmissionResponse), "application/json")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "This installation takes the files with the request, the upload has no file with a file extension, or the delivery details violate the rules of the mandate.", typeof(ValidationProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status401Unauthorized, "The caller is not authorized.")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "No mandate with the given key is accessible, or the upload does not exist.")]
    [SwaggerResponse(StatusCodes.Status409Conflict, "The mandate cannot take a delivery, or the upload is still being processed by an earlier attempt.")]
    public async Task<IActionResult> Create(SubmissionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (uploadOptions.Backend != UploadBackend.Cloud)
        {
            return BadRequest("This installation takes the files with the request. Send them as multipart/form-data to api/v1/submission/multipart instead of referencing an upload.");
        }

        var supplier = await context.GetSupplierAsync(User);

        // The key is free text from the request: it may be reflected to its sender, but it must not reach the log.
        var mandate = await mandateService.GetMandateByKeyAsync(request.MandateKey, supplier);
        if (mandate is null)
        {
            logger.LogInformation("A machine delivery was refused because no accessible mandate carries the given key.");
            return NotFound($"No mandate with key <{request.MandateKey}> found.");
        }

        MandateDeliverability deliverability;
        try
        {
            deliverability = await mandateService.GetDeliverabilityAsync(mandate, request.UploadId);
        }
        catch (ArgumentException)
        {
            logger.LogInformation("A machine delivery was refused because upload <{UploadId}> is unknown.", request.UploadId);
            return NotFound($"No upload with id <{request.UploadId}> found.");
        }
        catch (InvalidOperationException)
        {
            // The upload exists but none of its files carries an extension, so its file types cannot be checked.
            logger.LogInformation("A machine delivery was refused because upload <{UploadId}> has no file with a file extension.", request.UploadId);
            return BadRequest($"Upload <{request.UploadId}> has no file with a file extension, so its file types cannot be checked against the mandate.");
        }

        switch (deliverability)
        {
            case MandateDeliverability.DeliveryNotAllowed:
                return Conflict($"Mandate <{request.MandateKey}> does not accept deliveries.");
            case MandateDeliverability.PipelineNotConfigured:
                return Conflict($"Mandate <{request.MandateKey}> names no pipeline this installation offers, which is a configuration issue of the installation.");
            case MandateDeliverability.FilesNotAccepted:
                return BadRequest($"Mandate <{request.MandateKey}> does not accept all file types of the upload.");
            default:
                break;
        }

        var clientReference = ReadClientReference(request.ClientReference, nameof(SubmissionRequest.ClientReference));
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var fields = new DeliveryFields(request.PartialDelivery, request.PrecursorDeliveryId, request.Comment, request.Metadata, clientReference);
        var fieldErrors = await ValidateDeliveryFieldsAsync(mandate, fields, supplier, cancellationToken);
        if (fieldErrors.Count > 0)
        {
            foreach (var fieldError in fieldErrors)
            {
                foreach (var message in fieldError.Value)
                {
                    ModelState.AddModelError(fieldError.Key, message);
                }
            }

            return ValidationProblem(ModelState);
        }

        // Started on the request thread: the execution protocol classifies the client from the current request,
        // and without it every machine delivery would be recorded as coming from an unknown client. The delivery
        // fields make the job an attempt whose delivery geopilot creates itself. A machine client answers no start input.
        ProcessingJob job;
        try
        {
            job = await processingService.StartJobAsync(request.UploadId, mandate.Id, supplier, fields, ImmutableDictionary<string, StartInputAnswerRequest>.Empty);
        }
        catch (JobAlreadyActiveException)
        {
            logger.LogInformation("A machine delivery was refused because upload <{UploadId}> is still being processed.", request.UploadId);
            return Conflict($"Upload <{request.UploadId}> is still being processed by an earlier attempt. Poll that attempt instead of submitting the upload again.");
        }

        logger.LogInformation("Accepted machine delivery <{JobId}> for mandate <{MandateId}>.", job.Id, mandate.Id);
        return Accepted(BuildStatusUrl(job.Id), await BuildAcceptedResponseAsync(job, cancellationToken));
    }

    /// <summary>
    /// Starts a machine delivery whose files come with the request. This is the form an installation expects
    /// that writes uploads through the API itself. The form fields must precede the files, so a wrong mandate
    /// or a missing delivery detail is refused before any file content is read.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [Authorize(Policy = GeopilotPolicies.Supplier)]
    [HttpPost("multipart")]
    [Consumes("multipart/form-data")]
    [SelfManagedBodySize]
    [DisableFormValueModelBinding]
    [MultipartRequestBody(typeof(SubmissionMultipartRequest))]
    [SwaggerResponse(StatusCodes.Status202Accepted, "The attempt was accepted and is being processed, or already failed because its processing could not be started.", typeof(SubmissionResponse), "application/json")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "This installation expects the files to be uploaded beforehand, or the delivery details violate the rules of the mandate.", typeof(ValidationProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status401Unauthorized, "The caller is not authorized.")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "No mandate with the given key is accessible.")]
    [SwaggerResponse(StatusCodes.Status409Conflict, "The mandate cannot take a delivery.")]
    [SwaggerResponse(StatusCodes.Status413PayloadTooLarge, "A file is larger than this installation accepts.")]
    [SwaggerResponse(StatusCodes.Status503ServiceUnavailable, "This installation is at its upload capacity. Retry after the time the Retry-After header names.")]
    public async Task<IActionResult> CreateWithFiles(CancellationToken cancellationToken)
    {
        // Only a backend that writes through the API can take the files from the request itself.
        if (uploadStorage is not DirectUploadStorage directStorage)
        {
            return BadRequest("This installation stores uploads outside the API. Upload the files first and reference the upload id in a JSON request to api/v1/submission.");
        }

        var boundary = ReadBoundary();
        if (boundary is null)
        {
            return BadRequest("The request is not a valid multipart form.");
        }

        var atCapacity = await RefuseWhileAtCapacityAsync();
        if (atCapacity is not null)
            return atCapacity;

        RaiseBodySizeLimit();

        var supplier = await context.GetSupplierAsync(User);
        var uploadId = Guid.NewGuid();
        var storedFiles = new List<UploadedFileInfo>();
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Set when the first file part arrives, which is the moment the fields are complete and checked.
        (Mandate Mandate, DeliveryFields Fields)? target = null;
        var accepted = false;

        try
        {
            // The session comes before the body, so the sweep finds an owner for every file from the moment it
            // lands, and the release in the finally covers it on every failure. Its file list stays empty until
            // the last file is stored, so the direct upload endpoint takes nothing for it meanwhile.
            await uploadStore.CreateUploadAsync(uploadId, ImmutableList<UploadedFileInfo>.Empty, cancellationToken);

            var reader = new MultipartReader(boundary, Request.Body)
            {
                // Bound what a single part may write before it is refused: without this a file over the limit
                // is stored in full and only then compared, so it costs the disk space anyway. The exact limit
                // is still enforced on the stored size. Never below the field limit, so the fields stay
                // readable on an installation whose file limit is smaller than a field.
                BodyLengthLimit = Math.Max((long)uploadOptions.MaxFileSizeMB * 1024 * 1024, MaxFormFieldBytes + 1),
            };

            for (var section = await ReadSectionAsync(reader, cancellationToken); section is not null; section = await ReadSectionAsync(reader, cancellationToken))
            {
                var disposition = section.GetContentDispositionHeader();
                if (disposition is null)
                    continue;

                if (disposition.IsFormDisposition())
                {
                    var name = disposition.Name.Value ?? string.Empty;

                    // The fields are read and checked before the first file, so one arriving afterwards would
                    // have no effect at all. Refusing it beats accepting a delivery without the detail it carried.
                    if (target is not null)
                        return BadRequest($"The form field <{name}> arrived after a file. Send every field before the files.");

                    var value = await ReadFieldAsync(section, cancellationToken);
                    if (value is null)
                        return BadRequest($"The form field <{name}> is longer than the {MaxFormFieldBytes} bytes a delivery detail may take.");

                    fields[name] = value;
                    continue;
                }

                if (!disposition.IsFileDisposition())
                    continue;

                if (target is null)
                {
                    var (resolvedMandate, resolvedFields, failure) = await ResolveMandateAsync(fields, supplier, cancellationToken);
                    if (resolvedMandate is null || resolvedFields is null)
                        return failure ?? BadRequest("The mandate and the delivery details could not be read from the request.");

                    target = (resolvedMandate, resolvedFields);
                }

                var fileFailure = await StoreFileAsync(section, disposition, target.Value.Mandate, directStorage, uploadId, storedFiles, cancellationToken);
                if (fileFailure is not null)
                    return fileFailure;
            }

            if (target is null || storedFiles.Count == 0)
            {
                return BadRequest("The request carries no files. Send the mandate and the delivery details as form fields, followed by the files.");
            }

            var (mandate, deliveryFields) = target.Value;
            await uploadStore.SetFilesAsync(uploadId, storedFiles.ToImmutableList(), cancellationToken);

            var job = await processingService.StartJobAsync(uploadId, mandate.Id, supplier, deliveryFields, ImmutableDictionary<string, StartInputAnswerRequest>.Empty);
            accepted = true;

            logger.LogInformation("Accepted machine delivery <{JobId}> with {FileCount} files for mandate <{MandateId}>.", job.Id, storedFiles.Count, mandate.Id);
            return Accepted(BuildStatusUrl(job.Id), await BuildAcceptedResponseAsync(job, cancellationToken));
        }
        catch (Exception ex) when (ex is InvalidDataException or RequestBodyException)
        {
            // Both are the caller's to fix: a body the multipart reader cannot make sense of, and one that ended
            // before it said it would. A server error is reserved for what the installation can fix, which is why
            // the storage keeps raising its own IOException instead of being folded in here. The one size case is
            // answered as 413 where the file is stored.
            logger.LogInformation(ex, "A machine delivery was refused because its multipart body could not be read.");
            return BadRequest("The multipart body could not be read.");
        }
        finally
        {
            // Whatever landed for a refused or failed attempt is nobody's data. Released through the
            // orchestration, because the upload session has to go with the files: left behind it would count
            // against MaxActiveJobs until the age-based sweep runs and crowd out real callers. The release
            // swallows and logs its own errors, so it cannot mask the failure that brought us here.
            if (!accepted)
                await uploadOrchestration.ReleaseUploadAsync(uploadId);
        }
    }

    /// <summary>
    /// Gets the state of a machine delivery attempt. The attempt is readable while its job lives; afterwards
    /// the delivery it created is the durable record.
    /// </summary>
    /// <param name="id">The id of the attempt.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [Authorize(Policy = GeopilotPolicies.Supplier)]
    [HttpGet("{id}", Name = nameof(GetSubmissionStatus))]
    [SwaggerResponse(StatusCodes.Status200OK, "The attempt was found.", typeof(SubmissionResponse), "application/json")]
    [SwaggerResponse(StatusCodes.Status401Unauthorized, "The caller is not authorized.")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "This process knows no such attempt. It never existed, it expired with its job, or it belongs to another caller.")]
    public async Task<IActionResult> GetSubmissionStatus(Guid id, CancellationToken cancellationToken)
    {
        var attempt = await ResolveAttemptAsync(id, cancellationToken);
        if (attempt is null)
            return NotFound($"No submission with id <{id}> found.");

        return Ok(BuildResponse(attempt, await FindDeliveryIdAsync(id)));
    }

    /// <summary>
    /// Downloads a file the run offers, whatever one of its steps tagged for download.
    /// </summary>
    /// <param name="id">The id of the attempt.</param>
    /// <param name="name">The storage name of the file, taken from the <c>url</c> of a download listed on the attempt. That URL, not this name, is what a client follows.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [Authorize(Policy = GeopilotPolicies.Supplier)]
    [HttpGet("{id}/downloads/{name}", Name = nameof(GetDownload))]
    [SwaggerResponse(StatusCodes.Status200OK, "The file was found.")]
    [SwaggerResponse(StatusCodes.Status401Unauthorized, "The caller is not authorized.")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "The attempt or the file cannot be found.")]
    public async Task<IActionResult> GetDownload(Guid id, string name, CancellationToken cancellationToken)
    {
        var attempt = await ResolveAttemptAsync(id, cancellationToken);
        if (attempt is null)
            return NotFound($"No submission with id <{id}> found.");

        // shortcut: checked before the name lookup, so a file deleted meanwhile answers 500 instead of 404.
        if (!downloadFileStore.Exists(id, name))
            return NotFound($"No file <{name}> found for submission <{id}>.");

        // Served under the name the step gave it, as the attempt lists it, not the storage name. Opened last, so a
        // lookup that throws leaves no stream open.
        var downloadName = await context.FindDownloadNameAsync(id, name, cancellationToken) ?? Path.GetFileName(name);
        var contentType = contentTypeProvider.GetContentTypeAsString(name);
        return File(downloadFileStore.OpenFile(id, name), contentType, downloadName);
    }

    /// <summary>
    /// The run of an attempt, dead or not, if the caller started it. Only a run started as a machine delivery is an
    /// attempt, and another caller must not learn its state.
    /// </summary>
    private async Task<ReportableRun?> ResolveAttemptAsync(Guid id, CancellationToken cancellationToken)
    {
        var report = await context.FindReportableRecordingAsync(id, jobRetention, cancellationToken);
        if (report?.Run.SubmissionMandateKey is null)
            return null;

        var supplier = await context.GetSupplierAsync(User);
        return report.Run.UserId == supplier.UserId && report.Run.MachineClientId == supplier.MachineClientId ? report : null;
    }

    /// <summary>
    /// The delivery created for the job, by geopilot or by the caller itself. A job yields at most one in place,
    /// which the unique index on the job id of a delivery ensures, so the delivery is the record of its creation.
    /// A delivery deleted later counts as well, otherwise the attempt would fall back to processing; one still in
    /// place comes first.
    /// </summary>
    private Task<int?> FindDeliveryIdAsync(Guid jobId)
        => context.Deliveries
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(d => d.JobId == jobId)
            .OrderBy(d => d.Deleted)
            .Select(d => (int?)d.Id)
            .FirstOrDefaultAsync();

    private async Task<Dictionary<string, string[]>> ValidateDeliveryFieldsAsync(Mandate mandate, DeliveryFields fields, Supplier supplier, CancellationToken cancellationToken)
    {
        // shortcut: loads every delivery of the mandate the supplier sees; a lookup by id and an existence check
        // once mandates collect thousands.
        var visibleDeliveries = await context.Deliveries
            .AsNoTracking()
            .Where(d => d.Mandate.Id == mandate.Id)
            .FilterDeliveriesVisibleTo(supplier)
            .ToListAsync(cancellationToken);
        return DeliveryFieldValidator.Validate(mandate, fields, visibleDeliveries);
    }

    /// <summary>
    /// The status document of an attempt that was just started, from its start record like every later status, so an
    /// attempt that failed at its start reads the same in both. If the record cannot be read, the state the job itself
    /// knows, without messages: the attempt runs regardless, and a client without its id would submit it again.
    /// </summary>
    private async Task<SubmissionResponse> BuildAcceptedResponseAsync(ProcessingJob job, CancellationToken cancellationToken)
    {
        try
        {
            var attempt = await context.FindReportableRecordingAsync(job.Id, jobRetention, cancellationToken)
                ?? throw new InvalidOperationException($"The execution protocol has no run of attempt <{job.Id}>, which was just started.");
            return BuildResponse(attempt, deliveryId: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The start record of attempt <{JobId}> could not be read; the attempt is answered with its own state.", job.Id);
            var intent = job.DeliveryIntent;
            return new SubmissionResponse(job.Id, DeriveState(job.State, deliveryFailure: null, deliveryId: null), intent?.MandateKey ?? string.Empty, intent?.Fields.ClientReference, DeliveryId: null, [], []);
        }
    }

    private SubmissionResponse BuildResponse(ReportableRun attempt, int? deliveryId)
    {
        var run = attempt.Run;
        var jobResponse = attempt.ToStatusResponse(BuildDownloadUrl, BuildDownloadUrl);
        var deliveryFailure = run.DeliveryFailure ?? DescribeNotPermitted(run) ?? DescribeDiedBeforeTheDelivery(attempt);
        return BuildResponse(
            jobResponse,
            DeriveState(jobResponse.State, deliveryFailure, deliveryId),
            run.SubmissionMandateKey ?? string.Empty,
            run.ClientReference,
            deliveryFailure,
            deliveryId);
    }

    /// <summary>
    /// Why a dead attempt whose run ended has no delivery: a dead run with a terminal state is one whose data allowed
    /// a delivery its starter may make, and its instance died before it created the delivery or recorded a failure.
    /// </summary>
    private static string? DescribeDiedBeforeTheDelivery(ReportableRun attempt)
        => attempt.IsDead && attempt.Run.TerminalState is not null ? "The processing was interrupted before geopilot created the delivery." : null;

    /// <summary>
    /// Why a run whose data allow a delivery does not become one when whoever started it may not deliver, as the
    /// creation refuses it. The protocol keeps no failure for such a run, which settles with its terminal state alone.
    /// </summary>
    private static string? DescribeNotPermitted(Recording run)
        => run.PermissionToDeliver == PermissionToDeliver.NotPermitted && run.TerminalState is { } state && state.IsDeliverable()
            ? DeliveryCreationResult.DescribeNotPermitted(run.JobId)
            : null;

    private static SubmissionResponse BuildResponse(ProcessingJobResponse jobResponse, SubmissionState state, string mandateKey, string? clientReference, string? deliveryFailure, int? deliveryId)
    {
        // Both URL builders of the callers produce the download URL of this resource: visualizations are not part
        // of the machine contract and are dropped here, so they never need a URL of their own.
        var messages = new List<SubmissionMessage>();
        var downloads = new List<SubmissionDownload>();
        foreach (var step in jobResponse.Steps)
        {
            var severity = ToSeverity(step.State);
            if (step.StatusMessage is not null)
                messages.Add(new SubmissionMessage(step.Id, severity, step.StatusMessage));

            if (step.ConditionMessage is not null)
                messages.Add(new SubmissionMessage(step.Id, severity, step.ConditionMessage));

            if (step.FailureNotice is not null)
                messages.Add(new SubmissionMessage(step.Id, severity, step.FailureNotice));

            downloads.AddRange(step.Downloads.Select(download => new SubmissionDownload(step.Id, download.OriginalFileName, download.Url)));
        }

        // The notice belongs to no step, so it names the processing as a whole.
        if (jobResponse.FailureNotice is not null)
            messages.Add(new SubmissionMessage("processing", SubmissionMessageSeverity.Error, jobResponse.FailureNotice));

        // A delivery the caller created by hand after geopilot could not supersedes the failure.
        if (deliveryId is null && deliveryFailure is not null)
        {
            messages.Add(new SubmissionMessage(
                "delivery",
                SubmissionMessageSeverity.Error,
                new Dictionary<string, string> { ["en"] = deliveryFailure }));
        }

        return new SubmissionResponse(jobResponse.JobId, state, mandateKey, clientReference, deliveryId, messages, downloads);
    }

    // The state is the one the status reports: a dead processing without a terminal state is cancelled there.
    private static SubmissionState DeriveState(ProcessingState state, string? deliveryFailure, int? deliveryId)
    {
        if (deliveryId is not null)
            return SubmissionState.Delivered;

        // A delivery geopilot could not create after a run the pipeline allowed is not the fault of the delivered
        // data, so it is a failure like any other: the client retries rather than corrects. Why it failed is in the
        // messages.
        if (deliveryFailure is not null)
            return SubmissionState.Failed;

        return state switch
        {
            ProcessingState.DeliveryRestriction => SubmissionState.Rejected,
            ProcessingState.Failed or ProcessingState.Cancelled => SubmissionState.Failed,

            // A finished run whose delivery is not written yet stays in processing: reporting it as delivered
            // without a delivery id would be a lie.
            _ => SubmissionState.Processing,
        };
    }

    private static SubmissionMessageSeverity ToSeverity(StepState state) => state switch
    {
        StepState.Error or StepState.Cancelled => SubmissionMessageSeverity.Error,
        StepState.Warning or StepState.DeliveryRestriction => SubmissionMessageSeverity.Warning,
        _ => SubmissionMessageSeverity.Info,
    };

    private async Task<(Mandate? Mandate, DeliveryFields? Fields, IActionResult? Failure)> ResolveMandateAsync(Dictionary<string, string> fields, Supplier supplier, CancellationToken cancellationToken)
    {
        if (!fields.TryGetValue("mandateKey", out var mandateKey) || string.IsNullOrWhiteSpace(mandateKey))
            return (null, null, BadRequest("The form field <mandateKey> is required and must be sent before the files."));

        // The key is free text from the request: it may be reflected to its sender, but it must not reach the log.
        var mandate = await mandateService.GetMandateByKeyAsync(mandateKey, supplier);
        if (mandate is null)
        {
            logger.LogInformation("A machine delivery was refused because no accessible mandate carries the given key.");
            return (null, null, NotFound($"No mandate with key <{mandateKey}> found."));
        }

        // Without an upload id this covers everything but the file types, which are checked per file below.
        var deliverability = await mandateService.GetDeliverabilityAsync(mandate, uploadId: null);
        if (deliverability == MandateDeliverability.DeliveryNotAllowed)
            return (null, null, Conflict($"Mandate <{mandateKey}> does not accept deliveries."));

        if (deliverability == MandateDeliverability.PipelineNotConfigured)
            return (null, null, Conflict($"Mandate <{mandateKey}> names no pipeline this installation offers, which is a configuration issue of the installation."));

        var deliveryFields = ReadDeliveryFields(fields);
        if (!ModelState.IsValid)
            return (null, null, ValidationProblem(ModelState));

        var fieldErrors = await ValidateDeliveryFieldsAsync(mandate, deliveryFields, supplier, cancellationToken);
        if (fieldErrors.Count > 0)
        {
            foreach (var fieldError in fieldErrors)
            {
                foreach (var message in fieldError.Value)
                {
                    ModelState.AddModelError(fieldError.Key, message);
                }
            }

            return (null, null, ValidationProblem(ModelState));
        }

        return (mandate, deliveryFields, null);
    }

    private DeliveryFields ReadDeliveryFields(Dictionary<string, string> fields)
    {
        bool? partialDelivery = null;
        if (fields.TryGetValue("partialDelivery", out var partialText) && !string.IsNullOrWhiteSpace(partialText))
        {
            if (bool.TryParse(partialText, out var parsed))
                partialDelivery = parsed;
            else
                ModelState.AddModelError("partialDelivery", "Must be true or false.");
        }

        int? precursorDeliveryId = null;
        if (fields.TryGetValue("precursorDeliveryId", out var precursorText) && !string.IsNullOrWhiteSpace(precursorText))
        {
            if (int.TryParse(precursorText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                precursorDeliveryId = parsed;
            else
                ModelState.AddModelError("precursorDeliveryId", "Must be a whole number.");
        }

        fields.TryGetValue("comment", out var comment);
        var clientReference = ReadClientReference(fields.GetValueOrDefault("clientReference"), "clientReference");
        return new DeliveryFields(partialDelivery, precursorDeliveryId, comment, ReadMetadata(fields), clientReference);
    }

    private Dictionary<string, JsonElement>? ReadMetadata(Dictionary<string, string> fields)
    {
        if (!fields.TryGetValue("metadata", out var metadataText) || string.IsNullOrWhiteSpace(metadataText))
            return null;

        try
        {
            // The text null is a valid JSON document and reads as no metadata.
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(metadataText);
        }
        catch (JsonException)
        {
            ModelState.AddModelError("metadata", "Must be a JSON object with the ids of the metadata fields as keys.");
            return null;
        }
    }

    /// <summary>
    /// Reads the caller's own identifier of the delivery, trimmed; nothing but white space means none. The protocol
    /// keeps it as sent, so what its column cannot hold is refused, and so is an invisible character, which would make
    /// two references that look alike two deliveries. Free text from the request: it may be reflected to its sender,
    /// but it must not reach the log.
    /// </summary>
    private string? ReadClientReference(string? value, string fieldName)
    {
        var reference = value?.Trim();
        if (string.IsNullOrEmpty(reference))
            return null;

        if (reference.Length > Recording.ClientReferenceMaxLength)
            ModelState.AddModelError(fieldName, $"Must be at most {Recording.ClientReferenceMaxLength} characters.");
        else if (reference.Any(StringExtensions.IsControlOrFormat))
            ModelState.AddModelError(fieldName, "Must not contain control or invisible format characters.");

        return reference;
    }

    private async Task<IActionResult?> StoreFileAsync(
        MultipartSection section,
        ContentDispositionHeaderValue disposition,
        Mandate mandate,
        DirectUploadStorage storage,
        Guid uploadId,
        List<UploadedFileInfo> storedFiles,
        CancellationToken cancellationToken)
    {
        var fileName = HeaderUtilities.RemoveQuotes(disposition.FileName).Value;
        if (string.IsNullOrWhiteSpace(fileName))
            return BadRequest("Every file part must carry a file name.");

        if (!fileName.IsSanitizedFileName())
            return BadRequest($"The file <{fileName}> has a name geopilot would have to change: remove control and invisible characters, \\ / : * ? \" < > |, '..', spaces at the start or end and a dot at the end.");

        if (storedFiles.Any(file => string.Equals(file.FileName, fileName, StringComparison.OrdinalIgnoreCase)))
            return BadRequest($"The file <{fileName}> is sent more than once.");

        if (storedFiles.Count >= uploadOptions.MaxFilesPerJob)
            return BadRequest($"A delivery takes at most {uploadOptions.MaxFilesPerJob} files.");

        var extension = Path.GetExtension(fileName);
        if (!await mandateService.AcceptsFileExtensionAsync(mandate.Id, extension))
            return BadRequest($"The mandate does not accept files of type <{extension}>.");

        var storageKey = $"uploads/{uploadId}/{fileName}";
        var maxFileSize = (long)uploadOptions.MaxFileSizeMB * 1024 * 1024;

        long written;
        try
        {
            // Read through the wrapper: the copy into the file raises an IOException for a body that ended early
            // and for a disk that cannot take the file, and only the first is the caller's to fix. Whatever is
            // still an IOException after this came from the writing side.
            using var body = new RequestBodyStream(section.Body, leaveOpen: true);
            written = await storage.WriteAsync(storageKey, body, cancellationToken);
        }
        catch (InvalidDataException)
        {
            // The reader cut the part off at its length limit, so the file is over the limit and only partly
            // written. The whole attempt is refused anyway; the partial file goes right away.
            await storage.DeleteAsync(storageKey);
            return StatusCode(StatusCodes.Status413PayloadTooLarge, $"File <{fileName}> exceeds the {uploadOptions.MaxFileSizeMB} MB this installation accepts.");
        }

        if (written > maxFileSize)
        {
            await storage.DeleteAsync(storageKey);
            return StatusCode(StatusCodes.Status413PayloadTooLarge, $"File <{fileName}> exceeds the {uploadOptions.MaxFileSizeMB} MB this installation accepts.");
        }

        storedFiles.Add(new UploadedFileInfo(fileName, storageKey, written, section.ContentType));
        return null;
    }

    /// <summary>
    /// Refuses the attempt while the installation is already holding as much as it accepts. The JSON form
    /// inherits these two limits from the upload it references, which was initiated through
    /// <see cref="UploadController"/>; this form creates its upload itself and has to apply them.
    /// </summary>
    private async Task<IActionResult?> RefuseWhileAtCapacityAsync()
    {
        // shortcut: counted, not reserved; attempts at the limit can each pass it, a lock on the count if that matters.
        if (await uploadStore.GetActiveUploadCountAsync() >= uploadOptions.MaxActiveJobs)
            return AtCapacity($"This installation is already running the {uploadOptions.MaxActiveJobs} uploads it accepts at once.");

        // A multipart request declares no sizes, so its own length is the estimate. Without one (a chunked
        // request) the attempt is charged the largest one this installation would take.
        var incoming = Request.ContentLength ?? (long)uploadOptions.MaxJobSizeMB * 1024 * 1024;
        var held = await uploadStorage.GetTotalSizeAsync("uploads/");
        if (held + incoming > (long)uploadOptions.MaxGlobalActiveSizeMB * 1024 * 1024)
            return AtCapacity($"This installation is already holding the {uploadOptions.MaxGlobalActiveSizeMB} MB of uploads it accepts at once.");

        return null;
    }

    private ObjectResult AtCapacity(string message)
    {
        // An exhausted installation is not a wrong request: a machine client has to tell "correct this" from
        // "come back later", and only the latter is worth retrying unchanged.
        Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        logger.LogInformation("A machine delivery was refused for want of capacity: {Message}", message);
        return StatusCode(StatusCodes.Status503ServiceUnavailable, message);
    }

    /// <summary>
    /// Reads the next part of the form, and reports a body that ended early as such. The multipart reader raises
    /// that as an <see cref="IOException"/>, which is the same type the storage raises when a write fails, and
    /// the two deserve opposite answers.
    /// </summary>
    private static async Task<MultipartSection?> ReadSectionAsync(MultipartReader reader, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadNextSectionAsync(cancellationToken);
        }
        catch (IOException ex)
        {
            throw new RequestBodyException("The request body ended before the form was complete.", ex);
        }
    }

    /// <summary>
    /// Reads one form field, or <see langword="null"/> if it is longer than <see cref="MaxFormFieldBytes"/>.
    /// </summary>
    private static async Task<string?> ReadFieldAsync(MultipartSection section, CancellationToken cancellationToken)
    {
        // One byte over the limit is enough to know it is too long, and nothing beyond it is ever read.
        var buffer = new byte[MaxFormFieldBytes + 1];

        int read;
        try
        {
            read = await section.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        }
        catch (IOException ex)
        {
            throw new RequestBodyException("The request body ended before the form was complete.", ex);
        }

        return read > MaxFormFieldBytes ? null : Encoding.UTF8.GetString(buffer, 0, read);
    }

    private string? ReadBoundary()
    {
        if (string.IsNullOrEmpty(Request.ContentType))
            return null;

        var boundary = HeaderUtilities.RemoveQuotes(MediaTypeHeaderValue.Parse(Request.ContentType).Boundary).Value;
        return string.IsNullOrEmpty(boundary) ? null : boundary;
    }

    private void RaiseBodySizeLimit()
    {
        // The attempt as a whole is bounded by the configured job size; the per file limit is checked while the
        // sections are read. The feature is absent under the TestServer, where those checks still apply.
        var feature = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
            feature.MaxRequestBodySize = (long)uploadOptions.MaxJobSizeMB * 1024 * 1024;
    }

    private Uri BuildStatusUrl(Guid id)
    {
        var url = Url.RouteUrl(nameof(GetSubmissionStatus), new { id }, Request.Scheme, Request.Host.Value)
            ?? throw new InvalidOperationException($"Could not generate the status URL for submission <{id}>.");
        return new Uri(url);
    }

    private Uri BuildDownloadUrl(Guid id, string fileName)
    {
        var url = Url.RouteUrl(nameof(GetDownload), new { id, name = fileName }, Request.Scheme, Request.Host.Value)
            ?? throw new InvalidOperationException($"Could not generate the download URL for submission <{id}> file <{fileName}>.");
        return new Uri(url);
    }
}
