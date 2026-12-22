using Geopilot.Pipeline;
using Geopilot.Pipeline.Processes.XtfErrorVisualization;

namespace Geopilot.Pipeline.Test.Processes;

[TestClass]
public class XtfErrorVisualizationProcessTest
{
    private const string XtfLogPath = "TestData/DownloadFiles/ilicop/errorLogWithErrors.xtf";
    private const string SwisstopoBaseMapWmtsCapabilitiesUrl = "https://wmts.geo.admin.ch/EPSG/2056/1.0.0/WMTSCapabilities.xml";

    [TestMethod]
    public async Task DefaultProducesMapAndTree()
    {
        var process = new XtfErrorVisualizationProcess();
        var xtfLog = new PipelineFile(XtfLogPath, "errorLogWithErrors.xtf");

        var processResult = await process.RunAsync(xtfLog, CancellationToken.None).ConfigureAwait(false);
        Assert.IsNotNull(processResult);
        Assert.IsNotNull(processResult.Visualization);
        Assert.IsNotNull(processResult.StatusMessage);
        var visualization = processResult.Visualization;
        Assert.IsNotNull(visualization);

        // The envelope carries the discriminator; the frontend selects the composite component from it.
        Assert.AreEqual("xtfError", visualization.Type);

        var config = visualization.Data;
        Assert.IsNotNull(config.Map, "default config includes the map");
        Assert.IsNotNull(config.Tree, "default config includes the tree");

        // Map: a base map (WMTS) layer followed by a feature layer with one point per geo-located error.
        Assert.HasCount(2, config.Map.Layers);
        var baseMapLayer = config.Map.Layers[0];
        Assert.AreEqual(SwisstopoBaseMapWmtsCapabilitiesUrl, baseMapLayer.Wmts);
        Assert.AreEqual("swisstopo", baseMapLayer.Attribution);
        Assert.AreEqual(
            "https://www.swisstopo.admin.ch/de/nutzungsbedingungen-kostenlose-geodaten-und-geodienste",
            baseMapLayer.AttributionUrl);
        Assert.IsNull(baseMapLayer.Features);
        Assert.IsNotNull(baseMapLayer.LayerIds);
        Assert.HasCount(1, baseMapLayer.LayerIds);
        var featureLayer = config.Map.Layers[1];
        Assert.IsNull(featureLayer.Wmts);
        var features = featureLayer.Features;
        Assert.IsNotNull(features);

        // The fixture has 19 errors carrying a coordinate; each becomes a point feature.
        Assert.HasCount(19, features);
        foreach (var feature in features)
        {
            StringAssert.StartsWith(feature.Geom, "POINT(");
            Assert.IsNotEmpty(feature.Info);
        }

        // Every feature carries the id of its error.
        var featureIds = features.Select(f => f.Id).ToList();
        Assert.IsTrue(featureIds.All(id => !string.IsNullOrEmpty(id)), "every feature has an id");

        // Tree carries the grouping keys; the composite root carries the filter keys (the filter spans map + tree).
        Assert.IsEmpty(config.Tree.GroupBy, "no grouping (flat list) unless groupBy is configured");
        Assert.IsNotNull(config.FilterBy);
        Assert.IsEmpty(config.FilterBy, "no filters are offered unless filterBy is configured");
        Assert.IsNotEmpty(config.Tree.Items);

        // Each feature's errorId also appears on a flat tree item (cross-select correlation).
        var itemIds = config.Tree.Items.Where(i => i.Id is not null).Select(i => i.Id!).ToHashSet();
        Assert.IsTrue(featureIds.All(itemIds.Contains), "every feature's errorId is present on a tree item");

        // Each item carries a severity for the icon/color and the raw validator message.
        foreach (var item in config.Tree.Items)
        {
            Assert.IsTrue(item.Severity is "error" or "warning", "item carries an error or warning severity");
            Assert.IsNotEmpty(item.Message);
        }

        var statusMessage = processResult.StatusMessage;
        Assert.IsNotNull(statusMessage);

        // Assert.HasCount(4, statusMessage);
        Assert.AreEqual("Error visualization created", statusMessage["en"]);
    }

    [TestMethod]
    public async Task IncludeMapOnlyOmitsTree()
    {
        var process = new XtfErrorVisualizationProcess(include: [ErrorView.Map]);
        var xtfLog = new PipelineFile(XtfLogPath, "errorLogWithErrors.xtf");

        var processResult = await process.RunAsync(xtfLog, CancellationToken.None).ConfigureAwait(false);

        var visualization = processResult.Visualization;
        Assert.IsNotNull(visualization);
        Assert.IsNotNull(visualization.Data.Map);
        Assert.IsNull(visualization.Data.Tree);
    }

