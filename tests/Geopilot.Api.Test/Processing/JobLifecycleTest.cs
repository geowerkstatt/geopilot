using Geopilot.Api.Contracts;
using Geopilot.Api.Exceptions;
using Geopilot.Api.Models;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Config;
using Geopilot.Pipeline.Ilitools;
using Geopilot.Pipeline.Process;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using System.Collections.Immutable;
using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;

namespace Geopilot.Api.Processing;

[TestClass]
public class JobLifecycleTest
{
    private const string PipelineId = "pipe_a";
    private const string StartInputId = "previous_state";

    private static readonly LocalizedText PipelineName = TestHelpers.Localized(PipelineId);

    // One per test: mandate keys are unique, and the tests run in parallel.
    private readonly string mandateKey = $"LIFECYCLE-{Guid.NewGuid()}";

    private FlakyDatabase database;
    private Context context;
    private string uploadRoot;
    private DirectUploadStorage uploadStorage;
    private UploadStore uploadStore;
    private ProcessingJobStore jobStore;
    private Mock<IPipelineFactory> pipelineFactory;
    private Channel<PreflightRequest> preflightQueue;
    private Recorder recorder;
    private ServiceProvider services;
    private Mandate mandate;
    private Supplier supplier;
    private Mock<IDeliveryCreationService> creationService;
    private JobLifecycle lifecycle;

    private static readonly DeliveryFields Fields = new(PartialDelivery: null, PrecursorDeliveryId: null, Comment: "created by geopilot");

    // What geopilot's own creation answers, and the failure the attempt then reports, if any.
    public static IEnumerable<object?[]> CreationResults =>
        [
            [new DeliveryCreationResult(DeliveryCreationStatus.Created, DeliveryId: 42), null],
            [new DeliveryCreationResult(DeliveryCreationStatus.AlreadyDelivered, DeliveryId: 42, Message: "already delivered"), null],
            [new DeliveryCreationResult(DeliveryCreationStatus.JobNotDeliverable, Message: "not deliverable"), null],
            [new DeliveryCreationResult(DeliveryCreationStatus.JobNotPermitted, Message: "Nobody may deliver it."), "Nobody may deliver it."],
            [new DeliveryCreationResult(DeliveryCreationStatus.MandateNotDeliverable, Message: "Mandate with id <7> not found."), "Mandate with id <7> not found."],
            [new DeliveryCreationResult(DeliveryCreationStatus.NoAssets, Message: "No assets found."), "No assets found."],
            [new DeliveryCreationResult(DeliveryCreationStatus.FieldRulesViolated, FieldErrors: new Dictionary<string, string[]> { ["comment"] = ["Is required."] }), "The delivery details do not satisfy the mandate. comment: Is required."],
        ];

    // Outcome, state of the job and in the protocol, upload released, delivery created by geopilot, failure reason and
    // run outcome in the protocol.
    public static IEnumerable<object?[]> RunOutcomes =>
        [
            [new RunOutcome.Completed(ProcessingState.Success), ProcessingState.Success, true, true, null, RunOutcomeKind.Completed],
            [new RunOutcome.Completed(ProcessingState.Warning), ProcessingState.Warning, true, true, null, RunOutcomeKind.Completed],
            [new RunOutcome.Completed(ProcessingState.DeliveryRestriction), ProcessingState.DeliveryRestriction, true, false, null, RunOutcomeKind.Completed],
            [new RunOutcome.Completed(ProcessingState.Failed), ProcessingState.Failed, true, false, null, RunOutcomeKind.Completed],
            [new RunOutcome.Completed(ProcessingState.Cancelled), ProcessingState.Cancelled, false, false, null, RunOutcomeKind.Completed],
            [new RunOutcome.Completed(ProcessingState.Pending), ProcessingState.Failed, true, false, "The pipeline returned in the non-terminal state <Pending>.", RunOutcomeKind.Completed],
            [new RunOutcome.Completed(ProcessingState.Running), ProcessingState.Failed, true, false, "The pipeline returned in the non-terminal state <Running>.", RunOutcomeKind.Completed],
            [new RunOutcome.TimedOut(), ProcessingState.Cancelled, false, false, "Job timed out after 00:05:00.", RunOutcomeKind.TimedOut],
            [new RunOutcome.ShutDown(), ProcessingState.Cancelled, false, false, "host shutdown", RunOutcomeKind.ShutDown],
            [new RunOutcome.Interrupted("The protocol could not record it."), ProcessingState.Cancelled, false, false, "The protocol could not record it.", RunOutcomeKind.Interrupted],
            [new RunOutcome.Crashed("My Dog ate the Storage Disk"), ProcessingState.Failed, true, false, "My Dog ate the Storage Disk", RunOutcomeKind.Crashed],
        ];

    // How a test ends a job that is held, from its pipeline or its preflight.
    public enum JobEnd
    {
        RunSucceeded,
        PreflightFailed,
        PreflightInterrupted,
    }

    // An answer to a start input the start refuses, and why.
    public enum RefusedAnswer
    {
        AssetOfAnotherOrganisation,
        AssetOfAnotherMandate,
        AssetOfADeletedDelivery,
        UnknownAsset,
        WithoutAsset,
        UndeclaredStartInput,
        StartInputOfAnotherType,
        MachineClient,
        Anonymous,
    }

    [TestInitialize]
    public void Initialize()
    {
        database = new FlakyDatabase();
        context = AssemblyInitialize.DbFixture.GetTestContext(database);
        uploadRoot = Path.Combine(Path.GetTempPath(), $"geopilot-lifecycle-test-{Guid.NewGuid():N}");
        uploadStorage = new DirectUploadStorage(Options.Create(new UploadDirectOptions { Directory = uploadRoot }), Mock.Of<ILogger<DirectUploadStorage>>());
        uploadStore = new UploadStore(context);
        jobStore = new ProcessingJobStore();

        preflightQueue = Channel.CreateUnbounded<PreflightRequest>();
        pipelineFactory = new Mock<IPipelineFactory>();
        pipelineFactory.SetupGet(f => f.Pipelines).Returns([new PipelineConfig { Id = PipelineId, DisplayName = PipelineName, Steps = [] }]);
        pipelineFactory.Setup(f => f.GetDefinitionSnapshotJson(It.IsAny<string>())).Returns("{}");
        recorder = new Recorder(context, pipelineFactory.Object, uploadStorage, Mock.Of<IHttpContextAccessor>(), Mock.Of<ILogger<Recorder>>());

        var orchestration = new UploadOrchestrationService(
            uploadStorage, Mock.Of<IUploadScanService>(), jobStore, uploadStore, AssemblyInitialize.TestDirectoryProvider, Options.Create(new UploadOptions()), Mock.Of<ILogger<UploadOrchestrationService>>());

        // Mocked, so the tests see when and for whom geopilot creates a delivery; creating is tested on its own.
        creationService = new Mock<IDeliveryCreationService>();
        creationService
            .Setup(d => d.CreateAsync(It.IsAny<Guid>(), It.IsAny<DeliveryFields>(), It.IsAny<Supplier>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeliveryCreationResult(DeliveryCreationStatus.Created, DeliveryId: 42));

        services = new ServiceCollection()
            .AddSingleton(context)
            .AddSingleton<IUploadStore>(uploadStore)
            .AddSingleton<IRecorder>(recorder)
            .AddSingleton<IUploadOrchestrationService>(orchestration)
            .AddSingleton(creationService.Object)
            .BuildServiceProvider();

        lifecycle = CreateLifecycle(refMappingEnabled: false);

        mandate = new Mandate { Name = TestHelpers.Localized(nameof(JobLifecycleTest)), Key = mandateKey, FileTypes = [".xtf"], PipelineId = PipelineId };
        context.Mandates.Add(mandate);
        var user = context.Users.Add(new User { AuthIdentifier = Guid.NewGuid().ToString() }).Entity;
        context.SaveChanges();
        supplier = Supplier.ForUser(user.Id);
    }

    [TestCleanup]
    public void Cleanup()
    {
        services.Dispose();
        context.Dispose();
        if (Directory.Exists(uploadRoot))
            Directory.Delete(uploadRoot, true);
    }

    /// <summary>
    /// Stands in for a database that goes away for some statements: every command <see cref="Fails"/> picks fails before
    /// it reaches the database, as on a lost connection, so the transaction of the test stays usable. Every command
    /// <see cref="Stalls"/> picks first waits for its cancellation, up to a minute, as on a database that does not answer.
    /// </summary>
    private sealed class FlakyDatabase : DbCommandInterceptor
    {
        public Func<string, bool>? Fails { get; set; }

        public Func<string, bool>? Stalls { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await StallOrFailIfPickedAsync(command, cancellationToken);
            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await StallOrFailIfPickedAsync(command, cancellationToken);
            return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private async Task StallOrFailIfPickedAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (Stalls?.Invoke(command.CommandText) == true)
                await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken);

            if (Fails?.Invoke(command.CommandText) == true)
                throw new NpgsqlException("The connection to the database was lost.", new TimeoutException());
        }
    }

