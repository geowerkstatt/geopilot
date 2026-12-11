using Geopilot.Api.FileAccess;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Threading.Channels;

namespace Geopilot.Api.Test.Processing;

[TestClass]
public class ProcessingJobCleanupServiceTest
{
    private const double JobRetentionHours = 24;
    private const double DownloadRetentionHours = 1;
    private const double VisualizationRetentionHours = 0.5;
    private const double ProtocolRetentionDays = 3650;
    private const string Payload = "payload.xtf";
    private Mock<IProcessingJobStore> jobStoreMock;
    private Mock<IDirectoryProvider> directoryProviderMock;
    private Mock<IUploadOrchestrationService> orchestrationServiceMock;
    private JobLifecycle lifecycle;
    private Mock<ILogger<ProcessingJobCleanupService>> loggerMock;
    private Context context;
    private string tempAssetRoot;
    private string tempAssetStagingRoot;
    private string tempDownloadRoot;
    private string tempVisualizationRoot;
    private string tempPipelineRoot;
    private ProcessingJobCleanupService service;

    [TestInitialize]
    public void Setup()
    {
        jobStoreMock = new Mock<IProcessingJobStore>();
        jobStoreMock.Setup(s => s.GetJobIds()).Returns(Array.Empty<Guid>());
        directoryProviderMock = new Mock<IDirectoryProvider>();
        loggerMock = new Mock<ILogger<ProcessingJobCleanupService>>();
        context = AssemblyInitialize.DbFixture.GetTestContext();

        var processingOptions = new ProcessingOptions
        {
            JobRetention = TimeSpan.FromHours(JobRetentionHours),
            DownloadRetention = TimeSpan.FromHours(DownloadRetentionHours),
            VisualizationRetention = TimeSpan.FromHours(VisualizationRetentionHours),
            ProtocolRetention = TimeSpan.FromDays(ProtocolRetentionDays),
            JobCleanupInterval = TimeSpan.FromHours(24),
            JobTimeout = TimeSpan.FromHours(12),
        };

        var optionsMock = new Mock<IOptions<ProcessingOptions>>();
        optionsMock.Setup(o => o.Value).Returns(processingOptions);

        orchestrationServiceMock = new Mock<IUploadOrchestrationService>();
        orchestrationServiceMock.Setup(c => c.ReleaseUploadAsync(It.IsAny<Guid>())).Returns(Task.CompletedTask);

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(sp => sp.GetService(typeof(Context))).Returns(context);
        serviceProviderMock.Setup(sp => sp.GetService(typeof(IUploadOrchestrationService))).Returns(orchestrationServiceMock.Object);
        var scopeMock = new Mock<IServiceScope>();
        scopeMock.SetupGet(s => s.ServiceProvider).Returns(serviceProviderMock.Object);
        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);

        lifecycle = new JobLifecycle(Mock.Of<ILogger<JobLifecycle>>(), jobStoreMock.Object, Mock.Of<IPipelineFactory>(), Channel.CreateUnbounded<PreflightRequest>().Writer, scopeFactoryMock.Object, optionsMock.Object, Options.Create(new RefMappingOptions()));

        service = new ProcessingJobCleanupService(
            jobStoreMock.Object,
            lifecycle,
            directoryProviderMock.Object,
            new PhysicalAssetFileStore(directoryProviderMock.Object),
            scopeFactoryMock.Object,
            loggerMock.Object,
            optionsMock.Object);

        tempAssetRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        tempAssetStagingRoot = Path.Combine(tempAssetRoot, "staging");
        tempDownloadRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        tempVisualizationRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        tempPipelineRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempAssetRoot);
        Directory.CreateDirectory(tempAssetStagingRoot);
        Directory.CreateDirectory(tempDownloadRoot);
        Directory.CreateDirectory(tempVisualizationRoot);
        Directory.CreateDirectory(tempPipelineRoot);
        directoryProviderMock.Setup(d => d.AssetDirectory).Returns(tempAssetRoot);
        directoryProviderMock.Setup(d => d.AssetStagingDirectory).Returns(tempAssetStagingRoot);
        directoryProviderMock.Setup(d => d.DownloadDirectory).Returns(tempDownloadRoot);
        directoryProviderMock.Setup(d => d.VisualizationDirectory).Returns(tempVisualizationRoot);
        directoryProviderMock.Setup(d => d.PipelineDirectory).Returns(tempPipelineRoot);
        directoryProviderMock
            .Setup(d => d.GetAssetDirectoryPath(It.IsAny<Guid>()))
            .Returns<Guid>(jobId => Path.Combine(tempAssetRoot, jobId.ToString()));
        directoryProviderMock
            .Setup(d => d.GetAssetStagingDirectoryPath(It.IsAny<Guid>()))
            .Returns<Guid>(jobId => Path.Combine(tempAssetStagingRoot, jobId.ToString()));
        directoryProviderMock
            .Setup(d => d.GetDownloadDirectoryPath(It.IsAny<Guid>()))
            .Returns<Guid>(jobId => Path.Combine(tempDownloadRoot, jobId.ToString()));
        directoryProviderMock
            .Setup(d => d.GetVisualizationDirectoryPath(It.IsAny<Guid>()))
            .Returns<Guid>(jobId => Path.Combine(tempVisualizationRoot, jobId.ToString()));
        directoryProviderMock
            .Setup(d => d.GetPipelineDirectoryPath(It.IsAny<Guid>()))
            .Returns<Guid>(jobId => Path.Combine(tempPipelineRoot, jobId.ToString()));
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var root in new[] { tempAssetRoot, tempDownloadRoot, tempVisualizationRoot, tempPipelineRoot })
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        context.Dispose();
        service.Dispose();
    }

    [TestMethod]
    public async Task RunCleanupPurgesProtocolRecordsPastTheirOwnRetention()
    {
        var expired = NewRunRecord(DateTime.UtcNow.AddDays(-ProtocolRetentionDays - 1));
        var kept = NewRunRecord(DateTime.UtcNow.AddDays(-1));
        context.Recordings.AddRange(expired, kept);
        await context.SaveChangesAsync();

        await service.RunCleanupAsync();

        Assert.IsFalse(await context.Recordings.AnyAsync(r => r.JobId == expired.JobId), "a run past the protocol retention must be purged.");
        Assert.IsFalse(await context.RecordingSteps.AnyAsync(s => s.StepId == "step-of-" + expired.JobId), "children must go with their run.");
        Assert.IsTrue(await context.Recordings.AnyAsync(r => r.JobId == kept.JobId), "a run within the protocol retention must survive.");
    }

    [TestMethod]
    public async Task RunCleanupKeepsProtocolForeverWhenRetentionIsUnset()
    {
        var ancient = NewRunRecord(DateTime.UtcNow.AddYears(-50));
        context.Recordings.Add(ancient);
        await context.SaveChangesAsync();

        var optionsWithoutProtocolRetention = new Mock<IOptions<ProcessingOptions>>();
        optionsWithoutProtocolRetention.Setup(o => o.Value).Returns(new ProcessingOptions
        {
            JobRetention = TimeSpan.FromHours(JobRetentionHours),
            DownloadRetention = TimeSpan.FromHours(DownloadRetentionHours),
            VisualizationRetention = TimeSpan.FromHours(VisualizationRetentionHours),
            JobCleanupInterval = TimeSpan.FromHours(24),
            JobTimeout = TimeSpan.FromHours(12),
        });

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(sp => sp.GetService(typeof(Context))).Returns(context);
        serviceProviderMock.Setup(sp => sp.GetService(typeof(IUploadOrchestrationService))).Returns(orchestrationServiceMock.Object);
        var scopeMock = new Mock<IServiceScope>();
        scopeMock.SetupGet(s => s.ServiceProvider).Returns(serviceProviderMock.Object);
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);

        using var serviceWithoutRetention = new ProcessingJobCleanupService(
            jobStoreMock.Object,
            lifecycle,
            directoryProviderMock.Object,
            new PhysicalAssetFileStore(directoryProviderMock.Object),
            scopeFactoryMock.Object,
            loggerMock.Object,
            optionsWithoutProtocolRetention.Object);

        await serviceWithoutRetention.RunCleanupAsync();

        Assert.IsTrue(
            await context.Recordings.AnyAsync(r => r.JobId == ancient.JobId),
            "an unset protocol retention must disable purging, so a missing key can never erase the protocol.");
    }

    private static Recording NewRunRecord(DateTime startedAt)
    {
        var jobId = Guid.NewGuid();
        return new Recording
        {
            JobId = jobId,
            PipelineId = "pipe_a",
            Definition = "{}",
            AppVersion = "test",
            UploadId = Guid.NewGuid(),
            UploadStorageLocation = "file:///tmp/uploads",
            UploadInitiatedAt = startedAt,
            StartedAt = startedAt,
            Steps = new List<RecordingStep>
            {
                new()
                {
                    Order = 0,
                    StepId = "step-of-" + jobId,
                    DisplayName = TestHelpers.Localized("step"),
                    ProcessImplementation = "Test.Process",
                    State = StepState.Success,
                },
            },
        };
    }

    [TestMethod]
    public async Task RunCleanupRetiresOrphanedJob()
    {
        var orphanJobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(orphanJobId);

        jobStoreMock.Setup(s => s.GetJob(orphanJobId)).Returns((ProcessingJob?)null);
        jobStoreMock.Setup(s => s.RemoveJob(orphanJobId)).Returns(true);

        await service.RunCleanupAsync();
        Assert.IsFalse(Directory.Exists(downloadDir));
        Assert.IsFalse(Directory.Exists(visualizationDir));
        Assert.IsTrue(Directory.Exists(assetDir), "A delivery directory without a delivery is reported, never deleted.");
        Assert.IsFalse(Directory.Exists(pipelineDir));
        jobStoreMock.Verify(s => s.RemoveJob(orphanJobId), Times.Once);
    }

    [TestMethod]
    public async Task RunCleanupRetiresExpiredUnsubmittedJob()
    {
        var jobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);

        var oldJob = FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow.AddHours(-JobRetentionHours - 1));

        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(oldJob);
        jobStoreMock.Setup(s => s.RemoveJob(jobId)).Returns(true);

        await service.RunCleanupAsync();
        Assert.IsFalse(Directory.Exists(downloadDir));
        Assert.IsFalse(Directory.Exists(visualizationDir));
        Assert.IsTrue(Directory.Exists(assetDir), "A delivery directory without a delivery is reported, never deleted.");
        Assert.IsFalse(Directory.Exists(pipelineDir));
        jobStoreMock.Verify(s => s.RemoveJob(jobId), Times.Once);
    }

    [TestMethod]
    public async Task RunCleanupKeepsAssetDirForSubmittedDelivery()
    {
        var jobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);

        // The job has been submitted as a delivery; the asset directory must survive cleanup.
        SeedDelivery(jobId);

        SeedRun(jobId, settledAgo: TimeSpan.FromHours(JobRetentionHours + 1));
        jobStoreMock.Setup(s => s.RemoveJob(jobId)).Returns(true);

        await service.RunCleanupAsync();
        Assert.IsFalse(Directory.Exists(downloadDir), "Download directory should be cleaned on JobRetention.");
        Assert.IsFalse(Directory.Exists(visualizationDir), "Visualization directory should be cleaned on JobRetention.");
        Assert.IsFalse(Directory.Exists(pipelineDir), "Pipeline working directory should be cleaned on JobRetention.");
        Assert.IsTrue(Directory.Exists(assetDir), "Asset directory must survive cleanup for submitted deliveries.");
        jobStoreMock.Verify(s => s.RemoveJob(jobId), Times.Once);
    }

    [TestMethod]
    public async Task RunCleanupExpiresDownloadsBeforeFullRetention()
    {
        var jobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);

        SeedRun(jobId, settledAgo: TimeSpan.FromHours(DownloadRetentionHours + 1));
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow));

        await service.RunCleanupAsync();
        Assert.IsTrue(Directory.Exists(assetDir), "Asset directory should still exist within JobRetention.");
        Assert.IsTrue(Directory.Exists(pipelineDir), "Pipeline working directory should still exist within JobRetention.");
        Assert.IsFalse(Directory.Exists(downloadDir), "Download directory should be cleaned after DownloadRetention.");
        Assert.IsFalse(Directory.Exists(visualizationDir), "Visualization directory should be cleaned after VisualizationRetention.");
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task RunCleanupExpiresVisualizationsBeforeDownloadRetention()
    {
        var jobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);

        SeedRun(jobId, settledAgo: TimeSpan.FromHours(VisualizationRetentionHours + 0.25));
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow));

        await service.RunCleanupAsync();
        Assert.IsTrue(Directory.Exists(assetDir), "Asset directory should still exist within JobRetention.");
        Assert.IsTrue(Directory.Exists(downloadDir), "Download directory should still exist within DownloadRetention.");
        Assert.IsTrue(Directory.Exists(pipelineDir), "Pipeline working directory should still exist within JobRetention.");
        Assert.IsFalse(Directory.Exists(visualizationDir), "Visualization directory should be cleaned after VisualizationRetention.");
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task RunCleanupKeepsAJobThatWaitedLongBeforeItsRun()
    {
        var jobId = Guid.NewGuid();
        var (_, downloadDir, visualizationDir, _) = CreateJobDirectories(jobId);

        // Started before the job retention ran out, but the run only just finished: downloads, visualizations and
        // the job itself all count from the end of the run.
        SeedRun(jobId, startedAgo: TimeSpan.FromHours(JobRetentionHours + 1), settledAgo: TimeSpan.Zero);

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(downloadDir), "Downloads must stay for the full retention after the run ended.");
        Assert.IsTrue(Directory.Exists(visualizationDir), "Visualizations must stay for the full retention after the run ended.");
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never, "The job retention counts from the end of the run too.");
    }

    [TestMethod]
    public async Task RunCleanupDoesNotReleaseTheUploadOfARetiredJob()
    {
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        CreateJobDirectories(jobId);

        var oldJob = FinishedJob(jobId, uploadId, ProcessingState.Cancelled, DateTime.UtcNow.AddHours(-JobRetentionHours - 1));

        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(oldJob);
        jobStoreMock.Setup(s => s.RemoveJob(jobId)).Returns(true);

        await service.RunCleanupAsync();

        // Every other upload went when its job ended; a cancelled run keeps its upload until the upload session
        // expires, which takes longer than the job retention.
        jobStoreMock.Verify(s => s.RemoveJob(jobId), Times.Once);
        orchestrationServiceMock.Verify(c => c.ReleaseUploadAsync(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task RunCleanupRetiresAJobWithoutAnyDirectory()
    {
        // A job that produced no assets and whose pipeline directory was already disposed leaves no
        // directory behind, so the job store is the only place the cleanup can find it.
        var jobId = Guid.NewGuid();
        var oldJob = FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow.AddHours(-JobRetentionHours - 1));

        jobStoreMock.Setup(s => s.GetJobIds()).Returns(new[] { jobId });
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(oldJob);
        jobStoreMock.Setup(s => s.RemoveJob(jobId)).Returns(true);

        await service.RunCleanupAsync();

        jobStoreMock.Verify(s => s.RemoveJob(jobId), Times.Once);
    }

    [TestMethod]
    [DataRow(ProcessingState.Pending)]
    [DataRow(ProcessingState.Running)]
    public async Task RunCleanupLeavesAStuckJobAlone(ProcessingState state)
    {
        // Past its retention but not finished: preflight or the pipeline is hanging. Retiring it would
        // delete its working directory and drop the job from under a run that may yet continue.
        var jobId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);

        var stuckJob = new ProcessingJob(
            jobId,
            uploadId,
            null,
            DateTime.UtcNow.AddHours(-JobRetentionHours - 1))
        {
            State = state,
        };

        jobStoreMock.Setup(s => s.GetJobIds()).Returns(new[] { jobId });
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(stuckJob);

        await service.RunCleanupAsync();

        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never, "retiring would drop the job and its working directory mid-run");
        Assert.IsTrue(Directory.Exists(assetDir));
        Assert.IsTrue(Directory.Exists(pipelineDir));

        // Their retentions count from the end of the run, so an unfinished job keeps its downloads and
        // visualizations too.
        Assert.IsTrue(Directory.Exists(downloadDir));
        Assert.IsTrue(Directory.Exists(visualizationDir));
    }

    [TestMethod]
    public async Task RunCleanupRetiresAJobOnlyOnceAProcessItsRunStoppedWaitingForEnded()
    {
        // The run timed out long ago, while a process that ignored its token still works in the working directory.
        var jobId = Guid.NewGuid();
        var (_, downloadDir, _, pipelineDir) = CreateJobDirectories(jobId);
        var pipeline = new Mock<IPipeline>();
        pipeline.SetupGet(p => p.HasAbandonedProcess).Returns(true);
        var job = FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Cancelled, DateTime.UtcNow.AddHours(-JobRetentionHours - 1)) with { Pipeline = pipeline.Object };
        jobStoreMock.Setup(s => s.GetJobIds()).Returns(new[] { jobId });
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(job);
        jobStoreMock.Setup(s => s.RemoveJob(jobId)).Returns(true);
        SeedRun(jobId, settledAgo: TimeSpan.FromHours(JobRetentionHours + 1));

        await service.RunCleanupAsync();

        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never, "retiring would delete the working directory from under the process");
        Assert.IsTrue(Directory.Exists(pipelineDir));
        Assert.IsTrue(Directory.Exists(downloadDir));
        VerifyWarning(message => message.Contains(jobId.ToString(), StringComparison.Ordinal) && message.Contains("a process its run stopped waiting for still runs", StringComparison.Ordinal), Times.Once());

        pipeline.SetupGet(p => p.HasAbandonedProcess).Returns(false);
        await service.RunCleanupAsync();

        jobStoreMock.Verify(s => s.RemoveJob(jobId), Times.Once);
        Assert.IsFalse(Directory.Exists(pipelineDir));
    }

    [TestMethod]
    public async Task RunCleanupKeepsFreshJobDirectories()
    {
        var jobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);

        var freshJob = new ProcessingJob(
            jobId,
            Guid.NewGuid(),
            null,
            DateTime.UtcNow);

        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(freshJob);

        await service.RunCleanupAsync();
        Assert.IsTrue(Directory.Exists(assetDir));
        Assert.IsTrue(Directory.Exists(downloadDir));
        Assert.IsTrue(Directory.Exists(visualizationDir));
        Assert.IsTrue(Directory.Exists(pipelineDir));
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task RunCleanupRetiresOrphanedPipelineDirectory()
    {
        // A pipeline working directory left behind by a hard restart: the in-memory job store
        // is empty and no upload or asset directory exists that would flag the job for retirement.
        var orphanJobId = Guid.NewGuid();
        var pipelineDir = Path.Combine(tempPipelineRoot, orphanJobId.ToString());
        Directory.CreateDirectory(pipelineDir);

        jobStoreMock.Setup(s => s.GetJob(orphanJobId)).Returns((ProcessingJob?)null);

        await service.RunCleanupAsync();

        Assert.IsFalse(Directory.Exists(pipelineDir));
    }

    [TestMethod]
    public async Task RunCleanupRetiresOrphanedStagedDelivery()
    {
        // A staged delivery payload left behind by a hard restart: the in-memory job store no longer
        // knows the job, so nobody can create the delivery any more.
        var orphanJobId = Guid.NewGuid();
        var stagedDir = Path.Combine(tempAssetStagingRoot, orphanJobId.ToString());
        Directory.CreateDirectory(stagedDir);

        jobStoreMock.Setup(s => s.GetJob(orphanJobId)).Returns((ProcessingJob?)null);

        await service.RunCleanupAsync();

        Assert.IsFalse(Directory.Exists(stagedDir));
        jobStoreMock.Verify(s => s.RemoveJob(orphanJobId), Times.Once);
    }

    [TestMethod]
    public async Task RunCleanupKeepsTheStagedDeliveryOfAJobWithinRetention()
    {
        var jobId = Guid.NewGuid();
        var stagedDir = Path.Combine(tempAssetStagingRoot, jobId.ToString());
        Directory.CreateDirectory(stagedDir);

        var recentJob = FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow);
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(recentJob);

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(stagedDir), "A deliverable job within its retention can still be delivered, so its staged payload has to stay.");
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    public enum SeededDeliveries
    {
        None,
        OnlyDeleted,
        Active,
    }

    public enum JobDirectories
    {
        Delivery,
        Staging,
        Both,
    }

    [TestMethod]
    [DataRow(SeededDeliveries.Active, true, JobDirectories.Delivery, true, false)]
    [DataRow(SeededDeliveries.Active, false, JobDirectories.Delivery, true, false)]
    [DataRow(SeededDeliveries.OnlyDeleted, true, JobDirectories.Delivery, true, false)]
    [DataRow(SeededDeliveries.OnlyDeleted, false, JobDirectories.Delivery, false, false)]
    [DataRow(SeededDeliveries.None, true, JobDirectories.Delivery, true, false)]
    [DataRow(SeededDeliveries.None, false, JobDirectories.Delivery, true, false, DisplayName = "After restoring an older database")]
    [DataRow(SeededDeliveries.Active, true, JobDirectories.Staging, true, false)]
    [DataRow(SeededDeliveries.Active, false, JobDirectories.Staging, true, false)]
    [DataRow(SeededDeliveries.OnlyDeleted, true, JobDirectories.Staging, false, true)]
    [DataRow(SeededDeliveries.OnlyDeleted, false, JobDirectories.Staging, false, false)]
    [DataRow(SeededDeliveries.None, true, JobDirectories.Staging, false, true)]
    [DataRow(SeededDeliveries.None, false, JobDirectories.Staging, false, false)]
    [DataRow(SeededDeliveries.Active, true, JobDirectories.Both, true, true)]
    [DataRow(SeededDeliveries.Active, false, JobDirectories.Both, true, true)]
    public async Task RunCleanupDecidesDeliveryAndStagingDirectoriesByTheDeliveries(
        SeededDeliveries deliveries, bool jobKnown, JobDirectories directories, bool deliveryDirectoryAfter, bool stagingAfter)
    {
        var jobId = Guid.NewGuid();
        var deliveryDirectory = Path.Combine(tempAssetRoot, jobId.ToString());
        var stagingDirectory = Path.Combine(tempAssetStagingRoot, jobId.ToString());
        if (directories is JobDirectories.Delivery or JobDirectories.Both)
            CreateWithPayload(deliveryDirectory);
        if (directories is JobDirectories.Staging or JobDirectories.Both)
            CreateWithPayload(stagingDirectory);
        if (deliveries != SeededDeliveries.None)
            SeedDelivery(jobId, deleted: deliveries == SeededDeliveries.OnlyDeleted);
        var job = jobKnown ? FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow) : null;
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(job);

        await service.RunCleanupAsync();

        Assert.AreEqual(deliveryDirectoryAfter, Directory.Exists(deliveryDirectory), "delivery directory");
        Assert.AreEqual(stagingAfter, Directory.Exists(stagingDirectory), "staging directory");
        if (deliveryDirectoryAfter)
            Assert.IsTrue(File.Exists(Path.Combine(deliveryDirectory, Payload)), "A moved staging arrives with its content.");
    }

    [TestMethod]
    public async Task RunCleanupKeepsGoingWhenAStagingCannotMove()
    {
        // A file where the delivery directory belongs makes the move throw.
        var blockedJobId = Guid.NewGuid();
        var blockedStaging = Path.Combine(tempAssetStagingRoot, blockedJobId.ToString());
        CreateWithPayload(blockedStaging);
        File.WriteAllText(Path.Combine(tempAssetRoot, blockedJobId.ToString()), "not a directory");
        SeedDelivery(blockedJobId);
        jobStoreMock.Setup(s => s.GetJob(blockedJobId)).Returns(FinishedJob(blockedJobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow));

        var deletedJobId = Guid.NewGuid();
        var deletedDeliveryDirectory = Path.Combine(tempAssetRoot, deletedJobId.ToString());
        CreateWithPayload(deletedDeliveryDirectory);
        SeedDelivery(deletedJobId, deleted: true);
        jobStoreMock.Setup(s => s.GetJob(deletedJobId)).Returns((ProcessingJob?)null);

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(blockedStaging), "The staged files of an active delivery wait for the next run.");
        Assert.IsFalse(Directory.Exists(deletedDeliveryDirectory), "One failed move must not stop the run.");
        VerifyWarning(
            message => message.Contains(blockedJobId.ToString(), StringComparison.Ordinal) && message.Contains("no delivery directory", StringComparison.Ordinal),
            Times.Never(),
            "files still waiting in staging are on their way, not missing");
    }

    [TestMethod]
    public async Task RunCleanupReportsADeliveryDirectoryWithoutDelivery()
    {
        var jobId = Guid.NewGuid();
        CreateWithPayload(Path.Combine(tempAssetRoot, jobId.ToString()));
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns((ProcessingJob?)null);

        await service.RunCleanupAsync();

        VerifyWarning(message => message.Contains(jobId.ToString(), StringComparison.Ordinal) && message.Contains("no delivery", StringComparison.Ordinal), Times.Once());
    }

    [TestMethod]
    public async Task RunCleanupReportsAnActiveDeliveryWithoutDirectory()
    {
        // Seeded last, so it leads the list despite the deliveries other tests left without a directory here.
        var jobId = Guid.NewGuid();
        SeedDelivery(jobId);

        await service.RunCleanupAsync();

        VerifyWarning(message => message.Contains(jobId.ToString(), StringComparison.Ordinal) && message.Contains("no delivery directory", StringComparison.Ordinal), Times.Once());
    }

    [TestMethod]
    public async Task RunCleanupDoesNotReportADeliveryWaitingInStaging()
    {
        var jobId = Guid.NewGuid();
        CreateWithPayload(Path.Combine(tempAssetStagingRoot, jobId.ToString()));
        SeedDelivery(jobId);
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns((ProcessingJob?)null);

        await service.RunCleanupAsync();

        VerifyWarning(message => message.Contains(jobId.ToString(), StringComparison.Ordinal), Times.Never());
    }

    [TestMethod]
    public async Task RunCleanupDoesNotReportADeliveryBeingCreated()
    {
        var jobId = Guid.NewGuid();
        CreateWithPayload(Path.Combine(tempAssetStagingRoot, jobId.ToString()));
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow));

        await service.RunCleanupAsync();

        VerifyWarning(message => message.Contains(jobId.ToString(), StringComparison.Ordinal), Times.Never());
    }

    public enum ConcurrentCreation
    {
        BeforeStagingIsListed,
        BeforeDeliveryDirectoriesAreListed,
    }

    [TestMethod]
    [DataRow(ConcurrentCreation.BeforeStagingIsListed)]
    [DataRow(ConcurrentCreation.BeforeDeliveryDirectoriesAreListed)]
    public async Task RunCleanupDoesNotReportADeliveryCreatedDuringTheRun(ConcurrentCreation moment)
    {
        // A creation saves the delivery and renames its staging while the cleanup runs: right before the cleanup
        // first lists the chosen directory.
        var jobId = Guid.NewGuid();
        var stagingDirectory = Path.Combine(tempAssetStagingRoot, jobId.ToString());
        CreateWithPayload(stagingDirectory);
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(FinishedJob(jobId, Guid.NewGuid(), ProcessingState.Success, DateTime.UtcNow));
        var created = false;
        void CreateDelivery()
        {
            if (created)
                return;
            created = true;
            SeedDelivery(jobId);
            Directory.Move(stagingDirectory, Path.Combine(tempAssetRoot, jobId.ToString()));
        }

        if (moment == ConcurrentCreation.BeforeStagingIsListed)
            directoryProviderMock.Setup(d => d.AssetStagingDirectory).Callback(CreateDelivery).Returns(tempAssetStagingRoot);
        else
            directoryProviderMock.Setup(d => d.AssetDirectory).Callback(CreateDelivery).Returns(tempAssetRoot);

        await service.RunCleanupAsync();

        Assert.IsTrue(created, "The creation ran during the cleanup.");
        VerifyWarning(message => message.Contains(jobId.ToString(), StringComparison.Ordinal), Times.Never());
    }

    [TestMethod]
    public async Task RunCleanupReportsTheCountAndAtMostTenJobIds()
    {
        var jobIds = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToList();
        foreach (var jobId in jobIds)
            CreateWithPayload(Path.Combine(tempAssetRoot, jobId.ToString()));

        await service.RunCleanupAsync();

        VerifyWarning(
            message => message.StartsWith("12 delivery directories", StringComparison.Ordinal)
                && jobIds.Count(jobId => message.Contains(jobId.ToString(), StringComparison.Ordinal)) == 10,
            Times.Once());
    }

    [TestMethod]
    public async Task RunCleanupSkipsNonGuidFolders()
    {
        var nonGuidDir = Path.Combine(tempAssetRoot, "not-a-guid");
        var nonGuidPipelineDir = Path.Combine(tempPipelineRoot, "not-a-guid");
        Directory.CreateDirectory(nonGuidDir);
        Directory.CreateDirectory(nonGuidPipelineDir);

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(nonGuidDir));
        Assert.IsTrue(Directory.Exists(nonGuidPipelineDir));
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task KeepsTheFilesOfARunOnlyTheDatabaseKnows()
    {
        // Another instance executes the run: this instance's memory is empty.
        var jobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);
        SeedRun(jobId, startedAgo: TimeSpan.FromHours(DownloadRetentionHours + 1), heartbeatAgo: TimeSpan.Zero);

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(downloadDir));
        Assert.IsTrue(Directory.Exists(visualizationDir));
        Assert.IsTrue(Directory.Exists(assetDir));
        Assert.IsFalse(Directory.Exists(pipelineDir), "The working directory is local: the instance that runs the job has its own.");
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task RetiresADeadRunAfterRetentionFromItsLastHeartbeat()
    {
        var withinRetention = Guid.NewGuid();
        var pastRetention = Guid.NewGuid();
        var (_, withinDownload, _, _) = CreateJobDirectories(withinRetention);
        var (_, pastDownload, _, pastPipeline) = CreateJobDirectories(pastRetention);
        SeedRun(withinRetention, startedAgo: TimeSpan.FromDays(3), heartbeatAgo: TimeSpan.FromHours(DownloadRetentionHours / 2));
        SeedRun(pastRetention, startedAgo: TimeSpan.FromDays(3), heartbeatAgo: TimeSpan.FromHours(JobRetentionHours + 1));

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(withinDownload), "a dead run counts from its last heartbeat, not from its start");
        Assert.IsFalse(Directory.Exists(pastDownload));
        Assert.IsFalse(Directory.Exists(pastPipeline));
        jobStoreMock.Verify(s => s.RemoveJob(pastRetention), Times.Once);
        jobStoreMock.Verify(s => s.RemoveJob(withinRetention), Times.Never);
    }

    [TestMethod]
    public async Task KeepsTheWorkingDirectoryOfAJobInItsOwnMemory()
    {
        // The pipeline directory exists before the start record is committed: no run yet.
        var jobId = Guid.NewGuid();
        var pipelineDir = Path.Combine(tempPipelineRoot, jobId.ToString());
        Directory.CreateDirectory(pipelineDir);
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(new ProcessingJob(jobId, Guid.NewGuid(), null, DateTime.UtcNow));

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(pipelineDir));
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task DeletesTheWorkingDirectoryOfAJobItsOwnMemoryDoesNotKnow()
    {
        // Both runs died within the job retention; a hard restart emptied the memory of the first one's instance.
        var forgottenJobId = Guid.NewGuid();
        var knownJobId = Guid.NewGuid();
        var (_, forgottenDownload, forgottenVisualization, forgottenPipeline) = CreateJobDirectories(forgottenJobId);
        var (_, _, _, knownPipeline) = CreateJobDirectories(knownJobId);
        SeedRun(forgottenJobId, startedAgo: TimeSpan.FromMinutes(20), heartbeatAgo: TimeSpan.FromMinutes(10));
        SeedRun(knownJobId, startedAgo: TimeSpan.FromMinutes(20), heartbeatAgo: TimeSpan.FromMinutes(10));
        jobStoreMock.Setup(s => s.GetJob(knownJobId)).Returns(FinishedJob(knownJobId, Guid.NewGuid(), ProcessingState.Cancelled, DateTime.UtcNow));

        await service.RunCleanupAsync();

        Assert.IsFalse(Directory.Exists(forgottenPipeline), "Only a job in the memory of this instance works in its local directory.");
        Assert.IsTrue(Directory.Exists(knownPipeline));
        Assert.IsTrue(Directory.Exists(forgottenDownload), "The shared directories keep the rules of the database.");
        Assert.IsTrue(Directory.Exists(forgottenVisualization));
    }

    [TestMethod]
    public async Task DeletesADownloadDirectoryWithoutRun()
    {
        var jobId = Guid.NewGuid();
        var downloadDir = Path.Combine(tempDownloadRoot, jobId.ToString());
        var visualizationDir = Path.Combine(tempVisualizationRoot, jobId.ToString());
        Directory.CreateDirectory(downloadDir);
        Directory.CreateDirectory(visualizationDir);

        await service.RunCleanupAsync();

        Assert.IsFalse(Directory.Exists(downloadDir));
        Assert.IsFalse(Directory.Exists(visualizationDir));
    }

    [TestMethod]
    public async Task KeepsTheFilesOfARunningJobInItsOwnMemoryWhenTheDatabaseConsidersItsRunDead()
    {
        var jobId = Guid.NewGuid();
        var (assetDir, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);
        SeedRun(jobId, startedAgo: TimeSpan.FromDays(3), heartbeatAgo: TimeSpan.FromDays(2));
        jobStoreMock.Setup(s => s.GetJob(jobId)).Returns(new ProcessingJob(jobId, Guid.NewGuid(), null, DateTime.UtcNow) { State = ProcessingState.Running });

        await service.RunCleanupAsync();

        Assert.IsTrue(Directory.Exists(downloadDir));
        Assert.IsTrue(Directory.Exists(visualizationDir));
        Assert.IsTrue(Directory.Exists(assetDir));
        Assert.IsTrue(Directory.Exists(pipelineDir));
        jobStoreMock.Verify(s => s.RemoveJob(It.IsAny<Guid>()), Times.Never);
    }

    [TestMethod]
    public async Task RunCleanupCountsADirectoryAnotherInstanceDeletedFirst()
    {
        // The cleanups of two instances find the files of the same orphaned job due, and the other one is faster.
        var jobId = Guid.NewGuid();
        var (_, downloadDir, visualizationDir, pipelineDir) = CreateJobDirectories(jobId);
        directoryProviderMock
            .Setup(d => d.GetDownloadDirectoryPath(jobId))
            .Returns(() =>
            {
                if (Directory.Exists(downloadDir))
                    Directory.Delete(downloadDir, recursive: true);
                return downloadDir;
            });

        await service.RunCleanupAsync();

        Assert.IsFalse(Directory.Exists(visualizationDir), "The run goes on.");
        Assert.IsFalse(Directory.Exists(pipelineDir));
        jobStoreMock.Verify(s => s.RemoveJob(jobId), Times.Once);
        VerifyLog(LogLevel.Information, message => message.Contains("expired download dirs: 1,", StringComparison.Ordinal), Times.Once(), "a directory that is gone counts as deleted");
        VerifyLog(LogLevel.Error, _ => true, Times.Never());
    }

    [TestMethod]
    public async Task RunCleanupGoesOnWhenADirectoryCannotBeDeleted()
    {
        var jobId = Guid.NewGuid();
        var (_, _, visualizationDir, _) = CreateJobDirectories(jobId);
        directoryProviderMock
            .Setup(d => d.GetDownloadDirectoryPath(jobId))
            .Throws(new IOException("The network mount is gone."));

        await service.RunCleanupAsync();

        // Only this directory waits for the next run.
        Assert.IsFalse(Directory.Exists(visualizationDir));
        VerifyLog(LogLevel.Error, message => message.Contains(jobId.ToString(), StringComparison.Ordinal), Times.AtLeastOnce());
        VerifyLog(LogLevel.Error, message => message.StartsWith("Error during processing job cleanup", StringComparison.Ordinal), Times.Never());
    }

    private void SeedRun(Guid jobId, TimeSpan? startedAgo = null, TimeSpan? heartbeatAgo = null, TimeSpan? settledAgo = null)
    {
        var run = NewRunRecord(DateTime.UtcNow - (startedAgo ?? settledAgo ?? TimeSpan.Zero));
        run.JobId = jobId;
        run.Steps.Clear();
        context.Recordings.Add(run);
        context.SaveChanges();

        // Without a heartbeat argument the run has none, like a run recorded before the heartbeat existed. Heartbeat and
        // end come from the database clock, which the cleanup compares them with.
        context.Recordings
            .Where(r => r.Id == run.Id)
            .ExecuteUpdate(setters =>
            {
                setters.SetProperty(r => r.TerminalState, settledAgo is null ? (ProcessingState?)null : ProcessingState.Success);
                if (heartbeatAgo is { } heartbeat)
                    setters.SetProperty(r => r.HeartbeatAt, r => DateTime.UtcNow - heartbeat);
                if (settledAgo is { } settled)
                    setters.SetProperty(r => r.TerminalAt, r => DateTime.UtcNow - settled);
            });
    }

    private (string Asset, string Download, string Visualization, string Pipeline) CreateJobDirectories(Guid jobId)
    {
        var asset = Path.Combine(tempAssetRoot, jobId.ToString());
        var download = Path.Combine(tempDownloadRoot, jobId.ToString());
        var visualization = Path.Combine(tempVisualizationRoot, jobId.ToString());
        var pipeline = Path.Combine(tempPipelineRoot, jobId.ToString());
        Directory.CreateDirectory(asset);
        Directory.CreateDirectory(download);
        Directory.CreateDirectory(visualization);
        Directory.CreateDirectory(pipeline);
        return (asset, download, visualization, pipeline);
    }

    private void SeedDelivery(Guid jobId, bool deleted = false)
    {
        var mandate = context.Mandates.First();
        var user = context.Users.First();
        context.Deliveries.Add(new Delivery
        {
            JobId = jobId,
            Mandate = mandate,
            DeliveredByUser = user,
            Comment = "test",
            Deleted = deleted,
            Assets = new List<Asset>(),
        });
        context.SaveChanges();
    }

    private void VerifyWarning(Func<string, bool> message, Times times, string? because = null)
        => VerifyLog(LogLevel.Warning, message, times, because);

    private void VerifyLog(LogLevel level, Func<string, bool> message, Times times, string? because = null)
        => loggerMock.Verify(
            logger => logger.Log(
                level,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => message(state.ToString() ?? string.Empty)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times,
            because ?? string.Empty);

    private static void CreateWithPayload(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, Payload), "payload");
    }

    private static ProcessingJob FinishedJob(Guid jobId, Guid uploadId, ProcessingState state, DateTime finishedAt) =>
        new(jobId, uploadId, null, finishedAt)
        {
            State = state,
            FinishedAt = finishedAt,
        };
}
