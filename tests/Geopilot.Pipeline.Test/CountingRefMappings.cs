using Geopilot.Pipeline.Ilitools;
using Geopilot.Pipeline.Process;

namespace Geopilot.Pipeline.Test;

/// <summary>
/// A reference data mapping with fixed entries that counts how often a process reads it.
/// </summary>
/// <param name="entries">The entries every read returns.</param>
/// <param name="parameter">The constructor parameter the instance was created for, if a factory created it.</param>
internal sealed class CountingRefMappings(IReadOnlyList<RefMappingEntry> entries, BindingParameter? parameter = null) : IRefMappings
{
    public BindingParameter? Parameter => parameter;

    public int Calls { get; private set; }

    public Task<IReadOnlyList<RefMappingEntry>> GetEntriesAsync(CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(entries);
    }
}
