namespace Geopilot.Pipeline.Ilitools;

/// <summary>
/// The reference data mapping the admin portal maintains, a binding of the host, see
/// <see cref="Process.PipelineJobBindings"/>. A process receives it through a constructor parameter of this type:
/// <see langword="null"/> where the installation does not maintain the mapping, otherwise an instance of its own that
/// reads the entries only when asked.
/// </summary>
internal interface IRefMappings
{
    /// <summary>
    /// Gets every entry of the mapping, possibly none. The processing reads them on the first call of any of its steps
    /// and hands every later call the same entries. The first call of a step records them as an input of the step.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>The entries.</returns>
    Task<IReadOnlyList<RefMappingEntry>> GetEntriesAsync(CancellationToken cancellationToken);
}
