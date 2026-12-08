using Geopilot.Pipeline.Ilitools;
using Geopilot.Pipeline.Processes.XtfValidation;
using Geopilot.PipelineCore.Ilitools;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.Extensions.Logging;
using Moq;
using System.Xml.Linq;

namespace Geopilot.Pipeline.Test.Processes;

[TestClass]
public class XtfValidatorProcessTest
{
    private Mock<IIlivalidatorClient> ilivalidatorClientMock;
    private IlivalidatorArgs? capturedArgs;
    private IPipelineFile? capturedTransferFile;
    private IPipelineFile? capturedArchive;
    private IReadOnlyList<IPipelineFile>? capturedModelFiles;
    private IPipelineFile? capturedRefMappingFile;
    private IReadOnlyList<IPipelineFile>? capturedReferenceDataFiles;

    [TestInitialize]
    public void SetUp()
    {
        capturedArgs = null;
        capturedTransferFile = null;
        capturedArchive = null;
        capturedModelFiles = null;
        capturedRefMappingFile = null;
        capturedReferenceDataFiles = null;
        ilivalidatorClientMock = new Mock<IIlivalidatorClient>();
    }

    [TestMethod]
    public async Task ReportsSuccessfulValidation()
    {
        var process = CreateProcess(validationProfile: null, modelDirs: null, success: true);

        var result = await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsTrue(result.ValidationSuccessful);
        Assert.AreEqual("RoadsExdm2ien.xtf", capturedTransferFile?.OriginalFileName);
        Assert.AreEqual("errorLog.log", result.ErrorLog?.OriginalFileName);
        Assert.AreEqual("xtfLog.xtf", result.XtfLog?.OriginalFileName);

        LocalizedText expected = new Dictionary<string, string>
        {
            { "de", "Die Validierung war erfolgreich." },
            { "fr", "La validation a réussi." },
            { "it", "La validazione è riuscita." },
            { "en", "Validation successful." },
        };
        Assert.AreEqual(expected, result.StatusMessage);
    }

