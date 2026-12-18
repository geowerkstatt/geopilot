using Asp.Versioning;
using Geopilot.Api.Contracts;
using Geopilot.Api.Exceptions;
using Geopilot.Api.FileAccess;
using Geopilot.Api.Processing;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Swashbuckle.AspNetCore.Annotations;
using System.Web;

namespace Geopilot.Api.Controllers;

/// <summary>
/// Controller for processing jobs.
/// </summary>
[ApiController]
[Route("api/v{version:apiVersion}/[controller]")]
[ApiVersion("2.0")]
[AllowAnonymous]
public class ProcessingController : ControllerBase
{
    private readonly ILogger<ProcessingController> logger;
    private readonly IProcessingService processingService;
    private readonly IDownloadFileStore downloadFileStore;
    private readonly IVisualizationFileStore visualizationFileStore;
    private readonly IContentTypeProvider contentTypeProvider;
    private readonly Context context;
    private readonly TimeSpan jobRetention;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessingController"/> class.
    /// </summary>
    public ProcessingController(ILogger<ProcessingController> logger, IProcessingService processingService, IDownloadFileStore downloadFileStore, IVisualizationFileStore visualizationFileStore, IContentTypeProvider contentTypeProvider, Context context, IOptions<ProcessingOptions> processingOptions)
    {
        ArgumentNullException.ThrowIfNull(processingOptions);
        jobRetention = processingOptions.Value.JobRetention;
        this.logger = logger;
        this.processingService = processingService;
        this.downloadFileStore = downloadFileStore;
        this.visualizationFileStore = visualizationFileStore;
        this.contentTypeProvider = contentTypeProvider;
        this.context = context;
    }

    /// <summary>
    /// Returns the processing settings.
    /// </summary>
    [HttpGet]
    [SwaggerResponse(StatusCodes.Status200OK, "The specified settings for uploading files.", typeof(ProcessingSettingsResponse), "application/json")]
    public async Task<IActionResult> GetProcessingSettings()
    {
        return Ok(new ProcessingSettingsResponse
        {
            AllowedFileExtensions = await processingService.GetSupportedFileExtensionsAsync(),
        });
    }

