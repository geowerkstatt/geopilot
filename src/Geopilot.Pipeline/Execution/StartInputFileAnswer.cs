namespace Geopilot.Pipeline;

/// <summary>
/// An answer to a start input that is a file, which a step reads as input with <c>${start_input(id)}</c>. The pipeline
/// fetches the file only when a step reads it, and each step that reads it gets its own copy.
/// </summary>
public sealed class StartInputFileAnswer : StartInputAnswer
{
    private readonly Func<CancellationToken, Task<Stream>> openRead;

    /// <summary>
    /// Initializes a new instance of the <see cref="StartInputFileAnswer"/> class.
    /// </summary>
    /// <param name="fileName">The original name of the file, including its extension.</param>
    /// <param name="openRead">Opens the content of the file for reading. A run calls it when a step first reads the file, and again only after that read was cancelled, for the next step that reads it. If it fails, for example because the file no longer exists, every step that reads the file fails.</param>
    /// <param name="size">The size of the file in bytes, recorded with each step that reads it. <see langword="null"/> when unknown.</param>
    /// <param name="sha256">The SHA-256 of the content of the file as lowercase hex, recorded with each step that reads it. <see langword="null"/> when unknown.</param>
    public StartInputFileAnswer(string fileName, Func<CancellationToken, Task<Stream>> openRead, long? size = null, string? sha256 = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentNullException.ThrowIfNull(openRead);

        FileName = fileName;
        this.openRead = openRead;
        Size = size;
        Sha256 = sha256;
    }

    /// <summary>
    /// The original name of the file, including its extension.
    /// </summary>
    public string FileName { get; }

    /// <summary>
    /// The size of the file in bytes, or <see langword="null"/> when unknown.
    /// </summary>
    public long? Size { get; }

    /// <summary>
    /// The SHA-256 of the content of the file as lowercase hex, or <see langword="null"/> when unknown.
    /// </summary>
    public string? Sha256 { get; }

    /// <summary>
    /// Opens the content of the file for reading.
    /// </summary>
    internal Task<Stream> OpenReadAsync(CancellationToken cancellationToken) => openRead(cancellationToken);
}
