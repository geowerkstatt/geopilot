using Geopilot.PipelineCore.Pipeline;
using NetTopologySuite.Geometries;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geopilot.Api.Models;

/// <summary>
/// A contract between the system owner and an organisation for data delivery.
/// The mandate describes where and in what format data should be delivered.
/// </summary>
public class Mandate
{
    /// <summary>
    /// The unique identifier for the mandate.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// An optional unique key for the mandate, used for automated deliveries.
    /// </summary>
    [Column(TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string? Key { get; set; }

    /// <summary>
    /// The localized display name of the mandate.
    /// </summary>
    public LocalizedText Name { get; set; } = LocalizedText.Empty;

    /// <summary>
    /// The localized description of the mandate.
    /// </summary>
    public LocalizedText Description { get; set; } = LocalizedText.Empty;

    /// <summary>
    /// Indicates whether the mandate is public or restricted.
    /// Public mandates can be accessed by anyone, even not logged in users.
    /// Non-public, restricted mandates can only be accessed by logged in users that are part of an organisation listed in the mandates organisations.
    /// </summary>
    public bool IsPublic { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether delivery is permitted.
    /// </summary>
    public bool AllowDelivery { get; set; }

    /// <summary>
    /// Who may see the deliveries of this mandate in the STAC catalog and download their assets through it; the
    /// <see cref="Consumers"/> download them without the catalog.
    /// Independent of <see cref="IsPublic"/>, which only concerns validating against the mandate.
    /// </summary>
    [Column(TypeName = "varchar(12)")]
    public StacAccess StacAccess { get; set; }

    /// <summary>
    /// List of file types that are allowed to be delivered. Include the period "." and support wildcards "*".
    /// </summary>
#pragma warning disable CA1819 // Properties should not return arrays
    public string[] FileTypes { get; set; } = Array.Empty<string>();
#pragma warning restore CA1819 // Properties should not return arrays

    /// <summary>
    /// Gets or sets the unique identifier of the pipeline associated with this instance.
    /// </summary>
    [Column(TypeName = "varchar(128)")]
    public string? PipelineId { get; set; }

    /// <summary>
    /// The id of the reaction set the mandate chose in the pipeline definition, or <see langword="null"/>
    /// for none. The set decides what happens to a delivery once the uploader can no longer delete it.
    /// </summary>
    [Column(TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string? ReactionSetId { get; set; }

    /// <summary>
    /// The values the mandate supplies to the reactions of its set, per reaction id and key: a text or a list of texts.
    /// </summary>
    public Dictionary<string, Dictionary<string, JsonElement>>? ReactionSetValues { get; set; }

    /// <summary>
    /// The spatial extent of the mandate. The extent is a polygon in WGS84.
    /// Delivered data must be within the extent.
    /// </summary>
    [JsonIgnore]
    public Geometry SpatialExtent { get; set; } = GeometryFactory.Default.CreatePolygon();

    /// <summary>
    /// The coordinates representing the spatial extent of the mandate.
    /// </summary>
    [NotMapped]
    public List<Coordinate> Coordinates { get; set; } = new List<Coordinate>();

    /// <summary>
    /// Defines how <see cref="Delivery.PrecursorDelivery"/> is evaluated.
    /// </summary>
    [Column(TypeName = "varchar(12)")]
    public FieldEvaluationType EvaluatePrecursorDelivery { get; set; }

    /// <summary>
    /// Defines how <see cref="Delivery.Partial"/> is evaluated.
    /// </summary>
    [Column(TypeName = "varchar(12)")]
    [AllowedValues(FieldEvaluationType.NotEvaluated, FieldEvaluationType.Required)]
    public FieldEvaluationType EvaluatePartial { get; set; }

    /// <summary>
    /// Defines how <see cref="Delivery.Comment"/> is evaluated.
    /// </summary>
    [Column(TypeName = "varchar(12)")]
    public FieldEvaluationType EvaluateComment { get; set; }

    /// <summary>
    /// Additional fields a deliverer fills in, in the order the form shows them.
    /// </summary>
    public List<MetadataField> MetadataFields { get; set; } = [];

    /// <summary>
    /// Organisations allowed to deliver data fulfilling the mandate.
    /// </summary>
    public List<Organisation> Organisations { get; set; } = new List<Organisation>();

    /// <summary>
    /// Machine clients that download the files of the mandate's deliveries as soon as a delivery's delete window has
    /// closed, without waiting for its transfers. Saved with the mandate, like its organisations.
    /// </summary>
    public List<MachineClient> Consumers { get; set; } = new List<MachineClient>();

    /// <summary>
    /// Data deliveries fulfilling the mandate.
    /// </summary>
    public List<Delivery> Deliveries { get; set; } = new List<Delivery>();

    /// <summary>
    /// Transforms the <see cref="Coordinates"/> list to a <see cref="SpatialExtent"/> polygon.
    /// </summary>
    /// <returns>
    /// <c>true</c> if the spatial extent was set; <c>false</c> if this mandate does not have exactly 2 coordinates,
    /// or if the lower left corner is not strictly below and to the left of the upper right corner.
    /// </returns>
    public bool SetPolygonFromCoordinates()
    {
        if (Coordinates.Count != 2)
        {
            return false;
        }

        var lowerLeft = Coordinates[0];
        var upperRight = Coordinates[1];

        if (lowerLeft.X >= upperRight.X || lowerLeft.Y >= upperRight.Y)
        {
            return false;
        }

        SpatialExtent = Geometry.DefaultFactory.CreatePolygon(new NetTopologySuite.Geometries.Coordinate[]
        {
            new(lowerLeft.X, lowerLeft.Y),
            new(lowerLeft.X, upperRight.Y),
            new(upperRight.X, upperRight.Y),
            new(upperRight.X, lowerLeft.Y),
            new(lowerLeft.X, lowerLeft.Y),
        });
        return true;
    }

    /// <summary>
    /// Transforms the <see cref="SpatialExtent"/> polygon to a <see cref="Coordinates"/> list.
    /// </summary>
    /// <exception cref="InvalidOperationException">Exception thrown if the coordinate list is of an invalid length.</exception>
    public void SetCoordinateListFromPolygon()
    {
        Coordinates = new List<Coordinate>();

        switch (SpatialExtent.Coordinates.Length)
        {
            case 0:
                break;
            case 5:
                var lowerLeft = SpatialExtent.Coordinates[0];
                var upperRight = SpatialExtent.Coordinates[2];

                Coordinates.Add(new Coordinate { X = lowerLeft.X, Y = lowerLeft.Y });
                Coordinates.Add(new Coordinate { X = upperRight.X, Y = upperRight.Y });
                break;
            default:
                throw new InvalidOperationException("Unsupported number of coordinates. Spatial extent must be a rectangle.");
        }
    }
}
