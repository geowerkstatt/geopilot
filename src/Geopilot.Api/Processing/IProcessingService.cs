using Geopilot.Api.Contracts;
using Geopilot.Api.Exceptions;
using Geopilot.Api.Services;

namespace Geopilot.Api.Processing;

/// <summary>
/// Handles the business logic for processing jobs: checks what a start may use and hands the start to
/// <see cref="JobLifecycle"/>, which writes the job. Reads jobs from the <see cref="IProcessingJobStore"/>.
/// </summary>
public interface IProcessingService
{
    /// <summary>
    /// Creates a processing job for the given upload, starts the asynchronous preflight, and queues the pipeline. A
    /// pipeline that cannot be created ends the job right away as failed, which the execution protocol then holds.
    /// </summary>
    /// <param name="uploadId">The id of the upload whose files should be processed.</param>
    /// <param name="mandateId">The mandate selecting the pipeline to run.</param>
    /// <param name="supplier">The user or machine client starting the job, or <see langword="null"/> for an anonymous public mandate.</param>
    /// <param name="deliveryFields">The delivery fields of a machine delivery, whose delivery geopilot then creates
    /// itself once the run allows it; <see langword="null"/> for a start whose delivery is created by hand, if at
    /// all. Requires a <paramref name="supplier"/>.</param>
    /// <param name="startInputAnswers">The answers to the start inputs of the pipeline, by start input id. Empty for a
    /// start without answers.</param>
    /// <exception cref="ArgumentException">If no upload with the specified <paramref name="uploadId"/> exists, or
    /// <paramref name="deliveryFields"/> come without a <paramref name="supplier"/>.</exception>
    /// <exception cref="InvalidOperationException">If the job could not be started with the given mandate, also when
    /// its pipeline is not in the pipeline definition, or an answer to a start input is refused.</exception>
    /// <exception cref="JobAlreadyActiveException">If a run of the upload is still alive, on whichever instance.</exception>
    Task<ProcessingJob> StartJobAsync(Guid uploadId, int mandateId, Supplier? supplier, DeliveryFields? deliveryFields, IReadOnlyDictionary<string, StartInputAnswerRequest> startInputAnswers);

    /// <summary>
    /// All file extensions supported for upload.
    /// All entries start with a "." like ".txt", ".xml" and may include ".*" (all files allowed).
    /// </summary>
    Task<ICollection<string>> GetSupportedFileExtensionsAsync();

    /// <summary>
    /// Whether the specified <paramref name="fileExtension"/> is supported for upload.
    /// </summary>
    Task<bool> IsFileExtensionSupportedAsync(string fileExtension);
}
