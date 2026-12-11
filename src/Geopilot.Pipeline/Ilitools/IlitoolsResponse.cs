namespace Geopilot.Pipeline.Ilitools;

/// <summary>
/// What the clients of ilitools-wrapper share about its responses.
/// </summary>
internal static class IlitoolsResponse
{
    /// <summary>
    /// The exception for a response that ended without a status. ilitools-wrapper sends the status first, so such a
    /// response broke off and says nothing about the data.
    /// </summary>
    /// <param name="tool">The tool whose response it was, as named in the message.</param>
    internal static InvalidDataException EndedWithoutStatus(string tool)
        => new($"The response of ilitools-wrapper for {tool} ended without a status.");
}