    /// <summary>
    /// Creates and starts a processing job for the previously uploaded files referenced by the request.
    /// </summary>
    /// <param name="startJobRequest">The upload, the mandate to process it for and the answers to the start inputs of its pipeline.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpPost]
    [SwaggerResponse(StatusCodes.Status202Accepted, "The job was created. Its status is the one the status endpoint returns: queued for background preflight and processing, or already failed because its pipeline could not be created.", typeof(ProcessingJobResponse), "application/json")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "The server cannot process the request due to invalid or malformed request, the mandate is not valid for the user/upload or names no pipeline of the pipeline definition, or an answer to a start input is refused.", typeof(ProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "The upload with the specified uploadId cannot be found.", typeof(ProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status409Conflict, "A job for the upload is still pending or running. Retry once it has ended.", typeof(ProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status500InternalServerError, "The server encountered an unexpected error while starting the job.", typeof(ProblemDetails), "application/json")]
    public async Task<IActionResult> StartJobAsync([FromBody] StartJobRequest startJobRequest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startJobRequest);

        ProcessingJob job;
        try
        {
            // Open to everyone, so a valid token whose subject nobody knows yet (a person before the web
            // created the user, a machine nobody registered) processes like a caller without a token.
            var supplier = User?.Identity?.IsAuthenticated == true
                        ? await context.GetSupplierOrDefaultAsync(User)
                        : null;

            logger.LogInformation("Starting job for upload <{UploadId}> with mandate <{MandateId}> for <{Supplier}>.", startJobRequest.UploadId, startJobRequest.MandateId, supplier?.ToString() ?? "Unauthenticated");
            job = await processingService.StartJobAsync(startJobRequest.UploadId, startJobRequest.MandateId, supplier, deliveryFields: null, startJobRequest.StartInputs ?? []);
            logger.LogInformation("Job with id <{JobId}> was accepted.", job.Id);
        }
        catch (ArgumentException ex)
        {
            logger.LogTrace(ex, "Starting job for upload <{UploadId}> failed: upload not found.", startJobRequest.UploadId);
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogTrace(ex, "Starting job for upload <{UploadId}> failed.", startJobRequest.UploadId);
            return Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (JobAlreadyActiveException ex)
        {
            logger.LogInformation("Starting job for upload <{UploadId}> refused: a job for it is still active.", startJobRequest.UploadId);
            return Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Starting job for upload <{UploadId}> failed unexpectedly.", startJobRequest.UploadId);
            return Problem("An unexpected error occured.", statusCode: StatusCodes.Status500InternalServerError);
        }

        return AcceptedAtAction(nameof(GetStatus), new { jobId = job.Id }, await BuildAcceptedResponseAsync(job, cancellationToken));
    }

    /// <summary>
    /// The status of a job that was just started, from its start record like every later status, so a job that failed
    /// at its start reads the same in both. If the record cannot be read, the state the job itself knows, without steps:
    /// the job runs regardless, and its client needs the id to ask for the status.
    /// </summary>
    private async Task<ProcessingJobResponse> BuildAcceptedResponseAsync(ProcessingJob job, CancellationToken cancellationToken)
    {
        try
        {
            var report = await context.FindReportableRecordingAsync(job.Id, jobRetention, cancellationToken)
                ?? throw new InvalidOperationException($"The execution protocol has no run of job <{job.Id}>, which was just started.");
            return report.ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl).WithRunningStepWhileJobRuns();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The start record of job <{JobId}> could not be read; the job is answered with its own state.", job.Id);
            return new ProcessingJobResponse(job.Id, job.State, RunOutcome: null, FailureNotice: null, job.MandateId, job.Pipeline?.DisplayName ?? LocalizedText.Empty, []);
        }
    }

    /// <summary>
    /// Gets the status information for the specified <paramref name="jobId"/>.
    /// </summary>
    [HttpGet("{jobId}")]
    [SwaggerResponse(StatusCodes.Status200OK, "The job with the specified jobId was found.", typeof(ProcessingJobResponse), "application/json")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "The server cannot process the request due to invalid or malformed request.", typeof(ValidationProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "The jobId is unknown, or the job retention has passed since the job ended or, if the processing is dead, since its last heartbeat.", typeof(ProblemDetails), "application/json")]
    public async Task<IActionResult> GetStatus(Guid jobId, CancellationToken cancellationToken)
    {
        logger.LogTrace("Status for job <{JobId}> requested.", jobId);

        var report = await context.FindReportableRecordingAsync(jobId, jobRetention, cancellationToken);
        if (report == null || !await MaySeeResultsAsync(report.Run.UserId, report.Run.MachineClientId, cancellationToken))
        {
            logger.LogTrace("No job information available for job id <{JobId}>", jobId);
            return Problem($"No job information available for job id <{jobId}>", statusCode: StatusCodes.Status404NotFound);
        }

        return Ok(report.ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl).WithRunningStepWhileJobRuns());
    }

    /// <summary>
    /// Download a file produced by the processing pipeline for a job.
    /// </summary>
    [HttpGet("{jobId}/files/{file}", Name = nameof(Download))]
    [SwaggerResponse(StatusCodes.Status200OK, "The specified file was found.")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "The server cannot process the request due to invalid or malformed request.", typeof(ValidationProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "The job or file cannot be found.", typeof(ProblemDetails), "application/json")]
    public async Task<IActionResult> Download(Guid jobId, string file, CancellationToken cancellationToken)
    {
        logger.LogInformation("Download file <{File}> for job <{JobId}> requested.", HttpUtility.HtmlEncode(file), jobId);

        // shortcut: checked before the name lookup, so a file deleted meanwhile answers 500 instead of 404.
        if (!await MaySeeResultsOfAsync(jobId, cancellationToken) || !downloadFileStore.Exists(jobId, file))
        {
            logger.LogTrace("No file <{File}> found for job id <{JobId}>", HttpUtility.HtmlEncode(file), jobId);
            return Problem($"No file <{file}> found for job id <{jobId}>", statusCode: StatusCodes.Status404NotFound);
        }

        // Opened last: a lookup that throws would leave the stream open, and on Windows its directory undeletable.
        var downloadName = await context.FindDownloadNameAsync(jobId, file, cancellationToken) ?? Path.GetFileName(file);
        var contentType = contentTypeProvider.GetContentTypeAsString(file);
        return File(downloadFileStore.OpenFile(jobId, file), contentType, downloadName);
    }

