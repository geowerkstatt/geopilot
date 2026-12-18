using Geopilot.Api.Contracts;
using Geopilot.Api.Exceptions;
using Geopilot.Api.Models;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Config;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Collections.Immutable;
using System.Threading.Channels;

namespace Geopilot.Api.Processing;

[TestClass]
[DoNotParallelize]
public class JobLifecycleConcurrencyTest
{
    private const string PipelineId = "pipe_a";

    // A database of its own: two starts on two connections must see each other's commits, which the transaction of
    // a test hides.
    private static readonly string ConnectionString = TestDatabaseFixture.ConnectionString.Replace(
        "Database=geopilot-test",
        "Database=geopilot-job-start-test",
        StringComparison.Ordinal);

    private static int mandateId;

    [ClassInitialize]
    public static void CreateDatabase(TestContext testContext)
    {
        using var context = CreateContext();
        context.Database.EnsureDeleted();
        context.Database.Migrate();

        var mandate = new Mandate { Name = TestHelpers.Localized(nameof(JobLifecycleConcurrencyTest)), FileTypes = [".xtf"], PipelineId = PipelineId };
        context.Mandates.Add(mandate);
        context.SaveChanges();
        mandateId = mandate.Id;
    }

    [ClassCleanup]
    public static void DropDatabase()
    {
        using var context = CreateContext();
        context.Database.EnsureDeleted();
    }

    [TestMethod]
    public async Task SecondOfTwoConcurrentStartsWaitsForTheFirstAndIsRefused()
    {
        var upload = await CreateUploadAsync();
        var mandate = new Mandate { Id = mandateId };
        using var firstBuildsItsPipeline = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();

        // The first instance stops while it builds the pipeline: it holds the lock on the upload, its run is not
        // committed yet.
        using var first = new Instance(() =>
        {
            firstBuildsItsPipeline.Set();
            releaseFirst.Wait(TimeSpan.FromSeconds(30));
        });
        using var second = new Instance(() => { });

        var firstStart = Task.Run(() => first.Lifecycle.StartAsync(upload, mandate, PipelineId, supplier: null, mayDeliver: false, deliveryFields: null, new Dictionary<string, StartInputAnswerRequest>()));
        Task<ProcessingJob> secondStart;
        try
        {
            Assert.IsTrue(firstBuildsItsPipeline.Wait(TimeSpan.FromSeconds(30)), "The first start never reached its pipeline.");
            secondStart = Task.Run(() => second.Lifecycle.StartAsync(upload, mandate, PipelineId, supplier: null, mayDeliver: false, deliveryFields: null, new Dictionary<string, StartInputAnswerRequest>()));
            await WaitUntilASessionWaitsForALockAsync();
        }
        finally
        {
            releaseFirst.Set();
        }

        // Once the first start commits, the second one gets the lock and finds the run of the first alive.
        var job = await firstStart;
        await Assert.ThrowsExactlyAsync<JobAlreadyActiveException>(() => secondStart);

        Assert.Contains(job.Id, first.Lifecycle.HeldJobIds);
        Assert.IsEmpty(second.Store.GetJobIds(), "A refused start must not leave a job behind.");
        Assert.IsEmpty(second.Lifecycle.HeldJobIds);
        await using var context = CreateContext();
        Assert.AreEqual(1, await context.Recordings.CountAsync(r => r.UploadId == upload.Id), "Only the first start may write a run.");
    }

    private static async Task<UploadInfo> CreateUploadAsync()
    {
        await using var context = CreateContext();
        var uploadId = Guid.NewGuid();
        return await new UploadStore(context).CreateUploadAsync(uploadId, ImmutableList.Create(new UploadedFileInfo("data.xtf", $"uploads/{uploadId}/data.xtf", 7)));
    }

    private static async Task WaitUntilASessionWaitsForALockAsync()
    {
        await using var observer = CreateContext();
        for (var poll = 0; poll < 200; poll++)
        {
            var waiting = await observer.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                .SingleAsync();
            if (waiting > 0)
                return;

            await Task.Delay(50);
        }

        Assert.Fail("The second start never waited for the lock of the first one.");
    }

    private static Context CreateContext()
        => new(new DbContextOptionsBuilder<Context>().UseNpgsql(ConnectionString, o => o.UseNetTopologySuite()).Options);

    /// <summary>
    /// One instance of the API on the database of this class: a memory of its own, and a fresh context, so a
    /// connection of its own, in every scope. <c>buildingPipeline</c> runs while a start builds the pipeline of its job.
    /// </summary>
    private sealed class Instance : IDisposable
    {
        private readonly ServiceProvider services;

        public Instance(Action buildingPipeline)
        {
            var pipelineFactory = new Mock<IPipelineFactory>();
            pipelineFactory.SetupGet(f => f.Pipelines).Returns([new PipelineConfig { Id = PipelineId, DisplayName = TestHelpers.Localized(PipelineId), Steps = [] }]);
            pipelineFactory.Setup(f => f.GetDefinitionSnapshotJson(PipelineId)).Returns("{}");
            pipelineFactory
                .Setup(f => f.CreatePipeline(PipelineId, It.IsAny<Guid>()))
                .Returns((string _, Guid jobId) =>
                {
                    buildingPipeline();
                    return Mock.Of<IPipeline>(p => p.Id == PipelineId && p.JobId == jobId && p.Steps == new List<IPipelineStep>());
                });

            var uploadStorage = Mock.Of<IUploadStorage>(s => s.StorageLocation == "https://storage.example.com/uploads");
            services = new ServiceCollection()
                .AddScoped(_ => CreateContext())
                .AddScoped<IUploadStore, UploadStore>()
                .AddScoped<IRecorder>(provider => new Recorder(provider.GetRequiredService<Context>(), pipelineFactory.Object, uploadStorage, Mock.Of<IHttpContextAccessor>(), NullLogger<Recorder>.Instance))
                .BuildServiceProvider();

            Lifecycle = new JobLifecycle(
                NullLogger<JobLifecycle>.Instance,
                Store,
                pipelineFactory.Object,
                Channel.CreateUnbounded<PreflightRequest>().Writer,
                services.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new ProcessingOptions { JobTimeout = TimeSpan.FromMinutes(5) }),
                Options.Create(new RefMappingOptions()));
        }

        public ProcessingJobStore Store { get; } = new();

        public JobLifecycle Lifecycle { get; }

        public void Dispose() => services.Dispose();
    }
}
