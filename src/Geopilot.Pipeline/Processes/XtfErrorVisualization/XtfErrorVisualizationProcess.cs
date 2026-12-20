using Geopilot.Pipeline.Visualization;
using Geopilot.PipelineCore.Pipeline;
using Geopilot.PipelineCore.Pipeline.Process;

namespace Geopilot.Pipeline.Processes.XtfErrorVisualization;

/// <summary>
/// Turns the validator's error-log XTF into a composite <c>xtfError</c> visualization combining a map
/// view and an error-tree view of the same errors. <c>include</c> selects which views to produce
/// (default: both). The two views share one envelope so the frontend can render and later cross-link them.
/// </summary>
internal class XtfErrorVisualizationProcess
{
    private static readonly Dictionary<string, string> SuccessfulStatusMessage = new()
    {
        { "de", "Fehlervisualisierung erstellt" },
        { "fr", "Visualisation des erreurs créée" },
        { "it", "Visualizzazione degli errori creata" },
        { "en", "Error visualization created" },
    };

    private readonly bool includeMap;
    private readonly bool includeTree;
    private readonly MapLayer baseMapLayer;
    private readonly IReadOnlyList<TreeField> groupBy;
    private readonly IReadOnlyList<TreeField> filterBy;
    private readonly HtmlRenderer? htmlRenderer;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtfErrorVisualizationProcess"/> class.
    /// </summary>
    /// <param name="include">The views to produce (<see cref="ErrorView"/> names, case-insensitive). Null or empty means both.</param>
    /// <param name="baseMapWmtsCapabilitiesUrl">Optional override for the base map WMTS capabilities URL.</param>
    /// <param name="groupBy">Fields the frontend groups the tree items by (<see cref="TreeField"/> names, case-insensitive). Null means no grouping (a flat list).</param>
    /// <param name="filterBy">Fields the frontend offers as filters, in display order (<see cref="TreeField"/> names, case-insensitive). Null means no filters are offered.</param>
    /// <param name="baseMapAttribution">Optional override for the base map copyright/attribution text.</param>
    /// <param name="baseMapAttributionUrl">Optional override for the URL the base map attribution links to.</param>
    /// <param name="baseMapLayerIds">Optional override for the layers requested from the base map service, drawn in this order. Null or empty means the gray swisstopo national map.</param>
    /// <param name="baseMapOpacity">Optional opacity of the base map from 0 to 1. Null means half transparent for the gray default map and opaque for configured layers.</param>
    /// <param name="htmlRenderer">PROTOTYPE (HtmlRendering): writes the HTML file; given by the factory, null in tests.</param>
    public XtfErrorVisualizationProcess(IReadOnlyList<ErrorView>? include = null, string? baseMapWmtsCapabilitiesUrl = null, IReadOnlyList<TreeField>? groupBy = null, IReadOnlyList<TreeField>? filterBy = null, string? baseMapAttribution = null, string? baseMapAttributionUrl = null, IReadOnlyList<string>? baseMapLayerIds = null, double? baseMapOpacity = null, HtmlRenderer? htmlRenderer = null)
    {
        this.htmlRenderer = htmlRenderer;
        var selected = include is { Count: > 0 } ? include : null;
        includeMap = selected?.Contains(ErrorView.Map) ?? true;
        includeTree = selected?.Contains(ErrorView.Tree) ?? true;
        baseMapLayer = BaseMap.CreateLayer(baseMapWmtsCapabilitiesUrl, baseMapLayerIds, baseMapAttribution, baseMapAttributionUrl, baseMapOpacity);
        this.groupBy = groupBy ?? [];
        this.filterBy = filterBy ?? [];
    }

    /// <summary>
    /// Builds the composite visualization from the given error-log XTF.
    /// </summary>
    /// <param name="xtfLog">The error-log XTF produced by the validation.</param>
    /// <param name="cancellationToken">Cancels reading the log.</param>
    /// <returns>The output map with the composite visualization envelope and a status message.</returns>
    [PipelineProcessRun]
    public async Task<XtfErrorVisualizationResult> RunAsync(IPipelineFile xtfLog, CancellationToken cancellationToken)
    {
        var parsed = await XtfLogParser.ParseAsync(xtfLog, cancellationToken);
        var errors = parsed
            .Select((error, index) => new IndexedError($"e{index}", error))
            .ToList();

        var config = new XtfErrorVisualizationConfig
        {
            Map = includeMap ? MapVisualizationBuilder.Build(errors, baseMapLayer) : null,
            Tree = includeTree
                ? new TreeVisualizationConfig { Items = LogErrorToTreeItemMapper.Map(errors), GroupBy = groupBy }
                : null,
            FilterBy = includeTree ? filterBy : null,
        };

        var visualization = config.ToVisualization();
        return new XtfErrorVisualizationResult
        {
            Visualization = visualization,
            HtmlRendering = htmlRenderer is null ? [] : await htmlRenderer.RenderAsync(visualization, xtfLog.OriginalFileNameWithoutExtension, cancellationToken),
            StatusMessage = SuccessfulStatusMessage,
        };
    }
}
