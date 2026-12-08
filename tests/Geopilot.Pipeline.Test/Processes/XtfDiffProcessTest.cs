using Geopilot.Pipeline.Processes.XtfDiff;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.Extensions.Logging;
using Moq;

namespace Geopilot.Pipeline.Test.Processes;

[TestClass]
public class XtfDiffProcessTest
{
    private const string TwoChanges = """
        [{"oid":"a","changeType":"added","valueType":"object","interlisName":"Model.Topic.Class"},
         {"oid":"b","changeType":"deleted","valueType":"object","interlisName":"Model.Topic.Class"}]
        """;

    private const string AddedPointWithZ = """
        [{"oid":"a","changeType":"added","valueType":"object","interlisName":"Model.Topic.Class","newLocation":"POINT (2600000 1200000)",
          "newExactLocation":"01E90300000000000020D6434100000000804F32410000000000007940"}]
        """;

    // Shortened from the log the tool writes for a duplicate TID.
    private const string DuplicateTidLog =
        "10:53:57.026 [main] WARN  ch.geowerkstatt.xtfdifftool.ObjectPool - Class or Association \"Model.Topic.Class\" has no stable OID.\n" +
        "10:53:57.027 [main] ERROR ch.geowerkstatt.xtfdifftool.Main - Error processing XTF files\n" +
        "java.lang.IllegalStateException: Duplicate TID encountered x\n" +
        "\tat ch.geowerkstatt.xtfdifftool.ObjectPool.lambda$new$3(ObjectPool.java:49)\n" +
        "\tat ch.geowerkstatt.xtfdifftool.Main.main(Main.java:72)\n";

    [TestMethod]
    public async Task ReportsTheChangesFromTheOldToTheNewState()
    {
        var client = new XtfDiffClientFake(compared: true, diffContent: TwoChanges, logContent: "Total changes found: 2");
        var process = CreateProcess(client, modelDirs: null);

        var result = await process.RunAsync(CreateFile("stand_alt.xtf"), CreateFile("stand_neu.xtf"), CancellationToken.None);

        Assert.AreEqual(ComparisonState.Compared, result.ComparisonState);
        Assert.HasCount(1, result.Diff);
        Assert.AreEqual("diff.json", result.Diff[0].OriginalFileName);
        Assert.HasCount(1, result.GpkgDiff);
        Assert.AreEqual("diff.gpkg", result.GpkgDiff[0].OriginalFileName);
        Assert.IsTrue(File.Exists(await result.GpkgDiff[0].GetLocalPathAsync()), "The GeoPackage has to exist to be offered.");
        Assert.AreEqual("diffLog.log", result.Log.OriginalFileName);
        Assert.AreEqual("stand_alt.xtf", client.OldTransferFile?.OriginalFileName, "The old state has to reach the tool as the old one.");
        Assert.AreEqual("stand_neu.xtf", client.NewTransferFile?.OriginalFileName, "The new state has to reach the tool as the new one.");

        LocalizedText expected = new Dictionary<string, string>
        {
            { "de", "2 Änderungen gefunden." },
            { "fr", "2 modifications trouvées." },
            { "it", "2 modifiche trovate." },
            { "en", "2 changes found." },
        };
        Assert.AreEqual(expected, result.StatusMessage);
    }

    [TestMethod]
    [DataRow("[]", "Keine Änderungen gefunden.")]
    [DataRow("""[{"oid":"a","changeType":"changed","valueType":"attribute","interlisName":"Model.Topic.Class"}]""", "Eine Änderung gefunden.")]
    public async Task NamesTheNumberOfChanges(string diffContent, string expectedMessage)
    {
        var process = CreateProcess(new XtfDiffClientFake(compared: true, diffContent, logContent: string.Empty), modelDirs: null);

        var result = await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        Assert.AreEqual(expectedMessage, result.StatusMessage["de"]);
        Assert.HasCount(4, result.StatusMessage.Languages, "The status message has to stay available in every supported language.");
    }