    [TestMethod]
    public async Task StartCreatesAPendingJobAndHandsItToThePreflight()
    {
        var upload = await CreateUploadAsync();
        var pipeline = SetupPipeline();

        var job = await StartJobAsync(upload, supplier);

        Assert.AreEqual(ProcessingState.Pending, job.State);
        Assert.AreSame(pipeline.Object, job.Pipeline);
        Assert.AreEqual(mandate.Id, job.MandateId);
        Assert.IsNull(job.DeliveryIntent, "Without delivery fields the delivery is created by hand, if at all.");
        Assert.AreEqual(job, jobStore.GetJob(job.Id));

        Assert.IsTrue(preflightQueue.Reader.TryRead(out var request), "The preflight must be asked to check the job.");
        Assert.AreEqual(new PreflightRequest(job.Id, upload.Id), request);

        var run = await ReadRunAsync(job.Id);
        Assert.IsNull(run.TerminalState);
        Assert.AreEqual(supplier.UserId, run.UserId, "The protocol must name who started the job.");
        await AssertUploadKeptAsync(upload.Id, true);
        pipeline.Verify(p => p.Dispose(), Times.Never, "The run still needs the pipeline.");
    }

    [TestMethod]
    [DataRow(true, PermissionToDeliver.Permitted)]
    [DataRow(false, PermissionToDeliver.NotPermitted)]
    public async Task StartRecordsWhetherTheStarterMayDeliver(bool mayDeliver, PermissionToDeliver expectedPermission)
    {
        var upload = await CreateUploadAsync();
        SetupPipeline();

        var job = await StartJobAsync(upload, supplier, mayDeliver);

        // Both values, because a value fixed on the way to the job would pass with true alone.
        Assert.AreEqual(mayDeliver, job.MayDeliver);
        Assert.AreEqual(mayDeliver, jobStore.GetJob(job.Id)!.MayDeliver);
        Assert.AreEqual(expectedPermission, (await ReadRunAsync(job.Id)).PermissionToDeliver, "The protocol keeps it beyond the job's retention and a restart.");
    }

    [TestMethod]
    public async Task StartBindsTheDeliveryIntentToTheJob()
    {
        var upload = await CreateUploadAsync();
        SetupPipeline();

        var job = await StartJobAsync(upload, supplier, deliveryFields: Fields);

        // Bound when the job is created, so no run can end before geopilot knows to create its delivery.
        Assert.AreEqual(new DeliveryIntent(supplier, mandateKey, Fields), job.DeliveryIntent);
    }

    [TestMethod]
    public async Task StartBindsTheChosenFileOfAnEarlierDeliveryAndRecordsEveryStartInput()
    {
        var (_, own, _) = SetupStartInputs();
        var upload = await CreateUploadAsync();
        SetupPipeline();

        var job = await StartJobAsync(upload, supplier, startInputAnswers: new Dictionary<string, StartInputAnswerRequest> { [StartInputId] = new(own.Id) });

        var chosen = job.StartInputs[StartInputId];
        Assert.HasCount(1, job.StartInputs, "A start input without an answer has no entry.");
        Assert.AreEqual(own.Id, chosen.AssetId);
        Assert.AreEqual(own.Delivery.Id, chosen.DeliveryId);
        Assert.AreEqual(own.Delivery.JobId, chosen.DeliveryJobId, "The run reads the file from the directory of its delivery.");
        Assert.AreEqual("previous.xtf", chosen.StoredFileName);
        Assert.AreEqual("abcd", chosen.Sha256);

        context.ChangeTracker.Clear();
        var recorded = (await context.Recordings.Include(r => r.StartInputs).SingleAsync(r => r.JobId == job.Id)).StartInputs.OrderBy(s => s.StartInputId, StringComparer.Ordinal).ToList();
        Assert.HasCount(2, recorded, "The protocol holds every start input the pipeline declares.");
        Assert.AreEqual<(string, int?, int?, string?, string?)>((StartInputId, own.Delivery.Id, own.Id, "previous.xtf", "abcd"), (recorded[0].StartInputId, recorded[0].DeliveryId, recorded[0].AssetId, recorded[0].FileName, recorded[0].Sha256));
        Assert.AreEqual<(string, int?, int?, string?, string?)>(("unanswered", null, null, null, null), (recorded[1].StartInputId, recorded[1].DeliveryId, recorded[1].AssetId, recorded[1].FileName, recorded[1].Sha256));
    }

    [TestMethod]
    [DataRow(RefusedAnswer.AssetOfAnotherOrganisation)]
    [DataRow(RefusedAnswer.AssetOfAnotherMandate)]
    [DataRow(RefusedAnswer.AssetOfADeletedDelivery)]
    [DataRow(RefusedAnswer.UnknownAsset)]
    [DataRow(RefusedAnswer.WithoutAsset)]
    [DataRow(RefusedAnswer.UndeclaredStartInput)]
    [DataRow(RefusedAnswer.StartInputOfAnotherType)]
    [DataRow(RefusedAnswer.MachineClient)]
    [DataRow(RefusedAnswer.Anonymous)]
    public async Task StartRefusesAnAnswerTheStarterMayNotGive(RefusedAnswer refused)
    {
        var (ownOrganisation, own, foreign) = SetupStartInputs();
        var client = context.AddClientIn(ownOrganisation);
        var upload = await CreateUploadAsync();
        SetupPipeline();

        var (startedBy, startInputId, answer) = refused switch
        {
            RefusedAnswer.AssetOfAnotherOrganisation => (supplier, StartInputId, new StartInputAnswerRequest(foreign.Id)),
            RefusedAnswer.AssetOfAnotherMandate => (supplier, StartInputId, new StartInputAnswerRequest(AddDeliveredFileOnAnotherMandate(ownOrganisation).Id)),
            RefusedAnswer.AssetOfADeletedDelivery => (supplier, StartInputId, new StartInputAnswerRequest(DeleteDeliveryOf(own).Id)),
            RefusedAnswer.UnknownAsset => (supplier, StartInputId, new StartInputAnswerRequest(int.MaxValue)),
            RefusedAnswer.WithoutAsset => (supplier, StartInputId, new StartInputAnswerRequest(AssetId: null)),
            RefusedAnswer.UndeclaredStartInput => (supplier, "other_state", new StartInputAnswerRequest(own.Id)),
            RefusedAnswer.StartInputOfAnotherType => (supplier, DeclareStartInputOfAnotherType(), new StartInputAnswerRequest(own.Id)),
            RefusedAnswer.MachineClient => (Supplier.ForClient(client.Id), StartInputId, new StartInputAnswerRequest(own.Id)),
            RefusedAnswer.Anonymous => ((Supplier?)null, StartInputId, new StartInputAnswerRequest(own.Id)),
            _ => throw new ArgumentOutOfRangeException(nameof(refused), refused, null),
        };

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => StartJobAsync(upload, startedBy, startInputAnswers: new Dictionary<string, StartInputAnswerRequest> { [startInputId] = answer }));

