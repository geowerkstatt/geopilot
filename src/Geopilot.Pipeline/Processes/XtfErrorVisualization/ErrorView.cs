namespace Geopilot.Pipeline.Processes.XtfErrorVisualization;

/// <summary>
/// A view the XTF error visualization can produce, configured with <c>include</c>.
/// </summary>
internal enum ErrorView
{
    /// <summary>
    /// The map with a point for every error that carries a coordinate.
    /// </summary>
    Map,

    /// <summary>
    /// The error tree, grouped by <c>groupBy</c> and filtered by <c>filterBy</c>.
    /// </summary>
    Tree,
}