    [TestMethod]
    public async Task OffersNoGeoPackageWithoutChanges()
    {
        // A GeoPackage of empty tables shows nothing in a GIS, and the status message already says that nothing changed.
        var process = CreateProcess(new XtfDiffClientFake(compared: true, diffContent: "[]", logContent: string.Empty), modelDirs: null);

        var result = await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        Assert.IsEmpty(result.GpkgDiff);
        Assert.HasCount(1, result.Diff);
    }

    [TestMethod]
    [DataRow("""[{"oid":"a","changeType":"added","valueType":"object","interlisName":"Model.Topic.Class","newLocation":"POINT (2600000 1200000)"}]""", DisplayName = "New state")]
    [DataRow("""[{"oid":"a","changeType":"deleted","valueType":"object","interlisName":"Model.Topic.Class","oldLocation":"POINT (2600000 1200000)"}]""", DisplayName = "Old state")]
    public async Task WarnsAndOffersNoGeoPackageForLocationsWithoutExactOnes(string diffContent)
    {
        // As an ilitools-wrapper before v1.1.28 writes the diff: with the location, but without the exact one.
        var logger = new Mock<ILogger>();
        var process = CreateProcess(new XtfDiffClientFake(compared: true, diffContent, logContent: string.Empty), modelDirs: null, logger.Object);

        var result = await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        // Pipelines that do not offer the GeoPackage keep running with an older wrapper.
        Assert.IsEmpty(result.GpkgDiff);
        Assert.HasCount(1, result.Diff);
        VerifyWarning(logger, "v1.1.28");
    }

    [TestMethod]
    public async Task WarnsAndOffersNoGeoPackageForAnUnknownGeometryType()
    {
        var logger = new Mock<ILogger>();
        var process = CreateProcess(new XtfDiffClientFake(compared: true, AddedPointWithZ, logContent: string.Empty), modelDirs: null, logger.Object);

        var result = await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        // Without the point the GeoPackage would look as if it had not changed, so there is none.
        Assert.IsEmpty(result.GpkgDiff);
        Assert.HasCount(1, result.Diff);
        Assert.AreEqual("Eine Änderung gefunden.", result.StatusMessage["de"]);
        VerifyWarning(logger, "1001");
    }

