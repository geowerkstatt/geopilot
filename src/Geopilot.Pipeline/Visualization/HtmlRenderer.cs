using Geopilot.PipelineCore.Pipeline;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geopilot.Pipeline.Visualization;

/// <summary>
/// PROTOTYPE (HtmlRendering): writes a visualization envelope into the viewer template of the frontend build, so that
/// the visualization leaves geopilot as one HTML file that opens without geopilot, with the components of the wizard.
/// </summary>
internal sealed class HtmlRenderer
{
    private const string Placeholder = "__GEOPILOT_VISUALIZATION__";

    // PROTOTYPE: the wire format of ProcessingRunner.VisualizationJsonOptions, which the wizard reads. The default encoder
    // escapes <, > and &, so no value in the envelope can end the script element that carries the JSON.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string? templatePath;
    private readonly IPipelineFileManager fileManager;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HtmlRenderer"/> class.
    /// </summary>
    /// <param name="templatePath">The viewer template (<c>Pipeline:HtmlRenderingTemplate</c>); null when none is configured.</param>
    /// <param name="fileManager">Creates the HTML file in the directory of the step.</param>
    /// <param name="logger">Logs why a visualization gets no HTML file.</param>
    public HtmlRenderer(string? templatePath, IPipelineFileManager fileManager, ILogger logger)
    {
        this.templatePath = templatePath;
        this.fileManager = fileManager;
        this.logger = logger;
    }

    /// <summary>
    /// Renders the visualization as <paramref name="fileName"/>.html, or offers none when the template is missing, so
    /// that pipelines without the HTML file keep running.
    /// </summary>
    /// <param name="visualization">The envelope the wizard also gets.</param>
    /// <param name="fileName">The name of the HTML file without its extension.</param>
    /// <param name="cancellationToken">Cancels reading the template and writing the file.</param>
    /// <returns>The HTML file, or none.</returns>
    public async Task<IPipelineFile[]> RenderAsync(IVisualization visualization, string fileName, CancellationToken cancellationToken)
    {
        var template = await ReadTemplateAsync(cancellationToken);
        if (template is null)
            return [];

        var placeholderIndex = template.IndexOf(Placeholder, StringComparison.Ordinal);
        var file = fileManager.GeneratePipelineFile(fileName, "html");
        await using var stream = file.OpenWriteFileStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(template[..placeholderIndex]), cancellationToken);
        await JsonSerializer.SerializeAsync<object>(stream, visualization, JsonOptions, cancellationToken);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(template[(placeholderIndex + Placeholder.Length)..]), cancellationToken);
        return [file];
    }

    private async Task<string?> ReadTemplateAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
        {
            logger.LogWarning("The visualization is not offered as an HTML file, as the template <{TemplatePath}> does not exist.", templatePath);
            return null;
        }

        var template = await File.ReadAllTextAsync(templatePath, cancellationToken);
        var placeholderIndex = template.IndexOf(Placeholder, StringComparison.Ordinal);
        if (placeholderIndex < 0 || template.IndexOf(Placeholder, placeholderIndex + 1, StringComparison.Ordinal) >= 0)
        {
            logger.LogWarning("The visualization is not offered as an HTML file, as the template <{TemplatePath}> does not hold the placeholder exactly once.", templatePath);
            return null;
        }

        return template;
    }
}
