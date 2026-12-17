using Geopilot.PipelineCore.Pipeline;
using Geopilot.PipelineCore.Pipeline.Process;

// In the namespace of the built-in processes, so the factory resolves it from the app domain.
namespace Geopilot.Pipeline.Processes.StartInputTest;

/// <summary>
/// Test process that requires a file and overwrites its copy of it.
/// </summary>
internal class OverwriteFileTestProcess
{
    internal const string NewContent = "changed";

    [PipelineProcessRun]
    public async Task<FileTestResult> RunAsync(IPipelineFile file, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(await file.GetLocalPathAsync(cancellationToken), NewContent, cancellationToken);
        return new FileTestResult { FileName = file.OriginalFileName, Content = await ReadFileTestProcess.ReadAsync(file, cancellationToken) };
    }
}
