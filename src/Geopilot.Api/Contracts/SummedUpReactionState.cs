namespace Geopilot.Api.Contracts;

/// <summary>
/// The reactions of one kind of a delivery summed up, as the administration shows and filters them. For the transfers
/// this is the state of the forwarding. The values come in the order of what holds the reactions up the most, so the
/// first value any of them has is their summed up state.
/// </summary>
public enum SummedUpReactionState
{
    /// <summary>
    /// One of them gave up after its last attempt and stays so until an administrator resets it.
    /// </summary>
    Error,

    /// <summary>
    /// One of them failed an attempt and waits for the next one.
    /// </summary>
    Retrying,

    /// <summary>
    /// An instance runs an attempt of one of them.
    /// </summary>
    Running,

    /// <summary>
    /// One of them waits for its first attempt: until the delete window closes, a notification until the delivery is
    /// forwarded, or after an administrator reset it.
    /// </summary>
    Pending,

    /// <summary>
    /// All of them succeeded.
    /// </summary>
    Done,
}
