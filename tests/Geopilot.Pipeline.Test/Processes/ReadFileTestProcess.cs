using Geopilot.PipelineCore.Pipeline;
using Geopilot.PipelineCore.Pipeline.Process;

// In the namespace of the built-in processes, so the factory resolves them from the app domain and a test reads their
// results as the types declared here.
namespace Geopilot.Pipeline.Processes.StartInputTest;

/// <summary>
/// Test process that reads the file it is given, if it is given one.
/// </summary>
internal class ReadFileTestProcess
{
    [PipelineProcessRun]
    public async Task<FileTestResult> RunAsync(IPipelineFile? file, CancellationToken cancellationToken)
    {
        if (file is null)
            return new FileTestResult();

        return new FileTestResult { FileName = file.OriginalFileName, Content = await ReadAsync(file, cancellationToken) };
    }

    internal static async Task<string> ReadAsync(IPipelineFile file, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(await file.OpenReadAsync(cancellationToken));
        return await reader.ReadToEndAsync(cancellationToken);
    }
}

/// <summary>
/// Result of the test processes that take a file.
/// </summary>
internal class FileTestResult
{
    public string? FileName { get; init; }

    public string? Content { get; init; }
}
