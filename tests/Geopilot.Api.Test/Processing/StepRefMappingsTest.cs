using Geopilot.Pipeline;
using Geopilot.Pipeline.Ilitools;
using Geopilot.Pipeline.Process;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Geopilot.Api.Processing;

[TestClass]
public class StepRefMappingsTest
{
    private readonly Guid jobId = Guid.NewGuid();
    private Mock<IRecorder> recorder;
    private ServiceProvider services;

    [TestInitialize]
    public void Initialize()
    {
        recorder = new Mock<IRecorder>();
        services = new ServiceCollection().AddSingleton(recorder.Object).BuildServiceProvider();
    }

    [TestCleanup]
    public void Cleanup() => services.Dispose();

    [TestMethod]
    public async Task AnEmptyMappingIsRecordedAsAnEmptyList()
    {
        var refMappings = CreateRefMappings(_ => Task.FromResult<IReadOnlyList<RefMappingEntry>>([]));

        Assert.IsEmpty(await refMappings.GetEntriesAsync(CancellationToken.None));

        recorder.Verify(
            r => r.RecordBindingInputAsync(jobId, "validation", new StepInput("refMappings", InputOrigin.Binding, "refMapping", InputKind.Value, "[]", null, null, null, null), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task AFailedReadFailsTheCallAndRecordsNothing()
    {
        var refMappings = CreateRefMappings(_ => Task.FromException<IReadOnlyList<RefMappingEntry>>(new InvalidOperationException("The database is gone.")));

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => refMappings.GetEntriesAsync(CancellationToken.None));

        Assert.AreEqual("The database is gone.", exception.Message);
        recorder.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task AFailedRecordLeavesTheEntriesToTheStep()
    {
        IReadOnlyList<RefMappingEntry> entries = [new("449", ["ilidata:dmav_LFP3_449"], "Sauge")];
        recorder
            .Setup(r => r.RecordBindingInputAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<StepInput>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The recorder could not be resolved."));
        var refMappings = CreateRefMappings(_ => Task.FromResult(entries));

        Assert.AreSame(entries, await refMappings.GetEntriesAsync(CancellationToken.None), "A protocol write must not fail the step.");
    }

    private StepRefMappings CreateRefMappings(Func<CancellationToken, Task<IReadOnlyList<RefMappingEntry>>> readEntries) =>
        new(readEntries, jobId, new BindingParameter("validation", "refMappings"), services.GetRequiredService<IServiceScopeFactory>(), Mock.Of<ILogger>());
}
