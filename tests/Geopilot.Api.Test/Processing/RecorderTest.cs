using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Moq;
using Npgsql;
using System.Collections.Immutable;
using System.Data.Common;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;

namespace Geopilot.Api.Test.Processing;

[TestClass]
public class RecorderTest
{
    private const string FileDrop = "Geopilot.Pipeline.Channels.FileDrop.FileDropChannel";

    private FailingWrites failingWrites;
    private Context context;
    private Mock<IPipelineFactory> pipelineFactoryMock;
    private Mock<IUploadStorage> uploadStorageMock;
    private Mock<IHttpContextAccessor> httpContextAccessorMock;
    private HttpContext? currentHttpContext;
    private Recorder recorder;
    private Mandate mandate;
    private User user;
    private Supplier supplier;

    [TestInitialize]
    public void Initialize()
    {
        failingWrites = new FailingWrites();
        context = AssemblyInitialize.DbFixture.GetTestContext(failingWrites);

        pipelineFactoryMock = new Mock<IPipelineFactory>();
        pipelineFactoryMock.Setup(f => f.GetDefinitionSnapshotJson(It.IsAny<string>())).Returns("{}");
        pipelineFactoryMock.SetupGet(f => f.Pipelines).Returns([]);

        uploadStorageMock = new Mock<IUploadStorage>();
        uploadStorageMock.SetupGet(s => s.StorageLocation).Returns("https://storage.example.com/uploads");

        httpContextAccessorMock = new Mock<IHttpContextAccessor>();
        httpContextAccessorMock.SetupGet(a => a.HttpContext).Returns(() => currentHttpContext);

        recorder = new Recorder(
            context,
            pipelineFactoryMock.Object,
            uploadStorageMock.Object,
            httpContextAccessorMock.Object,
            Mock.Of<ILogger<Recorder>>());

        mandate = new Mandate { Name = TestHelpers.Localized(nameof(RecorderTest)), FileTypes = [".xtf"], PipelineId = "pipe_a" };
        user = new User { FullName = nameof(RecorderTest), AuthIdentifier = Guid.NewGuid().ToString() };
        context.Mandates.Add(mandate);
        context.Users.Add(user);
        context.SaveChanges();
        supplier = Supplier.ForUser(user.Id);
    }

    [TestCleanup]
    public void Cleanup() => context.Dispose();

    /// <summary>
    /// Stands in for a database that fails writes: the next <see cref="Remaining"/> commands that are not queries fail
    /// with <see cref="Failure"/> before they reach the database, so the transaction of the test stays usable, while
    /// EF Core hands the failure on as it would one from the database.
    /// </summary>
    private sealed class FailingWrites : DbCommandInterceptor
    {
        public int Remaining { get; set; }

        public Func<Exception> Failure { get; set; } = () => new NpgsqlException("The connection to the database was lost.", new TimeoutException());

