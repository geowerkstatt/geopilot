namespace Geopilot.Pipeline.Channels;

/// <summary>
/// A delivered file as a channel sees it: a name, what geopilot knows about it and its content, never a path the
/// channel could write to.
/// </summary>
internal interface IDeliveryFile
{
    /// <summary>
    /// The name the file was delivered under, unique within the delivery.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// The SHA-256 of the content as geopilot computed it on delivery, hexadecimal in lower case.
    /// </summary>
    string Sha256 { get; }

    /// <summary>
    /// The path to download the file from, relative to the address of geopilot, such as
    /// <c>api/v1/delivery/assets/42</c>. A consumer of the mandate may download it once the delivery is completed.
    /// </summary>
    string DownloadPath { get; }

    /// <summary>
    /// Opens the content of the file for reading.
    /// </summary>
    Task<Stream> OpenReadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets the size of the content in bytes from where the file is stored, anew on every call.
    /// </summary>
    Task<long> GetSizeAsync(CancellationToken cancellationToken);
}
