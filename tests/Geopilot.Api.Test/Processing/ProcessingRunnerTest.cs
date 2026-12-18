using Geopilot.Api.Contracts;
using Geopilot.Api.FileAccess;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Config;
using Geopilot.Pipeline.Processes.XtfDiff;
using Geopilot.Pipeline.Visualization;
using Geopilot.PipelineCore.Pipeline;
using Geopilot.PipelineCore.Pipeline.Process;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Collections.Immutable;
using System.Text;
using System.Threading.Channels;

namespace Geopilot.Api.Test.Processing;

[TestClass]
public class ProcessingRunnerTest
{
    private readonly ILogger pipelineLogger = Mock.Of<ILogger>();
    private readonly List<Guid> createdJobIds = new();
    private readonly List<string> tempFiles = new();

    private PhysicalDownloadFileStore downloadStore;
    private PhysicalAssetFileStore assetStore;
    private PhysicalAssetStagingFileStore stagingStore;
    private PhysicalVisualizationFileStore visualizationStore;
    private Mock<IUploadOrchestrationService> orchestrationServiceMock;
    private Mock<IRecorder> runRecorderMock;
    private Mock<IDeliveryCreationService> creationServiceMock;
    private IServiceScopeFactory scopeFactory;
    private Context? context;

    [TestInitialize]
    public void Initialize()
    {
        downloadStore = new PhysicalDownloadFileStore(AssemblyInitialize.TestDirectoryProvider);
        assetStore = new PhysicalAssetFileStore(AssemblyInitialize.TestDirectoryProvider);
        stagingStore = new PhysicalAssetStagingFileStore(AssemblyInitialize.TestDirectoryProvider);
        visualizationStore = new PhysicalVisualizationFileStore(AssemblyInitialize.TestDirectoryProvider);
        orchestrationServiceMock = new Mock<IUploadOrchestrationService>();
        orchestrationServiceMock.Setup(c => c.ReleaseUploadAsync(It.IsAny<Guid>())).Returns(Task.CompletedTask);

        // Like a healthy database: every run is still alive at its end, and its end is recorded.
        runRecorderMock = new Mock<IRecorder>();
        runRecorderMock.Setup(r => r.RecordHeartbeatAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        runRecorderMock
            .Setup(r => r.RecordRunFinishedAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyList<IPipelineStep>>(), It.IsAny<ProcessingState>(), It.IsAny<RunOutcomeKind>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        creationServiceMock = new Mock<IDeliveryCreationService>();

        var serviceProvider = new Mock<IServiceProvider>();
        serviceProvider.Setup(p => p.GetService(typeof(IDownloadFileStore))).Returns(downloadStore);
        serviceProvider.Setup(p => p.GetService(typeof(IAssetFileStore))).Returns(assetStore);
        serviceProvider.Setup(p => p.GetService(typeof(IAssetStagingFileStore))).Returns(stagingStore);
        serviceProvider.Setup(p => p.GetService(typeof(IVisualizationFileStore))).Returns(visualizationStore);
        serviceProvider.Setup(p => p.GetService(typeof(IUploadOrchestrationService))).Returns(orchestrationServiceMock.Object);
        serviceProvider.Setup(p => p.GetService(typeof(IRecorder))).Returns(runRecorderMock.Object);
        serviceProvider.Setup(p => p.GetService(typeof(IDeliveryCreationService))).Returns(creationServiceMock.Object);

        // Only a start needs the database, where it locks its upload and looks for a living run of it.
        var uploadStore = new Mock<IUploadStore>();
        uploadStore.Setup(s => s.LockUploadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        serviceProvider.Setup(p => p.GetService(typeof(IUploadStore))).Returns(uploadStore.Object);
        serviceProvider.Setup(p => p.GetService(typeof(Context))).Returns(() => context);

        var scope = new Mock<IServiceScope>();
        scope.SetupGet(s => s.ServiceProvider).Returns(serviceProvider.Object);

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scope.Object);
        scopeFactory = scopeFactoryMock.Object;
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var jobId in createdJobIds)
        {
            downloadStore.DeleteJob(jobId);
            assetStore.DeleteJob(jobId);
            stagingStore.DeleteJob(jobId);
            visualizationStore.DeleteJob(jobId);
        }

        foreach (var path in tempFiles.Where(File.Exists))
            File.Delete(path);

        context?.Dispose();
    }

    private sealed class FileEmittingProcess
    {
        private readonly string filePath;
        private readonly string originalFileName;

        public FileEmittingProcess(string filePath, string originalFileName)
        {
            this.filePath = filePath;
            this.originalFileName = originalFileName;
        }

        [PipelineProcessRun]
        public Task<FileEmittingProcessResult> RunAsync(CancellationToken cancellationToken)
            => Task.FromResult(new FileEmittingProcessResult { Result = new PipelineFile(filePath, originalFileName) });
    }

    private sealed class FileEmittingProcessResult
    {
        public required IPipelineFile Result { get; init; }
    }

    private sealed class PassthroughProcess
    {
        [PipelineProcessRun]
        public Task<PassthroughProcessResult> RunAsync(IPipelineFile[] files)
            => Task.FromResult(new PassthroughProcessResult { Result = files });
    }

    private sealed class PassthroughProcessResult
    {
        public required IPipelineFile[] Result { get; init; }
    }

    private sealed class BlockingProcess
    {
        private readonly Task gate;

        public BlockingProcess(Task gate) => this.gate = gate;

        [PipelineProcessRun]
        public async Task<EmptyResult> RunAsync(CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken);
            return new EmptyResult();
        }
    }

    /// <summary>
    /// Ignores its token, like a process that cannot be cancelled: it ends only when the gate opens, and then either
    /// returns or fails in its own terms, like a client that reports a cut connection with an exception of its own.
    /// </summary>
    private sealed class StubbornProcess
    {
        private readonly Task gate;
        private readonly bool fails;

        public StubbornProcess(Task gate, bool fails)
        {
            this.gate = gate;
            this.fails = fails;
        }

        [PipelineProcessRun]
        public async Task<EmptyResult> RunAsync()
        {
            await gate;
            return fails ? throw new IOException("The connection was cut.") : new EmptyResult();
        }
    }

    private sealed class ThrowingProcess
    {
        [PipelineProcessRun]
        public Task<EmptyResult> RunAsync(CancellationToken cancellationToken)
            => Task.FromException<EmptyResult>(new InvalidOperationException("step failed"));
    }

    private sealed class EmptyResult
    {
    }

    // Backs the FileStepResult / ObjectStepResult helpers: a result type exposing a single output under
    // the property name "Output". The paired step tags that same property via BuildBareStep.
    private sealed class SingleOutputResult
    {
        public object? Output { get; init; }
    }

    private sealed class TestVisualizationConfig
    {
        public string Data { get; init; }
    }

    /// <summary>
    /// Stands in for a file that still has to be fetched from remote storage and never becomes ready.
    /// It only completes when the token it was handed is cancelled, so a caller that drops the token
    /// hangs instead of failing.
    /// </summary>
    private sealed class NeverReadyFile : IPipelineFile
    {
        public string OriginalFileName => "never-ready.log";

        public string OriginalFileNameWithoutExtension => "never-ready";

        public string FileExtension => "log";

        public string OriginalRelativePath => string.Empty;

        public async Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public FileStream OpenWriteFileStream() => throw new NotSupportedException();

        public Task<string> GetLocalPathAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Stands in for an uploaded file whose fetch from remote storage fails, as when the storage is
    /// unreachable by the time the run stages the file for delivery.
    /// </summary>
    private sealed class UnreachableFile : IPipelineFile
    {
        public string OriginalFileName => "data.xtf";

        public string OriginalFileNameWithoutExtension => "data";

        public string FileExtension => "xtf";

        public string OriginalRelativePath => string.Empty;

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default)
            => Task.FromException<Stream>(new IOException("The upload storage is unreachable."));

        public FileStream OpenWriteFileStream() => throw new NotSupportedException();

