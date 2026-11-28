using Geopilot.PipelineCore.Pipeline;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geopilot.Pipeline.Channels.Kafka;

/// <summary>
/// What the Kafka channel writes about a delivery, as documented in <c>docs/pipeline/Kanaele/kafka.md</c>: everything a
/// channel learns about it except the files and the addresses of the supplier, and the path of its STAC item.
/// </summary>
internal sealed record DeliveryMessage(
    int DeliveryId,
    string DeliveryKey,
    DateTimeOffset DeliveredAt,
    DeliveryMessage.MandatePart Mandate,
    DeliveryMessage.SupplierPart Supplier,
    bool? Partial,
    int? PrecursorDeliveryId,
    string? Comment,
    IReadOnlyList<DeliveryMessage.MetadataPart> Metadata,
    string StacItemPath)
{
    // Text stays as it is, umlauts and apostrophes included, so the message reads well in a viewer of the topic: it is
    // JSON for a topic and never part of an HTML page. Enum values are written like the REST API writes them.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// Takes what goes into the message from what the channel learns about the delivery.
    /// </summary>
    internal static DeliveryMessage From(DeliveryInfo delivery) => new(
        delivery.Id,
        delivery.Key,
        delivery.DeliveredAt,
        new MandatePart(delivery.Mandate.Id, delivery.Mandate.Key, delivery.Mandate.Name),
        new SupplierPart(delivery.Supplier.Kind, delivery.Supplier.Name),
        delivery.Partial,
        delivery.PrecursorDeliveryId,
        delivery.Comment,
        delivery.Metadata.Select(field => new MetadataPart(field.Title, field.Texts.Count == 0 ? null : field.Texts, field.Option, field.Number, field.Date)).ToList(),
        delivery.StacItemPath);

    /// <summary>
    /// The message as JSON, without the values that are not set.
    /// </summary>
    internal string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>
    /// The mandate the delivery fulfils.
    /// </summary>
    internal sealed record MandatePart(int Id, string? Key, LocalizedText Name);

    /// <summary>
    /// Who delivered, without addresses.
    /// </summary>
    internal sealed record SupplierPart(SupplierKind Kind, string Name);

    /// <summary>
    /// A metadata field the supplier filled in; exactly one of the values is set.
    /// </summary>
    internal sealed record MetadataPart(LocalizedText Title, IReadOnlyList<string>? Texts, LocalizedText? Option, decimal? Number, DateOnly? Date);
}
