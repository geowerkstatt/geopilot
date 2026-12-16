using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Pipeline;

/// <summary>
/// Context for a pipeline execution, containing the results of each step.
/// </summary>
public class PipelineContext
{
    /// <summary>
    /// Gets or sets the list of files to be uploaded to the pipeline.
    /// </summary>
    /// <remarks>This property allows the user to specify multiple files for upload. Ensure that the list is
    /// not empty before initiating the upload process.</remarks>
    public required IReadOnlyList<IPipelineFile> Upload { get; set; }

    /// <summary>
    /// The results of each step in the pipeline.
    /// </summary>
    public required Dictionary<string, StepResult> StepResults { get; set; }

    /// <summary>
    /// Invoked by a step once it bound its inputs, right before its process runs. Set by the pipeline run from
    /// <see cref="IPipeline.OnStepInputsBound"/>.
    /// </summary>
    internal Func<IPipelineStep, IReadOnlyList<StepInput>, CancellationToken, Task>? OnStepInputsBound { get; init; }

    /// <summary>
    /// The files of the start inputs that have an answer, keyed by the id of the start input. A start input without an
    /// answer is missing. Set by the pipeline run from the answers it was given.
    /// </summary>
    internal IReadOnlyDictionary<string, StartInputFile> StartInputs { get; init; } = new Dictionary<string, StartInputFile>();
}