        public Task<string> GetLocalPathAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    [TestMethod]
    public async Task ExtractStepDownloadsWritesDownloadFileToDownloadStoreOnly()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Download);
        var stepResult = FileStepResult("result.log", "log-content");

        await runner.ExtractStepDownloadsAsync(jobId, step, stepResult);

        Assert.HasCount(1, step.Downloads);
        var persisted = step.Downloads[0];
        Assert.AreEqual("result.log", persisted.OriginalFileName);
        Assert.AreEqual("step_1_result.log", persisted.PersistedFileName);
        Assert.IsTrue(downloadStore.Exists(jobId, persisted.PersistedFileName));
        Assert.IsFalse(assetStore.Exists(jobId, persisted.PersistedFileName), "Download files must not be written to the asset store.");
        Assert.AreEqual("log-content", File.ReadAllText(downloadStore.GetPath(jobId, persisted.PersistedFileName)));
    }

    [TestMethod]
    public async Task ExtractStepDownloadsWritesEachFileWhenDownloadOutputIsAFileCollection()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Download);
        var files = new IPipelineFile[]
        {
            new PipelineFile(WriteTempFile("first_content"), "first.log"),
            new PipelineFile(WriteTempFile("second_content"), "second.log"),
        };

        var stepResult = ObjectStepResult(files);

        await runner.ExtractStepDownloadsAsync(jobId, step, stepResult);

        Assert.HasCount(2, step.Downloads);
        var persistedFirst = step.Downloads[0];
        var persistedSecond = step.Downloads[1];

        Assert.AreEqual("first.log", persistedFirst.OriginalFileName);
        Assert.AreEqual("step_1_first.log", persistedFirst.PersistedFileName);
        Assert.AreEqual("second.log", persistedSecond.OriginalFileName);
        Assert.AreEqual("step_1_second.log", persistedSecond.PersistedFileName);

        Assert.IsTrue(downloadStore.Exists(jobId, persistedFirst.PersistedFileName));
        Assert.IsTrue(downloadStore.Exists(jobId, persistedSecond.PersistedFileName));
        Assert.IsFalse(assetStore.Exists(jobId, persistedFirst.PersistedFileName), "Download files must not be written to the asset store.");
        Assert.IsFalse(assetStore.Exists(jobId, persistedSecond.PersistedFileName), "Download files must not be written to the asset store.");
        Assert.AreEqual("first_content", File.ReadAllText(downloadStore.GetPath(jobId, persistedFirst.PersistedFileName)));
        Assert.AreEqual("second_content", File.ReadAllText(downloadStore.GetPath(jobId, persistedSecond.PersistedFileName)));
    }

    [TestMethod]
    public async Task ExtractStepDownloadsWritesVisualizationToVisualizationStoreOnly()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Visualization);
        Visualization<TestVisualizationConfig> visualization = new("testViz", new TestVisualizationConfig { Data = "Hello World." });
        var stepResult = ObjectStepResult(visualization);

        await runner.ExtractStepDownloadsAsync(jobId, step, stepResult);

        Assert.HasCount(1, step.Visualizations);
        var persisted = step.Visualizations[0];
        Assert.AreEqual("Output.json", persisted.OriginalFileName);
        Assert.AreEqual("step_1_Output.json", persisted.PersistedFileName);
        Assert.IsTrue(visualizationStore.Exists(jobId, persisted.PersistedFileName));
        Assert.IsFalse(downloadStore.Exists(jobId, persisted.PersistedFileName), "Visualizations must not be written to the download store.");
        Assert.IsEmpty(step.Downloads);

        var json = File.ReadAllText(visualizationStore.GetPath(jobId, persisted.PersistedFileName));
        StringAssert.Contains(json, "{\"data\":\"Hello World.\"}");
    }

    [TestMethod]
    public async Task ExtractStepDownloadsIgnoresStepThatDidNotRun()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Download, OutputAction.Visualization);
        var stepResult = new StepResult();

        await runner.ExtractStepDownloadsAsync(jobId, step, stepResult);

        Assert.IsEmpty(step.Downloads);
        Assert.IsEmpty(step.Visualizations);
    }

    [TestMethod]
    public async Task ExtractStepDownloadsSkipsMissingOutput()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Download, OutputAction.Visualization);
        var stepResult = new StepResult { Result = new SingleOutputResult() };

        await runner.ExtractStepDownloadsAsync(jobId, step, stepResult);

        Assert.IsEmpty(step.Downloads);
        Assert.IsEmpty(step.Visualizations);
    }

    [TestMethod]
    public async Task ExtractStepDownloadsOffersTheLogOfStatesThatCannotBeCompared()
    {
        // Tagged like the comparison of the development pipeline: states the tool cannot compare have no diff, which
        // must neither fail the run nor keep the log from being offered.
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = PipelineStep
            .Builder()
            .Id("comparison")
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions(
            [
                new OutputActionConfig { Property = nameof(XtfDiffResult.Diff), Actions = new HashSet<OutputAction> { OutputAction.Download } },
                new OutputActionConfig { Property = nameof(XtfDiffResult.Log), Actions = new HashSet<OutputAction> { OutputAction.Download } },
            ])
            .Process(new object())
            .Logger(pipelineLogger)
            .Build();
        var stepResult = new StepResult
        {
            Result = new XtfDiffResult
            {
                ComparisonState = ComparisonState.NotComparable,
                StatusMessage = LocalizedText.Empty,
                Diff = [],
                GpkgDiff = [],
                Log = new PipelineFile(WriteTempFile("XTF files use different INTERLIS models"), "diffLog.log"),
            },
        };

        await runner.ExtractStepDownloadsAsync(jobId, step, stepResult);

        Assert.HasCount(1, step.Downloads);
        Assert.AreEqual("diffLog.log", step.Downloads[0].OriginalFileName);
    }

    [TestMethod]
    public async Task ExtractStepDownloadsFailsWhenPropertyDoesNotExistOnResult()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());

        var step = PipelineStep
            .Builder()
            .Id("step_1")
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([new OutputActionConfig { Property = "DoesNotExist", Actions = new HashSet<OutputAction> { OutputAction.Download } }])
            .Process(new object())
            .Logger(pipelineLogger)
            .Build();
        var stepResult = ObjectStepResult("some_data");

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => runner.ExtractStepDownloadsAsync(jobId, step, stepResult));
    }

    [TestMethod]
    public async Task ExtractDeliveryFilesStagesDeliveryFileWithoutTouchingTheAssetStore()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Delivery);
        var stepResult = FileStepResult("data.xtf", "delivery-content");
        using var pipeline = BuildPipeline(jobId, step);
        var context = ContextWith(step, stepResult);

        await runner.ExtractDeliveryFilesAsync(pipeline, context);

        Assert.HasCount(1, step.DeliveryFiles);
        var persisted = step.DeliveryFiles[0];
        Assert.AreEqual("data.xtf", persisted.OriginalFileName);
        Assert.AreEqual("data.xtf", persisted.PersistedFileName, "A delivery file keeps its original name, without the step prefix.");
        Assert.IsTrue(stagingStore.Exists(jobId, persisted.PersistedFileName));
        Assert.IsFalse(assetStore.Exists(jobId, persisted.PersistedFileName), "The asset store holds deliveries only; until the delivery is created the file is staged.");
        Assert.IsFalse(downloadStore.Exists(jobId, persisted.PersistedFileName), "Delivery files must not be written to the download store.");
        Assert.IsEmpty(step.Downloads);
    }

    [TestMethod]
    public async Task DeliveryFilesSetFromUploadPerFile()
    {
        var jobId = NewJob();
        var upload = new PipelineFile(WriteTempFile("upload-content"), "uploaded.xtf");

        var passthrough = BuildUploadPassthroughStep("passthrough");
        var producer = BuildEmittingStep("producer", "payload", "report.log", "report-content", OutputAction.Delivery);
        using var pipeline = BuildPipeline(jobId, passthrough, producer);

        var (runner, store) = CreateRunnerWithStore(pipeline, uploads: [upload]);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Success, pipeline.State);
        Assert.IsTrue(
            passthrough.DeliveryFiles.Single().FromUpload,
            "A delivered upload forwarded by a step must be marked as coming from the upload.");
        Assert.IsFalse(
            producer.DeliveryFiles.Single().FromUpload,
            "A delivered file produced by a step must not be marked as coming from the upload.");
    }

    [TestMethod]
    public async Task ExecuteRecordsProtocolForStepsAndRun()
    {
        var jobId = NewJob();
        var step = BuildEmittingStep("step_1", "Result", "run.log", "content", OutputAction.Download);
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Success, pipeline.State);
        runRecorderMock.Verify(r => r.RecordStepStartedAsync(jobId, step, 0, It.IsAny<CancellationToken>()), Times.Once);
        runRecorderMock.Verify(r => r.RecordStepCompletedAsync(jobId, step, 0, It.IsAny<CancellationToken>()), Times.Once);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.Is<IReadOnlyList<IPipelineStep>>(steps => steps.Count == 1 && steps[0] == step), ProcessingState.Success, RunOutcomeKind.Completed, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ExecuteRecordsTheInputsOfEachStep()
    {
        var jobId = NewJob();
        var upload = new PipelineFile(WriteTempFile("upload-content"), "uploaded.xtf");
        var passthrough = BuildUploadPassthroughStep("passthrough");
        using var pipeline = BuildPipeline(jobId, passthrough);

        var (runner, _) = CreateRunnerWithStore(pipeline, uploads: [upload]);

        await runner.StartAsync(CancellationToken.None);
        Assert.IsNotNull(runner.ExecuteTask);
        await runner.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        var expected = new StepInput("files", InputOrigin.Upload, null, InputKind.File, FileName: "uploaded.xtf", FromUpload: true);
        runRecorderMock.Verify(
            r => r.RecordStepInputsAsync(jobId, passthrough, 0, It.Is<IReadOnlyList<StepInput>>(inputs => inputs.SequenceEqual(new[] { expected }))),
            Times.Once);
    }

    [TestMethod]
    public async Task ExecuteContinuesWhenProtocolRecorderFails()
    {
        var jobId = NewJob();
        runRecorderMock
            .Setup(r => r.RecordStepStartedAsync(It.IsAny<Guid>(), It.IsAny<IPipelineStep>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("protocol database down"));

        var step = BuildEmittingStep("step_1", "Result", "run.log", "content", OutputAction.Download);
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Success, pipeline.State, "a protocol write failure must not tear down the pipeline.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Success), Times.Once);
    }

    [TestMethod]
    public async Task CallbackThatCannotRecordInterruptsTheRun()
    {
        var jobId = NewJob();
        var uploadId = Guid.NewGuid();
        var step = BuildEmittingStep("step_1", "Result", "run.log", "content", OutputAction.Download);
        using var pipeline = BuildPipeline(jobId, step);
        var unavailable = new RecordingUnavailableException("that step <step_1> started", new TimeoutException());
        runRecorderMock
            .Setup(r => r.RecordStepStartedAsync(jobId, step, 0, It.IsAny<CancellationToken>()))
            .ThrowsAsync(unavailable);

        var (runner, store) = CreateRunnerWithStore(pipeline);
        store.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, uploadId, ProcessingState.Cancelled));

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(StepState.Pending, step.State, "The step whose start could not be recorded must not run.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Cancelled), Times.Once);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.Interrupted, unavailable.Message, It.IsAny<CancellationToken>()),
            Times.Once);

        // The database interrupted the run, not the data, so the upload stays for another start.
        orchestrationServiceMock.Verify(c => c.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task FileTaggedDownloadAndDeliveryKeepsThePrefixOnlyAsDownload()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Download, OutputAction.Delivery);
        var stepResult = FileStepResult("report.pdf", "report-content");
        using var pipeline = BuildPipeline(jobId, step);
        var context = ContextWith(step, stepResult);

        await runner.ExtractStepDownloadsAsync(jobId, step, stepResult);
        await runner.ExtractDeliveryFilesAsync(pipeline, context);

        Assert.AreEqual("step_1_report.pdf", step.Downloads.Single().PersistedFileName);
        Assert.AreEqual("report.pdf", step.DeliveryFiles.Single().PersistedFileName);
        Assert.IsTrue(downloadStore.Exists(jobId, "step_1_report.pdf"));
        Assert.IsTrue(stagingStore.Exists(jobId, "report.pdf"));
    }

    [TestMethod]
    public async Task DeliveryFilesWithTheSameNameFromTwoStepsGetACounter()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var first = BuildBareStep("first", OutputAction.Delivery);
        var second = BuildBareStep("second", OutputAction.Delivery);
        var third = BuildBareStep("third", OutputAction.Delivery);
        using var pipeline = BuildPipeline(jobId, first, second, third);
        var context = new PipelineContext
        {
            Upload = Array.Empty<IPipelineFile>(),
            StepResults = new Dictionary<string, StepResult>
            {
                { first.Id, FileStepResult("myFile.pdf", "first-content") },
                { second.Id, FileStepResult("myFile.pdf", "second-content") },
                { third.Id, FileStepResult("MYFILE.pdf", "third-content") },
            },
        };

        await runner.ExtractDeliveryFilesAsync(pipeline, context);

        Assert.AreEqual("myFile.pdf", first.DeliveryFiles.Single().PersistedFileName, "The first file keeps its name.");
        Assert.AreEqual("myFile_2.pdf", second.DeliveryFiles.Single().PersistedFileName);
        Assert.AreEqual("MYFILE_3.pdf", third.DeliveryFiles.Single().PersistedFileName, "Names differing only in case collide as well.");
        using var reader = new StreamReader(stagingStore.OpenFile(jobId, "myFile_2.pdf"));
        Assert.AreEqual("second-content", await reader.ReadToEndAsync());
    }

    [TestMethod]
    public async Task DownloadFromCompletedStepIsAvailableWhileLaterStepStillRuns()
    {
        var jobId = NewJob();
        var gate = new TaskCompletionSource();

        var step1 = BuildEmittingStep("step_1", "log", "first.log", "first-content", OutputAction.Download);
        var step2 = BuildBlockingStep("step_2", gate.Task);
        using var pipeline = BuildPipeline(jobId, step1, step2);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => step1.Downloads.Count > 0, TimeSpan.FromSeconds(10));

            // Mid-run: step 1's download exists on disk, while step 2 has not finished.
            Assert.AreEqual(StepState.Success, step1.State);
            Assert.AreNotEqual(StepState.Success, step2.State, "Step 2 must still be running while step 1's download is offered.");
            Assert.AreEqual(ProcessingState.Running, pipeline.State);
            store.Verify(s => s.TryPipelineFinished(It.IsAny<Guid>(), It.IsAny<ProcessingState>()), Times.Never);

            var persistedName = step1.Downloads[0].PersistedFileName;
            Assert.IsTrue(downloadStore.Exists(jobId, persistedName), "Step 1's download must be on disk before the pipeline finishes.");
            Assert.HasCount(1, step1.Downloads);
            Assert.AreEqual("first.log", step1.Downloads[0].OriginalFileName);
            Assert.IsEmpty(step1.DeliveryFiles);

            gate.SetResult();
            await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.AreEqual(ProcessingState.Success, pipeline.State);
            Assert.IsTrue(downloadStore.Exists(jobId, persistedName));
            store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Success), Times.Once);
        }
        finally
        {
            gate.TrySetResult();
            await runner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task StepOffersItsDeliveryFileAsADelivery()
    {
        var jobId = NewJob();
        var step1 = BuildEmittingStep("step_1", "log", "first.log", "first-content", OutputAction.Delivery);
        using var pipeline = BuildPipeline(jobId, step1);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.IsEmpty(step1.Downloads);
        Assert.HasCount(1, step1.DeliveryFiles);
        Assert.AreEqual("first.log", step1.DeliveryFiles[0].PersistedFileName);
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Success), Times.Once);
    }

    [TestMethod]
    public async Task DownloadFromCompletedStepSurvivesLaterStepFailure()
    {
        var jobId = NewJob();
        var step1 = BuildEmittingStep("step_1", "log", "first.log", "first-content", OutputAction.Download);
        var step2 = BuildThrowingStep("step_2");
        using var pipeline = BuildPipeline(jobId, step1, step2);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.HasCount(1, step1.Downloads);
        Assert.IsTrue(downloadStore.Exists(jobId, step1.Downloads[0].PersistedFileName), "Earlier step's download must survive a later step failure.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Failed), Times.Once);
    }

    [TestMethod]
    public async Task StepExceptionIsRecordedOnTheStepOnly()
    {
        var jobId = NewJob();
        var step = BuildThrowingStep("step_1");
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.IsNotNull(step.ErrorMessage);
        Assert.Contains("step failed", step.ErrorMessage);
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Failed), Times.Once);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Failed, RunOutcomeKind.Completed, null, It.IsAny<CancellationToken>()),
            Times.Once,
            "The run must not repeat the exception of the step as its own failure reason.");
    }

    [TestMethod]
    public async Task DownloadFromCompletedStepSurvivesJobTimeout()
    {
        var jobId = NewJob();
        var gate = new TaskCompletionSource();

        var step1 = BuildEmittingStep("step_1", "log", "first.log", "first-content", OutputAction.Download);
        var step2 = BuildBlockingStep("step_2", gate.Task);
        using var pipeline = BuildPipeline(jobId, step1, step2);

        var (runner, store) = CreateRunnerWithStore(pipeline, TimeSpan.FromSeconds(2));

        await runner.StartAsync(CancellationToken.None);
        try
        {
            await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            gate.TrySetResult();
            await runner.StopAsync(CancellationToken.None);
        }

        Assert.HasCount(1, step1.Downloads);
        Assert.IsTrue(downloadStore.Exists(jobId, step1.Downloads[0].PersistedFileName), "Pre-timeout step's download must survive the job timeout.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Cancelled), Times.Once);
    }

    [TestMethod]
    public async Task ExtractStepDownloadsPassesTheJobsTokenToTheFetch()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Download);
        var stepResult = ObjectStepResult(new NeverReadyFile());

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // A matcher hands the uploaded file on unchanged, so a matcher output tagged for download can
        // trigger the first fetch right here. Without the token that fetch waits forever, and because
        // Pipeline.Run awaits this callback the job would outlive its timeout and the host shutdown.
        await AssertObservesCancellationAsync(runner.ExtractStepDownloadsAsync(jobId, step, stepResult, cts.Token));
    }

    [TestMethod]
    public async Task ExtractDeliveryFilesPassesTheJobsTokenToTheFetch()
    {
        var jobId = NewJob();
        using var runner = CreateRunner(Mock.Of<IProcessingJobStore>());
        var step = BuildBareStep("step_1", OutputAction.Delivery);
        var stepResult = ObjectStepResult(new NeverReadyFile());
        using var pipeline = BuildPipeline(jobId, step);
        var context = ContextWith(step, stepResult);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await AssertObservesCancellationAsync(runner.ExtractDeliveryFilesAsync(pipeline, context, cts.Token));
    }

    /// <summary>
    /// Asserts that an extraction fed an already-cancelled token gives up instead of waiting on a fetch
    /// that never completes. Races the call against a deadline rather than relying on a test timeout, so
    /// a regression fails with this message instead of wedging the whole test run.
    /// </summary>
    private static async Task AssertObservesCancellationAsync(Task extraction)
    {
        var finished = await Task.WhenAny(extraction, Task.Delay(TimeSpan.FromSeconds(5)));

        Assert.AreSame(extraction, finished, "the fetch did not observe the job's cancellation token and kept waiting");
        await Assert.ThrowsAsync<OperationCanceledException>(() => extraction);
    }

    [TestMethod]
    public async Task HostShutdownCancelsTheRunningJobAndKeepsItsUpload()
    {
        var jobId = NewJob();
        var uploadId = Guid.NewGuid();
        var gate = new TaskCompletionSource();
        var step = BuildBlockingStep("step_1", gate.Task);
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerAwaitingShutdown(pipeline);
        store.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, uploadId, ProcessingState.Cancelled));

        await runner.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => step.State == StepState.Running, TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Cancelled), Times.Once, "A run the shutdown cancelled must not stay Running.");
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.ShutDown, "host shutdown", It.IsAny<CancellationToken>()),
            Times.Once);

        // The shutdown says nothing about the data, so the originals stay for a second attempt until
        // UploadCleanupService's age-based sweep collects them.
        orchestrationServiceMock.Verify(c => c.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task JobTimeoutCancelsTheRunningJobAndKeepsItsUpload()
    {
        var store = new ProcessingJobStore();
        var gate = new TaskCompletionSource();

        var job = store.CreateJob(Guid.NewGuid(), mayDeliver: true);
        createdJobIds.Add(job.Id);

        var jobTimeout = TimeSpan.FromSeconds(2);
        var step = BuildBlockingStep("step_1", gate.Task);
        using var pipeline = BuildPipeline(job.Id, step);
        store.AttachPipeline(job.Id, pipeline, 1);
        store.EnqueueForProcessing(job.Id, Array.Empty<IPipelineFile>());

        using var runner = CreateRunner(store, jobTimeout);
        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => store.GetJob(job.Id)!.State != ProcessingState.Running, TimeSpan.FromSeconds(10));
        }
        finally
        {
            gate.TrySetResult();
            await runner.StopAsync(CancellationToken.None);
        }

        orchestrationServiceMock.Verify(c => c.ReleaseUploadAsync(job.UploadId), Times.Never);
        Assert.AreEqual(ProcessingState.Cancelled, store.GetJob(job.Id)!.State);
        Assert.AreEqual(StepState.Cancelled, step.State, "The step the timeout interrupted must not be reported as an error.");
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(job.Id, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.TimedOut, $"Job timed out after {jobTimeout}.", It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task JobTimeoutStopsWaitingForAProcessThatIgnoresItsTokenAndFreesItsSlot()
    {
        var store = new ProcessingJobStore();
        var gate = new TaskCompletionSource();
        var stubbornStep = BuildStubbornStep("step_1", gate.Task, fails: false);
        using var stubbornPipeline = QueueJob(store, stubbornStep);
        using var followingPipeline = QueueJob(store, BuildBlockingStep("step_1", Task.CompletedTask));

        // One slot, so the second job runs only once the first one gave it up.
        var jobTimeout = TimeSpan.FromSeconds(1);
        using var runner = CreateRunner(store, jobTimeout, maxConcurrentJobs: 1);
        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => store.GetJob(followingPipeline.JobId)!.State != ProcessingState.Running, TimeSpan.FromSeconds(10));
            Assert.IsTrue(stubbornPipeline.HasAbandonedProcess, "The second job ran while the process of the first one still ran.");
        }
        finally
        {
            gate.TrySetResult();
            await runner.StopAsync(CancellationToken.None);
        }

        Assert.AreEqual(StepState.Cancelled, stubbornStep.State);
        Assert.AreEqual(ProcessingState.Cancelled, store.GetJob(stubbornPipeline.JobId)!.State);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(stubbornPipeline.JobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.TimedOut, $"Job timed out after {jobTimeout}.", It.IsAny<CancellationToken>()),
            Times.Once);
        Assert.AreEqual(ProcessingState.Success, store.GetJob(followingPipeline.JobId)!.State);
    }

    [TestMethod]
    public async Task HostShutdownLetsTheRunningJobFinishWithinTheDrainWindow()
    {
        var jobId = NewJob();
        var gate = new TaskCompletionSource();
        var step = BuildBlockingStep("step_1", gate.Task);
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerAwaitingShutdown(pipeline, TimeSpan.FromSeconds(30));

        await runner.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => step.State == StepState.Running, TimeSpan.FromSeconds(10));
        var stopping = runner.StopAsync(CancellationToken.None);

        Assert.IsFalse(stopping.IsCompleted, "The runner must wait for the job in flight during the drain window.");
        gate.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(ProcessingState.Success, pipeline.State);
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Success), Times.Once);
    }

    [TestMethod]
    public async Task HostShutdownCancelsAWaitingJobRightAwayAndKeepsItsUpload()
    {
        var store = new ProcessingJobStore();
        var gate = new TaskCompletionSource();
        var runningStep = BuildBlockingStep("step_1", gate.Task);
        var waitingStep = BuildBlockingStep("step_1", gate.Task);
        using var runningPipeline = QueueJob(store, runningStep);
        using var waitingPipeline = QueueJob(store, waitingStep);
        var waitingJob = store.GetJob(waitingPipeline.JobId)!;

        // One slot, so the second job waits in the queue while the first one runs into the drain window.
        using var runner = CreateRunner(store, maxConcurrentJobs: 1, shutdownDrainTimeout: TimeSpan.FromSeconds(30));
        await runner.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => runningStep.State == StepState.Running, TimeSpan.FromSeconds(10));
        var stopping = runner.StopAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => store.GetJob(waitingJob.Id)!.State == ProcessingState.Cancelled, TimeSpan.FromSeconds(10));
            Assert.IsFalse(stopping.IsCompleted, "The waiting job must end when the drain window begins, not when it ends.");
        }
        finally
        {
            gate.TrySetResult();
            await stopping.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.AreEqual(StepState.Pending, waitingStep.State, "No step of the waiting job was reached.");
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(waitingJob.Id, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.ShutDown, "host shutdown", It.IsAny<CancellationToken>()),
            Times.Once);
        orchestrationServiceMock.Verify(c => c.ReleaseUploadAsync(waitingJob.UploadId), Times.Never);
    }

    [TestMethod]
    public async Task AbortedQueuedJobEndsCancelledAndKeepsItsUpload()
    {
        var store = new ProcessingJobStore();
        var step = BuildEmittingStep("step_1", "Result", "run.log", "content", OutputAction.Download);
        var (lifecycle, job) = await StartQueuedJobAsync(store, step);

        // The heartbeat aborts the job while it waits for a free slot.
        lifecycle.Abort([job.Id], "heartbeat lost");

        using var runner = CreateRunner(store, lifecycle: lifecycle);
        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => store.GetJob(job.Id)?.State != ProcessingState.Running, TimeSpan.FromSeconds(10));
        }
        finally
        {
            await runner.StopAsync(CancellationToken.None);
        }

        Assert.AreEqual(StepState.Pending, step.State, "An aborted job must not start once a slot is free.");
        AssertAbortedAndKeptItsUpload(store, job.Id, "heartbeat lost");
    }

    [TestMethod]
    public async Task AbortedRunningJobEndsCancelledAndKeepsItsUpload()
    {
        var store = new ProcessingJobStore();
        var gate = new TaskCompletionSource();
        var step = BuildBlockingStep("step_1", gate.Task);
        var (lifecycle, job) = await StartQueuedJobAsync(store, step);

        using var runner = CreateRunner(store, lifecycle: lifecycle);
        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => step.State == StepState.Running, TimeSpan.FromSeconds(10));
            lifecycle.Abort([job.Id], "database unreachable");
            await WaitUntilAsync(() => store.GetJob(job.Id)?.State != ProcessingState.Running, TimeSpan.FromSeconds(10));
        }
        finally
        {
            gate.TrySetResult();
            await runner.StopAsync(CancellationToken.None);
        }

        Assert.AreEqual(StepState.Cancelled, step.State, "The abort reaches the step through the token of the run.");
        AssertAbortedAndKeptItsUpload(store, job.Id, "database unreachable");
    }

    [TestMethod]
    [DataRow(false, DisplayName = "process returns")]
    [DataRow(true, DisplayName = "process throws")]
    public async Task AbortedJobKeepsItsUploadWhateverItsProcessDoesThen(bool processThrows)
    {
        var store = new ProcessingJobStore();
        var gate = new TaskCompletionSource();
        var step = BuildStubbornStep("step_1", gate.Task, processThrows);
        var (lifecycle, job) = await StartQueuedJobAsync(store, step);

        using var runner = CreateRunner(store, lifecycle: lifecycle);
        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => step.State == StepState.Running, TimeSpan.FromSeconds(10));

            // The process ignores the abort and ends in its own way once the gate opens, after its step stopped waiting.
            lifecycle.Abort([job.Id], "heartbeat lost");
            gate.SetResult();
            await WaitUntilAsync(() => store.GetJob(job.Id)?.State != ProcessingState.Running, TimeSpan.FromSeconds(10));
        }
        finally
        {
            gate.TrySetResult();
            await runner.StopAsync(CancellationToken.None);
        }

        AssertAbortedAndKeptItsUpload(store, job.Id, "heartbeat lost");
    }

    [TestMethod]
    public async Task AbortDuringAProtocolWriteKeepsTheStepFromRunning()
    {
        var store = new ProcessingJobStore();
        var step = BuildEmittingStep("step_1", "Result", "run.log", "content", OutputAction.Download);
        var (lifecycle, job) = await StartQueuedJobAsync(store, step);

        // The start of the step cannot be written at first, and the abort comes while the write pauses before its
        // next attempt, which would then succeed.
        runRecorderMock
            .Setup(r => r.RecordStepStartedAsync(job.Id, step, 0, It.IsAny<CancellationToken>()))
            .Returns<Guid, IPipelineStep, int, CancellationToken>(async (_, _, _, cancellationToken) =>
            {
                lifecycle.Abort([job.Id], "heartbeat lost");
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            });

        using var runner = CreateRunner(store, lifecycle: lifecycle);
        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => store.GetJob(job.Id)?.State != ProcessingState.Running, TimeSpan.FromSeconds(10));
        }
        finally
        {
            await runner.StopAsync(CancellationToken.None);
        }

        Assert.AreEqual(StepState.Pending, step.State, "The step whose start was being written when the abort came must not run.");
        AssertAbortedAndKeptItsUpload(store, job.Id, "heartbeat lost");
    }

    [TestMethod]
    public async Task DeliveryFilesAreStagedWhenPipelineSucceedsAndDeliveryAllowed()
    {
        var jobId = NewJob();
        var step = BuildEmittingStep("step_1", "payload", "data.xtf", "delivery-content", OutputAction.Delivery);
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Success, pipeline.State);
        Assert.HasCount(1, step.DeliveryFiles);
        Assert.IsTrue(stagingStore.Exists(jobId, "data.xtf"));
        Assert.IsFalse(assetStore.Exists(jobId, "data.xtf"), "The payload stays staged until the delivery is created.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Success), Times.Once);
    }

    [TestMethod]
    public async Task DeliveryFilesAreStagedWhenPipelineWarnsAndDeliveryAllowed()
    {
        var jobId = NewJob();
        var step = BuildWarningDeliveryStep("step_1", "payload", "data.xtf", "delivery-content");
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Warning, pipeline.State);
        Assert.HasCount(1, step.DeliveryFiles);
        Assert.IsTrue(stagingStore.Exists(jobId, "data.xtf"));
        Assert.IsFalse(assetStore.Exists(jobId, "data.xtf"), "The payload stays staged until the delivery is created.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Warning), Times.Once);
    }

    [TestMethod]
    public async Task DeliveryFilesAreNotStagedWhenAFailConditionAbortsThePipeline()
    {
        var jobId = NewJob();
        var step1 = BuildEmittingStep("step_1", "payload", "data.xtf", "delivery-content", OutputAction.Delivery);
        var step2 = BuildFailConditionStep("step_2");
        using var pipeline = BuildPipeline(jobId, step1, step2);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Failed, pipeline.State);
        Assert.IsEmpty(step1.DeliveryFiles, "No delivery files may be staged when the pipeline does not complete successfully.");
        Assert.IsFalse(stagingStore.Exists(jobId, "data.xtf"), "No partial delivery may be staged on failure.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Failed), Times.Once);
    }

    [TestMethod]
    public async Task DeliveryFilesAreNotStagedWhenDeliveryIsRestricted()
    {
        var jobId = NewJob();
        var step = BuildRestrictDeliveryStep("step_1", "payload", "data.xtf", "delivery-content");
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.DeliveryRestriction, pipeline.State);
        Assert.IsEmpty(step.DeliveryFiles, "No delivery files may be staged when a step restricts delivery.");
        Assert.IsFalse(stagingStore.Exists(jobId, "data.xtf"), "No delivery may be staged when delivery is restricted.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.DeliveryRestriction), Times.Once);
    }

    [TestMethod]
    public async Task DeliveryFilesAreNotStagedWhenNobodyMayDeliverTheRun()
    {
        var jobId = NewJob();
        var step = BuildEmittingStep("step_1", "payload", "data.xtf", "delivery-content", OutputAction.Delivery);
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline, mayDeliver: false);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        // The run itself still succeeds: whether it is kept as a delivery depends on who started it, not on the data.
        Assert.AreEqual(ProcessingState.Success, pipeline.State);
        Assert.IsEmpty(step.DeliveryFiles);
        Assert.IsFalse(stagingStore.Exists(jobId, "data.xtf"), "A run nobody may deliver must not be kept as a delivery.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Success), Times.Once);
    }

    [TestMethod]
    public async Task JobTurnsDeliverableOnlyOnceItsDeliveryFilesAreStaged()
    {
        var jobId = NewJob();
        var step = BuildEmittingStep("step_1", "payload", "data.xtf", "delivery-content", OutputAction.Delivery);
        using var pipeline = BuildPipeline(jobId, step);

        var (runner, store) = CreateRunnerWithStore(pipeline);

        // Creating a delivery lets a job through on its state alone, so the job must not turn deliverable before
        // its delivery files are staged, and the unattended creation must not start before that. Recorded
        // here and asserted after the run, because the runner catches whatever these callbacks throw.
        var stagedWhenDeliverable = false;
        var calls = new List<string>();
        var deliveryIntent = new DeliveryIntent(Supplier.ForUser(7), "GRUMPYFALCON", new DeliveryFields(null, null, null));
        store
            .Setup(s => s.GetJob(jobId))
            .Returns(new ProcessingJob(jobId, Guid.NewGuid(), 1, DateTime.UtcNow) { DeliveryIntent = deliveryIntent, MayDeliver = true });
        store
            .Setup(s => s.TryPipelineFinished(jobId, ProcessingState.Success))
            .Callback(() =>
            {
                stagedWhenDeliverable = stagingStore.Exists(jobId, "data.xtf");
                calls.Add(nameof(IProcessingJobStore.TryPipelineFinished));
            })
            .Returns(true);
        creationServiceMock
            .Setup(d => d.CreateAsync(jobId, deliveryIntent.Fields, deliveryIntent.Supplier, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add(nameof(IDeliveryCreationService.CreateAsync)))
            .ReturnsAsync(new DeliveryCreationResult(DeliveryCreationStatus.Created, DeliveryId: 42));

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        CollectionAssert.AreEqual(
            new[] { nameof(IProcessingJobStore.TryPipelineFinished), nameof(IDeliveryCreationService.CreateAsync) },
            calls,
            "The unattended creation must not start before the job is deliverable.");
        Assert.IsTrue(stagedWhenDeliverable, "The job must not turn deliverable while its delivery files are still being staged.");
    }

    [TestMethod]
    public async Task JobFailsWhenItsDeliveryFilesCannotBeStaged()
    {
        var jobId = NewJob();
        using var pipeline = BuildPipeline(jobId, BuildUploadPassthroughStep("passthrough"));

        // The step succeeds, but fetching the upload it passes on fails once the run stages it for delivery,
        // as when the upload storage is unreachable: the pipeline ends as Success with an incomplete staging.
        var (runner, store) = CreateRunnerWithStore(pipeline, uploads: [new UnreachableFile()]);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Success, pipeline.State, "The steps succeeded, only the staging failed.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Failed), Times.Once);
        store.Verify(
            s => s.TryPipelineFinished(It.IsAny<Guid>(), ProcessingState.Success),
            Times.Never,
            "A job whose delivery files could not be staged must never turn deliverable.");
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Failed, RunOutcomeKind.Crashed, It.IsNotNull<string>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "A failure outside the steps must keep its reason on the run.");
    }

    [TestMethod]
    public async Task JobIsCancelledWhenTheTimeoutHitsWhileItsDeliveryFilesAreStaged()
    {
        var jobId = NewJob();
        using var pipeline = BuildPipeline(jobId, BuildUploadPassthroughStep("passthrough"));

        // The step succeeds, but the upload it passes on never becomes ready, so the job timeout hits while the
        // run stages it for delivery: the pipeline ends as Success with an incomplete staging.
        var (runner, store) = CreateRunnerWithStore(pipeline, TimeSpan.FromSeconds(2), uploads: [new NeverReadyFile()]);

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(20));
        await runner.StopAsync(CancellationToken.None);

        Assert.AreEqual(ProcessingState.Success, pipeline.State, "The steps succeeded, only the staging was cut short.");
        store.Verify(s => s.TryPipelineFinished(jobId, ProcessingState.Cancelled), Times.Once);
        store.Verify(
            s => s.TryPipelineFinished(It.IsAny<Guid>(), ProcessingState.Success),
            Times.Never,
            "A job whose staging was cut short by the timeout must never turn deliverable.");
    }

    [TestMethod]
    public async Task RunReadsTheChosenFilesOfEarlierDeliveriesFromTheAssetStore()
    {
        const string content = "previous state";
        var jobId = NewJob();
        var chosen = new PreviousDeliveryAsset(7, DateTime.UtcNow, Guid.NewGuid(), 11, "previous.xtf", "previous.xtf", "0a1b");
        var deleted = chosen with { DeliveryId = 8, DeliveryJobId = Guid.NewGuid(), AssetId = 12 };
        await using (var file = assetStore.CreateFile(chosen.DeliveryJobId, chosen.StoredFileName))
            await file.WriteAsync(Encoding.UTF8.GetBytes(content));

        IReadOnlyDictionary<string, StartInputAnswer>? answers = null;
        var pipeline = BuildStubPipeline(jobId);
        pipeline
            .Setup(p => p.Run(It.IsAny<IReadOnlyList<IPipelineFile>>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswer>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<IPipelineFile> _, IReadOnlyDictionary<string, StartInputAnswer> given, CancellationToken _) => answers = given)
            .ReturnsAsync(new PipelineContext { Upload = Array.Empty<IPipelineFile>(), StepResults = new Dictionary<string, StepResult>() });
        var (runner, store) = CreateRunnerWithStore(pipeline.Object, startInputs: new Dictionary<string, PreviousDeliveryAsset> { ["previous_state"] = chosen, ["older_state"] = deleted });
        store.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Failed));

        try
        {
            await runner.StartAsync(CancellationToken.None);
            await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
            await runner.StopAsync(CancellationToken.None);

            Assert.IsNotNull(answers);
            var answer = (StartInputFileAnswer)answers["previous_state"];
            Assert.AreEqual((chosen.FileName, (long?)content.Length, chosen.Sha256), (answer.FileName, answer.Size, answer.Sha256));
            using (var reader = new StreamReader(await answer.OpenReadAsync(CancellationToken.None)))
                Assert.AreEqual(content, await reader.ReadToEndAsync());

            // Deleted with its delivery after the start: only the step that reads it fails.
            var deletedAnswer = (StartInputFileAnswer)answers["older_state"];
            Assert.IsNull(deletedAnswer.Size);
            var exception = await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => deletedAnswer.OpenReadAsync(CancellationToken.None));
            Assert.AreEqual("The file <previous.xtf> of delivery <8>, chosen at the start, no longer exists.", exception.Message);
        }
        finally
        {
            assetStore.DeleteJob(chosen.DeliveryJobId);
        }
    }

    [TestMethod]
    public async Task PipelineDisposeFailureDoesNotAbortTheRunner()
    {
        var jobId = NewJob();
        var pipeline = BuildStubPipeline(jobId);
        pipeline.Setup(p => p.Dispose()).Throws(new IOException("The directory is not empty."));

        var (runner, store) = CreateRunnerWithStore(pipeline.Object);
        store.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Failed));

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        // A faulted ExecuteTask is what tears down the Parallel.ForEachAsync loop and, by default,
        // the host: the queue would stop draining for every other job as well.
        Assert.IsTrue(runner.ExecuteTask.IsCompletedSuccessfully, "A failing pipeline disposal must not fault the runner loop.");
        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task ReleasingTheUploadFailingDoesNotAbortTheRunner()
    {
        var jobId = NewJob();
        var uploadId = Guid.NewGuid();
        var pipeline = BuildStubPipeline(jobId);

        var (runner, store) = CreateRunnerWithStore(pipeline.Object);
        store.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, uploadId, ProcessingState.Failed));

        // Releasing the upload reaches the upload store over the network, so it fails for reasons that have
        // nothing to do with the job: an expired token, a timeout, a storage that is briefly unreachable.
        orchestrationServiceMock
            .Setup(c => c.ReleaseUploadAsync(uploadId))
            .ThrowsAsync(new InvalidOperationException("Storage unavailable."));

        await runner.StartAsync(CancellationToken.None);
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await runner.StopAsync(CancellationToken.None);

        Assert.IsTrue(runner.ExecuteTask.IsCompletedSuccessfully, "A failing upload release must not fault the runner loop.");
        orchestrationServiceMock.Verify(c => c.ReleaseUploadAsync(uploadId), Times.Once);
    }

    [TestMethod]
    public async Task RunnerRunsNoMoreJobsAtOnceThanMaxConcurrentJobs()
    {
        var store = new ProcessingJobStore();
        var gates = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource()).ToList();
        var pipelines = new List<Geopilot.Pipeline.Pipeline>();

        foreach (var gate in gates)
        {
            var job = store.CreateJob(Guid.NewGuid(), mayDeliver: true);
            createdJobIds.Add(job.Id);
            var pipeline = BuildPipeline(job.Id, BuildBlockingStep("step_1", gate.Task));
            pipelines.Add(pipeline);
            store.AttachPipeline(job.Id, pipeline, 1);
            store.EnqueueForProcessing(job.Id, Array.Empty<IPipelineFile>());
        }

        using var runner = CreateRunner(store, maxConcurrentJobs: 2);
        await runner.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => pipelines[0].State == ProcessingState.Running && pipelines[1].State == ProcessingState.Running, TimeSpan.FromSeconds(10));
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            Assert.AreEqual(ProcessingState.Pending, pipelines[2].State, "The third job must wait while both slots are taken.");

            gates[0].SetResult();
            await WaitUntilAsync(() => pipelines[2].State == ProcessingState.Running, TimeSpan.FromSeconds(10));
        }
        finally
        {
            gates.ForEach(gate => gate.TrySetResult());
            await runner.StopAsync(CancellationToken.None);
            pipelines.ForEach(pipeline => pipeline.Dispose());
        }
    }

    /// <summary>
    /// A stand-in pipeline whose run completes without steps in a state that is not deliverable, so the
    /// runner reaches its cleanup with the upload still to release.
    /// </summary>
    private static Mock<IPipeline> BuildStubPipeline(Guid jobId)
    {
        var pipeline = new Mock<IPipeline>();
        pipeline.SetupGet(p => p.Id).Returns("stub_pipeline");
        pipeline.SetupGet(p => p.JobId).Returns(jobId);
        pipeline.SetupGet(p => p.Steps).Returns(new List<IPipelineStep>());
        pipeline.SetupGet(p => p.State).Returns(ProcessingState.Failed);
        pipeline
            .Setup(p => p.Run(It.IsAny<IReadOnlyList<IPipelineFile>>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswer>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PipelineContext
            {
                Upload = Array.Empty<IPipelineFile>(),
                StepResults = new Dictionary<string, StepResult>(),
            });

        return pipeline;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Condition was not met within the timeout.");
            await Task.Delay(20);
        }
    }

    private static PipelineContext ContextWith(PipelineStep step, StepResult stepResult) =>
        new PipelineContext
        {
            Upload = Array.Empty<IPipelineFile>(),
            StepResults = new Dictionary<string, StepResult> { { step.Id, stepResult } },
        };

    private Guid NewJob()
    {
        var jobId = Guid.NewGuid();
        createdJobIds.Add(jobId);
        return jobId;
    }

    /// <summary>
    /// Creates a job whose pipeline runs the step and queues it for its run, as a passed preflight does.
    /// </summary>
    private Geopilot.Pipeline.Pipeline QueueJob(ProcessingJobStore store, PipelineStep step)
    {
        var job = store.CreateJob(Guid.NewGuid(), mayDeliver: true);
        createdJobIds.Add(job.Id);
        var pipeline = BuildPipeline(job.Id, step);
        store.AttachPipeline(job.Id, pipeline, 1);
        store.EnqueueForProcessing(job.Id, Array.Empty<IPipelineFile>());
        return pipeline;
    }

    private ProcessingRunner CreateRunner(IProcessingJobStore jobStore, TimeSpan? jobTimeout = null, int maxConcurrentJobs = 2, TimeSpan shutdownDrainTimeout = default, JobLifecycle? lifecycle = null)
    {
        var options = Options.Create(new ProcessingOptions
        {
            JobTimeout = jobTimeout ?? TimeSpan.FromMinutes(5),
            MaxConcurrentJobs = maxConcurrentJobs,
            ShutdownDrainTimeout = shutdownDrainTimeout,
        });

        lifecycle ??= CreateLifecycle(jobStore, options, Mock.Of<IPipelineFactory>());
        return new ProcessingRunner(Mock.Of<ILogger<ProcessingRunner>>(), jobStore, lifecycle, scopeFactory, options);
    }

    /// <summary>
    /// The real lifecycle, not a mock: it resolves the recorder, the orchestration and the creation service from the
    /// same scope factory, so the runner's tests still see every consequence of a run.
    /// </summary>
    private JobLifecycle CreateLifecycle(IProcessingJobStore jobStore, IOptions<ProcessingOptions> options, IPipelineFactory pipelineFactory)
        => new(Mock.Of<ILogger<JobLifecycle>>(), jobStore, pipelineFactory, Channel.CreateUnbounded<PreflightRequest>().Writer, scopeFactory, options, Options.Create(new RefMappingOptions()));

    /// <summary>
    /// Starts a job with a pipeline of the single <paramref name="step"/> through a lifecycle, which holds the job from
    /// then on as after a real start, and lets its preflight pass, so the job waits in the processing queue of
    /// <paramref name="store"/> for a free slot.
    /// </summary>
    private async Task<(JobLifecycle Lifecycle, ProcessingJob Job)> StartQueuedJobAsync(ProcessingJobStore store, PipelineStep step)
    {
        var pipelineFactory = new Mock<IPipelineFactory>();
        pipelineFactory.SetupGet(f => f.Pipelines).Returns([new PipelineConfig { Id = "test_pipeline", DisplayName = TestHelpers.Localized("test_pipeline"), Steps = [] }]);
        pipelineFactory
            .Setup(f => f.CreatePipeline("test_pipeline", It.IsAny<Guid>()))
            .Returns((string _, Guid jobId) => BuildPipeline(jobId, step));

        var lifecycle = CreateLifecycle(store, Options.Create(new ProcessingOptions { JobTimeout = TimeSpan.FromMinutes(5) }), pipelineFactory.Object);
        context ??= AssemblyInitialize.DbFixture.GetTestContext();
        var upload = new UploadInfo(Guid.NewGuid(), ImmutableList<UploadedFileInfo>.Empty, DateTime.UtcNow);
        var job = await lifecycle.StartAsync(upload, new Mandate { Id = 1 }, "test_pipeline", supplier: null, mayDeliver: true, deliveryFields: null, new Dictionary<string, StartInputAnswerRequest>());
        createdJobIds.Add(job.Id);

        await lifecycle.PreflightPassedAsync(job.Id, new ScanResult(true), []);
        return (lifecycle, job);
    }

    /// <summary>
    /// An aborted job ends like after a timeout, cancelled with the reason of the abort, and keeps its upload: another
    /// instance may already process the same upload again.
    /// </summary>
    private void AssertAbortedAndKeptItsUpload(ProcessingJobStore store, Guid jobId, string reason)
    {
        Assert.AreEqual(ProcessingState.Cancelled, store.GetJob(jobId)?.State);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.Interrupted, reason, It.IsAny<CancellationToken>()),
            Times.Once);
        orchestrationServiceMock.Verify(c => c.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
    }

    /// <summary>
    /// Like <see cref="CreateRunnerWithStore"/>, but the queue stays open, so the runner only ends when it is
    /// stopped, which is how a host shutdown reaches it.
    /// </summary>
    private (ProcessingRunner Runner, Mock<IProcessingJobStore> Store) CreateRunnerAwaitingShutdown(IPipeline pipeline, TimeSpan shutdownDrainTimeout = default)
    {
        var channel = Channel.CreateUnbounded<ProcessingWorkItem>();
        channel.Writer.TryWrite(new ProcessingWorkItem(pipeline, Array.Empty<IPipelineFile>(), MayDeliver: true, new Dictionary<string, PreviousDeliveryAsset>()));

        var store = new Mock<IProcessingJobStore>();
        store.SetupGet(s => s.ProcessingQueue).Returns(channel.Reader);
        store.Setup(s => s.TryPipelineFinished(It.IsAny<Guid>(), It.IsAny<ProcessingState>())).Returns(true);

        return (CreateRunner(store.Object, shutdownDrainTimeout: shutdownDrainTimeout), store);
    }

    private static ProcessingJob FinishedJob(Guid jobId, Guid uploadId, ProcessingState state)
        => new ProcessingJob(jobId, uploadId, 1, DateTime.UtcNow) { State = state, FinishedAt = DateTime.UtcNow };

    private (ProcessingRunner Runner, Mock<IProcessingJobStore> Store) CreateRunnerWithStore(IPipeline pipeline, TimeSpan? jobTimeout = null, IReadOnlyList<IPipelineFile>? uploads = null, bool mayDeliver = true, IReadOnlyDictionary<string, PreviousDeliveryAsset>? startInputs = null)
    {
        var channel = Channel.CreateUnbounded<ProcessingWorkItem>();
        channel.Writer.TryWrite(new ProcessingWorkItem(pipeline, uploads ?? Array.Empty<IPipelineFile>(), mayDeliver, startInputs ?? new Dictionary<string, PreviousDeliveryAsset>()));
        channel.Writer.Complete();

        var store = new Mock<IProcessingJobStore>();
        store.SetupGet(s => s.ProcessingQueue).Returns(channel.Reader);

        // Without this the mock answers false, which is the "job unknown or already ended" case and
        // would send every test down the lifecycle's warning branch instead of its normal one.
        store.Setup(s => s.TryPipelineFinished(It.IsAny<Guid>(), It.IsAny<ProcessingState>())).Returns(true);

        return (CreateRunner(store.Object, jobTimeout), store);
    }

    private string WriteTempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"geopilot-test-{Guid.NewGuid()}.tmp");
        File.WriteAllText(path, content);
        tempFiles.Add(path);
        return path;
    }

    // The tagging (which action applies) now lives on the step's OutputActions; the step result carries
    // only the raw process result. Both agree on the property name "Output": the step tags it, the result
    // exposes it under that name, and the runner resolves the data via StepResult.ExtractProperty.
    private StepResult FileStepResult(string originalFileName, string content) =>
        new StepResult { Result = new SingleOutputResult { Output = new PipelineFile(WriteTempFile(content), originalFileName) } };

    private static StepResult ObjectStepResult(object data) =>
        new StepResult { Result = new SingleOutputResult { Output = data } };

    private PipelineStep BuildBareStep(string id, params OutputAction[] actions) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions(actions.Length == 0
                ? []
                : [new OutputActionConfig { Property = "Output", Actions = new HashSet<OutputAction>(actions) }])
            .Process(new object())
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildEmittingStep(string id, string outputKey, string originalFileName, string content, params OutputAction[] actions) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([new OutputActionConfig { Property = "Result", Actions = new HashSet<OutputAction>(actions) }])
            .Process(new FileEmittingProcess(WriteTempFile(content), originalFileName))
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildUploadPassthroughStep(string id) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .PipelineDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .Inputs(new Dictionary<string, InputValue> { ["files"] = new InputValue.UploadReference() })
            .OutputActions([new OutputActionConfig { Property = "Result", Actions = new HashSet<OutputAction>(new[] { OutputAction.Delivery }) }])
            .Process(new PassthroughProcess())
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildBlockingStep(string id, Task gate) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([])
            .Process(new BlockingProcess(gate))
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildStubbornStep(string id, Task gate, bool fails) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([])
            .Process(new StubbornProcess(gate, fails))
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildThrowingStep(string id) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([])
            .Process(new ThrowingProcess())
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildFailConditionStep(string id) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([])
            .StepConditions(new PipelineStepConditionsConfig
            {
                Pre = new PipelineStepPreConditionConfig
                {
                    FailConditions = new List<ConditionConfig> { new ConditionConfig { Expression = "1 == 1" } },
                },
            })
            .Process(new object())
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildWarningDeliveryStep(string id, string outputKey, string originalFileName, string content) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([new OutputActionConfig { Property = "Result", Actions = new HashSet<OutputAction>(new[] { OutputAction.Delivery }) }])
            .StepConditions(new PipelineStepConditionsConfig
            {
                Post = new PipelineStepPostConditionConfig
                {
                    WarnConditions = new List<ConditionConfig> { new ConditionConfig { Expression = "1 == 1" } },
                },
            })
            .Process(new FileEmittingProcess(WriteTempFile(content), originalFileName))
            .Logger(pipelineLogger)
            .Build();

    private PipelineStep BuildRestrictDeliveryStep(string id, string outputKey, string originalFileName, string content) =>
        PipelineStep
            .Builder()
            .Id(id)
            .DisplayName(LocalizedText.Empty)
            .Inputs(new Dictionary<string, InputValue>())
            .OutputActions([new OutputActionConfig { Property = "Result", Actions = new HashSet<OutputAction>(new[] { OutputAction.Delivery }) }])
            .StepConditions(new PipelineStepConditionsConfig
            {
                Post = new PipelineStepPostConditionConfig
                {
                    RestrictDeliveryConditions = new List<ConditionConfig> { new ConditionConfig { Expression = "1 == 1" } },
                },
            })
            .Process(new FileEmittingProcess(WriteTempFile(content), originalFileName))
            .Logger(pipelineLogger)
            .Build();

    private Geopilot.Pipeline.Pipeline BuildPipeline(Guid jobId, params PipelineStep[] steps) =>
        Geopilot.Pipeline.Pipeline
            .Builder()
            .Id("test_pipeline")
            .DisplayName(LocalizedText.Empty)
            .Steps(steps.Cast<IPipelineStep>().ToList())
            .Logger(pipelineLogger)
            .PipelineDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))
            .JobId(jobId)
            .Build();
}
