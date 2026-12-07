using Geopilot.Pipeline;
using Geopilot.Pipeline.Ilitools;
using Geopilot.Pipeline.Process;
using System.Text.Json;

namespace Geopilot.Api.Processing;

/// <summary>
/// The reference data mapping one constructor parameter of a step receives: the entries of its processing, which the
/// first call of the step records as an input of the step.
/// </summary>
internal sealed class StepRefMappings : IRefMappings
{
    /// <summary>
    /// The key of the binding, the reference of its input in the protocol.
    /// </summary>
    internal const string Key = "refMapping";

    private readonly Func<CancellationToken, Task<IReadOnlyList<RefMappingEntry>>> readEntries;
    private readonly Guid jobId;
    private readonly BindingParameter parameter;
    private readonly IServiceScopeFactory serviceScopeFactory;
    private readonly ILogger logger;
    private int recorded;

    /// <summary>
    /// Initializes a new instance of the <see cref="StepRefMappings"/> class.
    /// </summary>
    /// <param name="readEntries">Gets the entries of the processing, the same for every step.</param>
    /// <param name="jobId">The job of the processing.</param>
    /// <param name="parameter">The constructor parameter of the step that receives this instance.</param>
    /// <param name="serviceScopeFactory">Creates the scope of the protocol write.</param>
    /// <param name="logger">Logs a protocol write that could not even start.</param>
    public StepRefMappings(
        Func<CancellationToken, Task<IReadOnlyList<RefMappingEntry>>> readEntries,
        Guid jobId,
        BindingParameter parameter,
        IServiceScopeFactory serviceScopeFactory,
        ILogger logger)
    {
        this.readEntries = readEntries;
        this.jobId = jobId;
        this.parameter = parameter;
        this.serviceScopeFactory = serviceScopeFactory;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RefMappingEntry>> GetEntriesAsync(CancellationToken cancellationToken)
    {
        var entries = await readEntries(cancellationToken);
        if (Interlocked.Exchange(ref recorded, 1) == 0)
            await RecordAsync(entries, cancellationToken);

        return entries;
    }

    // Soft like the other protocol writes: the recorder logs its own failures, this guard covers resolving it.
    private async Task RecordAsync(IReadOnlyList<RefMappingEntry> entries, CancellationToken cancellationToken)
    {
        var input = new StepInput(parameter.Name, InputOrigin.Binding, Key, InputKind.Value, JsonSerializer.Serialize(entries, JsonSerializerOptions.Web));
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IRecorder>().RecordBindingInputAsync(jobId, parameter.StepId, input, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record the reference data mapping that step <{StepId}> of job <{JobId}> read.", parameter.StepId, jobId);
        }
    }
}
