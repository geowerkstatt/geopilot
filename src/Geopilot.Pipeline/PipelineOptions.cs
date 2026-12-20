using Geopilot.Pipeline.Config;

namespace Geopilot.Pipeline;

/// <summary>
/// Represents configuration options for a pipeline, including its definition and associated plugins.
/// </summary>
public class PipelineOptions
{
    /// <summary>
    /// Gets or sets the definition for the pipelines (YAML).
    /// </summary>
    public required string Definition { get; set; }

    /// <summary>
    /// Gets or sets the list of processor plugin assembly that are used by the pipelines.
    /// </summary>
    public List<string>? Plugins { get; set; }

    /// <summary>
    /// Gets or sets the configuration settings for each process.
    /// </summary>
    /// <remarks>Each entry in the dictionary represents a process, where the key is the process name and the
    /// value is a <see cref="Parameterization"/> for that process.</remarks>
    public Dictionary<string, Parameterization> ProcessConfigs { get; set; } = new Dictionary<string, Parameterization>();

    /// <summary>
    /// Gets or sets the base configuration of the delivery channels, keyed by channel implementation, such as a base
    /// directory or credentials. Neither the pipeline definition nor a mandate can override it. Kept apart from
    /// <see cref="ProcessConfigs"/>, so it never goes into the definition snapshot of a run.
    /// </summary>
    public Dictionary<string, Parameterization> ChannelConfigs { get; set; } = new Dictionary<string, Parameterization>();

    /// <summary>
    /// PROTOTYPE (HtmlRendering): gets or sets the path of the viewer template the visualization processes write their
    /// HTML file from, built by <c>npm run build:html-rendering</c>. Null means the visualizations offer no HTML file.
    /// </summary>
    public string? HtmlRenderingTemplate { get; set; }
}
