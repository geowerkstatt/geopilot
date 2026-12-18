namespace Geopilot.Api.Processing;

/// <summary>
/// A file of an earlier delivery that a supplier may choose as the answer to a start input of type
/// <c>previous_delivery_asset_select</c>, or chose at the start of a processing, which then binds it to its job.
/// </summary>
/// <param name="DeliveryId">The delivery the file belongs to.</param>
/// <param name="DeliveryDate">When the delivery was created.</param>
/// <param name="DeliveryJobId">The job of the delivery. Its directory in the asset store holds the file.</param>
/// <param name="AssetId">The asset of the file.</param>
/// <param name="FileName">The original name of the file.</param>
/// <param name="StoredFileName">The name of the file in the asset store.</param>
/// <param name="Sha256">The SHA-256 of the file as lowercase hex, computed when the delivery was created.</param>
public sealed record PreviousDeliveryAsset(int DeliveryId, DateTime DeliveryDate, Guid DeliveryJobId, int AssetId, string FileName, string StoredFileName, string Sha256);
