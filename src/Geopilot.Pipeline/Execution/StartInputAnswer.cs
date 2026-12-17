namespace Geopilot.Pipeline;

/// <summary>
/// The answer to a start input of a pipeline, which <see cref="IPipeline"/> takes when it runs. Only
/// <c>Geopilot.Pipeline</c> derives kinds of answers from it, such as <see cref="StartInputFileAnswer"/>, so a pipeline
/// knows every kind it can be given.
/// </summary>
public abstract class StartInputAnswer
{
    /// <summary>
    /// Initializes a new instance of the <see cref="StartInputAnswer"/> class.
    /// </summary>
    private protected StartInputAnswer()
    {
    }
}