    [TestMethod]
    public async Task ThrowsWhenTheProfileCannotBeResolved()
    {
        // The tool exits like a failed validation, so only its log tells the two apart.
        var log = $"Info: dataFile <file1.xtf>\nError: {IlitoolsHelper.IlivalidatorMetaConfigNotFoundMarker} <ilidata:PROFILE-A>\n";
        var process = CreateProcess("PROFILE-A", "https://models.example.com/", success: false, logContent: log);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None));

        Assert.Contains("ilidata:PROFILE-A", exception.Message);
        Assert.Contains("https://models.example.com/", exception.Message);
        Assert.Contains("validationProfile", exception.Message, "The message should name the setting to fix.");
    }

    [TestMethod]
    public async Task ReportsFailedValidation()
    {
        // A log without the marker is an ordinary failed validation and must not throw.
        var process = CreateProcess("PROFILE-A", modelDirs: null, success: false, logContent: "Error: Attribute Hoehengenauigkeit requires a value\n");

        var result = await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsFalse(result.ValidationSuccessful);

        // The failed validation is a result, not an error: the logs still have to reach the caller.
        Assert.AreEqual("errorLog.log", result.ErrorLog?.OriginalFileName);
        Assert.AreEqual("xtfLog.xtf", result.XtfLog?.OriginalFileName);
        Assert.HasCount(4, result.StatusMessage.Languages, "The status message has to stay available in every supported language.");
        Assert.Contains("Fehler", result.StatusMessage["de"]);
    }

    [TestMethod]
    public async Task PassesModelReposAndProfileToTheTool()
    {
        var process = CreateProcess("PROFILE-A", "https://models.example.com/;%ITF_DIR", success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.AreEqual("ilidata:PROFILE-A", capturedArgs?.MetaConfig);

        // The order of the repositories decides which model wins, so it must survive unchanged.
        string[] expectedModelDirs = ["https://models.example.com/", "%ITF_DIR"];
        CollectionAssert.AreEqual(expectedModelDirs, capturedArgs?.ModelDirs?.ToList());
    }

    [TestMethod]
    public async Task ThrowsWhenACheckWasSkipped()
    {
        // The dangerous shape: the tool reports success although it never evaluated the constraint, which is what
        // a missing plugin looks like. A green result for a check that did not run must not reach the delivery.
        var log = "Info: validate mandatory constraint Model.Topic.Class.Constraint1...\n"
            + $"Warning: line 12: Model.Topic.Class: tid 1: MandatoryConstraint Model.Topic.Class.Constraint1 of Model.Topic.Class {IlitoolsHelper.CheckNotEvaluatedMarker}.\n";
        var process = CreateProcess(null, null, success: true, logContent: log, pluginIds: "geow-interlis-functions");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None));

        Assert.Contains("geow-interlis-functions", exception.Message, "The message should name what was configured.");
    }

    [TestMethod]
    public async Task ThrowsWhenACheckWasSkippedWithoutAnyPluginConfigured()
    {
        // The likelier misconfiguration: nobody configured the plugin the model needs. Reported the same way,
        // because the result says just as little about that check.
        var log = $"Warning: MandatoryConstraint Model.Topic.Class.Constraint1 of Model.Topic.Class {IlitoolsHelper.CheckNotEvaluatedMarker}.\n";
        var process = CreateProcess(null, null, success: true, logContent: log);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None));

        Assert.Contains("none", exception.Message);
    }

    [TestMethod]
    public async Task ThrowsWhenASetConstraintWasSkipped()
    {
        // The tool words the skip once per constraint type and twice generically, so the marker is the common
        // substring and not one message. A set constraint is one of the wordings that a search for
        // MandatoryConstraint would miss.
        var log = $"Warning: Function in set constraint Model.Topic.Class.Constraint2 {IlitoolsHelper.CheckNotEvaluatedMarker}.\n";
        var process = CreateProcess(null, null, success: true, logContent: log);

        await Assert.ThrowsAsync<InvalidOperationException>(() => process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None));
    }

    [TestMethod]
    public async Task PassesTheConfiguredPluginsAsIds()
    {
        var process = CreateProcess(null, null, success: true, pluginIds: " geow-interlis-functions ; ngk-so ; ");

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        // Hand written configuration, so blanks around the separator and a trailing one are expected.
        string[] expectedPluginIds = ["geow-interlis-functions", "ngk-so"];
        CollectionAssert.AreEqual(expectedPluginIds, capturedArgs?.PluginIds?.ToList());
    }

    [TestMethod]
    public async Task PassesNoPluginsWhenNoneAreConfigured()
    {
        var process = CreateProcess(null, null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        // No selection has to stay no selection: the wrapper then leaves --plugins unset, which is what keeps the
        // tool on its own default instead of loading something the pipeline never asked for.
        Assert.IsNull(capturedArgs?.PluginIds);
    }

    [TestMethod]
    public async Task PassesTheConfiguredToolVersion()
    {
        var process = CreateProcess(null, null, success: true, toolVersion: "1.14.4");

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.AreEqual("1.14.4", capturedArgs?.ToolVersion);
    }

    [TestMethod]
    public async Task PassesNoToolVersionWhenNoneIsConfigured()
    {
        var process = CreateProcess(null, null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        // No choice has to stay no choice: the wrapper then runs the version its deployment configured as the
        // default, which is deliberately decoupled from the newest version the deployment offers.
        Assert.IsNull(capturedArgs?.ToolVersion);
    }

    [TestMethod]
    public async Task NormalizesTheConfiguredToolVersion()
    {
        // Hand written configuration, so blanks around the value are expected.
        var process = CreateProcess(null, null, success: true, toolVersion: " 1.14.4 ");

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.AreEqual("1.14.4", capturedArgs?.ToolVersion);

        // A value that is only blanks has to read as no choice. Passed on, it would reach the wrapper as a version
        // name and be rejected, so an accidental empty entry would take the pipeline down instead of doing nothing.
        var blankProcess = CreateProcess(null, null, success: true, toolVersion: "   ");

        await blankProcess.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsNull(capturedArgs?.ToolVersion);
    }

    [TestMethod]
    public async Task PassesTheConfiguredRefMapping()
    {
        var process = CreateProcess(null, null, success: true, refMapping: " ilidata:DMAV_RefData_Mapping ");

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.AreEqual("ilidata:DMAV_RefData_Mapping", capturedArgs?.RefMapping);

        var bareProcess = CreateProcess(null, null, success: true, refMapping: "DMAV_RefData_Mapping");

        await bareProcess.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        // Unlike the profile, the mapping mirrors --refmapping and reaches the tool as written, so the wrapper rejects a bare id.
        Assert.AreEqual("DMAV_RefData_Mapping", capturedArgs?.RefMapping);

        var blankProcess = CreateProcess(null, null, success: true, refMapping: "   ");

        await blankProcess.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsNull(capturedArgs?.RefMapping, "A blank mapping must not reach the tool as an empty reference.");
    }

    [TestMethod]
    public async Task PassesTheScopeOfEachRun()
    {
        var process = CreateProcess(null, null, success: true);

        // Wired from a step output later, where the value comes out of a transfer file, so blanks are expected.
        await process.RunAsync(CreateTransferFile(), [], [], scope: " 449 ", CancellationToken.None);

        Assert.AreEqual("449", capturedArgs?.Scope);

        // The scope belongs to one run: a later run without one must not inherit it.
        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsNull(capturedArgs?.Scope);
    }

    [TestMethod]
    public async Task PassesNoScopeWhenOnlyBlanksAreWired()
    {
        var process = CreateProcess(null, null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: "   ", CancellationToken.None);

        Assert.IsNull(capturedArgs?.Scope, "A blank scope must not reach the tool as an empty extent.");
    }

    [TestMethod]
    public async Task TrimsTheConfiguredModelRepositories()
    {
        // Hand written configuration, so blanks around the separator and a trailing one are expected.
        var process = CreateProcess(null, " https://models.example.com/ ; %ITF_DIR ; ", success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        string[] expectedModelDirs = ["https://models.example.com/", "%ITF_DIR"];
        CollectionAssert.AreEqual(expectedModelDirs, capturedArgs?.ModelDirs?.ToList());
    }

    [TestMethod]
    public async Task KeepsAnAlreadyPrefixedProfile()
    {
        var process = CreateProcess("ilidata:PROFILE-A", modelDirs: null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.AreEqual("ilidata:PROFILE-A", capturedArgs?.MetaConfig);
    }

    [TestMethod]
    public async Task OmitsTheProfileWhenNoneIsConfigured()
    {
        var process = CreateProcess("   ", modelDirs: null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsNull(capturedArgs?.MetaConfig, "A blank profile must not reach the tool as an empty meta config.");
        Assert.IsNull(capturedArgs?.ModelDirs);

        // The check service applied this option to every validation, so an unconfigured pipeline has to keep it.
        Assert.IsTrue(capturedArgs?.AllObjectsAccessible, "Missing configuration must not weaken the validation.");
    }

    [TestMethod]
    public async Task PassesTheModelRepositoryArchiveOn()
    {
        var archive = new PipelineFile(Path.Combine("TestData", "ModelRepository", "model-repository.zip"), "model-repository.zip");
        var process = CreateProcess(null, "%ITF_DIR", success: true, modelRepository: archive);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.AreSame(archive, capturedArchive, "The configured archive has to reach the client unchanged.");
    }

    [TestMethod]
    public async Task SendsNoArchiveWhenNoneIsConfigured()
    {
        var process = CreateProcess(null, modelDirs: null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsNull(capturedArchive);
    }

    [TestMethod]
    public async Task PassesTheConfiguredRefMappingFileOn()
    {
        var mapping = new PipelineFile(Path.Combine("TestData", "Ilitools", "refmapping.xtf"), "refmapping.xtf");
        var process = CreateProcess(null, null, success: true, refMappingFile: mapping);

        await process.RunAsync(CreateTransferFile(), [], [], scope: "449", CancellationToken.None);

        Assert.AreSame(mapping, capturedRefMappingFile, "The configured mapping file has to reach the client unchanged.");
        Assert.IsNull(capturedArgs?.RefMapping, "A mapping file must not come with a mapping reference.");
    }

    [TestMethod]
    public async Task SendsNoRefMappingFileWhenNoneIsConfigured()
    {
        var process = CreateProcess(null, modelDirs: null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsNull(capturedRefMappingFile);
    }

    [TestMethod]
    public async Task AcceptsTurningOffAllObjectsAccessible()
    {
        var process = CreateProcess(null, modelDirs: null, success: true, allObjectsAccessible: false);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsFalse(capturedArgs?.AllObjectsAccessible);
    }

    [TestMethod]
    public async Task ForwardsTheDeliveredModelFilesVerbatim()
    {
        var process = CreateProcess(null, "%ITF_DIR", success: true);

        // The pipeline decides what counts as a model (typically through a matcher), so the process has to hand
        // the wired files on unchanged instead of filtering them itself.
        IPipelineFile[] delivered =
        [
            new PipelineFile("TestData/Ilitools/model.ili", "delivered.ili"),
            new PipelineFile("TestData/Ilitools/model.ili", "second.ili"),
        ];

        await process.RunAsync(CreateTransferFile(), delivered, [], scope: null, CancellationToken.None);

        Assert.IsNotNull(capturedModelFiles);
        CollectionAssert.AreEqual(delivered, capturedModelFiles.ToList(), "The wired model files have to reach the client unchanged and in order.");
    }

    [TestMethod]
    public async Task SendsNoModelOrReferenceDataFilesWhenNoneAreDelivered()
    {
        var process = CreateProcess(null, modelDirs: null, success: true);

        await process.RunAsync(CreateTransferFile(), [], [], scope: null, CancellationToken.None);

        Assert.IsNotNull(capturedModelFiles);
        Assert.HasCount(0, capturedModelFiles);
        Assert.IsNotNull(capturedReferenceDataFiles);
        Assert.HasCount(0, capturedReferenceDataFiles);
    }

    [TestMethod]
    public async Task ForwardsTheDeliveredReferenceDataFilesVerbatim()
    {
        var process = CreateProcess(null, "%ITF_DIR/models", success: true);

        // Whether delivered reference data count is the pipeline's decision, made by what it wires, so the process
        // hands the files on unchanged, an .xml catalog included, and never mixes them into the models.
        IPipelineFile[] delivered =
        [
            new PipelineFile("TestData/Ilitools/refdata_catalog.xtf", "catalog.xtf"),
            new PipelineFile("TestData/Ilitools/refdata_catalog.xtf", "catalog.xml"),
        ];

        await process.RunAsync(CreateTransferFile(), [], delivered, scope: null, CancellationToken.None);

        Assert.IsNotNull(capturedReferenceDataFiles);
        CollectionAssert.AreEqual(delivered, capturedReferenceDataFiles.ToList(), "The wired reference data files have to reach the client unchanged and in order.");
        Assert.IsNotNull(capturedModelFiles);
        Assert.HasCount(0, capturedModelFiles);
    }

    [TestMethod]
    public async Task RunThrowsWhenTheStepConfiguresARefMappingNextToTheBoundOne()
    {
        var refMappings = new CountingRefMappings([]);
        var process = CreateProcess(null, null, success: true, refMapping: "ilidata:DMAV_RefData_Mapping", refMappingFromPortal: true, refMappings: refMappings);

        // Otherwise it would stay open which mapping applies. Also with an empty binding, so the conflict shows
        // before the first entry is added in the admin portal.
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => process.RunAsync(new Mock<IPipelineFile>().Object, [], [], null, CancellationToken.None));

        Assert.Contains("refMapping", exception.Message);
        Assert.Contains("refMappingFromPortal", exception.Message);
        Assert.AreEqual(0, refMappings.Calls, "The checks come before the mapping is read.");
    }

    [TestMethod]
    public async Task RunThrowsWhenTheStepConfiguresRefMappingFromPortalWithoutBoundMappings()
    {
        var process = CreateProcess(null, null, success: true, refMappingFromPortal: true, refMappings: null);

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => process.RunAsync(new Mock<IPipelineFile>().Object, [], [], null, CancellationToken.None));

        Assert.Contains("refMappingFromPortal", exception.Message);
        Assert.Contains("RefMapping:Enabled", exception.Message);
    }

    [TestMethod]
    public async Task RunThrowsWhenTheStepConfiguresARefMappingFileNextToTheBoundOne()
    {
        var mapping = new PipelineFile(Path.Combine("TestData", "Ilitools", "refmapping.xtf"), "refmapping.xtf");
        var process = CreateProcess(null, null, success: true, refMappingFile: mapping, refMappingFromPortal: true, refMappings: new CountingRefMappings([]));

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => process.RunAsync(new Mock<IPipelineFile>().Object, [], [], null, CancellationToken.None));

        Assert.Contains("refMappingFile", exception.Message);
        Assert.Contains("refMappingFromPortal", exception.Message);
    }

    [TestMethod]
    public async Task RunThrowsWhenTheStepConfiguresARefMappingFileNextToRefMapping()
    {
        var mapping = new PipelineFile(Path.Combine("TestData", "Ilitools", "refmapping.xtf"), "refmapping.xtf");
        var process = CreateProcess(null, null, success: true, refMapping: "ilidata:DMAV_RefData_Mapping", refMappingFile: mapping);

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => process.RunAsync(new Mock<IPipelineFile>().Object, [], [], null, CancellationToken.None));

        Assert.Contains("refMapping", exception.Message);
        Assert.Contains("refMappingFile", exception.Message);
    }

    [TestMethod]
    public async Task SendsNoRefMappingFileWhenTheBoundMappingIsEmpty()
    {
        var process = CreateProcess(null, null, success: true, refMappingFromPortal: true, refMappings: new CountingRefMappings([]));

        await process.RunAsync(CreateTransferFile(), [], [], scope: "449", CancellationToken.None);

        Assert.IsNull(capturedRefMappingFile, "A mapping without entries would only make the wrapper reject older tool versions.");
        Assert.IsNull(capturedArgs?.RefMapping);
    }

    [TestMethod]
    public async Task SendsNoBoundMappingWithoutFlag()
    {
        var refMappings = new CountingRefMappings(
        [
            new RefMappingEntry("449", ["ilidata:dmav_Gemeinden95_V1_0", "ilidata:dmav_LFP3_449"], "Sauge"),
            new RefMappingEntry("BE", ["ilidata:dmav_LFP2_BE"], null),
        ]);
        var process = CreateProcess(null, null, success: true, refMappings: refMappings);

        await process.RunAsync(CreateTransferFile(), [], [], scope: "449", CancellationToken.None);

        Assert.IsNull(capturedRefMappingFile, "The mapping file must only be sent when refMappingFromPortal is true.");
        Assert.IsNull(capturedArgs?.RefMapping, "A mapping file must not come with a mapping reference.");
        Assert.AreEqual(0, refMappings.Calls, "Without the opt-in the mapping is never read.");
    }

    [TestMethod]
    public async Task SendsTheBoundMappingAsRefMappingFile()
    {
        var refMappings = new CountingRefMappings(
        [
            new RefMappingEntry("449", ["ilidata:dmav_Gemeinden95_V1_0", "ilidata:dmav_LFP3_449"], "Sauge"),
            new RefMappingEntry("BE", ["ilidata:dmav_LFP2_BE"], null),
        ]);
        var process = CreateProcess(null, null, success: true, refMappingFromPortal: true, refMappings: refMappings);

        await process.RunAsync(CreateTransferFile(), [], [], scope: "449", CancellationToken.None);

        Assert.AreEqual(1, refMappings.Calls, "With the opt-in the validation reads the mapping exactly once.");
        Assert.IsNotNull(capturedRefMappingFile);
        Assert.IsNull(capturedArgs?.RefMapping, "A mapping file must not come with a mapping reference.");

        XNamespace ns = "http://www.interlis.ch/xtf/2.4/IliVRefData_V1_0";
        var xtf = XDocument.Load(await capturedRefMappingFile.GetLocalPathAsync());
        var objects = xtf.Descendants(ns + "RefData").ToList();
        Assert.HasCount(2, objects, "One object per entry.");
        Assert.AreEqual("449", objects[0].Element(ns + "scope")?.Value);
        CollectionAssert.AreEqual(new[] { "ilidata:dmav_Gemeinden95_V1_0", "ilidata:dmav_LFP3_449" }, objects[0].Elements(ns + "refdata").Select(e => e.Value).ToList());
        Assert.AreEqual("Sauge", objects[0].Element(ns + "comment")?.Value);
        Assert.IsNull(objects[1].Element(ns + "comment"), "A missing comment must not reach the mapping as an empty text.");
    }

    private static PipelineFile CreateTransferFile()
    {
        return new PipelineFile("TestData/UploadFiles/RoadsExdm2ien.xtf", "RoadsExdm2ien.xtf");
    }

    private XtfValidatorProcess CreateProcess(string? validationProfile, string? modelDirs, bool success, bool? allObjectsAccessible = null, string? logContent = null, IPipelineFile? modelRepository = null, string? pluginIds = null, string? toolVersion = null, string? refMapping = null, IPipelineFile? refMappingFile = null, bool? refMappingFromPortal = null, IRefMappings? refMappings = null)
    {
        ilivalidatorClientMock
            .Setup(c => c.ValidateAsync(It.IsAny<IlivalidatorArgs>(), It.IsAny<IPipelineFile>(), It.IsAny<IPipelineFile>(), It.IsAny<IPipelineFile>(), It.IsAny<IPipelineFile?>(), It.IsAny<IReadOnlyList<IPipelineFile>?>(), It.IsAny<IPipelineFile?>(), It.IsAny<IReadOnlyList<IPipelineFile>?>(), It.IsAny<CancellationToken>()))
            .Callback<IlivalidatorArgs, IPipelineFile, IPipelineFile, IPipelineFile, IPipelineFile?, IReadOnlyList<IPipelineFile>?, IPipelineFile?, IReadOnlyList<IPipelineFile>?, CancellationToken>((args, transferFile, logFile, _, archive, modelFiles, mappingFile, referenceDataFiles, _) =>
            {
                capturedArgs = args;
                capturedTransferFile = transferFile;
                capturedArchive = archive;
                capturedModelFiles = modelFiles;
                capturedRefMappingFile = mappingFile;
                capturedReferenceDataFiles = referenceDataFiles;

                if (logContent != null)
                {
                    using var stream = logFile.OpenWriteFileStream();
                    using var writer = new StreamWriter(stream);
                    writer.Write(logContent);
                }
            })
            .ReturnsAsync(new IlivalidatorResult(success));

        var pipelineFileManager = new PipelineFileManager(Path.GetTempPath(), "XtfValidatorProcess");
        return new XtfValidatorProcess(validationProfile, refMapping, modelDirs, allObjectsAccessible, pluginIds, toolVersion, modelRepository, refMappingFile, refMappingFromPortal, refMappings, ilivalidatorClientMock.Object, pipelineFileManager, Mock.Of<ILogger<XtfValidatorProcessTest>>());
    }
}
