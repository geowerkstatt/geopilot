using System.ComponentModel.DataAnnotations;

namespace Geopilot.Api.Contracts;

/// <summary>
/// Request to start a job.
/// </summary>
public class StartJobRequest
{
    /// <summary>
    /// The id of the upload whose files should be processed.
    /// </summary>
    [Required]
    public Guid UploadId { get; set; }

    /// <summary>
    /// The id of the mandate the job should be started with.
    /// </summary>
    [Required]
    public int MandateId { get; set; }

    /// <summary>
    /// The answers to the start inputs of the pipeline of the mandate, by start input id. A start input without an
    /// answer is left out. Omit it to start without answers.
    /// </summary>
    public Dictionary<string, StartInputAnswerRequest>? StartInputs { get; set; }
}
