namespace Geopilot.Api.Contracts;

/// <summary>
/// The answer to a start input when a job is started. Which field it needs depends on the type of the start input.
/// </summary>
/// <param name="AssetId">For <c>previous_delivery_asset_select</c>: the id of the asset of an earlier delivery the
/// supplier chose, as <c>GET api/v1/mandate/{id}/startinputs</c> offers them.</param>
public record StartInputAnswerRequest(int? AssetId);
