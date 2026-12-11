using Geopilot.Pipeline.Processes.Matcher.XtfMatcher;
using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Pipeline.Test.Processes;

[TestClass]
public class XtfMatcherProcessTest
{
    private const string RoadsExdm2ienXtf = "TestData/UploadFiles/RoadsExdm2ien.xtf";
    private const string RoadsExdm2ienAltPrefixXtf = "TestData/UploadFiles/RoadsExdm2ien_altPrefix.xtf";
    private const string RoadsExdm2ienDefaultNsXtf = "TestData/UploadFiles/RoadsExdm2ien_defaultNs.xtf";
    private const string IseltwaldGwpBe13Xtf = "TestData/UploadFiles/iseltwald_gwp_be13_1.xtf";
    private const string Interlis1Itf = "TestData/Ilitools/transfer_interlis1.itf";
    private const string HelloWorldPdf = "TestData/UploadFiles/helloWorld.pdf";
    private const string RoadsExdm2ienModel = "roadsexdm2ien";
    private const string IseltwaldGwpBe13Model = "gwp_bern_13_1";
    private const string Interlis1Model = "simplemodel1";

    // Files whose content is no transfer file: the matcher reads every matched file for its INTERLIS version.
    private static IPipelineFile[] FileList(params string[] fileNames) =>
        fileNames.Select(n => (IPipelineFile)new PipelineFile(HelloWorldPdf, n)).ToArray();

    private static IPipelineFile[] FileListWithPath(params (string Path, string Name)[] files) =>
        files.Select(f => (IPipelineFile)new PipelineFile(f.Path, f.Name)).ToArray();

    [TestMethod]
    public async Task NoFiltersConfiguredReturnsAllFiles()
    {
        var process = new XtfMatcherProcess(null, null, null);
        var files = FileList("road.xtf", "map.itf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(2, result.XtfFiles);
        Assert.HasCount(0, result.UnmatchedFiles);
        Assert.AreEqual("2 of 2 file(s) match the XTF filter criteria.", result.StatusMessage["en"]);
    }

    [TestMethod]
    public async Task ExtensionFilterOnlyReturnsMatchingFiles()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, null, null);
        var files = FileList("road.xtf", "map.itf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.AreEqual("road.xtf", result.XtfFiles[0].OriginalFileName);
        Assert.HasCount(1, result.UnmatchedFiles);
        Assert.AreEqual("map.itf", result.UnmatchedFiles[0].OriginalFileName);
        Assert.AreEqual("1 von 2 Datei(en) entsprechen den XTF-Filterkriterien.", result.StatusMessage["de"]);
        Assert.AreEqual("1 fichier(s) sur 2 correspondent aux critères du filtre XTF.", result.StatusMessage["fr"]);
        Assert.AreEqual("1 file su 2 corrispondono ai criteri del filtro XTF.", result.StatusMessage["it"]);
        Assert.AreEqual("1 of 2 file(s) match the XTF filter criteria.", result.StatusMessage["en"]);
    }

