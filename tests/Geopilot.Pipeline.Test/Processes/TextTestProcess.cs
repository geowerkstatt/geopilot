using Geopilot.PipelineCore.Pipeline.Process;

// In the namespace of the built-in processes, so the factory resolves it from the app domain.
namespace Geopilot.Pipeline.Processes.StartInputTest;

/// <summary>
/// Test process whose parameter takes a text, to which no file binds. The parameter has the name of the parameter of
/// the other test processes, so a step can switch to this process by its process id alone.
/// </summary>
internal class TextTestProcess
{
    [PipelineProcessRun]
    public Task<FileTestResult> RunAsync(string? file) => Task.FromResult(new FileTestResult { Content = file });
}
