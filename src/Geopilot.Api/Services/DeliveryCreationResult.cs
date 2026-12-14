namespace Geopilot.Api.Services;

/// <summary>
/// The outcome of creating a delivery. Deliberately not an HTTP result: the creation runs both from a
/// controller and from the job lifecycle, and those report a failure in different ways.
/// </summary>
/// <param name="Status">What happened.</param>
/// <param name="DeliveryId">The delivery of the job: the one just created for <see cref="DeliveryCreationStatus.Created"/>,
/// the one that was already there for <see cref="DeliveryCreationStatus.AlreadyDelivered"/>, and null otherwise.</param>
/// <param name="Message">A message describing the outcome, meant for the caller.</param>
/// <param name="FieldErrors">The violated field rules keyed by field name, set only for
/// <see cref="DeliveryCreationStatus.FieldRulesViolated"/>.</param>
public record DeliveryCreationResult(
    DeliveryCreationStatus Status,
    int? DeliveryId = null,
    string? Message = null,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null)
{
    /// <summary>
    /// Why no delivery was created when creating it threw, as the execution protocol keeps it beside the reasons of
    /// <see cref="DescribeFailure"/>.
    /// </summary>
    public const string UnexpectedFailureDescription = "The delivery could not be created because of an unexpected error.";

    /// <summary>
    /// Why the delivery of a job nobody may deliver is refused (<see cref="DeliveryCreationStatus.JobNotPermitted"/>).
    /// </summary>
    /// <param name="jobId">The job whose delivery is refused.</param>
    public static string DescribeNotPermitted(Guid jobId)
        => $"Job with id <{jobId}> cannot become a delivery: whoever started it may not deliver to its mandate, or the mandate takes no deliveries.";

    /// <summary>
    /// Turns a refused creation into the one sentence the execution protocol keeps, and the caller of a machine delivery
    /// attempt reads. Violated field rules carry their detail in <see cref="FieldErrors"/> rather than in the message,
    /// and the status alone would not say which field has to be corrected.
    /// </summary>
    public string DescribeFailure()
    {
        if (FieldErrors is not { Count: > 0 })
            return Message ?? $"The delivery was refused ({Status}).";

        var violations = FieldErrors.Select(error => $"{error.Key}: {string.Join(" ", error.Value)}");
        return $"The delivery details do not satisfy the mandate. {string.Join(" ", violations)}";
    }
}

/// <summary>
/// The possible outcomes of creating a delivery.
/// </summary>
public enum DeliveryCreationStatus
{
    /// <summary>The delivery was created.</summary>
    Created,

    /// <summary>No job is known under the given id.</summary>
    JobNotFound,

    /// <summary>Somebody else than the supplier started the job, or nobody signed in did. Answered like
    /// <see cref="JobNotFound"/>, so the job id of another's run tells nothing about it.</summary>
    JobStartedByAnother,

    /// <summary>The job has not completed, or its run does not allow a delivery.</summary>
    JobNotDeliverable,

    /// <summary>Nobody may deliver the job's run: whoever started it may not deliver to its mandate, or the mandate takes no
    /// deliveries (see <see cref="Processing.ProcessingJob.MayDeliver"/>).</summary>
    JobNotPermitted,

    /// <summary>The job was started without a mandate and can therefore not be delivered.</summary>
    JobWithoutMandate,

    /// <summary>The job was already delivered. A job yields at most one delivery.</summary>
    AlreadyDelivered,

    /// <summary>The mandate is not accessible for the supplier, or does not accept deliveries.</summary>
    MandateNotDeliverable,

    /// <summary>The delivery fields violate the rules the mandate configures.</summary>
    FieldRulesViolated,

    /// <summary>The assets of the job could not be persisted.</summary>
    AssetRecordingFailed,

    /// <summary>The job produced no assets, so there is nothing to deliver.</summary>
    NoAssets,
}