    [TestMethod]
    public async Task ExtensionFilterOnlyNoMatchReturnsEmpty()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, null, null);
        var files = FileList("map.itf", "data.gpkg");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(2, result.UnmatchedFiles);
        Assert.AreEqual("map.itf", result.UnmatchedFiles[0].OriginalFileName);
        Assert.AreEqual("data.gpkg", result.UnmatchedFiles[1].OriginalFileName);
        Assert.AreEqual("No files match the XTF filter criteria.", result.StatusMessage["en"]);
    }

    [TestMethod]
    public async Task ExtensionFilterCaseInsensitive()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "XTF" }, null, null);
        var files = FileList("road.xtf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.HasCount(0, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task MultipleExtensionsOrSemantics()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf", "itf" }, null, null);
        var files = FileList("road.xtf", "map.itf", "data.gpkg");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(2, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task FileNamePatternOnlyReturnsMatchingFiles()
    {
        var process = new XtfMatcherProcess(null, null, new HashSet<string>() { "Road.*" });
        var files = FileList("RoadNetwork.xtf", "MapData.xtf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.AreEqual("RoadNetwork.xtf", result.XtfFiles[0].OriginalFileName);
        Assert.HasCount(1, result.UnmatchedFiles);
        Assert.AreEqual("MapData.xtf", result.UnmatchedFiles[0].OriginalFileName);
    }

    [TestMethod]
    public async Task FileNamePatternOnlyNoMatchReturnsEmpty()
    {
        var process = new XtfMatcherProcess(null, null, new HashSet<string>() { "Road.*" });
        var files = FileList("MapData.xtf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task MultipleFileNamePatternsOrSemantics()
    {
        var process = new XtfMatcherProcess(null, null, new HashSet<string>() { "Road.*", "Map.*" });
        var files = FileList("RoadNetwork.xtf", "MapData.xtf", "Other.xtf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(2, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task BothFiltersAndSemantics()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, null, new HashSet<string>() { "Road.*" });
        var files = FileList("RoadNetwork.xtf", "MapData.xtf", "RoadNetwork.itf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.AreEqual("RoadNetwork.xtf", result.XtfFiles[0].OriginalFileName);
        Assert.HasCount(2, result.UnmatchedFiles);
        Assert.AreEqual("MapData.xtf", result.UnmatchedFiles[0].OriginalFileName);
        Assert.AreEqual("RoadNetwork.itf", result.UnmatchedFiles[1].OriginalFileName);
    }

    [TestMethod]
    public async Task BothFiltersNoMatchForEitherReturnsEmpty()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, null, new HashSet<string>() { "Road.*" });
        var files = FileList("MapData.itf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
        Assert.AreEqual("MapData.itf", result.UnmatchedFiles[0].OriginalFileName);
    }

    [TestMethod]
    public async Task EmptyUploadListReturnsEmpty()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, null, null);
        var files = FileList();

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(0, result.UnmatchedFiles);
        Assert.AreEqual("No files match the XTF filter criteria.", result.StatusMessage["en"]);
    }

    [TestMethod]
    [DataRow(RoadsExdm2ienModel)]
    [DataRow(IseltwaldGwpBe13Model)]
    public async Task IliModelFilterOnlyReturnsMatchingFiles(string models)
    {
        var process = new XtfMatcherProcess(null, models.Split(",").ToHashSet(StringComparer.OrdinalIgnoreCase), null);
        var files = FileListWithPath(
            (RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"),
            (IseltwaldGwpBe13Xtf, "iseltwald_gwp_be13_1.xtf"));
        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task IliModelFilterInterlis24MatchesFileWithAlternativePrefix()
    {
        // INTERLIS 2.4 spec fixes only the namespace URI, the prefix is arbitrary.
        var process = new XtfMatcherProcess(null, new HashSet<string>() { RoadsExdm2ienModel }, null);
        var files = FileListWithPath((RoadsExdm2ienAltPrefixXtf, "RoadsExdm2ien_altPrefix.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.HasCount(0, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task IliModelFilterInterlis24MatchesFileWithDefaultNamespace()
    {
        // INTERLIS 2.4 file using the INTERLIS namespace as default (no prefix).
        var process = new XtfMatcherProcess(null, new HashSet<string>() { RoadsExdm2ienModel }, null);
        var files = FileListWithPath((RoadsExdm2ienDefaultNsXtf, "RoadsExdm2ien_defaultNs.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.HasCount(0, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task IliModelFilterOnlyNoMatchReturnsEmpty()
    {
        var process = new XtfMatcherProcess(null, new HashSet<string>() { "SomeOtherModel" }, null);
        var files = FileListWithPath((RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task IliModelFilterInterlis1MatchesModelFromModlLine()
    {
        var process = new XtfMatcherProcess(null, new HashSet<string>() { Interlis1Model }, null);
        var files = FileListWithPath((Interlis1Itf, "transfer_interlis1.ITF"), (RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.AreEqual("transfer_interlis1.ITF", result.XtfFiles[0].OriginalFileName);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task IliModelFilterInterlis1OtherModelReturnsEmpty()
    {
        var process = new XtfMatcherProcess(null, new HashSet<string>() { RoadsExdm2ienModel }, null);
        var files = FileListWithPath((Interlis1Itf, "transfer_interlis1.itf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task IliModelFilterItfExtensionWithXtfContentReturnsEmpty()
    {
        // The extension decides the format, as it does for the validation, so XML content in an .itf file is no ITF header.
        var process = new XtfMatcherProcess(null, new HashSet<string>() { RoadsExdm2ienModel }, null);
        var files = FileListWithPath((RoadsExdm2ienXtf, "RoadsExdm2ien.itf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task IliModelFilterNonParsableFileReturnsEmpty()
    {
        var process = new XtfMatcherProcess(null, new HashSet<string>() { RoadsExdm2ienModel }, null);
        var files = FileList("notAnXtfFile.xtf");

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(0, result.XtfFiles);
        Assert.HasCount(1, result.UnmatchedFiles);
    }

    [TestMethod]
    public async Task AllThreeFiltersAndSemantics()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, new HashSet<string>() { RoadsExdm2ienModel }, new HashSet<string>() { "Roads.*" });
        var files = FileListWithPath(
            (RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"),
            (RoadsExdm2ienXtf, "RoadsExdm2ien.itf"),
            (RoadsExdm2ienXtf, "OtherName.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.HasCount(1, result.XtfFiles);
        Assert.AreEqual("RoadsExdm2ien.xtf", result.XtfFiles[0].OriginalFileName);
        Assert.HasCount(2, result.UnmatchedFiles);
    }

    [TestMethod(DisplayName = "Recognize the INTERLIS version of a matched file")]
    [DataRow(Interlis1Itf, "Interlis1")]
    [DataRow(IseltwaldGwpBe13Xtf, "Interlis23")]
    [DataRow(RoadsExdm2ienXtf, "Interlis24")]
    [DataRow(RoadsExdm2ienAltPrefixXtf, "Interlis24")]
    [DataRow(RoadsExdm2ienDefaultNsXtf, "Interlis24")]
    public async Task InterlisVersionOfMatchedFile(string path, string expectedVersion)
    {
        var process = new XtfMatcherProcess(null, null, null);
        var files = FileListWithPath((path, Path.GetFileName(path)));

        var result = await process.RunAsync(files, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { expectedVersion }, result.InterlisVersions);
    }

    [TestMethod]
    public async Task InterlisVersionsOfAllMatchedFilesInAscendingOrder()
    {
        var process = new XtfMatcherProcess(null, null, null);
        var files = FileListWithPath(
            (RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"),
            (Interlis1Itf, "transfer_interlis1.itf"),
            (IseltwaldGwpBe13Xtf, "iseltwald_gwp_be13_1.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "Interlis1", "Interlis23", "Interlis24" }, result.InterlisVersions);
    }

    [TestMethod]
    public async Task InterlisVersionSharedByFilesIsReportedOnce()
    {
        var process = new XtfMatcherProcess(null, null, null);
        var files = FileListWithPath(
            (RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"),
            (RoadsExdm2ienAltPrefixXtf, "RoadsExdm2ien_altPrefix.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "Interlis24" }, result.InterlisVersions);
    }

    [TestMethod]
    public async Task InterlisVersionsIgnoreUnmatchedFiles()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, null, null);
        var files = FileListWithPath(
            (RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"),
            (Interlis1Itf, "transfer_interlis1.itf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "Interlis24" }, result.InterlisVersions);
    }

    [TestMethod]
    public async Task UnrecognizedFileAddsNoInterlisVersion()
    {
        var process = new XtfMatcherProcess(null, null, null);
        var files = FileListWithPath(
            (RoadsExdm2ienXtf, "RoadsExdm2ien.xtf"),
            (HelloWorldPdf, "helloWorld.xtf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "Interlis24" }, result.InterlisVersions);
    }

    [TestMethod]
    [DataRow(null, DisplayName = "Read for the INTERLIS version")]
    [DataRow(RoadsExdm2ienModel, DisplayName = "Read for the model filter")]
    public async Task FileThatCannotBeReadThrows(string? model)
    {
        // A file the upload storage cannot deliver says nothing about its content, so it fails the step.
        var process = new XtfMatcherProcess(null, model is null ? null : new HashSet<string>() { model }, null);
        var files = FileListWithPath(("TestData/UploadFiles/missing.xtf", "missing.xtf"));

        await Assert.ThrowsAsync<IOException>(() => process.RunAsync(files, CancellationToken.None));
    }

    [TestMethod]
    public async Task NoInterlisVersionsWithoutMatchedFiles()
    {
        var process = new XtfMatcherProcess(new HashSet<string>() { "xtf" }, null, null);
        var files = FileListWithPath((Interlis1Itf, "transfer_interlis1.itf"));

        var result = await process.RunAsync(files, CancellationToken.None);

        Assert.IsEmpty(result.InterlisVersions);
    }
}
