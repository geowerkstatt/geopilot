using Geopilot.Pipeline.Channels;

namespace Geopilot.Pipeline.Test.Channels;

/// <summary>
/// A delivered file for tests of channels that read no more than its name and content.
/// </summary>
internal abstract class TestDeliveryFile(string name) : IDeliveryFile
{
    public string Name => name;

    public string Sha256 => string.Empty;

    public string DownloadPath => string.Empty;

    public Task<long> GetSizeAsync(CancellationToken cancellationToken)
        => throw new InvalidOperationException("The channel under test reads no size.");

    public abstract Task<Stream> OpenReadAsync(CancellationToken cancellationToken);
}