    [TestMethod]
    public async Task FailsOnAFileThatIsNotADiffOfTheTool()
    {
        var process = CreateProcess(new XtfDiffClientFake(compared: true, diffContent: """[{"changeType":"added"}]""", logContent: string.Empty), modelDirs: null);

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None));

        Assert.Contains("oid", exception.Message);
    }

    [TestMethod]
    public async Task ReportsStatesOfDifferentInterlisVersionsAsNotComparable()
    {
        var log = $"ERROR ch.geowerkstatt.xtfdifftool.Main - Error processing XTF files\njava.lang.IllegalStateException: {XtfDiffProcess.DifferentInterlisVersionsMarker}\n";
        var process = CreateProcess(new XtfDiffClientFake(compared: false, diffContent: null, log), modelDirs: null);

        var result = await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        // Not comparable is a result and not an error: the definition decides whether it blocks the delivery.
        Assert.AreEqual(ComparisonState.NotComparable, result.ComparisonState);
        Assert.IsEmpty(result.Diff, "There is no diff to offer when the tool could not compare the states.");
        Assert.AreEqual("diffLog.log", result.Log.OriginalFileName);
        Assert.Contains("INTERLIS-Versionen", result.StatusMessage["de"]);
        Assert.HasCount(4, result.StatusMessage.Languages, "The status message has to stay available in every supported language.");
    }

    [TestMethod]
    public async Task ReportsStatesOfDifferentModelsAsNotComparable()
    {
        var log = $"ERROR ch.geowerkstatt.xtfdifftool.Main - Error processing XTF files\njava.lang.IllegalStateException: {XtfDiffProcess.DifferentModelsMarker}\n";
        var process = CreateProcess(new XtfDiffClientFake(compared: false, diffContent: null, log), modelDirs: null);

        var result = await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        Assert.AreEqual(ComparisonState.NotComparable, result.ComparisonState);
        Assert.IsEmpty(result.Diff);
        Assert.Contains("Modelle", result.StatusMessage["de"]);
    }

    [TestMethod]
    public async Task ReportsAnyOtherFailureAsNotComparable()
    {
        // A duplicate TID or an unreadable file is a matter of the data too, and only the log names it, so the log has to
        // reach the user instead of the step failing without it.
        var process = CreateProcess(new XtfDiffClientFake(compared: false, diffContent: null, DuplicateTidLog), modelDirs: null);

        var result = await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        Assert.AreEqual(ComparisonState.NotComparable, result.ComparisonState);
        Assert.IsEmpty(result.Diff);
        Assert.IsEmpty(result.GpkgDiff);
        Assert.AreEqual("diffLog.log", result.Log.OriginalFileName);

        // Whether the log is offered is up to the definition, so the message must not point to it.
        Assert.AreEqual("Die beiden Dateien lassen sich nicht vergleichen.", result.StatusMessage["de"]);
        Assert.HasCount(4, result.StatusMessage.Languages, "The status message has to stay available in every supported language.");
    }

    [TestMethod]
    public async Task WarnsWithTheCauseOfAnyOtherFailure()
    {
        var logger = new Mock<ILogger>();
        var process = CreateProcess(new XtfDiffClientFake(compared: false, diffContent: null, DuplicateTidLog), modelDirs: null, logger.Object);

        await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        // The operators learn the cause as well, without the lines before the error and without the stack frames.
        logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) =>
                    $"{state}".Contains("Duplicate TID encountered x", StringComparison.Ordinal)
                    && !$"{state}".Contains("no stable OID", StringComparison.Ordinal)
                    && !$"{state}".Contains("ObjectPool.java", StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ThrowsWhenTheToolLeavesNoLog()
    {
        // Without a log nothing names the cause, so all that is left to report is the failed step.
        var process = CreateProcess(new XtfDiffClientFake(compared: false, diffContent: null, logContent: null), modelDirs: null);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None));

        Assert.Contains("old.xtf", exception.Message);
        Assert.Contains("new.xtf", exception.Message);
    }

    [TestMethod]
    public async Task PassesTheConfiguredModelRepositoriesTrimmed()
    {
        var client = new XtfDiffClientFake(compared: true, diffContent: "[]", logContent: string.Empty);
        var process = CreateProcess(client, modelDirs: " %REPOSITORIES/dmav@0.1.1 ; https://models.interlis.ch/ ");

        await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "%REPOSITORIES/dmav@0.1.1", "https://models.interlis.ch/" }, client.ModelDirs?.ToArray());
    }

    [TestMethod]
    public async Task PassesNoModelRepositoriesWhenNoneAreConfigured()
    {
        var client = new XtfDiffClientFake(compared: true, diffContent: "[]", logContent: string.Empty);
        var process = CreateProcess(client, modelDirs: " ");

        await process.RunAsync(CreateFile("old.xtf"), CreateFile("new.xtf"), CancellationToken.None);

        // Without an entry the wrapper falls back to the default of the tool.
        Assert.IsNull(client.ModelDirs);
    }

    private static void VerifyWarning(Mock<ILogger> logger, string fragment) =>
        logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => $"{state}".Contains(fragment, StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

    private static XtfDiffProcess CreateProcess(XtfDiffClientFake client, string? modelDirs, ILogger? logger = null)
    {
        var pipelineFileManager = new PipelineFileManager(Path.GetTempPath(), "XtfDiffProcess");
        return new XtfDiffProcess(modelDirs, client, pipelineFileManager, logger ?? Mock.Of<ILogger<XtfDiffProcessTest>>());
    }

    private static PipelineFile CreateFile(string originalFileName)
    {
        return new PipelineFile(Path.Combine("TestData", "Ilitools", "transfer.xtf"), originalFileName);
    }
}
