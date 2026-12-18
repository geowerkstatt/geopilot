using Geopilot.Api.Contracts;
using Geopilot.Api.Enums;
using Geopilot.Api.Exceptions;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Config;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using System.Collections.Immutable;
using System.Threading.Channels;

namespace Geopilot.Api.Test.Services;

[TestClass]
public class PreflightBackgroundServiceTest
{
    private Mock<IProcessingJobStore> jobStoreMock;
    private Mock<IUploadOrchestrationService> orchestrationServiceMock;
    private Mock<IRecorder> runRecorderMock;
    private Mock<ILogger<PreflightBackgroundService>> loggerMock;
    private Channel<PreflightRequest> channel;
    private Mock<IPipelineFactory> pipelineFactoryMock;
    private JobLifecycle lifecycle;
    private PreflightBackgroundService service;
    private Context? context;

    [TestInitialize]
    public void Initialize()
    {
        jobStoreMock = new Mock<IProcessingJobStore>(MockBehavior.Strict);
        orchestrationServiceMock = new Mock<IUploadOrchestrationService>(MockBehavior.Strict);

        // Like a healthy database: every run is still alive when its preflight ends.
        runRecorderMock = new Mock<IRecorder>();
        runRecorderMock.Setup(r => r.RecordHeartbeatAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        loggerMock = new Mock<ILogger<PreflightBackgroundService>>();
        pipelineFactoryMock = new Mock<IPipelineFactory>();

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(sp => sp.GetService(typeof(IProcessingJobStore))).Returns(jobStoreMock.Object);
        serviceProviderMock.Setup(sp => sp.GetService(typeof(IUploadOrchestrationService))).Returns(orchestrationServiceMock.Object);
        serviceProviderMock.Setup(sp => sp.GetService(typeof(IRecorder))).Returns(runRecorderMock.Object);

        // Only a start needs the database, where it locks its upload and looks for a living run of it.
        var uploadStoreMock = new Mock<IUploadStore>();
        uploadStoreMock.Setup(s => s.LockUploadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        serviceProviderMock.Setup(sp => sp.GetService(typeof(IUploadStore))).Returns(uploadStoreMock.Object);
        serviceProviderMock.Setup(sp => sp.GetService(typeof(Context))).Returns(() => context);

        var scopeMock = new Mock<IServiceScope>();
        scopeMock.SetupGet(s => s.ServiceProvider).Returns(serviceProviderMock.Object);

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);

        // The real lifecycle, not a mock: it resolves the recorder and the orchestration from the same scope
        // factory, so these tests still see every consequence of a preflight.
        channel = Channel.CreateUnbounded<PreflightRequest>();
        lifecycle = new JobLifecycle(Mock.Of<ILogger<JobLifecycle>>(), jobStoreMock.Object, pipelineFactoryMock.Object, channel.Writer, scopeFactoryMock.Object, Options.Create(new ProcessingOptions { JobTimeout = TimeSpan.FromMinutes(5) }), Options.Create(new RefMappingOptions()));

        service = new PreflightBackgroundService(channel.Reader, scopeFactoryMock.Object, loggerMock.Object, lifecycle);
    }

    [TestCleanup]
    public void Cleanup() => context?.Dispose();

    [TestMethod]
    public async Task ProcessRequestAsyncHappyPath()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pendingJob = CreatePendingJob(jobId, uploadId, new Mock<IPipeline>(MockBehavior.Strict).Object);

        var registeredFiles = new List<IPipelineFile> { PipelineFileNamed("test.xtf") };
        var scanResult = new ScanResult(true, Hashes: new Dictionary<string, string> { ["uploads/key"] = "abc123" });

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>())).ReturnsAsync(scanResult);
        orchestrationServiceMock.Setup(x => x.RegisterJobFilesAsync(uploadId, jobId, It.IsAny<CancellationToken>())).ReturnsAsync(registeredFiles);
        jobStoreMock
            .Setup(x => x.EnqueueForProcessing(jobId, registeredFiles))
            .Returns(pendingJob with { State = ProcessingState.Running });

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        // The preflight runs the checks and hands the registered files on; what follows is JobLifecycleTest's.
        orchestrationServiceMock.Verify(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>()), Times.Once);
        orchestrationServiceMock.Verify(x => x.RegisterJobFilesAsync(uploadId, jobId, It.IsAny<CancellationToken>()), Times.Once);
        jobStoreMock.Verify(x => x.EnqueueForProcessing(jobId, registeredFiles), Times.Once);
    }

    [TestMethod]
    public async Task HostShutdownCancelsTheJobWhoseScanItInterruptsAndKeepsItsUpload()
    {
        var (request, pipeline) = QueuePendingJob();
        var scanStarted = new TaskCompletionSource();

        // The scan only ends when the shutdown cancels it, like a scan over several gigabytes would.
        orchestrationServiceMock
            .Setup(x => x.RunPreflightChecksAsync(request.UploadId, It.IsAny<CancellationToken>()))
            .Returns<Guid, CancellationToken>(async (_, cancellationToken) =>
            {
                scanStarted.SetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return new ScanResult(true);
            });

        await service.StartAsync(CancellationToken.None);
        await scanStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await service.StopAsync(CancellationToken.None);

        AssertEndedByShutdown(request.JobId);
        pipeline.Verify(p => p.Dispose(), Times.Once);
        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never);
        orchestrationServiceMock.Verify(x => x.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never, "The shutdown says nothing about the data, so the upload stays for another start.");
    }

    [TestMethod]
    public async Task HostShutdownCancelsTheJobsQueuedBehindARunningScan()
    {
        var (scanned, _) = QueuePendingJob();
        var (readAfterShutdown, _) = QueuePendingJob();
        var (stillQueued, _) = QueuePendingJob();
        var scanStarted = new TaskCompletionSource();
        var scanGate = new TaskCompletionSource();
        var registeredFiles = new List<IPipelineFile>();

        // A scan that does not notice the shutdown and passes after it began. The service then still reads the next
        // request from its queue, while the last one stays there.
        orchestrationServiceMock
            .Setup(x => x.RunPreflightChecksAsync(scanned.UploadId, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                scanStarted.SetResult();
                await scanGate.Task;
                return new ScanResult(true);
            });
        orchestrationServiceMock.Setup(x => x.RegisterJobFilesAsync(scanned.UploadId, scanned.JobId, It.IsAny<CancellationToken>())).ReturnsAsync(registeredFiles);
        jobStoreMock.Setup(x => x.EnqueueForProcessing(scanned.JobId, registeredFiles)).Returns(CreatePendingJob(scanned.JobId, scanned.UploadId, new Mock<IPipeline>().Object) with { State = ProcessingState.Running });

        await service.StartAsync(CancellationToken.None);
        await scanStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stopping = service.StopAsync(CancellationToken.None);
        scanGate.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(10));

        AssertEndedByShutdown(readAfterShutdown.JobId);
        AssertEndedByShutdown(stillQueued.JobId);
        jobStoreMock.Verify(x => x.EnqueueForProcessing(scanned.JobId, registeredFiles), Times.Once);
        jobStoreMock.Verify(x => x.TryPipelineFinished(scanned.JobId, It.IsAny<ProcessingState>()), Times.Never, "A job queued for its run is the runner's to end.");
        orchestrationServiceMock.Verify(x => x.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task ProcessRequestAsyncRecordsScanOutcomeOfDetectedThreat()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pipeline = new Mock<IPipeline>();
        var pendingJob = CreatePendingJob(jobId, uploadId, pipeline.Object);
        var scanResult = new ScanResult(false, "eicar.xtf: Win.Test.EICAR_HDB-1");

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UploadPreflightException(PreflightFailureReason.ThreatDetected, "The uploaded files could not be processed.", scanResult));
        orchestrationServiceMock.Setup(x => x.ReleaseUploadAsync(uploadId)).Returns(Task.CompletedTask);
        jobStoreMock.Setup(x => x.TryMarkAsFailed(jobId)).Returns(true);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        runRecorderMock.Verify(r => r.RecordScanOutcomeAsync(jobId, scanResult), Times.Once, "the rejected upload is the forensically relevant case.");
        runRecorderMock.Verify(
            r => r.RecordPreflightFailedAsync(jobId, It.Is<string>(reason => reason.Contains(nameof(PreflightFailureReason.ThreatDetected)))),
            Times.Once);
    }

    [TestMethod]
    public async Task ProcessRequestAsyncReportsTheReasonOfAPreflightException()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pendingJob = CreatePendingJob(jobId, uploadId, new Mock<IPipeline>().Object);

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UploadPreflightException(PreflightFailureReason.IncompleteUpload, "File missing."));
        orchestrationServiceMock.Setup(x => x.ReleaseUploadAsync(uploadId)).Returns(Task.CompletedTask);
        jobStoreMock.Setup(x => x.TryMarkAsFailed(jobId)).Returns(true);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(jobId, "IncompleteUpload: File missing."), Times.Once);
    }

    [TestMethod]
    public async Task ProcessRequestAsyncReportsTheMessageOfAnUnexpectedException()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pendingJob = CreatePendingJob(jobId, uploadId, new Mock<IPipeline>().Object);

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Network timeout"));
        orchestrationServiceMock.Setup(x => x.ReleaseUploadAsync(uploadId)).Returns(Task.CompletedTask);
        jobStoreMock.Setup(x => x.TryMarkAsFailed(jobId)).Returns(true);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(jobId, "Network timeout"), Times.Once);
    }

    [TestMethod]
    public async Task ProcessRequestAsyncKeepsThePassedScanWhenRegisteringTheFilesFails()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pendingJob = CreatePendingJob(jobId, uploadId, new Mock<IPipeline>().Object);
        var scanResult = new ScanResult(true, Hashes: new Dictionary<string, string> { ["uploads/key"] = "abc123" });

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>())).ReturnsAsync(scanResult);
        orchestrationServiceMock.Setup(x => x.RegisterJobFilesAsync(uploadId, jobId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Upload <{uploadId}> has no files to register."));
        orchestrationServiceMock.Setup(x => x.ReleaseUploadAsync(uploadId)).Returns(Task.CompletedTask);
        jobStoreMock.Setup(x => x.TryMarkAsFailed(jobId)).Returns(true);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        // The scan passed before registering failed, so its outcome and hashes still belong in the protocol.
        runRecorderMock.Verify(r => r.RecordScanOutcomeAsync(jobId, scanResult), Times.Once);
        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(jobId, $"Upload <{uploadId}> has no files to register."), Times.Once);
        jobStoreMock.Verify(x => x.EnqueueForProcessing(It.IsAny<Guid>(), It.IsAny<IReadOnlyList<IPipelineFile>>()), Times.Never);
    }

    [TestMethod]
    public async Task UnrecordablePreflightKeepsTheUpload()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pipeline = new Mock<IPipeline>();
        var pendingJob = CreatePendingJob(jobId, uploadId, pipeline.Object);
        var scanResult = new ScanResult(true);
        var unavailable = new RecordingUnavailableException("that the preflight passed", new TimeoutException());

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>())).ReturnsAsync(scanResult);
        orchestrationServiceMock.Setup(x => x.RegisterJobFilesAsync(uploadId, jobId, It.IsAny<CancellationToken>())).ReturnsAsync(new List<IPipelineFile>());
        orchestrationServiceMock.Setup(x => x.ReleaseUploadAsync(uploadId)).Returns(Task.CompletedTask);
        runRecorderMock.Setup(r => r.RecordPreflightPassedAsync(jobId, scanResult, It.IsAny<CancellationToken>())).ThrowsAsync(unavailable);
        jobStoreMock.Setup(x => x.TryMarkAsCancelled(jobId)).Returns(true);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        // The database interrupted the preflight, not the data: the job ends like after a timeout and keeps its upload.
        jobStoreMock.Verify(x => x.TryMarkAsCancelled(jobId), Times.Once);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.Interrupted, unavailable.Message, It.IsAny<CancellationToken>()),
            Times.Once);
        pipeline.Verify(p => p.Dispose(), Times.Once);
        orchestrationServiceMock.Verify(x => x.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never, "The preflight did not fail.");
    }

    [TestMethod]
    [DataRow(false, DisplayName = "While checking the upload")]
    [DataRow(true, DisplayName = "While registering its files")]
    public async Task DatabaseFailureWhileReadingTheUploadKeepsIt(bool whileRegistering)
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pipeline = new Mock<IPipeline>();
        var pendingJob = CreatePendingJob(jobId, uploadId, pipeline.Object);

        // A lost connection as EF reports it: the execution strategy of the provider wraps the transient failure.
        var lostConnection = new InvalidOperationException(
            "An exception has been raised that is likely due to a transient failure.",
            new NpgsqlException("The connection to the database was lost.", new TimeoutException()));

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>()))
            .Returns(whileRegistering ? Task.FromResult(new ScanResult(true)) : Task.FromException<ScanResult>(lostConnection));
        orchestrationServiceMock.Setup(x => x.RegisterJobFilesAsync(uploadId, jobId, It.IsAny<CancellationToken>())).ThrowsAsync(lostConnection);
        orchestrationServiceMock.Setup(x => x.ReleaseUploadAsync(uploadId)).Returns(Task.CompletedTask);
        jobStoreMock.Setup(x => x.TryMarkAsCancelled(jobId)).Returns(true);
        jobStoreMock.Setup(x => x.TryMarkAsFailed(jobId)).Returns(true);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        // The database interrupted the preflight, not the upload: the job ends like after a timeout and keeps its upload.
        jobStoreMock.Verify(x => x.TryMarkAsCancelled(jobId), Times.Once);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.Interrupted, PreflightBackgroundService.UploadUnreadable, It.IsAny<CancellationToken>()),
            Times.Once);
        pipeline.Verify(p => p.Dispose(), Times.Once);
        orchestrationServiceMock.Verify(x => x.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
        jobStoreMock.Verify(x => x.TryMarkAsFailed(It.IsAny<Guid>()), Times.Never, "The preflight did not fail.");
        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never, "The preflight did not fail.");
    }

    [TestMethod]
    public async Task TimeoutOutsideTheDatabaseFailsThePreflight()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var pendingJob = CreatePendingJob(jobId, uploadId, new Mock<IPipeline>().Object);

        // The scan or the upload storage timed out: nothing in the failure comes from the database.
        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);
        orchestrationServiceMock.Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("The scan timed out."));
        orchestrationServiceMock.Setup(x => x.ReleaseUploadAsync(uploadId)).Returns(Task.CompletedTask);
        jobStoreMock.Setup(x => x.TryMarkAsFailed(jobId)).Returns(true);
        jobStoreMock.Setup(x => x.TryMarkAsCancelled(jobId)).Returns(true);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        jobStoreMock.Verify(x => x.TryMarkAsFailed(jobId), Times.Once);
        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(jobId, "The scan timed out."), Times.Once);
        orchestrationServiceMock.Verify(x => x.ReleaseUploadAsync(uploadId), Times.Once);
        jobStoreMock.Verify(x => x.TryMarkAsCancelled(It.IsAny<Guid>()), Times.Never, "The database did not interrupt the preflight.");
    }

    [TestMethod]
    public async Task AbortedQueuedJobEndsCancelledAndKeepsItsUpload()
    {
        var uploadId = Guid.NewGuid();
        var pipeline = new Mock<IPipeline>();
        var jobId = await StartHeldJobAsync(uploadId, pipeline.Object);
        jobStoreMock.Setup(x => x.TryMarkAsCancelled(jobId)).Returns(true);

        // The heartbeat aborts the job while it still waits in the preflight queue.
        lifecycle.Abort([jobId], "heartbeat lost");
        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        orchestrationServiceMock.Verify(x => x.RunPreflightChecksAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never, "An aborted job is not checked any more.");
        AssertAbortedAndKeptItsUpload(jobId, pipeline, "heartbeat lost");
    }

    [TestMethod]
    public async Task AbortStopsTheRunningPreflightAndKeepsTheUpload()
    {
        var uploadId = Guid.NewGuid();
        var pipeline = new Mock<IPipeline>();
        var jobId = await StartHeldJobAsync(uploadId, pipeline.Object);
        jobStoreMock.Setup(x => x.TryMarkAsCancelled(jobId)).Returns(true);

        // The scan only ends when its token is cancelled; the abort comes while it runs.
        orchestrationServiceMock
            .Setup(x => x.RunPreflightChecksAsync(uploadId, It.IsAny<CancellationToken>()))
            .Returns<Guid, CancellationToken>(async (_, cancellationToken) =>
            {
                lifecycle.Abort([jobId], "database unreachable");
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return new ScanResult(true);
            });

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId)).WaitAsync(TimeSpan.FromSeconds(10));

        AssertAbortedAndKeptItsUpload(jobId, pipeline, "database unreachable");
    }

    [TestMethod]
    public async Task ProcessRequestAsyncSkipsJobNoLongerPending()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var alreadyProcessingJob = CreatePendingJob(jobId, uploadId, new Mock<IPipeline>().Object) with
        {
            State = ProcessingState.Running,
        };

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(alreadyProcessingJob);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        orchestrationServiceMock.Verify(x => x.RunPreflightChecksAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ProcessRequestAsyncSkipsMissingJob()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();

        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns((ProcessingJob?)null);

        await service.ProcessRequestAsync(new PreflightRequest(jobId, uploadId));

        orchestrationServiceMock.Verify(x => x.RunPreflightChecksAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static ProcessingJob CreatePendingJob(Guid jobId, Guid uploadId, IPipeline pipeline)
        => new ProcessingJob(jobId, uploadId, 1, DateTime.Now) { Pipeline = pipeline };

    /// <summary>
    /// Queues the preflight request of a pending job with its pipeline attached, as <see cref="JobLifecycle.StartAsync"/>
    /// leaves it, and lets the store cancel the job.
    /// </summary>
    private (PreflightRequest Request, Mock<IPipeline> Pipeline) QueuePendingJob()
    {
        var request = new PreflightRequest(Guid.NewGuid(), Guid.NewGuid());
        var pipeline = new Mock<IPipeline>();
        pipeline.SetupGet(p => p.JobId).Returns(request.JobId);
        pipeline.SetupGet(p => p.Steps).Returns(new List<IPipelineStep>());

        jobStoreMock.Setup(x => x.GetJob(request.JobId)).Returns(CreatePendingJob(request.JobId, request.UploadId, pipeline.Object));
        jobStoreMock.Setup(x => x.TryPipelineFinished(request.JobId, ProcessingState.Cancelled)).Returns(true);
        channel.Writer.TryWrite(request);

        return (request, pipeline);
    }

    /// <summary>
    /// Asserts that the job ended the way a host shutdown ends a run: cancelled, also in the execution protocol.
    /// </summary>
    private void AssertEndedByShutdown(Guid jobId)
    {
        jobStoreMock.Verify(x => x.TryPipelineFinished(jobId, ProcessingState.Cancelled), Times.Once);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.ShutDown, "host shutdown", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Starts a pending job through the lifecycle, which holds it from then on as after a real start.
    /// </summary>
    private async Task<Guid> StartHeldJobAsync(Guid uploadId, IPipeline pipeline)
    {
        var jobId = Guid.NewGuid();
        var pendingJob = CreatePendingJob(jobId, uploadId, pipeline);
        jobStoreMock.Setup(x => x.CreateJob(uploadId, true, null, It.IsAny<IReadOnlyDictionary<string, PreviousDeliveryAsset>>())).Returns(pendingJob with { Pipeline = null });
        pipelineFactoryMock.SetupGet(f => f.Pipelines).Returns([new PipelineConfig { Id = "pipe_a", DisplayName = TestHelpers.Localized("pipe_a"), Steps = [] }]);
        pipelineFactoryMock.Setup(f => f.CreatePipeline("pipe_a", jobId)).Returns(pipeline);
        jobStoreMock.Setup(x => x.AttachPipeline(jobId, pipeline, 1)).Returns(pendingJob);
        jobStoreMock.Setup(x => x.GetJob(jobId)).Returns(pendingJob);

        context ??= AssemblyInitialize.DbFixture.GetTestContext();
        var upload = new UploadInfo(uploadId, ImmutableList<UploadedFileInfo>.Empty, DateTime.UtcNow);
        await lifecycle.StartAsync(upload, new Mandate { Id = 1 }, "pipe_a", supplier: null, mayDeliver: true, deliveryFields: null, new Dictionary<string, StartInputAnswerRequest>());
        return jobId;
    }

    /// <summary>
    /// An aborted preflight ends like an interrupted one: the job is cancelled with the reason of the abort and keeps its
    /// upload, because another instance may already process the same upload again.
    /// </summary>
    private void AssertAbortedAndKeptItsUpload(Guid jobId, Mock<IPipeline> pipeline, string reason)
    {
        jobStoreMock.Verify(x => x.TryMarkAsCancelled(jobId), Times.Once);
        runRecorderMock.Verify(
            r => r.RecordRunFinishedAsync(jobId, It.IsAny<IReadOnlyList<IPipelineStep>>(), ProcessingState.Cancelled, RunOutcomeKind.Interrupted, reason, It.IsAny<CancellationToken>()),
            Times.Once);
        pipeline.Verify(p => p.Dispose(), Times.Once);
        orchestrationServiceMock.Verify(x => x.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
        runRecorderMock.Verify(r => r.RecordPreflightFailedAsync(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never, "The preflight did not fail.");
        Assert.IsEmpty(lifecycle.HeldJobIds, "The lifecycle lets go of a job once its end is carried out.");
    }

    private static IPipelineFile PipelineFileNamed(string originalFileName)
    {
        var fileMock = new Mock<IPipelineFile>();
        fileMock.SetupGet(f => f.OriginalFileName).Returns(originalFileName);
        return fileMock.Object;
    }
}
