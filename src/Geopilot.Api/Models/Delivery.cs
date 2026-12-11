using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace Geopilot.Api.Models;

/// <summary>
/// A fullfillment of a <see cref="Mandate"/>. Contains all relevant meta information and assets provided or created by the validation and delivery process.
/// </summary>
public class Delivery
{
    /// <summary>
    /// The unique identifier for the delivery.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// The id of the job with which the delivery was uploaded.
    /// </summary>
    public Guid JobId { get; set; }

    /// <summary>
    /// The date the delivery was created.
    /// </summary>
    public DateTime Date { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// The user that delivered, or <see langword="null"/> when a machine client did.
    /// </summary>
    public User? DeliveredByUser { get; set; }

    /// <summary>
    /// The id of <see cref="DeliveredByUser"/>. Exposed so a query can filter on it without joining the user.
    /// </summary>
    public int? DeliveredByUserId { get; set; }

    /// <summary>
    /// The machine client that delivered, or <see langword="null"/> when a user did. Exactly one
    /// of <see cref="DeliveredByUser"/> and <see cref="DeliveredByClient"/> is set; the database enforces it.
    /// </summary>
    public MachineClient? DeliveredByClient { get; set; }

    /// <summary>
    /// The id of <see cref="DeliveredByClient"/>.
    /// </summary>
    public int? DeliveredByClientId { get; set; }

    /// <summary>
    /// The name of whoever delivered, for display: the user's full name or the client's name.
    /// </summary>
    [NotMapped]
    public string DeliveredByName => DeliveredByUser?.FullName ?? DeliveredByClient?.Name ?? string.Empty;

    /// <summary>
    /// The mandate the delivery fulfills.
    /// </summary>
    public Mandate Mandate { get; set; } = null!;

    /// <summary>
    /// The organisations of the <see cref="Mandate"/> its supplier was a member of when the delivery was made. The
    /// delivery belongs to them and stays with them when memberships change later.
    /// </summary>
    [JsonIgnore]
    public List<Organisation> Organisations { get; set; } = [];

    /// <summary>
    /// Assets delivered or created by the validation and delivery process.
    /// </summary>
    public List<Asset> Assets { get; set; } = new List<Asset>();

    /// <summary>
    /// Indicate whether the delivery contains partial data.
    /// </summary>
    public bool? Partial { get; set; }

    /// <summary>
    /// The previous delivery on the same <see cref="Mandate"/>.
    /// </summary>
    public Delivery? PrecursorDelivery { get; set; }

    /// <summary>
    /// Comment to describe the delivery.
    /// </summary>
    public string Comment { get; set; } = string.Empty;

    /// <summary>
    /// The metadata fields of the mandate as they were at delivery time, each with the delivered value.
    /// </summary>
    public List<DeliveredMetadataField> Metadata { get; set; } = [];

    /// <summary>
    /// The deletion status of the delivery.
    /// </summary>
    public bool Deleted { get; set; }
}