    [TestMethod]
    public async Task IncludeTreeOnlyOmitsMap()
    {
        var process = new XtfErrorVisualizationProcess(include: [ErrorView.Tree]);
        var xtfLog = new PipelineFile(XtfLogPath, "errorLogWithErrors.xtf");

        var processResult = await process.RunAsync(xtfLog, CancellationToken.None).ConfigureAwait(false);

        var visualization = processResult.Visualization;
        Assert.IsNotNull(visualization);
        Assert.IsNull(visualization.Data.Map);
        Assert.IsNotNull(visualization.Data.Tree);
    }

    [TestMethod]
    public async Task RepositoryVersionWarningsStayInTheLog()
    {
        const string log = """
            <?xml version="1.0" encoding="UTF-8"?><TRANSFER xmlns="http://www.interlis.ch/INTERLIS2.3">
            <DATASECTION>
            <IliVErrors.ErrorLog BID="b1">
            <IliVErrors.ErrorLog.Error TID="o1"><Message>dataset ch.example.Catalogue_V1: no version without precursor; dataset ignored</Message><Type>Warning</Type></IliVErrors.ErrorLog.Error>
            <IliVErrors.ErrorLog.Error TID="o2"><Message>Attribute X requires a value</Message><Type>Error</Type></IliVErrors.ErrorLog.Error>
            </IliVErrors.ErrorLog>
            </DATASECTION>
            </TRANSFER>
            """;
        var logPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xtf");
        await File.WriteAllTextAsync(logPath, log, CancellationToken.None);

        try
        {
            var process = new XtfErrorVisualizationProcess();

            var processResult = await process.RunAsync(new PipelineFile(logPath, "xtfLog.xtf"), CancellationToken.None);

            var tree = processResult.Visualization?.Data.Tree;
            Assert.IsNotNull(tree);
            Assert.HasCount(1, tree.Items);
            Assert.AreEqual("Attribute X requires a value", tree.Items[0].Message);
            Assert.AreEqual(log, await File.ReadAllTextAsync(logPath, CancellationToken.None), "The log is offered for download and must keep the warning.");
        }
        finally
        {
            File.Delete(logPath);
        }
    }

    [TestMethod]
    public async Task TreeUsesConfiguredGroupBy()
    {
        var process = new XtfErrorVisualizationProcess(include: [ErrorView.Tree], groupBy: [TreeField.Class]);
        var xtfLog = new PipelineFile(XtfLogPath, "errorLogWithErrors.xtf");

        var processResult = await process.RunAsync(xtfLog, CancellationToken.None).ConfigureAwait(false);

        var visualization = processResult.Visualization;
        Assert.IsNotNull(visualization);
        Assert.IsNotNull(visualization.Data.Tree);
        CollectionAssert.AreEqual(new[] { TreeField.Class }, visualization.Data.Tree.GroupBy.ToList());
    }

    [TestMethod]
    public async Task TreeUsesConfiguredFilterBy()
    {
        var process = new XtfErrorVisualizationProcess(include: [ErrorView.Tree], filterBy: [TreeField.Class, TreeField.ErrorType]);
        var xtfLog = new PipelineFile(XtfLogPath, "errorLogWithErrors.xtf");

        var processResult = await process.RunAsync(xtfLog, CancellationToken.None).ConfigureAwait(false);

        var visualization = processResult.Visualization;
        Assert.IsNotNull(visualization);
        Assert.IsNotNull(visualization.Data.Tree);
        Assert.IsNotNull(visualization.Data.FilterBy);
        CollectionAssert.AreEqual(new[] { TreeField.Class, TreeField.ErrorType }, visualization.Data.FilterBy.ToList());
    }

    [TestMethod]
    public async Task MapUsesConfiguredBaseMapLayerIds()
    {
        var process = new XtfErrorVisualizationProcess(include: [ErrorView.Map], baseMapLayerIds: ["ch.kantone.cadastralwebmap-farbe"]);
        var xtfLog = new PipelineFile(XtfLogPath, "errorLogWithErrors.xtf");

        var processResult = await process.RunAsync(xtfLog, CancellationToken.None).ConfigureAwait(false);

        var baseMapLayerIds = processResult.Visualization?.Data.Map?.Layers[0].LayerIds;
        Assert.IsNotNull(baseMapLayerIds);
        CollectionAssert.AreEqual(new[] { "ch.kantone.cadastralwebmap-farbe" }, baseMapLayerIds.ToList());
    }
}