        // An asset of another organisation gets the answer of one that does not exist, so it reveals nothing.
        var expectedMessage = refused switch
        {
            RefusedAnswer.UndeclaredStartInput => $"The pipeline of mandate <{mandate.Id}> declares no start input <other_state>.",
            RefusedAnswer.StartInputOfAnotherType => $"The start input <{startInputId}> takes no answer at the start.",
            RefusedAnswer.WithoutAsset => $"The answer to start input <{StartInputId}> names no asset.",
            _ => $"The asset <{answer.AssetId}> cannot be chosen for start input <{StartInputId}>.",
        };
        Assert.AreEqual(expectedMessage, exception.Message);
        await AssertStartLeftNoJobAsync(upload.Id);
        Assert.IsFalse(await context.Recordings.AnyAsync(r => r.UploadId == upload.Id), "A refused start must not write a run.");
    }

    [TestMethod]
    public async Task StartRefusesADeliveryIntentWithoutASupplier()
    {
        var upload = await CreateUploadAsync();
        SetupPipeline();

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => StartJobAsync(upload, startedBy: null, deliveryFields: Fields));

        await AssertStartLeftNoJobAsync(upload.Id);
    }

    [TestMethod]
    public async Task StartRefusesAnUploadWhoseSessionIsGone()
    {
        // Read by the caller, then released, for instance at the end of an earlier run on another instance.
        var upload = await CreateUploadAsync();
        Assert.IsTrue(await uploadStore.RemoveUploadAsync(upload.Id));
        SetupPipeline();

        var exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() => StartJobAsync(upload));

        // What ProcessingService answers for an unknown upload, which the controller turns into 404.
        Assert.AreEqual(new ArgumentException($"Upload with id <{upload.Id}> not found.", "uploadId").Message, exception.Message);
        Assert.AreEqual("uploadId", exception.ParamName);
        Assert.IsEmpty(jobStore.GetJobIds(), "A failed start must not leave a job behind.");
        Assert.IsEmpty(lifecycle.HeldJobIds);
        Assert.IsFalse(preflightQueue.Reader.TryRead(out _), "A job that never started must not reach the preflight.");
        pipelineFactory.Verify(f => f.CreatePipeline(PipelineId, It.IsAny<Guid>()), Times.Never);
        Assert.IsFalse(await context.Recordings.AnyAsync(r => r.UploadId == upload.Id), "A refused start must not write a run.");
    }

    [TestMethod]
    public void JobBindingsHoldNoRefMappingWithoutTheSwitch()
    {
        var bindings = lifecycle.CreateJobBindings(Guid.NewGuid());

        Assert.IsNull(bindings.Create(typeof(IRefMappings), new BindingParameter("validation", "refMappings")), "Without the switch the processes do not get bound ref mappings.");
    }

    [TestMethod]
    public async Task RefMappingIsReadWhenAStepAsksForItNotWhenItIsCreated()
    {
        lifecycle = CreateLifecycle(refMappingEnabled: true);
        var refMappings = CreateRefMappings(lifecycle.CreateJobBindings(Guid.NewGuid()), "validation");

        // Added after the binding exists, so it shows only if creating the binding read nothing.
        var entry = await AddRefMappingAsync();
        var entries = await refMappings.GetEntriesAsync(CancellationToken.None);

        // Filtered by scope: the test database is shared with tests running in parallel.
        var mapping = Assert.ContainsSingle(entries.Where(e => e.Scope == entry.Scope));
        CollectionAssert.AreEqual(entry.RefDataUris, mapping.RefDataUris.ToList());
        Assert.AreEqual(entry.Comment, mapping.Comment);
    }

    [TestMethod]
    public async Task StepsOfAProcessingGetTheEntriesOfItsFirstRead()
    {
        var entry = await AddRefMappingAsync();
        lifecycle = CreateLifecycle(refMappingEnabled: true);
        var bindings = lifecycle.CreateJobBindings(Guid.NewGuid());
        var first = CreateRefMappings(bindings, "validation");
        var second = CreateRefMappings(bindings, "revalidation");

        await first.GetEntriesAsync(CancellationToken.None);
        entry.Comment = "changed in the admin portal";
        await context.SaveChangesAsync();
        var entries = await second.GetEntriesAsync(CancellationToken.None);

        Assert.AreNotSame(first, second, "Each step gets an instance of its own.");
        Assert.AreEqual("Sauge", Assert.ContainsSingle(entries.Where(e => e.Scope == entry.Scope)).Comment);
    }

    [TestMethod]
    public async Task EachStepRecordsWhatItReadOnceAndUncut()
    {
        // Longer than the 500 characters at which the runtime cuts the values it renders.
        var entry = await AddRefMappingAsync(comment: new string('x', 600));
        var upload = await CreateUploadAsync();
        SetupPipeline(StepMock("validation"), StepMock("revalidation"));
        lifecycle = CreateLifecycle(refMappingEnabled: true);
        var job = await StartJobAsync(upload);
        var bindings = lifecycle.CreateJobBindings(job.Id);
        var validation = CreateRefMappings(bindings, "validation");

        await validation.GetEntriesAsync(CancellationToken.None);
        await validation.GetEntriesAsync(CancellationToken.None);
        await CreateRefMappings(bindings, "revalidation").GetEntriesAsync(CancellationToken.None);

        foreach (var stepId in new[] { "validation", "revalidation" })
        {
            var input = Assert.ContainsSingle(await ReadInputsAsync(job.Id, stepId), $"Step <{stepId}> records its read once.");
            Assert.AreEqual(("refMappings", InputOrigin.Binding, "refMapping", InputKind.Value), (input.Parameter, input.Origin, input.Reference, input.Kind));

            // Filtered by scope: the test database is shared with tests running in parallel.
            using var value = JsonDocument.Parse(input.Value ?? string.Empty);
            var recorded = Assert.ContainsSingle(value.RootElement.EnumerateArray().Where(e => e.GetProperty("scope").GetString() == entry.Scope));
            CollectionAssert.AreEqual(entry.RefDataUris, recorded.GetProperty("refDataUris").EnumerateArray().Select(uri => uri.GetString()).ToList());
            Assert.AreEqual(entry.Comment, recorded.GetProperty("comment").GetString());
        }
    }

    [TestMethod]
    public async Task StartRefusesAPipelineThatIsNotInTheDefinition()
    {
        var upload = await CreateUploadAsync();
        SetupPipeline();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => lifecycle.StartAsync(upload, mandate, "pipe_gone", supplier, mayDeliver: true, deliveryFields: null, new Dictionary<string, StartInputAnswerRequest>()));

        await AssertStartLeftNoJobAsync(upload.Id);
        Assert.IsFalse(await context.Recordings.AnyAsync(r => r.UploadId == upload.Id), "A refused start must not write a run.");
    }

    [TestMethod]
    public async Task StartEndsTheProcessingWhenThePipelineCannotBeCreated()
    {
        var upload = await CreateUploadAsync();

        // How reflection hands on what the constructor of a processor threw.
        pipelineFactory
            .Setup(f => f.CreatePipeline(PipelineId, It.IsAny<Guid>()))
            .Throws(new TargetInvocationException(new InvalidOperationException("The processor found no configuration.")));

        var job = await StartJobAsync(upload, supplier);

        Assert.AreEqual(ProcessingState.Failed, job.State);
        Assert.IsNull(job.Pipeline);
        Assert.IsEmpty(jobStore.GetJobIds(), "Only the protocol is left of the processing.");
        Assert.IsEmpty(lifecycle.HeldJobIds);
        Assert.IsFalse(preflightQueue.Reader.TryRead(out _), "A processing without a pipeline must not reach the preflight.");

        var run = await ReadRunAsync(job.Id);
        Assert.AreEqual(ProcessingState.Failed, run.TerminalState);
        Assert.AreEqual(RunOutcomeKind.Crashed, run.RunOutcome);
        Assert.AreEqual("The pipeline <pipe_a> could not be created: The processor found no configuration.", run.FailureReason);
        Assert.AreEqual(PipelineName, run.PipelineDisplayName);
        Assert.AreEqual(supplier.UserId, run.UserId);
        Assert.IsFalse(await context.Recordings.Where(r => r.Id == run.Id).SelectMany(r => r.Steps).AnyAsync(), "A pipeline that does not exist has no steps.");
        await AssertUploadKeptAsync(upload.Id, false);
    }

    [TestMethod]
    public async Task StartLeavesNoJobWhenItCannotRecordTheEndOfAPipelineThatCannotBeCreated()
    {
        var upload = await CreateUploadAsync();
        pipelineFactory
            .Setup(f => f.CreatePipeline(PipelineId, It.IsAny<Guid>()))
            .Throws(new InvalidOperationException("The processor found no configuration."));

        // The database goes away right after the start record, through every attempt of the terminal write.
        database.Fails = sql => sql.StartsWith("UPDATE", StringComparison.Ordinal) && sql.Contains("\"TerminalState\"", StringComparison.Ordinal);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => StartJobAsync(upload));
        database.Fails = null;

        await AssertStartLeftNoJobAsync(upload.Id);
    }

    [TestMethod]
    public async Task StartLeavesNoJobWhenTheStartRecordCannotBeWritten()
    {
        var upload = await CreateUploadAsync();
        var pipeline = SetupPipeline();
        pipelineFactory
            .Setup(f => f.GetDefinitionSnapshotJson(PipelineId))
            .Throws(new InvalidOperationException("The definition snapshot could not be read."));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => StartJobAsync(upload));

        await AssertStartLeftNoJobAsync(upload.Id);
        pipeline.Verify(p => p.Dispose(), Times.Once, "The pipeline of a job that never started must not leak.");
    }

    [TestMethod]
    [DataRow(false, ProcessingState.Pending, DisplayName = "First job still in its preflight")]
    [DataRow(true, ProcessingState.Running, DisplayName = "First job running")]
    public async Task StartRefusesASecondJobForTheSameUpload(bool passPreflight, ProcessingState firstState)
    {
        var (firstId, uploadId, pipeline) = await CreateJobAsync(passPreflight);
        var upload = await uploadStore.GetUploadAsync(uploadId);
        Assert.IsNotNull(upload);
        Assert.IsTrue(preflightQueue.Reader.TryRead(out _));

        await Assert.ThrowsExactlyAsync<JobAlreadyActiveException>(() => StartJobAsync(upload));

        Assert.HasCount(1, jobStore.GetJobIds());
        Assert.AreEqual(firstState, jobStore.GetJob(firstId)!.State);
        Assert.IsFalse(preflightQueue.Reader.TryRead(out _), "The refused start must not reach the preflight.");
        pipelineFactory.Verify(f => f.CreatePipeline(PipelineId, It.IsAny<Guid>()), Times.Once);
        pipeline.Verify(p => p.Dispose(), Times.Never, "The refusal must leave the active job alone.");
    }

    [TestMethod]
    public async Task StartAcceptsTheUploadAgainAfterACancelledRun()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync();
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.TimedOut(), CancellationToken.None);
        var upload = await uploadStore.GetUploadAsync(uploadId);
        Assert.IsNotNull(upload, "A cancelled run keeps its upload for another start.");

        SetupPipeline();
        var second = await StartJobAsync(upload);

        Assert.AreNotEqual(jobId, second.Id);
        Assert.AreEqual(ProcessingState.Pending, second.State);
        Assert.AreEqual(ProcessingState.Cancelled, jobStore.GetJob(jobId)!.State);
    }

    [TestMethod]
    public async Task SecondStartOfTheSameUploadIsRefused()
    {
        var (firstId, uploadId, _) = await CreateJobAsync(passPreflight: false);
        var upload = await uploadStore.GetUploadAsync(uploadId);
        Assert.IsNotNull(upload);

        // Another instance on the same database, whose memory knows nothing of the first job. One connection only: the
        // transaction of the test hides its rows from every other one, so the race of two connections is the smoke test's.
        var otherStore = new ProcessingJobStore();
        var otherQueue = Channel.CreateUnbounded<PreflightRequest>();
        var otherInstance = CreateLifecycle(refMappingEnabled: false, otherStore, otherQueue.Writer);

        await Assert.ThrowsExactlyAsync<JobAlreadyActiveException>(() => otherInstance.StartAsync(upload, mandate, PipelineId, supplier: null, mayDeliver: true, deliveryFields: null, new Dictionary<string, StartInputAnswerRequest>()));

        Assert.IsEmpty(otherStore.GetJobIds(), "A refused start must not leave a job behind.");
        Assert.IsEmpty(otherInstance.HeldJobIds);
        Assert.IsFalse(otherQueue.Reader.TryRead(out _), "A refused start must not reach the preflight.");
        Assert.AreEqual(1, await context.Recordings.CountAsync(r => r.UploadId == uploadId), "A refused start must not write a run.");
        Assert.Contains(firstId, lifecycle.HeldJobIds, "The refusal must leave the first job alone.");
    }

    [TestMethod]
    public async Task DeadRunDoesNotBlockTheUpload()
    {
        var (firstId, uploadId, _) = await CreateJobAsync(passPreflight: false);
        var upload = await uploadStore.GetUploadAsync(uploadId);
        Assert.IsNotNull(upload);

        // Nobody refreshed the heartbeat for longer than Liveness.DeadAfter. The memory of this instance still holds the
        // first job as pending, but the database decides.
        await SetHeartbeatAgeAsync(firstId, Liveness.DeadAfter + TimeSpan.FromMinutes(1));
        SetupPipeline();

        var second = await StartJobAsync(upload);

        Assert.AreNotEqual(firstId, second.Id);
        Assert.AreEqual(ProcessingState.Pending, second.State);
        Assert.AreEqual(2, await context.Recordings.CountAsync(r => r.UploadId == uploadId));
    }

    [TestMethod]
    public async Task SettledRunDoesNotBlockTheUpload()
    {
        // A run from the web that timed out: it keeps its upload, and its end confirmed it with a fresh heartbeat.
        var (firstId, uploadId, pipeline) = await CreateJobAsync();
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.TimedOut(), CancellationToken.None);
        var upload = await uploadStore.GetUploadAsync(uploadId);
        Assert.IsNotNull(upload);
        Assert.IsTrue(await HeartbeatIsNowAsync(firstId), "Its terminal state frees the upload, not an old heartbeat.");

        var otherInstance = CreateLifecycle(refMappingEnabled: false, new ProcessingJobStore(), Channel.CreateUnbounded<PreflightRequest>().Writer);
        SetupPipeline();
        var second = await otherInstance.StartAsync(upload, mandate, PipelineId, supplier: null, mayDeliver: true, deliveryFields: null, new Dictionary<string, StartInputAnswerRequest>());

        Assert.AreEqual(ProcessingState.Pending, second.State);
        Assert.Contains(second.Id, otherInstance.HeldJobIds);
    }

    [TestMethod]
    [DynamicData(nameof(RunOutcomes))]
    public async Task RunFinishedCarriesOutTheConsequences(RunOutcome outcome, ProcessingState expectedState, bool uploadReleased, bool created, string? expectedReason, RunOutcomeKind expectedRunOutcome)
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);

        await lifecycle.RunFinishedAsync(pipeline.Object, outcome, CancellationToken.None);

        var job = jobStore.GetJob(jobId)!;
        Assert.AreEqual(expectedState, job.State);
        Assert.IsNotNull(job.FinishedAt);
        await AssertUploadKeptAsync(uploadId, !uploadReleased);
        creationService.Verify(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()), created ? Times.Once() : Times.Never());

        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(expectedState, run.TerminalState);
        Assert.AreEqual(expectedReason, run.FailureReason);
        Assert.AreEqual(expectedRunOutcome, run.RunOutcome);

        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task RunFinishedRecordsAnAbortedRunAsInterrupted()
    {
        var (jobId, _, pipeline) = await CreateJobAsync();

        // The run still lives, but its instance aborted the job before it reported its end.
        lifecycle.Abort([jobId], "aborted by the test");
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ProcessingState.Cancelled, run.TerminalState);
        Assert.AreEqual("aborted by the test", run.FailureReason);
        Assert.AreEqual(RunOutcomeKind.Interrupted, run.RunOutcome, "The protocol keeps how the job ended, not what its run reported.");
    }

    [TestMethod]
    public async Task RunFinishedKeepsItsOutcomeWhenTheCreationThrows()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);
        creationService
            .Setup(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The database went away."));

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        // A failing creation is guarded on its own: the run stays successful and the consequences after it run.
        // The attempt learns of it, instead of reporting a delivery in progress until the job is retired.
        var job = jobStore.GetJob(jobId)!;
        Assert.AreEqual(ProcessingState.Success, job.State);
        Assert.AreEqual("The delivery could not be created because of an unexpected error.", job.DeliveryFailure);
        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ProcessingState.Success, run.TerminalState);
        Assert.AreEqual("The delivery could not be created because of an unexpected error.", run.DeliveryFailure);
        await AssertUploadKeptAsync(uploadId, false);
        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    [DynamicData(nameof(CreationResults))]
    public async Task RunFinishedRecordsWhyTheDeliveryFailed(DeliveryCreationResult result, string? expectedFailure)
    {
        var (jobId, _, pipeline) = await CreateJobAsync(withDeliveryIntent: true);
        creationService
            .Setup(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        // A created or adopted delivery is its own record, and data that did not pass is a rejected attempt, not a
        // failed creation. Every other refusal is the one thing the caller of the attempt gets to read, and the
        // protocol keeps it beyond the job's retention.
        Assert.AreEqual(expectedFailure, jobStore.GetJob(jobId)!.DeliveryFailure);
        Assert.AreEqual(expectedFailure, (await ReadRunAsync(jobId)).DeliveryFailure);
    }

    [TestMethod]
    public async Task RunFinishedCreatesNothingWithoutADeliveryIntent()
    {
        var (_, _, pipeline) = await CreateJobAsync();

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        creationService.Verify(
            d => d.CreateAsync(It.IsAny<Guid>(), It.IsAny<DeliveryFields>(), It.IsAny<Supplier>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "A run started from the web interface is created by hand, if at all.");
    }

    [TestMethod]
    [DataRow(false, DisplayName = "Started on the web")]
    [DataRow(true, DisplayName = "Attempt of a machine delivery")]
    public async Task RunFinishedReleasesTheUploadOfARunNobodyMayDeliver(bool withDeliveryIntent)
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(mayDeliver: false, withDeliveryIntent: withDeliveryIntent);
        creationService
            .Setup(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeliveryCreationResult(DeliveryCreationStatus.JobNotPermitted, Message: DeliveryCreationResult.DescribeNotPermitted(jobId)));

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        // Nothing was staged for it, so its upload goes at the end of the run like that of any deliverable one. The
        // protocol keeps no reason for an attempt nobody may deliver, whose terminal state settles it.
        Assert.AreEqual(ProcessingState.Success, jobStore.GetJob(jobId)!.State);
        await AssertUploadKeptAsync(uploadId, false);
    }

    [TestMethod]
    public async Task RunFinishedKeepsTheUploadOfAnAttemptWhoseAnswerIsLost()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);
        creationService
            .Setup(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The database went away."));

        // The database goes away right after the terminal write: neither the delivery nor the reason it failed reaches it.
        database.Fails = sql => sql.StartsWith("UPDATE", StringComparison.Ordinal) && sql.Contains("\"DeliveryFailure\" =", StringComparison.Ordinal);
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);
        database.Fails = null;

        // Such an attempt reads dead three minutes later, and its upload can be started again.
        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ProcessingState.Success, run.TerminalState);
        Assert.IsNull(run.DeliveryFailure);
        await AssertUploadKeptAsync(uploadId, true);
    }

    [TestMethod]
    public async Task RunFinishedReleasesTheUploadWhenDisposingThePipelineFails()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync();
        pipeline.Setup(p => p.Dispose()).Throws(new IOException("The directory is not empty."));

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Failed), CancellationToken.None);

        Assert.AreEqual(ProcessingState.Failed, (await ReadRunAsync(jobId)).TerminalState);
        await AssertUploadKeptAsync(uploadId, false);
    }

    [TestMethod]
    public async Task RunFinishedStillCleansUpAJobThatAlreadyEnded()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync();
        Assert.IsTrue(jobStore.TryMarkAsFailed(jobId), "The job ends before its run reports.");

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        // The rejected transition only logs: the job keeps the state it reached, and the pipeline and the upload still go.
        Assert.AreEqual(ProcessingState.Failed, jobStore.GetJob(jobId)!.State);
        await AssertUploadKeptAsync(uploadId, false);
        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task PreflightPassedQueuesTheJobAndRecordsTheScan()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(passPreflight: false);

        await lifecycle.PreflightPassedAsync(jobId, new ScanResult(true), []);

        var job = jobStore.GetJob(jobId)!;
        Assert.AreEqual(ProcessingState.Running, job.State);
        Assert.IsNull(job.FinishedAt, "A queued job has not finished.");
        await AssertUploadKeptAsync(uploadId, true);

        Assert.IsTrue(jobStore.ProcessingQueue.TryRead(out var workItem), "The job must be queued for its run.");
        Assert.AreSame(pipeline.Object, workItem.Pipeline);

        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ScanState.Clean, run.ScanState);
        Assert.IsNull(run.TerminalState);

        pipeline.Verify(p => p.Dispose(), Times.Never, "The run still needs the pipeline.");
    }

    [TestMethod]
    public async Task PreflightFailedFailsTheJobAndReleasesItsUpload()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(passPreflight: false);

        await lifecycle.PreflightFailedAsync(jobId, "IncompleteUpload: File missing.", null, CancellationToken.None);

        var job = jobStore.GetJob(jobId)!;
        Assert.AreEqual(ProcessingState.Failed, job.State);
        Assert.IsNotNull(job.FinishedAt);
        await AssertUploadKeptAsync(uploadId, false);

        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ProcessingState.Failed, run.TerminalState);
        Assert.AreEqual("IncompleteUpload: File missing.", run.FailureReason);
        Assert.IsNull(run.RunOutcome, "No run took place, so there is no run outcome.");

        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task PreflightFailedRecordsTheThreatItFound()
    {
        var (jobId, _, _) = await CreateJobAsync(passPreflight: false);

        await lifecycle.PreflightFailedAsync(jobId, "ThreatDetected: The uploaded files could not be processed.", new ScanResult(false, "eicar.xtf: Win.Test.EICAR_HDB-1"), CancellationToken.None);

        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ScanState.ThreatDetected, run.ScanState);
        Assert.AreEqual("eicar.xtf: Win.Test.EICAR_HDB-1", run.ScanDetails);
    }

    [TestMethod]
    public async Task PreflightFailedStillCleansUpAJobThatAlreadyEnded()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(passPreflight: false);
        Assert.IsTrue(jobStore.TryMarkAsFailed(jobId), "The job moves on before the preflight reports its failure.");

        await lifecycle.PreflightFailedAsync(jobId, "IncompleteUpload: File missing.", null, CancellationToken.None);

        // The rejected transition only logs: the pipeline and the upload still go.
        await AssertUploadKeptAsync(uploadId, false);
        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task PreflightInterruptedCancelsTheJobAndKeepsItsUpload()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(passPreflight: false);

        await lifecycle.PreflightInterruptedAsync(jobId, "The protocol could not record it.", CancellationToken.None);

        var job = jobStore.GetJob(jobId)!;
        Assert.AreEqual(ProcessingState.Cancelled, job.State);
        Assert.IsNotNull(job.FinishedAt);
        await AssertUploadKeptAsync(uploadId, true);

        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ProcessingState.Cancelled, run.TerminalState);
        Assert.AreEqual("The protocol could not record it.", run.FailureReason);
        Assert.AreEqual(RunOutcomeKind.Interrupted, run.RunOutcome);

        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task PreflightFailedTakesOverWhenQueueingTheJobFails()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => lifecycle.PreflightPassedAsync(jobId, new ScanResult(true), []));
        await lifecycle.PreflightFailedAsync(jobId, "The job could not be queued.", new ScanResult(true), CancellationToken.None);

        Assert.AreEqual(ProcessingState.Failed, jobStore.GetJob(jobId)!.State);
        await AssertUploadKeptAsync(uploadId, false);
        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task RunFinishedRecordsTheTerminalStateBeforeCreatingTheDelivery()
    {
        var (jobId, _, pipeline) = await CreateJobAsync(withDeliveryIntent: true);
        ProcessingState? terminalStateWhenCreating = null;
        creationService
            .Setup(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                terminalStateWhenCreating = (await ReadRunAsync(jobId)).TerminalState;
                return new DeliveryCreationResult(DeliveryCreationStatus.Created, DeliveryId: 42);
            });

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        creationService.Verify(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()), Times.Once);
        Assert.AreEqual(ProcessingState.Success, terminalStateWhenCreating, "The delivery gate reads the terminal state, so it must be written first.");
    }

    [TestMethod]
    public async Task JobIsHeldUntilItsConsequencesAreCarriedOut()
    {
        var (finishedId, _, finishedPipeline) = await CreateJobAsync();
        var (failedId, _, _) = await CreateJobAsync(passPreflight: false);
        var (interruptedId, _, _) = await CreateJobAsync(passPreflight: false);
        CollectionAssert.IsSubsetOf(new[] { finishedId, failedId, interruptedId }, lifecycle.HeldJobIds.ToArray());

        await lifecycle.RunFinishedAsync(finishedPipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);
        Assert.DoesNotContain(finishedId, lifecycle.HeldJobIds);

        await lifecycle.PreflightFailedAsync(failedId, "IncompleteUpload: File missing.", null, CancellationToken.None);
        Assert.DoesNotContain(failedId, lifecycle.HeldJobIds);

        await lifecycle.PreflightInterruptedAsync(interruptedId, "The protocol could not record it.", CancellationToken.None);
        Assert.IsEmpty(lifecycle.HeldJobIds);

        var upload = await CreateUploadAsync();
        SetupPipeline();
        pipelineFactory
            .Setup(f => f.GetDefinitionSnapshotJson(PipelineId))
            .Throws(new InvalidOperationException("The definition snapshot could not be read."));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => StartJobAsync(upload));
        Assert.IsEmpty(lifecycle.HeldJobIds, "A start that failed holds no job.");
    }

    [TestMethod]
    public async Task StartHoldsTheJobOnlyOnceItsStartIsRecorded()
    {
        var upload = await CreateUploadAsync();
        SetupPipeline();
        IReadOnlyCollection<Guid>? heldWhileRecording = null;
        pipelineFactory
            .Setup(f => f.GetDefinitionSnapshotJson(PipelineId))
            .Returns(() =>
            {
                heldWhileRecording = lifecycle.HeldJobIds;
                return "{}";
            });

        var job = await StartJobAsync(upload);

        // A held job without its run in the database would look dead to the heartbeat, which would abort it.
        Assert.IsNotNull(heldWhileRecording, "The recorder reads the definition while it writes the start record.");
        Assert.IsEmpty(heldWhileRecording);
        Assert.Contains(job.Id, lifecycle.HeldJobIds);
    }

    [TestMethod]
    public async Task AbortedJobKeepsItsUploadWhateverItsOutcome()
    {
        var (finishedId, finishedUploadId, finishedPipeline) = await CreateJobAsync();
        var (failedId, failedUploadId, _) = await CreateJobAsync(passPreflight: false);

        // The abort comes after the outcome was decided, while its consequences are carried out.
        lifecycle.Abort([finishedId, failedId], "heartbeat lost");
        await lifecycle.RunFinishedAsync(finishedPipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);
        await lifecycle.PreflightFailedAsync(failedId, "IncompleteUpload: File missing.", null, CancellationToken.None);

        // Another instance may already process the same upload again.
        await AssertUploadKeptAsync(finishedUploadId, true);
        await AssertUploadKeptAsync(failedUploadId, true);
    }

    [TestMethod]
    public async Task AbortedAttemptGetsNoDeliveryAndKeepsItsUpload()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);

        // The abort comes after the run's last check, before its end is carried out, while the run still lives.
        lifecycle.Abort([jobId], "database unreachable");
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        // The run ends cancelled with the reason, which settles the attempt as failed instead of leaving it to wait for a
        // delivery; another instance may already process the same upload again.
        var run = await ReadRunAsync(jobId);
        Assert.AreEqual(ProcessingState.Cancelled, run.TerminalState);
        Assert.AreEqual("database unreachable", run.FailureReason);
        Assert.AreEqual(ProcessingState.Cancelled, jobStore.GetJob(jobId)!.State);
        creationService.Verify(d => d.CreateAsync(It.IsAny<Guid>(), It.IsAny<DeliveryFields>(), It.IsAny<Supplier>(), It.IsAny<CancellationToken>()), Times.Never);
        await AssertUploadKeptAsync(uploadId, true);
    }

    [TestMethod]
    [DataRow(JobEnd.RunSucceeded)]
    [DataRow(JobEnd.PreflightFailed)]
    [DataRow(JobEnd.PreflightInterrupted)]
    public async Task EndOfARunTheDatabaseConsidersDeadLeavesItDead(JobEnd end)
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(passPreflight: end == JobEnd.RunSucceeded, withDeliveryIntent: true);
        var abortToken = lifecycle.AbortTokenOf(jobId);

        // The instance stood still for longer than Liveness.DeadAfter, as in a frozen container, and wakes up to the end.
        await SetHeartbeatAgeAsync(jobId, TimeSpan.FromMinutes(4));
        await EndAsync(jobId, pipeline, end);

        // Another instance may already process the same upload again: the run stays dead, and the job ends aborted.
        Assert.IsNull((await ReadRunAsync(jobId)).TerminalState);
        Assert.IsFalse(await IsAnswerableAsync(jobId), "The status of a dead run stays 404.");
        creationService.Verify(d => d.CreateAsync(It.IsAny<Guid>(), It.IsAny<DeliveryFields>(), It.IsAny<Supplier>(), It.IsAny<CancellationToken>()), Times.Never);
        await AssertUploadKeptAsync(uploadId, true);
        Assert.IsTrue(abortToken.IsCancellationRequested, "The job is aborted.");
        Assert.AreEqual(ProcessingState.Cancelled, jobStore.GetJob(jobId)!.State);
        pipeline.Verify(p => p.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task EndOfARunThatIsStillAliveIsCarriedOut()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);

        // The last beat came long before the end, yet within Liveness.DeadAfter.
        await SetHeartbeatAgeAsync(jobId, TimeSpan.FromMinutes(2));
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);

        Assert.IsTrue(await HeartbeatIsNowAsync(jobId), "The end confirms the run with one more heartbeat.");
        Assert.AreEqual(ProcessingState.Success, (await ReadRunAsync(jobId)).TerminalState);
        Assert.AreEqual(ProcessingState.Success, jobStore.GetJob(jobId)!.State);
        creationService.Verify(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()), Times.Once);
        await AssertUploadKeptAsync(uploadId, false);
    }

    [TestMethod]
    public async Task EndOfARunWaitsOutAShortOutageOfTheDatabase()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);

        // The database is away for longer than the recorder tries in one round, while the run is confirmed.
        var heartbeats = 0;
        database.Fails = sql => IsHeartbeat(sql) && ++heartbeats <= 3;
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);
        database.Fails = null;

        // The confirmation waits for the database, and the run ends as it ran.
        Assert.AreEqual(4, heartbeats, "The run is confirmed with the first heartbeat the database takes.");
        Assert.AreEqual(ProcessingState.Success, (await ReadRunAsync(jobId)).TerminalState);
        Assert.AreEqual(ProcessingState.Success, jobStore.GetJob(jobId)!.State);
        creationService.Verify(d => d.CreateAsync(jobId, Fields, supplier, It.IsAny<CancellationToken>()), Times.Once);
        await AssertUploadKeptAsync(uploadId, false);
    }

    [TestMethod]
    public async Task EndOfARunStopsWaitingForTheDatabaseOnceTheJobIsAborted()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);

        // The database stays away until the heartbeat service gives up and aborts the job. It comes back later, so a
        // wait that ignored the abort would record the run instead of hanging.
        var heartbeats = 0;
        database.Fails = sql =>
        {
            if (!IsHeartbeat(sql))
                return false;

            if (++heartbeats == 4)
                lifecycle.Abort([jobId], "database unreachable");

            return heartbeats < 10;
        };
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);
        database.Fails = null;

        // The job ends aborted: no end in the protocol, no delivery, and the upload stays for another start.
        Assert.IsNull((await ReadRunAsync(jobId)).TerminalState);
        Assert.AreEqual(ProcessingState.Cancelled, jobStore.GetJob(jobId)!.State);
        creationService.Verify(d => d.CreateAsync(It.IsAny<Guid>(), It.IsAny<DeliveryFields>(), It.IsAny<Supplier>(), It.IsAny<CancellationToken>()), Times.Never);
        await AssertUploadKeptAsync(uploadId, true);
    }

    [TestMethod]
    public async Task ShutdownDuringTheEndOfARunBoundsTheRemainingWrites()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync();
        using var shutdown = new CancellationTokenSource();

        // The host begins to shut down while the run is confirmed, and the database stops answering right after.
        database.Fails = sql =>
        {
            if (IsHeartbeat(sql))
                shutdown.Cancel();

            return false;
        };
        database.Stalls = sql => shutdown.IsCancellationRequested && !IsHeartbeat(sql);
        var finished = lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), shutdown.Token);
        var endedInTime = await Task.WhenAny(finished, Task.Delay(TimeSpan.FromSeconds(30))) == finished;
        database.Fails = null;
        database.Stalls = null;

        // The terminal write gives up when the budget of the shutdown runs out, so the run keeps its upload.
        Assert.IsTrue(endedInTime, "The writes after the shutdown began must end with its budget.");
        Assert.IsNull((await ReadRunAsync(jobId)).TerminalState);
        await AssertUploadKeptAsync(uploadId, true);
    }

    [TestMethod]
    [DataRow(JobEnd.PreflightFailed)]
    [DataRow(JobEnd.PreflightInterrupted)]
    public async Task ShutdownBoundsTheWaitOfAPreflightEndForTheDatabase(JobEnd end)
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(passPreflight: false);
        using var shutdown = new CancellationTokenSource();

        // The host begins to shut down while the run is confirmed, and the database stays away; nothing aborts the job.
        database.Fails = sql =>
        {
            if (IsHeartbeat(sql))
                shutdown.Cancel();

            return IsHeartbeat(sql);
        };
        var ended = EndAsync(jobId, pipeline, end, shutdown.Token);
        var endedInTime = await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(30))) == ended;
        database.Fails = null;

        Assert.IsTrue(endedInTime, "The wait for the database must end with the budget of the shutdown.");
        Assert.IsNull((await ReadRunAsync(jobId)).TerminalState);
        await AssertUploadKeptAsync(uploadId, true);
    }

    [TestMethod]
    public async Task RunFinishedKeepsTheUploadWhenItsEndCannotBeRecorded()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync(withDeliveryIntent: true);

        // The database goes away right after the run was confirmed, through every attempt of the terminal write.
        database.Fails = sql => sql.StartsWith("UPDATE", StringComparison.Ordinal) && sql.Contains("\"TerminalState\"", StringComparison.Ordinal);
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), CancellationToken.None);
        database.Fails = null;

        // The confirmation passed, so the job ended as it ran; a run found dead would have been cancelled.
        Assert.AreEqual(ProcessingState.Success, jobStore.GetJob(jobId)?.State);

        // Without its terminal state the run reads dead three minutes later, and its upload can be started again.
        Assert.IsNull((await ReadRunAsync(jobId)).TerminalState);
        creationService.Verify(d => d.CreateAsync(It.IsAny<Guid>(), It.IsAny<DeliveryFields>(), It.IsAny<Supplier>(), It.IsAny<CancellationToken>()), Times.Never);
        await AssertUploadKeptAsync(uploadId, true);
    }

    [TestMethod]
    public async Task AbortCancelsTheTokenOfAHeldJobAndRemembersTheFirstReason()
    {
        var (jobId, _, pipeline) = await CreateJobAsync();
        var otherId = Guid.NewGuid();
        var token = lifecycle.AbortTokenOf(jobId);
        Assert.IsFalse(token.IsCancellationRequested);
        Assert.IsNull(lifecycle.AbortReasonOf(jobId));

        lifecycle.Abort([jobId, otherId], "first");
        lifecycle.Abort([jobId], "second");

        Assert.IsTrue(token.IsCancellationRequested);
        Assert.AreEqual("first", lifecycle.AbortReasonOf(jobId));
        Assert.IsNull(lifecycle.AbortReasonOf(otherId), "A job that is not held is ignored.");
        Assert.AreEqual(CancellationToken.None, lifecycle.AbortTokenOf(otherId));

        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Interrupted("first"), CancellationToken.None);

        Assert.AreEqual(CancellationToken.None, lifecycle.AbortTokenOf(jobId));
        Assert.IsNull(lifecycle.AbortReasonOf(jobId));
    }

    [TestMethod]
    public async Task RetireRemovesTheJobAndKeepsTheUploadOfACancelledRun()
    {
        var (jobId, uploadId, pipeline) = await CreateJobAsync();
        await lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.TimedOut(), CancellationToken.None);

        lifecycle.Retire(jobId);

        Assert.IsNull(jobStore.GetJob(jobId));
        await AssertUploadKeptAsync(uploadId, true);
        pipeline.Verify(p => p.Dispose(), Times.Once, "Ending and retiring the job together dispose its pipeline once.");
    }

    [TestMethod]
    public void RetireToleratesAnUnknownJob() => lifecycle.Retire(Guid.NewGuid());

    /// <summary>
    /// Starts a job for a real upload through the lifecycle itself. With <paramref name="passPreflight"/> the job
    /// goes on to Running as well.
    /// </summary>
    private async Task<(Guid JobId, Guid UploadId, Mock<IPipeline> Pipeline)> CreateJobAsync(bool passPreflight = true, bool mayDeliver = true, bool withDeliveryIntent = false)
    {
        var upload = await CreateUploadAsync();
        var pipeline = SetupPipeline();
        var job = withDeliveryIntent
            ? await StartJobAsync(upload, supplier, mayDeliver, Fields)
            : await StartJobAsync(upload, mayDeliver: mayDeliver);

        if (passPreflight)
            await lifecycle.PreflightPassedAsync(job.Id, new ScanResult(true), []);

        return (job.Id, upload.Id, pipeline);
    }

    /// <summary>
    /// Creates a lifecycle on the database of the test. With its own <paramref name="store"/> and
    /// <paramref name="queue"/> it stands for another instance, whose memory knows none of the jobs of this one.
    /// </summary>
    private JobLifecycle CreateLifecycle(bool refMappingEnabled, IProcessingJobStore? store = null, ChannelWriter<PreflightRequest>? queue = null) => new(
        Mock.Of<ILogger<JobLifecycle>>(),
        store ?? jobStore,
        pipelineFactory.Object,
        queue ?? preflightQueue.Writer,
        services.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new ProcessingOptions { JobTimeout = TimeSpan.FromMinutes(5) }),
        Options.Create(new RefMappingOptions { Enabled = refMappingEnabled }));

    private Task<ProcessingJob> StartJobAsync(UploadInfo upload, Supplier? startedBy = null, bool mayDeliver = true, DeliveryFields? deliveryFields = null, IReadOnlyDictionary<string, StartInputAnswerRequest>? startInputAnswers = null)
        => lifecycle.StartAsync(upload, mandate, PipelineId, startedBy, mayDeliver, deliveryFields, startInputAnswers ?? new Dictionary<string, StartInputAnswerRequest>());

    /// <summary>
    /// Declares two start inputs on the pipeline of the mandate, <see cref="StartInputId"/> for XTF files and one that
    /// no start answers, and shares the mandate between the organisation of the supplier and another one. Adds a
    /// delivered file of a colleague of the supplier, which the supplier may choose, and one of the other organisation,
    /// which the supplier may not.
    /// </summary>
    private (Organisation Own, Asset OwnAsset, Asset ForeignAsset) SetupStartInputs()
    {
        pipelineFactory.SetupGet(f => f.Pipelines).Returns(
        [
            new PipelineConfig
            {
                Id = PipelineId,
                DisplayName = PipelineName,
                Steps = [],
                StartInputs =
                [
                    new StartInputConfig { Id = StartInputId, Type = StartInputType.PreviousDeliveryAssetSelect, DisplayName = TestHelpers.Localized("Früherer Stand"), Config = new PreviousDeliveryAssetSelectConfig { FileExtensions = ["xtf"] } },
                    new StartInputConfig { Id = "unanswered", Type = StartInputType.PreviousDeliveryAssetSelect, DisplayName = TestHelpers.Localized("Ohne Antwort") },
                ],
            },
        ]);

        var own = new Organisation { Name = "own" };
        var other = new Organisation { Name = "other" };
        mandate.Organisations.Add(own);
        mandate.Organisations.Add(other);
        own.Users.Add(context.Users.Single(u => u.Id == supplier.UserId));
        context.SaveChanges();

        return (own, AddDeliveredFile(context.AddUserIn(own), "previous.xtf"), AddDeliveredFile(context.AddUserIn(other), "foreign.xtf"));
    }

    private Asset AddDeliveredFile(User deliveredBy, string fileName, Mandate? onMandate = null)
    {
        var asset = new Asset { OriginalFilename = fileName, SanitizedFilename = fileName, FileHash = [0xab, 0xcd] };
        context.AddDelivery(onMandate ?? mandate, deliveredBy).Assets.Add(asset);
        context.SaveChanges();
        return asset;
    }

    /// <summary>
    /// Adds a delivered file of a member of the <paramref name="organisation"/> on another mandate of it.
    /// </summary>
    private Asset AddDeliveredFileOnAnotherMandate(Organisation organisation)
    {
        var otherMandate = new Mandate { Name = TestHelpers.Localized("other mandate"), PipelineId = PipelineId };
        otherMandate.Organisations.Add(organisation);
        context.Mandates.Add(otherMandate);
        context.SaveChanges();
        return AddDeliveredFile(context.AddUserIn(organisation), "other_mandate.xtf", otherMandate);
    }

    private Asset DeleteDeliveryOf(Asset asset)
    {
        asset.Delivery.Deleted = true;
        context.SaveChanges();
        return asset;
    }

    /// <summary>
    /// Declares a start input of a type the start has no rule for, which stands in for a type geopilot adds later.
    /// </summary>
    private string DeclareStartInputOfAnotherType()
    {
        const string id = "other_type";
        var startInputs = pipelineFactory.Object.Pipelines.Single().StartInputs
            ?? throw new InvalidOperationException("The start inputs must be declared first.");
        startInputs.Add(new StartInputConfig { Id = id, Type = (StartInputType)int.MaxValue, DisplayName = TestHelpers.Localized("Anderer Typ") });
        return id;
    }

    private async Task<UploadInfo> CreateUploadAsync()
    {
        var uploadId = Guid.NewGuid();
        var key = $"uploads/{uploadId}/data.xtf";
        await uploadStorage.WriteAsync(key, new MemoryStream("content"u8.ToArray()));
        return await uploadStore.CreateUploadAsync(uploadId, ImmutableList.Create(new UploadedFileInfo("data.xtf", key, 7)));
    }

    /// <summary>
    /// Lets the pipeline factory hand out a pipeline mock, which learns its job id the moment it is created. Set up
    /// on the public overload: Moq cannot see the internal one with the bindings, whose default body forwards here.
    /// </summary>
    private Mock<IPipeline> SetupPipeline(params Mock<IPipelineStep>[] steps)
    {
        var pipeline = new Mock<IPipeline>();
        pipeline.SetupGet(p => p.Id).Returns(PipelineId);
        pipeline.SetupGet(p => p.Steps).Returns(steps.Select(step => step.Object).ToList());
        pipelineFactory
            .Setup(f => f.CreatePipeline(PipelineId, It.IsAny<Guid>()))
            .Returns((string _, Guid jobId) =>
            {
                pipeline.SetupGet(p => p.JobId).Returns(jobId);
                return pipeline.Object;
            });

        return pipeline;
    }

    private async Task AssertStartLeftNoJobAsync(Guid uploadId)
    {
        Assert.IsEmpty(jobStore.GetJobIds(), "A failed start must not leave a job behind.");
        Assert.IsFalse(preflightQueue.Reader.TryRead(out _), "A job that never started must not reach the preflight.");
        await AssertUploadKeptAsync(uploadId, true);
    }

    /// <summary>
    /// Checks both halves of an upload on their own, so a release that drops the session but leaves the files
    /// behind (or the other way round) cannot pass.
    /// </summary>
    private async Task AssertUploadKeptAsync(Guid uploadId, bool kept)
    {
        Assert.AreEqual(kept, await uploadStore.GetUploadAsync(uploadId) is not null, "upload session");
        Assert.AreEqual(kept, Directory.Exists(Path.Combine(uploadRoot, uploadId.ToString())), "uploaded files");
    }

    private async Task<Recording> ReadRunAsync(Guid jobId)
    {
        // Otherwise EF answers from what it tracks instead of what was written.
        context.ChangeTracker.Clear();
        return await context.Recordings.SingleAsync(r => r.JobId == jobId);
    }

    private Task EndAsync(Guid jobId, Mock<IPipeline> pipeline, JobEnd end, CancellationToken shutdown = default) => end switch
    {
        JobEnd.RunSucceeded => lifecycle.RunFinishedAsync(pipeline.Object, new RunOutcome.Completed(ProcessingState.Success), shutdown),
        JobEnd.PreflightFailed => lifecycle.PreflightFailedAsync(jobId, "IncompleteUpload: File missing.", new ScanResult(true), shutdown),
        JobEnd.PreflightInterrupted => lifecycle.PreflightInterruptedAsync(jobId, "The protocol could not record it.", shutdown),
        _ => throw new ArgumentOutOfRangeException(nameof(end), end, null),
    };

    // Moves the last heartbeat back by the database clock, which stands still within the transaction of a test.
    private async Task SetHeartbeatAgeAsync(Guid jobId, TimeSpan age) =>
        await context.Recordings
            .Where(r => r.JobId == jobId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.HeartbeatAt, r => DateTime.UtcNow - age));

    // The statement of Liveness.RefreshHeartbeatsAsync, which confirms a run at its end.
    private static bool IsHeartbeat(string sql) =>
        sql.StartsWith("UPDATE \"Recordings\" SET \"HeartbeatAt\" = now()", StringComparison.Ordinal);

    private Task<bool> HeartbeatIsNowAsync(Guid jobId) =>
        context.Recordings.AnyAsync(r => r.JobId == jobId && r.HeartbeatAt == DateTime.UtcNow);

    private Task<bool> IsAnswerableAsync(Guid jobId) =>
        context.Recordings.WhereAnswerable(context.Deliveries.IgnoreQueryFilters(), TimeSpan.FromDays(1)).AnyAsync(r => r.JobId == jobId);

    private async Task<RefMapping> AddRefMappingAsync(string comment = "Sauge")
    {
        var entry = new RefMapping() { Scope = Guid.NewGuid().ToString(), RefDataUris = ["ilidata:dmav_LFP3_449", "ilidata:dmav_HFP3_449"], Comment = comment };
        context.RefMappings.Add(entry);
        await context.SaveChangesAsync();
        return entry;
    }

    private static IRefMappings CreateRefMappings(PipelineJobBindings bindings, string stepId) =>
        Assert.IsInstanceOfType<IRefMappings>(bindings.Create(typeof(IRefMappings), new BindingParameter(stepId, "refMappings")));

    private async Task<List<RecordingInput>> ReadInputsAsync(Guid jobId, string stepId)
    {
        context.ChangeTracker.Clear();
        return await context.RecordingSteps
            .Where(s => s.StepId == stepId && context.Recordings.Any(r => r.Id == s.RecordingId && r.JobId == jobId))
            .SelectMany(s => s.Inputs)
            .ToListAsync();
    }

    private static Mock<IPipelineStep> StepMock(string id)
    {
        var step = new Mock<IPipelineStep>();
        step.SetupGet(s => s.Id).Returns(id);
        step.SetupGet(s => s.DisplayName).Returns(TestHelpers.Localized(id));
        step.SetupGet(s => s.Process).Returns(new object());
        step.SetupGet(s => s.State).Returns(StepState.Pending);
        return step;
    }
}