        public int Failed { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            FailIfDue(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            FailIfDue(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void FailIfDue(DbCommand command)
        {
            if (Remaining == 0 || command.CommandText.StartsWith("SELECT", StringComparison.Ordinal))
                return;

            Remaining--;
            Failed++;
            throw Failure();
        }
    }

    [TestMethod]
    public async Task RecordJobStartedWritesRunWithManifest()
    {
        currentHttpContext = new DefaultHttpContext();
        currentHttpContext.Request.Headers.Cookie = "geopilot.auth=token";

        var job = NewJob(out var upload, StepMock("matching").Object, StepMock("validation").Object);

        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        var run = await context.Recordings.Include(r => r.Files).Include(r => r.Steps).SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual("pipe_a", run.PipelineId);
        Assert.AreEqual("{}", run.Definition);
        Assert.AreEqual(mandate.Id, run.MandateId);
        Assert.AreEqual(user.Id, run.UserId);
        Assert.AreEqual(ClientKind.WebClient, run.ClientKind);
        Assert.AreEqual(upload.Id, run.UploadId);
        Assert.AreEqual("https://storage.example.com/uploads", run.UploadStorageLocation);
        Assert.AreEqual(ScanState.NotScanned, run.ScanState);
        Assert.IsNull(run.TerminalState, "a fresh run has no terminal state yet.");
        Assert.AreNotEqual(string.Empty, run.AppVersion);

        Assert.HasCount(2, run.Files);
        var file = run.Files.Single(f => f.FileName == "data.xtf");
        Assert.AreEqual("uploads/1/data.xtf", file.StorageKey);
        Assert.AreEqual(1024, file.DeclaredSize);
        Assert.IsNull(file.Sha256, "hashes are computed by the scan, which has not run yet.");

        // All step rows exist from the moment the job is accepted, so a run interrupted during
        // preflight still lists what was planned.
        Assert.HasCount(2, run.Steps);
        var firstStep = run.Steps.Single(s => s.StepId == "matching");
        Assert.AreEqual(0, firstStep.Order);
        Assert.AreEqual(StepState.Pending, firstStep.State);
        Assert.IsNull(firstStep.StartedAt, "a pre-created step row has no start time until the step is reached.");
        Assert.AreEqual(1, run.Steps.Single(s => s.StepId == "validation").Order);
    }

    [TestMethod]
    public async Task RecordJobStartedWritesTheMachineClient()
    {
        currentHttpContext = null;
        var client = context.MachineClients.Add(new MachineClient { AuthIdentifier = Guid.NewGuid().ToString(), Name = "SILENTHARBOR" }).Entity;
        context.SaveChanges();
        var job = NewJob(out var upload);

        await recorder.RecordJobStartedAsync(job, mandate, Supplier.ForClient(client.Id), upload);

        var run = await context.Recordings.SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual(client.Id, run.MachineClientId);
        Assert.IsNull(run.UserId, "a delivery of a machine has no user; the protocol names the client instead.");
    }

    [TestMethod]
    public async Task RecordJobStartedWritesTheClientReference()
    {
        currentHttpContext = null;
        var client = context.MachineClients.Add(new MachineClient { AuthIdentifier = Guid.NewGuid().ToString(), Name = "SILENTHARBOR" }).Entity;
        context.SaveChanges();
        var supplier = Supplier.ForClient(client.Id);
        var job = NewJob(out var upload) with
        {
            DeliveryIntent = new DeliveryIntent(supplier, "KEY", new DeliveryFields(null, null, null, ClientReference: "AV-2026-0042")),
        };

        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        var run = await context.Recordings.SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual("AV-2026-0042", run.ClientReference, "The list groups the attempts of a delivery by what the protocol kept.");
    }

    [TestMethod]
    public async Task RecordJobStartedClassifiesTheClient()
    {
        var bearerContext = new DefaultHttpContext();
        bearerContext.Request.Headers.Authorization = "Bearer some-token";
        Assert.AreEqual(ClientKind.ApiClient, await ClassifyAsync(bearerContext));

        var browserContext = new DefaultHttpContext();
        browserContext.Request.Headers.Origin = "https://localhost:5173";
        Assert.AreEqual(ClientKind.WebClient, await ClassifyAsync(browserContext), "an anonymous browser request is identified by its fetch metadata.");

        var bareContext = new DefaultHttpContext();
        Assert.AreEqual(ClientKind.Unknown, await ClassifyAsync(bareContext));

        Assert.AreEqual(ClientKind.Unknown, await ClassifyAsync(null), "a write outside a request cannot classify.");
    }

    [TestMethod]
    public async Task TheDatabaseRefusesARunStartedByAUserAndAMachineClient()
    {
        // The recorder cannot write this, a Supplier is one or the other, so only the database keeps every
        // other writer from recording a run that two principals started.
        var client = context.MachineClients.Add(new MachineClient { AuthIdentifier = Guid.NewGuid().ToString(), Name = "TWINLANTERN" }).Entity;
        context.SaveChanges();

        context.Recordings.Add(new Recording
        {
            JobId = Guid.NewGuid(),
            PipelineId = "pipe_a",
            Definition = "{}",
            AppVersion = "test",
            MandateId = mandate.Id,
            UserId = user.Id,
            MachineClientId = client.Id,
            UploadId = Guid.NewGuid(),
            UploadStorageLocation = "https://storage.example.com/uploads",
            UploadInitiatedAt = DateTime.UtcNow,
            StartedAt = DateTime.UtcNow,
        });

        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(),
            "A run names the user or the machine client that started it, or nobody; a row with both would leave the protocol unable to say who acted.");
        context.ChangeTracker.Clear();
    }

    [TestMethod]
    public async Task RecordJobStartedThrowsWhenRecordCannotBeWritten()
    {
        // Deliberately hard: the caller must not start a job it cannot account for. A duplicate job id
        // violates the unique index, standing in for any failing write.
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        await Assert.ThrowsAsync<DbUpdateException>(() => recorder.RecordJobStartedAsync(job, mandate, supplier, upload));
    }

    [TestMethod]
    [DataRow("1.4.0-preview.12", "1.4.0-preview.12", DisplayName = "Prerelease build of a plugin")]
    [DataRow(null, "1.4.0.0", DisplayName = "Plugin without informational version")]
    public async Task RecordJobStartedWritesTheBuildOfTheProcessAssembly(string? informationalVersion, string expectedVersion)
    {
        currentHttpContext = null;
        var step = StepMock("validation");
        step.SetupGet(s => s.Process).Returns(PluginProcess(informationalVersion));
        var job = NewJob(out var upload, step.Object);

        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        var row = await LoadStepRowAsync(job.Id, "validation");
        Assert.AreEqual(expectedVersion, row.ProcessAssemblyVersion);
    }

    [TestMethod]
    public async Task StepLifecycleUpsertsOneRowPerStep()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        var step = StepMock("validation");
        await recorder.RecordStepStartedAsync(job.Id, step.Object, 0);

        var row = await LoadStepRowAsync(job.Id, "validation");
        Assert.AreEqual(StepState.Running, row.State);
        Assert.IsNotNull(row.StartedAt);
        Assert.AreEqual(0, row.Order);
        Assert.AreEqual(typeof(object).FullName, row.ProcessImplementation);

        var startedAt = DateTime.UtcNow.AddSeconds(-2);
        var finishedAt = DateTime.UtcNow;
        step.SetupProperty(s => s.State, StepState.Warning);
        step.SetupGet(s => s.StartedAt).Returns(startedAt);
        step.SetupGet(s => s.FinishedAt).Returns(finishedAt);
        step.SetupGet(s => s.StatusMessage).Returns(TestHelpers.Localized("checked"));
        step.SetupGet(s => s.ConditionMessage).Returns(TestHelpers.Localized("warned"));
        step.SetupGet(s => s.ConditionEvaluations).Returns(new List<ConditionEvaluation>
        {
            new("skip-check", ConditionPhase.Pre, ConditionKind.Skip, "[a.B] == 999", false, new Dictionary<string, string?> { ["a.B"] = "123" }),
            new(null, ConditionPhase.Post, ConditionKind.Warn, "[a.B] == 123", true, new Dictionary<string, string?>()),
        });
        step.SetupGet(s => s.Downloads).Returns(new List<PersistedFile> { new("error.log", "validation_error.log") });
        step.SetupGet(s => s.Visualizations).Returns(new List<StepVisualization> { new("Visualization.json", "validation_Visualization.json") });

        await recorder.RecordStepCompletedAsync(job.Id, step.Object, 0);

        row = await LoadStepRowAsync(job.Id, "validation");
        Assert.AreEqual(StepState.Warning, row.State);
        Assert.AreEqual(startedAt, row.StartedAt);
        Assert.AreEqual(finishedAt, row.FinishedAt);
        Assert.IsNotNull(row.StatusMessage);
        Assert.HasCount(2, row.Conditions, "non-matching evaluations must be recorded too.");
        var skipped = row.Conditions.Single(c => c.ConditionId == "skip-check");
        Assert.IsFalse(skipped.Matched);
        Assert.AreEqual(ConditionPhase.Pre, skipped.Phase);
        Assert.AreEqual(ConditionKind.Skip, skipped.Kind);
        Assert.Contains("123", skipped.EvaluatedValues);
        Assert.HasCount(2, row.Artifacts);
        Assert.AreEqual(1, row.Artifacts.Count(a => a.Kind == ArtifactKind.Download));
        Assert.AreEqual(1, row.Artifacts.Count(a => a.Kind == ArtifactKind.Visualization));
    }

