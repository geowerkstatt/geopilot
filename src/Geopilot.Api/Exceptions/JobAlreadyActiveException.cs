namespace Geopilot.Api.Exceptions;

/// <summary>
/// The exception that is thrown when an upload is started while a run of it is still alive, on whichever instance.
/// </summary>
public class JobAlreadyActiveException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="JobAlreadyActiveException"/> class for the upload whose run is
    /// still alive.
    /// </summary>
    /// <param name="uploadId">The upload that was started again.</param>
    public JobAlreadyActiveException(Guid uploadId)
        : base($"Upload <{uploadId}> is still being processed. Wait for its job to end before starting it again.")
    {
    }
}
