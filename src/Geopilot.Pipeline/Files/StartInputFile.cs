using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Pipeline;

/// <summary>
/// The file of a <see cref="StartInputFileAnswer"/>. It is fetched into the pipeline working directory when a step first
/// reads it and reused from there, so a start input that no step reads is never fetched, and a condition that sees the
/// file does not fetch it either. Steps see the file through <see cref="CopyOnWriteFile"/>, so a step changes only its
/// own copy.
/// </summary>
internal sealed class StartInputFile : IPipelineFile
{
    private readonly string fetchDirectory;
    private readonly object fetchGate = new();
    private Task<string>? fetchTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="StartInputFile"/> class.
    /// </summary>
    /// <param name="answer">The answer the file belongs to.</param>
    /// <param name="fetchDirectory">The directory the file is fetched into on first access.</param>
    public StartInputFile(StartInputFileAnswer answer, string fetchDirectory)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentException.ThrowIfNullOrEmpty(fetchDirectory);

        Answer = answer;
        this.fetchDirectory = fetchDirectory;
    }

    /// <summary>
    /// The answer the file belongs to.
    /// </summary>
    public StartInputFileAnswer Answer { get; }

    /// <inheritdoc/>
    public string OriginalFileName => Answer.FileName;

    /// <inheritdoc/>
    public string OriginalRelativePath => string.Empty;

    /// <inheritdoc/>
    public string OriginalFileNameWithoutExtension => Path.GetFileNameWithoutExtension(OriginalFileName);

    /// <inheritdoc/>
    public string FileExtension => Path.GetExtension(OriginalFileName).TrimStart('.');

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default)
        => File.OpenRead(await FetchOnceAsync(cancellationToken).ConfigureAwait(false));

    /// <inheritdoc/>
    public Task<string> GetLocalPathAsync(CancellationToken cancellationToken = default)
        => FetchOnceAsync(cancellationToken);

    /// <inheritdoc/>
    public FileStream OpenWriteFileStream()
        => throw new NotSupportedException("Cannot write the file of a start input. Create a new output with IPipelineFileManager.GeneratePipelineFile.");

    /// <summary>
    /// Fetches the file on first access and hands every further caller the same copy. A failed fetch is not retried:
    /// the failure surfaces on every access, so each step that reads the file fails.
    /// </summary>
    private Task<string> FetchOnceAsync(CancellationToken cancellationToken)
    {
        lock (fetchGate)
        {
            return fetchTask ??= FetchAsync(cancellationToken);
        }
    }

    private async Task<string> FetchAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(fetchDirectory);

        // A name of its own, because the original name may contain characters the file system rejects.
        var path = Path.Combine(fetchDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            await using var source = await Answer.OpenReadAsync(cancellationToken).ConfigureAwait(false);
            await using var target = File.Create(path);
            await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A partial file would look like a complete one to the next reader.
            TryDeletePartialFile(path);
            throw;
        }

        return path;
    }

    private static void TryDeletePartialFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