    [TestMethod]
    public async Task RecordStepInputsWritesOneRowPerInputInOrder()
    {
        currentHttpContext = null;
        var step = StepMock("validation");
        var job = NewJob(out var upload, step.Object);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        var inputs = new[]
        {
            new StepInput("scope", InputOrigin.StepOutput, "metadata.Scope", InputKind.Value, "ch.dmav.sauge"),
            new StepInput("profile", InputOrigin.Definition, null, InputKind.Value, "DMAV"),
            new StepInput("modelFiles", InputOrigin.StepOutput, "unzip.Files", InputKind.Absent),
            new StepInput("refMappingFile", InputOrigin.Configuration, "dmav/mapping.xtf", InputKind.File, FileName: "mapping.xtf", Size: 5, Sha256: "beef01", FromUpload: false),
        };

        await recorder.RecordStepInputsAsync(job.Id, step.Object, 0, inputs);

        var row = await LoadStepRowAsync(job.Id, "validation");
        CollectionAssert.AreEqual(inputs, AsStepInputs(row.Inputs));
    }

    [TestMethod]
    public async Task RecordStepInputsTakesSizeAndHashOfAnUploadFromTheManifest()
    {
        currentHttpContext = null;
        var step = StepMock("validation");
        var job = NewJob(out var upload, step.Object);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        await recorder.RecordScanOutcomeAsync(job.Id, new ScanResult(IsClean: true, Hashes: new Dictionary<string, string> { ["uploads/1/data.xtf"] = "cafe01", ["uploads/1/model.ili"] = "cafe02" }));

        await recorder.RecordStepInputsAsync(job.Id, step.Object, 0, new[]
        {
            new StepInput("transferFiles", InputOrigin.Upload, null, InputKind.File, FileName: "data.xtf", FromUpload: true),
            new StepInput("modelFiles", InputOrigin.StepOutput, "matcher.Files", InputKind.File, FileName: "model.ili", FromUpload: true),
        });

        var row = await LoadStepRowAsync(job.Id, "validation");
        CollectionAssert.AreEqual(
            new[]
            {
                new StepInput("transferFiles", InputOrigin.Upload, null, InputKind.File, FileName: "data.xtf", Size: 1024, Sha256: "cafe01", FromUpload: true),

                // Passed on by an earlier step: the size of the upload, but no hash, like every file of an earlier step.
                new StepInput("modelFiles", InputOrigin.StepOutput, "matcher.Files", InputKind.File, FileName: "model.ili", Size: 256, FromUpload: true),
            },
            AsStepInputs(row.Inputs));
    }

    [TestMethod]
    public async Task RecordBindingInputAppendsTheInputAfterTheOthers()
    {
        currentHttpContext = null;
        var step = StepMock("validation");
        var job = NewJob(out var upload, step.Object);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        var given = new StepInput("profile", InputOrigin.Definition, null, InputKind.Value, "DMAV");
        await recorder.RecordStepInputsAsync(job.Id, step.Object, 0, [given]);

        // Longer than the 500 characters at which the runtime cuts the values it renders.
        var binding = new StepInput("refMappings", InputOrigin.Binding, "refMapping", InputKind.Value, $"[{{\"scope\":\"449\",\"refDataUris\":[],\"comment\":\"{new string('x', 600)}\"}}]");
        await recorder.RecordBindingInputAsync(job.Id, "validation", binding);

        var row = await LoadStepRowAsync(job.Id, "validation");
        CollectionAssert.AreEqual(new[] { given, binding }, AsStepInputs(row.Inputs));
    }

    [TestMethod]
    public async Task RecordBindingInputCreatesNoMissingStepRow()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload, StepMock("validation").Object);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        await recorder.RecordBindingInputAsync(job.Id, "unknown", new StepInput("refMappings", InputOrigin.Binding, "refMapping", InputKind.Value, "[]"));