    /// <summary>
    /// Fetch a visualization config produced by the processing pipeline for a job.
    /// </summary>
    [HttpGet("{jobId}/visualizations/{file}", Name = nameof(GetVisualization))]
    [SwaggerResponse(StatusCodes.Status200OK, "The specified visualization config was found.", typeof(VisualizationResponse), "application/json")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "The server cannot process the request due to invalid or malformed request.", typeof(ValidationProblemDetails), "application/json")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "The job or visualization config cannot be found.", typeof(ProblemDetails), "application/json")]
    public async Task<IActionResult> GetVisualization(Guid jobId, string file, CancellationToken cancellationToken)
    {
        logger.LogInformation("Visualization config <{File}> for job <{JobId}> requested.", HttpUtility.HtmlEncode(file), jobId);

        if (!await MaySeeResultsOfAsync(jobId, cancellationToken) || !visualizationFileStore.Exists(jobId, file))
        {
            logger.LogTrace("No visualization config <{File}> found for job id <{JobId}>", HttpUtility.HtmlEncode(file), jobId);
            return Problem($"No visualization config <{file}> found for job id <{jobId}>", statusCode: StatusCodes.Status404NotFound);
        }

        var stream = visualizationFileStore.OpenFile(jobId, file);
        return File(stream, "application/json");
    }

    /// <summary>
    /// Whether the caller may see the results of the run with the <paramref name="jobId"/>, see
    /// <see cref="MaySeeResultsAsync"/>. A run the protocol does not know has no results to see.
    /// </summary>
    private async Task<bool> MaySeeResultsOfAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var starter = await context.Recordings
            .Where(r => r.JobId == jobId)
            .Select(r => new { r.UserId, r.MachineClientId })
            .SingleOrDefaultAsync(cancellationToken);
        return starter != null && await MaySeeResultsAsync(starter.UserId, starter.MachineClientId, cancellationToken);
    }

    /// <summary>
    /// Whether the caller may see the results of a run with the given starter. Those of a run nobody signed in
    /// started go to anybody with its job id, those of any other run only to its starter and administrators.
    /// </summary>
    private async Task<bool> MaySeeResultsAsync(int? starterUserId, int? starterClientId, CancellationToken cancellationToken)
    {
        if (starterUserId == null && starterClientId == null)
            return true;

        // Resolved like the start, so a token whose subject nobody knows counts as anonymous.
        var caller = User?.Identity?.IsAuthenticated == true ? await context.GetSupplierOrDefaultAsync(User) : null;
        if (caller == null)
            return false;

        if (caller.UserId == starterUserId && caller.MachineClientId == starterClientId)
            return true;

        // From the database rather than through the Admin policy, which on this anonymous endpoint would ask the
        // identity provider and create an account for a subject it has never seen.
        return caller.UserId is int userId && await context.Users.AnyAsync(u => u.Id == userId && u.IsAdmin, cancellationToken);
    }

    private Uri BuildDownloadUrl(Guid jobId, string fileName)
    {
        var url = Url.RouteUrl(nameof(Download), new { jobId, file = fileName }, Request.Scheme, Request.Host.Value)
            ?? throw new InvalidOperationException($"Could not generate download URL for job <{jobId}> file <{fileName}>.");
        return new Uri(url);
    }

    private Uri BuildVisualizationUrl(Guid jobId, string fileName)
    {
        var url = Url.RouteUrl(nameof(GetVisualization), new { jobId, file = fileName }, Request.Scheme, Request.Host.Value)
            ?? throw new InvalidOperationException($"Could not generate visualization URL for job <{jobId}> file <{fileName}>.");
        return new Uri(url);
    }
}
