using Geopilot.Pipeline.Visualization;
using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Pipeline.Processes.XtfDiffVisualization;

internal class XtfDiffVisualizationResult
{
    public required Visualization<XtfDiffVisualizationConfig> Visualization { get; init; }

    /// <summary>
    /// PROTOTYPE (HtmlRendering): the visualization as one HTML file that opens without geopilot; empty without a template.
    /// </summary>
    public required IPipelineFile[] HtmlRendering { get; init; }

    public required LocalizedText StatusMessage { get; init; }
}