        context.ChangeTracker.Clear();
        var run = await context.Recordings.Include(r => r.Steps).ThenInclude(s => s.Inputs).SingleAsync(r => r.JobId == job.Id);
        var step = Assert.ContainsSingle(run.Steps);
        Assert.AreEqual("validation", step.StepId);
        Assert.IsEmpty(step.Inputs);
    }

    [TestMethod]
    public async Task RecordRunFinishedReconcilesStepsAndSetsTerminalState()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        // The first step completed with a delivery file that was extracted only after the last step;
        // the second step was never reached, so no row exists for it yet.
        var completed = StepMock("validation");
        completed.SetupProperty(s => s.State, StepState.Success);
        completed.SetupGet(s => s.DeliveryFiles).Returns(new List<PersistedFile> { new("data.xtf", "validation_data.xtf", true) });
        await recorder.RecordStepStartedAsync(job.Id, completed.Object, 0);

        var neverReached = StepMock("packaging");

        await recorder.RecordRunFinishedAsync(
            job.Id,
            new List<IPipelineStep> { completed.Object, neverReached.Object },
            ProcessingState.Success,
            RunOutcomeKind.Completed,
            null);

        var run = await context.RecordingsWithIncludes.SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual(ProcessingState.Success, run.TerminalState);
        Assert.IsNotNull(run.TerminalAt);
        Assert.HasCount(2, run.Steps, "a step that never got a row must be reconciled at run end.");

        var deliveryArtifact = run.Steps.Single(s => s.StepId == "validation").Artifacts.Single();
        Assert.AreEqual(ArtifactKind.Delivery, deliveryArtifact.Kind);
        Assert.IsTrue(deliveryArtifact.FromUpload ?? false);

        var pendingRow = run.Steps.Single(s => s.StepId == "packaging");
        Assert.AreEqual(StepState.Pending, pendingRow.State);
        Assert.AreEqual(1, pendingRow.Order);
    }

    [TestMethod]
    public async Task RecordRunFinishedKeepsTheTerminalStateOfAStepThatReportedANulCharacter()
    {
        currentHttpContext = null;
        var step = StepMock("validation");
        var job = NewJob(out var upload, step.Object);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        // PostgreSQL refuses NUL in text and jsonb, so it would fail the whole terminal write.
        step.SetupProperty(s => s.State, StepState.Success);
        step.SetupGet(s => s.StatusMessage).Returns(TestHelpers.Localized("2 Fehler\0 in Zeile 3"));

        Assert.IsTrue(await recorder.RecordRunFinishedAsync(job.Id, [step.Object], ProcessingState.Success, RunOutcomeKind.Completed, null));

        var run = await context.RecordingsWithIncludes.SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual(ProcessingState.Success, run.TerminalState);
        Assert.AreEqual(TestHelpers.Localized("2 Fehler in Zeile 3"), run.Steps.Single().StatusMessage);
    }

    [TestMethod]
    public async Task RecordJobStartedWritesPipelineNameAndHeartbeat()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);

        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        var run = await context.Recordings.AsNoTracking().SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual(job.Pipeline!.DisplayName, run.PipelineDisplayName);
        Assert.IsNotNull(run.HeartbeatAt, "the heartbeat starts with the record, from the database clock.");
        Assert.IsNull(run.SubmissionMandateKey);
        Assert.IsNull(run.QueuedAt, "the job waits for its preflight, not for a slot.");
    }

    [TestMethod]
    public async Task RecordJobStartedKeepsTheKeyOfAnAttempt()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload) with
        {
            DeliveryIntent = new DeliveryIntent(supplier, "machine-delivery", new DeliveryFields(null, null, null)),
        };

        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        var run = await context.Recordings.AsNoTracking().SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual("machine-delivery", run.SubmissionMandateKey);
    }

    [TestMethod]
    public async Task RecordPreflightPassedSetsQueuedAt()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        await recorder.RecordPreflightPassedAsync(job.Id, new ScanResult(IsClean: true));

        var run = await context.Recordings.AsNoTracking().SingleAsync(r => r.JobId == job.Id);
        Assert.IsNotNull(run.QueuedAt);
        Assert.AreEqual(ScanState.Clean, run.ScanState);
    }

    [TestMethod]
    public async Task RecordScanOutcomeSetsStateAndHashes()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        var scanResult = new ScanResult(
            IsClean: false,
            ThreatDetails: "eicar.xtf: Win.Test.EICAR_HDB-1",
            Hashes: new Dictionary<string, string> { ["uploads/1/data.xtf"] = "cafe01" });

        await recorder.RecordScanOutcomeAsync(job.Id, scanResult);

        var run = await context.Recordings.Include(r => r.Files).SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual(ScanState.ThreatDetected, run.ScanState);
        Assert.Contains("EICAR", run.ScanDetails);
        Assert.AreEqual("cafe01", run.Files.Single(f => f.FileName == "data.xtf").Sha256);
        Assert.IsNull(run.Files.Single(f => f.FileName == "model.ili").Sha256, "a file without hash entry stays unset.");
    }

    [TestMethod]
    public async Task RecordScanOutcomeKeepsNotScannedWhenScanningIsDisabled()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        await recorder.RecordScanOutcomeAsync(job.Id, new ScanResult(true, Scanned: false));

        var run = await context.Recordings.SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual(ScanState.NotScanned, run.ScanState, "a skipped scan must never be recorded as clean.");
    }

    [TestMethod]
    public async Task RecordPreflightFailedSetsTerminalFailed()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);

        await recorder.RecordPreflightFailedAsync(job.Id, "ThreatDetected: The uploaded files could not be processed.");

        var run = await context.Recordings.SingleAsync(r => r.JobId == job.Id);
        Assert.AreEqual(ProcessingState.Failed, run.TerminalState);
        Assert.IsNotNull(run.TerminalAt);
        Assert.Contains("ThreatDetected", run.FailureReason);
    }

    [TestMethod]
    [DataRow(null, DisplayName = "Machine delivery, created before the outcome is recorded")]
    [DataRow(ProcessingState.Success)]
    [DataRow(ProcessingState.Warning)]
    public async Task RecordDeliveryFailedKeepsTheReasonOfARunThatAllowedADelivery(ProcessingState? terminalState)
    {
        var job = await StartRunAsync(PermissionToDeliver.Permitted, terminalState);

        Assert.IsTrue(await recorder.RecordDeliveryFailedAsync(job.Id, "No assets found."));

        Assert.AreEqual("No assets found.", await ReadDeliveryFailureAsync(job.Id));
    }

    [TestMethod]
    [DataRow(PermissionToDeliver.Permitted, ProcessingState.Failed)]
    [DataRow(PermissionToDeliver.Permitted, ProcessingState.DeliveryRestriction)]
    [DataRow(PermissionToDeliver.Permitted, ProcessingState.Cancelled)]
    [DataRow(PermissionToDeliver.NotPermitted, ProcessingState.Success)]
    [DataRow(null, ProcessingState.Success, DisplayName = "Recorded before the protocol kept the permission")]
    public async Task RecordDeliveryFailedLeavesARunThatAllowedNoDeliveryAlone(PermissionToDeliver? permission, ProcessingState terminalState)
    {
        // A request for an expired job is refused without anybody knowing whether its run allowed a delivery.
        var job = await StartRunAsync(permission, terminalState);

        Assert.IsFalse(await recorder.RecordDeliveryFailedAsync(job.Id, $"No job information available for job with id <{job.Id}>"));

        Assert.IsNull(await ReadDeliveryFailureAsync(job.Id));
    }

    [TestMethod]
    [DataRow(null, DisplayName = "Died while it ran")]
    [DataRow(ProcessingState.Success, DisplayName = "Died before its delivery")]
    public async Task RecordDeliveryFailedLeavesADeadRunAlone(ProcessingState? terminalState)
    {
        // A reason would settle the dead attempt, and the next request could deliver it by hand.
        var job = await StartRunAsync(PermissionToDeliver.Permitted, terminalState);
        var stoppedBeating = Liveness.DeadAfter + TimeSpan.FromMinutes(1);
        await context.Recordings.Where(r => r.JobId == job.Id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.SubmissionMandateKey, "machine-delivery")
            .SetProperty(r => r.HeartbeatAt, r => DateTime.UtcNow - stoppedBeating));

        Assert.IsFalse(await recorder.RecordDeliveryFailedAsync(job.Id, $"No job information available for job with id <{job.Id}>"));

        Assert.IsNull(await ReadDeliveryFailureAsync(job.Id));
    }

    [TestMethod]
    public async Task RecordDeliveryFailedReplacesAnEarlierReason()
    {
        var job = await StartRunAsync(PermissionToDeliver.Permitted, ProcessingState.Success);
        await recorder.RecordDeliveryFailedAsync(job.Id, $"Mandate with id <{mandate.Id}> not found.");

        await recorder.RecordDeliveryFailedAsync(job.Id, "No assets found.");

        Assert.AreEqual("No assets found.", await ReadDeliveryFailureAsync(job.Id));
    }

    [TestMethod]
    public async Task RecordDeliveryFailedSavesNothingAFailedCreationLeftInTheContext()
    {
        // On the web the recorder shares the context of the request, where a delivery whose save failed stays attached.
        var job = await StartRunAsync(PermissionToDeliver.Permitted, ProcessingState.Success);
        context.Deliveries.Add(new Delivery { JobId = job.Id, Mandate = mandate, DeliveredByUser = user });

        await recorder.RecordDeliveryFailedAsync(job.Id, "The delivery could not be created because of an unexpected error.");

        Assert.IsFalse(await context.Deliveries.IgnoreQueryFilters().AnyAsync(d => d.JobId == job.Id));
        Assert.AreEqual("The delivery could not be created because of an unexpected error.", await ReadDeliveryFailureAsync(job.Id));
    }

    [TestMethod]
    public async Task SoftWritesWithoutRunRecordDoNotThrow()
    {
        var unknownJobId = Guid.NewGuid();
        var step = StepMock("validation");

        await recorder.RecordStepStartedAsync(unknownJobId, step.Object, 0);
        await recorder.RecordStepInputsAsync(unknownJobId, step.Object, 0, [new StepInput("profile", InputOrigin.Definition, null, InputKind.Value, "DMAV")]);
        await recorder.RecordBindingInputAsync(unknownJobId, step.Object.Id, new StepInput("refMappings", InputOrigin.Binding, "refMapping", InputKind.Value, "[]"));
        await recorder.RecordStepCompletedAsync(unknownJobId, step.Object, 0);
        await recorder.RecordRunFinishedAsync(unknownJobId, new List<IPipelineStep> { step.Object }, ProcessingState.Failed, RunOutcomeKind.Crashed, "boom");
        await recorder.RecordPreflightFailedAsync(unknownJobId, "boom");
        await recorder.RecordDeliveryFailedAsync(unknownJobId, "boom");

        Assert.IsFalse(await context.Recordings.AnyAsync(r => r.JobId == unknownJobId), "soft writes without a recording must be skipped, not fail.");
    }

    [TestMethod]
    public async Task HardWriteRetriesAfterATransientFailure()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        failingWrites.Remaining = 1;

        // Without a row from the start record, the first attempt adds one before the database fails it, so the second
        // attempt has to start over instead of adding it again.
        await recorder.RecordStepStartedAsync(job.Id, StepMock("validation").Object, 0);

        Assert.AreEqual(1, failingWrites.Failed);
        Assert.AreEqual(StepState.Running, (await LoadStepRowAsync(job.Id, "validation")).State);
    }

    [TestMethod]
    public async Task HardWriteGivesUpAfterThreeAttempts()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        failingWrites.Remaining = int.MaxValue;

        var exception = await Assert.ThrowsExactlyAsync<RecordingUnavailableException>(
            () => recorder.RecordPreflightPassedAsync(job.Id, new ScanResult(IsClean: true)));

        Assert.AreEqual(3, failingWrites.Failed);
        Assert.Contains("preflight", exception.Message, "The reason names the write the protocol could not hold.");
    }

    [TestMethod]
    public async Task HardWriteStopsRetryingOnceItsJobIsStopped()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        using var stop = new CancellationTokenSource();
        failingWrites.Remaining = int.MaxValue;
        failingWrites.Failure = () =>
        {
            // The job is stopped while the database is away, as by the abort of the heartbeat.
            stop.Cancel();
            return new NpgsqlException("The connection to the database was lost.", new TimeoutException());
        };

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => recorder.RecordPreflightPassedAsync(job.Id, new ScanResult(IsClean: true), stop.Token));

        Assert.AreEqual(1, failingWrites.Failed, "A stopped job's write is not tried again.");
    }

    [TestMethod]
    public async Task HardWriteDoesNotRetryAFailureThatIsNotTransient()
    {
        currentHttpContext = null;
        var step = StepMock("validation");
        var job = NewJob(out var upload, step.Object);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        failingWrites.Remaining = int.MaxValue;
        failingWrites.Failure = () => new NpgsqlException("The statement is invalid.");

        // Such a failure would only repeat, so it stays soft as before: logged, and the job goes on.
        await recorder.RecordStepStartedAsync(job.Id, step.Object, 0);

        Assert.AreEqual(1, failingWrites.Failed);
    }

    [TestMethod]
    [DataRow(1, true, DisplayName = "Alive")]
    [DataRow(4, false, DisplayName = "Dead")]
    public async Task RecordHeartbeatRefreshesOnlyARunThatIsStillAlive(int heartbeatMinutesAgo, bool alive)
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        var age = TimeSpan.FromMinutes(heartbeatMinutesAgo);
        await context.Recordings.Where(r => r.JobId == job.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.HeartbeatAt, r => DateTime.UtcNow - age));

        Assert.AreEqual(alive, await recorder.RecordHeartbeatAsync(job.Id));
        Assert.AreEqual(alive, await context.Recordings.AnyAsync(r => r.JobId == job.Id && r.HeartbeatAt == DateTime.UtcNow), "Only a run that is still alive gets a heartbeat, from the database clock.");
    }

    [TestMethod]
    public async Task RecordHeartbeatThrowsWhenTheDatabaseStaysUnavailable()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        failingWrites.Remaining = int.MaxValue;

        // Not the answer for a dead run, so the caller can wait for the database instead of discarding the run.
        await Assert.ThrowsExactlyAsync<RecordingUnavailableException>(() => recorder.RecordHeartbeatAsync(job.Id));
        Assert.AreEqual(3, failingWrites.Failed);
    }

    [TestMethod]
    public async Task RecordRunFinishedReportsWhetherItWroteTheTerminalState()
    {
        currentHttpContext = null;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        failingWrites.Remaining = int.MaxValue;

        Assert.IsFalse(await recorder.RecordRunFinishedAsync(job.Id, [], ProcessingState.Success, RunOutcomeKind.Completed, null));
        Assert.AreEqual(3, failingWrites.Failed);

        failingWrites.Remaining = 0;
        Assert.IsTrue(await recorder.RecordRunFinishedAsync(job.Id, [], ProcessingState.Success, RunOutcomeKind.Completed, null));
    }

    [TestMethod]
    public async Task ReactionAttemptStartedWritesARunningRowToTheRunOfTheDelivery()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var reaction = ClaimedReaction(delivery, attempt: 2);

        await recorder.RecordReactionAttemptStartedAsync(reaction, null);

        var row = await context.RecordingReactionEvents.SingleAsync(e => e.RecordingId == run.Id);
        Assert.AreEqual(delivery.Id, row.DeliveryId);
        Assert.AreEqual("weitergabe", row.ReactionId);
        Assert.AreEqual(ReactionKind.Transfer, row.ReactionKind);
        Assert.AreEqual(FileDrop, row.Implementation);
        Assert.AreEqual(ReactionEvent.Attempt, row.Event);
        Assert.AreEqual(2, row.Attempt);
        Assert.AreEqual(reaction.LastAttemptAt, row.OccurredAt);
        Assert.AreEqual(ReactionState.Running, row.State);
        Assert.IsNull(row.FinishedAt);
        Assert.IsNull(row.Message);
        Assert.IsNull(row.UserId);
    }

    [TestMethod]
    [DataRow(ReactionState.Done, DisplayName = "Delivered")]
    [DataRow(ReactionState.Pending, DisplayName = "Failed, tries again")]
    [DataRow(null, DisplayName = "No longer held its reaction")]
    public async Task ReactionAttemptFinishedCompletesTheRowOfTheAttempt(ReactionState? state)
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var reaction = ClaimedReaction(delivery);
        await recorder.RecordReactionAttemptStartedAsync(reaction, null);

        await recorder.RecordReactionAttemptFinishedAsync(reaction, null, state, TestHelpers.Localized("What the channel reported."));

        var row = await context.RecordingReactionEvents.SingleAsync(e => e.RecordingId == run.Id);
        Assert.AreEqual(state, row.State);
        Assert.AreEqual(TestHelpers.Localized("What the channel reported."), row.Message);
        Assert.IsNotNull(row.FinishedAt);
    }

    [TestMethod]
    public async Task ReactionAttemptFinishedWritesTheRowLateWhenItsStartIsMissing()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var reaction = ClaimedReaction(delivery);

        await recorder.RecordReactionAttemptFinishedAsync(reaction, null, ReactionState.Done, TestHelpers.Localized("Delivered to the target."));

        var row = await context.RecordingReactionEvents.SingleAsync(e => e.RecordingId == run.Id);
        Assert.AreEqual(reaction.LastAttemptAt, row.OccurredAt);
        Assert.AreEqual(ReactionState.Done, row.State);
        Assert.IsNotNull(row.FinishedAt);
    }

    [TestMethod]
    public async Task ReactionAttemptStartedRecordsTheVersionAndTheConfig()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var config = new Dictionary<string, RecordedConfigValue>
        {
            ["password"] = new("**********", ConfigOrigin.Base),
            ["template"] = new("mail/info.html", ConfigOrigin.Definition, "3a5f8dba468cf12de017fec68004a5020ec28c25ad671f026beba8b5fb900581"),
            ["to"] = new(JsonSerializer.SerializeToElement(new[] { "empfang@example.com" }), ConfigOrigin.Mandate),
        };

        await recorder.RecordReactionAttemptStartedAsync(ClaimedReaction(delivery), config);

        var row = await context.RecordingReactionEvents.AsNoTracking().SingleAsync(e => e.RecordingId == run.Id);
        Assert.IsFalse(string.IsNullOrEmpty(row.AppVersion));
        Assert.IsNotNull(row.Config);
        Assert.AreEqual(ConfigOrigin.Base, row.Config["password"].Origin);
        Assert.AreEqual("\"**********\"", JsonSerializer.Serialize(row.Config["password"].Value));
        Assert.AreEqual("3a5f8dba468cf12de017fec68004a5020ec28c25ad671f026beba8b5fb900581", row.Config["template"].Sha256);
        Assert.AreEqual("[\"empfang@example.com\"]", JsonSerializer.Serialize(row.Config["to"].Value));

        // Read with SQL too, the stored JSON names the origin in camelCase and has a hash only for a file.
        var stored = await context.Database
            .SqlQuery<string>($"SELECT concat_ws(',', \"Config\"->'to'->>'origin', \"Config\"->'password'->>'value', ((\"Config\"->'password') ? 'sha256')::text) AS \"Value\" FROM \"RecordingReactionEvents\" WHERE \"RecordingId\" = {run.Id}")
            .SingleAsync();
        Assert.AreEqual("mandate,**********,false", stored);
    }

    [TestMethod]
    public async Task ReactionAttemptFinishedWritesTheConfigIntoARowItCreatesLate()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var config = new Dictionary<string, RecordedConfigValue> { ["host"] = new("smtp.example.com", ConfigOrigin.Base) };

        await recorder.RecordReactionAttemptFinishedAsync(ClaimedReaction(delivery), config, ReactionState.Done, TestHelpers.Localized("Delivered to the target."));

        var row = await context.RecordingReactionEvents.AsNoTracking().SingleAsync(e => e.RecordingId == run.Id);
        Assert.IsFalse(string.IsNullOrEmpty(row.AppVersion));
        Assert.AreEqual(ConfigOrigin.Base, row.Config?["host"].Origin);
    }

    [TestMethod]
    public async Task ReactionAttemptOfAnUnknownChannelRecordsTheVersionWithoutConfig()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();

        await recorder.RecordReactionAttemptStartedAsync(ClaimedReaction(delivery), null);

        var row = await context.RecordingReactionEvents.AsNoTracking().SingleAsync(e => e.RecordingId == run.Id);
        Assert.IsFalse(string.IsNullOrEmpty(row.AppVersion));
        Assert.IsNull(row.Config);
    }

    [TestMethod]
    public async Task AReactionRowThatCouldNotBeSavedDoesNotTakeTheNextOneWithIt()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var refused = ClaimedReaction(delivery);
        refused.ReactionId = new string('x', 200);
        await recorder.RecordReactionAttemptStartedAsync(refused, null);

        await recorder.RecordReactionAttemptStartedAsync(ClaimedReaction(delivery), null);

        var row = await context.RecordingReactionEvents.SingleAsync(e => e.RecordingId == run.Id);
        Assert.AreEqual("weitergabe", row.ReactionId, "the row the database refused is forgotten instead of failing the next write again.");
    }

    [TestMethod]
    public async Task ReactionAttemptIsRecordedForADeletedDelivery()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        delivery.Deleted = true;
        await context.SaveChangesAsync();

        await recorder.RecordReactionAttemptStartedAsync(ClaimedReaction(delivery), null);

        Assert.IsTrue(await context.RecordingReactionEvents.AnyAsync(e => e.RecordingId == run.Id), "the protocol outlives the deletion of the delivery.");
    }

    [TestMethod]
    public async Task ReactionAttemptsWithoutRunRecordDoNotThrow()
    {
        var withoutRun = new Delivery { JobId = Guid.NewGuid(), Mandate = mandate, DeliveredByUser = user };
        context.Deliveries.Add(withoutRun);
        await context.SaveChangesAsync();
        var reaction = ClaimedReaction(withoutRun);

        await recorder.RecordReactionAttemptStartedAsync(reaction, null);
        await recorder.RecordReactionAttemptFinishedAsync(reaction, null, ReactionState.Done, TestHelpers.Localized("Delivered to the target."));
        await recorder.RecordDeliveryDeletedAsync(withoutRun.Id, [reaction], user.Id);

        Assert.IsFalse(await context.RecordingReactionEvents.AnyAsync(e => e.DeliveryId == withoutRun.Id), "soft writes without a recording must be skipped, not fail.");
    }

    [TestMethod]
    public async Task DeliveryDeletedWritesARowPerReactionWithWhoDeleted()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var forwarded = ReactionInState(delivery, "ablage", ReactionState.Done, "Delivered to the target.");
        var dropped = ReactionInState(delivery, "meldung", ReactionState.Deleted, "The delivery was deleted.");

        await recorder.RecordDeliveryDeletedAsync(delivery.Id, [forwarded, dropped], user.Id);

        var rows = await context.RecordingReactionEvents.Where(e => e.RecordingId == run.Id).OrderBy(e => e.Id).ToListAsync();
        Assert.HasCount(2, rows);
        Assert.IsTrue(rows.All(row => row.Event == ReactionEvent.Deletion && row.UserId == user.Id && row.Attempt is null && row.FinishedAt is null));
        Assert.IsTrue(rows.All(row => row.AppVersion is null && row.Config is null), "only an attempt runs a channel.");
        Assert.AreEqual("ablage", rows[0].ReactionId);
        Assert.AreEqual(ReactionState.Done, rows[0].State, "a reaction done before the deletion shows the delivery was forwarded.");
        Assert.AreEqual(TestHelpers.Localized("Delivered to the target."), rows[0].Message);
        Assert.AreEqual(ReactionState.Deleted, rows[1].State);
    }

    [TestMethod]
    public async Task ReactionsResetWritesARowPerReactionWithWhoReset()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();

        await recorder.RecordReactionsResetAsync(delivery.Id, [ReactionInState(delivery, "ablage", ReactionState.Pending)], user.Id);

        var row = await context.RecordingReactionEvents.SingleAsync(e => e.RecordingId == run.Id);
        Assert.AreEqual(ReactionEvent.Reset, row.Event);
        Assert.AreEqual("ablage", row.ReactionId);
        Assert.AreEqual(ReactionState.Pending, row.State);
        Assert.AreEqual(user.Id, row.UserId);
        Assert.IsNull(row.Attempt);
        Assert.IsNull(row.FinishedAt);
        Assert.IsNull(row.Message);
        Assert.IsNull(row.AppVersion);
        Assert.IsNull(row.Config);
    }

    [TestMethod]
    public async Task AnAttemptAfterAResetCompletesItsOwnRow()
    {
        var (run, delivery) = await SeedRunWithDeliveryAsync();
        var beforeReset = ClaimedReaction(delivery);
        await recorder.RecordReactionAttemptStartedAsync(beforeReset, null);
        await recorder.RecordReactionAttemptFinishedAsync(beforeReset, null, ReactionState.Error, TestHelpers.Localized("The base directory does not exist."));
        await recorder.RecordReactionsResetAsync(delivery.Id, [ReactionInState(delivery, "weitergabe", ReactionState.Pending)], user.Id);
        var afterReset = ClaimedReaction(delivery);
        await recorder.RecordReactionAttemptStartedAsync(afterReset, null);

        await recorder.RecordReactionAttemptFinishedAsync(afterReset, null, ReactionState.Done, TestHelpers.Localized("Delivered to the target."));

        var attempts = await context.RecordingReactionEvents
            .Where(e => e.RecordingId == run.Id && e.Event == ReactionEvent.Attempt)
            .OrderBy(e => e.Id)
            .ToListAsync();
        Assert.HasCount(2, attempts);
        Assert.IsTrue(attempts.All(attempt => attempt.Attempt == 1), "the attempts count from one again after a reset.");
        Assert.AreEqual(ReactionState.Error, attempts[0].State, "the attempt before the reset keeps its outcome.");
        Assert.AreEqual(ReactionState.Done, attempts[1].State);
    }

    private static DeliveryReaction ReactionInState(Delivery delivery, string reactionId, ReactionState state, string? message = null) => new()
    {
        DeliveryId = delivery.Id,
        ReactionId = reactionId,
        Kind = ReactionKind.Transfer,
        Implementation = FileDrop,
        State = state,
        Message = message is null ? null : TestHelpers.Localized(message),
    };

    private static DeliveryReaction ClaimedReaction(Delivery delivery, int attempt = 1) => new()
    {
        DeliveryId = delivery.Id,
        ReactionId = "weitergabe",
        Kind = ReactionKind.Transfer,
        Implementation = FileDrop,
        State = ReactionState.Running,
        Attempts = attempt,
        LastAttemptAt = new DateTime(2026, 10, 22, 8, 30, 0, DateTimeKind.Utc),
        ClaimToken = Guid.NewGuid(),
    };

    private async Task<(Recording Run, Delivery Delivery)> SeedRunWithDeliveryAsync()
    {
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        var delivery = new Delivery { JobId = job.Id, Mandate = mandate, DeliveredByUser = user };
        context.Deliveries.Add(delivery);
        await context.SaveChangesAsync();
        return (await context.Recordings.SingleAsync(r => r.JobId == job.Id), delivery);
    }

    // Writes the recording of a started run, then gives it the permission and the outcome under test.
    private async Task<ProcessingJob> StartRunAsync(PermissionToDeliver? permission, ProcessingState? terminalState)
    {
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        await context.Recordings
            .Where(r => r.JobId == job.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.PermissionToDeliver, permission)
                .SetProperty(r => r.TerminalState, terminalState));
        return job;
    }

    // Read past the change tracker, which still holds the recording as it was started.
    private Task<string?> ReadDeliveryFailureAsync(Guid jobId)
        => context.Recordings.Where(r => r.JobId == jobId).Select(r => r.DeliveryFailure).SingleAsync();

    private async Task<ClientKind> ClassifyAsync(HttpContext? httpContext)
    {
        currentHttpContext = httpContext;
        var job = NewJob(out var upload);
        await recorder.RecordJobStartedAsync(job, mandate, supplier, upload);
        var run = await context.Recordings.SingleAsync(r => r.JobId == job.Id);
        return run.ClientKind;
    }

    private static ProcessingJob NewJob(out UploadInfo upload, params IPipelineStep[] steps)
    {
        var uploadId = Guid.NewGuid();
        upload = new UploadInfo(
            uploadId,
            ImmutableList.Create(
                new UploadedFileInfo("data.xtf", "uploads/1/data.xtf", 1024),
                new UploadedFileInfo("model.ili", "uploads/1/model.ili", 256)),
            DateTime.UtcNow);

        var pipeline = new Mock<IPipeline>();
        pipeline.SetupGet(p => p.Id).Returns("pipe_a");
        pipeline.SetupGet(p => p.DisplayName).Returns(TestHelpers.Localized("Pipeline A"));
        pipeline.SetupGet(p => p.Steps).Returns(steps.ToList());

        return new ProcessingJob(Guid.NewGuid(), uploadId, null, DateTime.UtcNow) { Pipeline = pipeline.Object };
    }

    private static Mock<IPipelineStep> StepMock(string id)
    {
        var step = new Mock<IPipelineStep>();
        step.SetupGet(s => s.Id).Returns(id);
        step.SetupGet(s => s.DisplayName).Returns(TestHelpers.Localized(id));
        step.SetupGet(s => s.Process).Returns(new object());
        step.SetupProperty(s => s.State, StepState.Pending);
        step.SetupGet(s => s.ConditionEvaluations).Returns(new List<ConditionEvaluation>());
        step.SetupGet(s => s.Downloads).Returns(new List<PersistedFile>());
        step.SetupGet(s => s.Visualizations).Returns(new List<StepVisualization>());
        step.SetupGet(s => s.DeliveryFiles).Returns(new List<PersistedFile>());
        return step;
    }

    // Stands in for a plugin assembly with the assembly version 1.4.0.0; the informational version, if given, names its build.
    private static object? PluginProcess(string? informationalVersion)
    {
        var plugin = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Geopilot.Test.Plugin") { Version = new Version(1, 4, 0, 0) }, AssemblyBuilderAccess.Run);
        if (informationalVersion is not null)
            plugin.SetCustomAttribute(new CustomAttributeBuilder(typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)]), [informationalVersion]));

        var processType = plugin.DefineDynamicModule("Geopilot.Test.Plugin").DefineType("Geopilot.Test.Plugin.ValidationProcess", TypeAttributes.Public).CreateType();
        return Activator.CreateInstance(processType);
    }

    private async Task<RecordingStep> LoadStepRowAsync(Guid jobId, string stepId)
    {
        var run = await context.Recordings.SingleAsync(r => r.JobId == jobId);
        return await context.RecordingSteps
            .Include(s => s.Conditions)
            .Include(s => s.Artifacts)
            .Include(s => s.Inputs)
            .SingleAsync(s => s.RecordingId == run.Id && s.StepId == stepId);
    }

    private static StepInput[] AsStepInputs(IEnumerable<RecordingInput> rows) => rows
        .OrderBy(row => row.Id)
        .Select(row => new StepInput(row.Parameter, row.Origin, row.Reference, row.Kind, row.Value, row.FileName, row.Size, row.Sha256, row.FromUpload))
        .ToArray();
}
