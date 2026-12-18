using Geopilot.Pipeline.Config;
using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Api.Contracts;

/// <summary>
/// A start input of the pipeline of a mandate, with the answers the caller may give it.
/// </summary>
/// <param name="Id">The id of the start input, under which a start answers it.</param>
/// <param name="Type">The type of the start input. It decides which answers the caller may give.</param>
/// <param name="DisplayName">The name of the start input in the user interface. It tells the supplier what the selection is for.</param>
/// <param name="Deliveries">The earlier deliveries the caller may choose a file of, newest first, each with its files that pass the filters of the start input. Empty when there is nothing to choose, also for an anonymous caller and a machine client.</param>
public record StartInputResponse(string Id, StartInputType Type, LocalizedText DisplayName, IReadOnlyList<SelectableDeliveryResponse> Deliveries);

/// <summary>
/// An earlier delivery whose files a caller may choose for a start input.
/// </summary>
/// <param name="Id">The id of the delivery.</param>
/// <param name="Date">When the delivery was created.</param>
/// <param name="Files">The files of the delivery the caller may choose.</param>
public record SelectableDeliveryResponse(int Id, DateTime Date, IReadOnlyList<SelectableFileResponse> Files);

/// <summary>
/// A file of an earlier delivery that a caller may choose for a start input.
/// </summary>
/// <param name="AssetId">The id of the asset, which a start sends as the answer to the start input.</param>
/// <param name="FileName">The name of the file.</param>
public record SelectableFileResponse(int AssetId, string FileName);
