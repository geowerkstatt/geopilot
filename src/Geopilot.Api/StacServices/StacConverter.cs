using Geopilot.Api.Conventions;
using Geopilot.Api.Models;
using Geopilot.Pipeline;
using Itenso.TimePeriod;
using Microsoft.AspNetCore.StaticFiles;
using NetTopologySuite.Geometries;
using Stac;
using Stac.Api.Interfaces;
using Stac.Api.WebApi.Services;
using Stac.Collection;
using System.Globalization;

namespace Geopilot.Api.StacServices;

/// <summary>
/// Converts objects of different types to STAC objects.
/// </summary>
public class StacConverter
{
    private IStacLinker StacLinker { get; }

    private IContentTypeProvider FileContentTypeProvider { get; }

    private IStacApiContextFactory StacApiContextFactory { get; }

    private const string DeliveryNamePrefix = "Datenlieferung_";

    /// <summary>
    /// Initializes a new instance of the <see cref="StacConverter"/> class.
    /// </summary>
    public StacConverter(IStacLinker stacLinker, IStacApiContextFactory stacApiContextFactory, IContentTypeProvider fileContentTypeProvider)
    {
        StacLinker = stacLinker;
        FileContentTypeProvider = fileContentTypeProvider;
        StacApiContextFactory = stacApiContextFactory;
    }

    /// <summary>
    /// Returns the collection id for the specified <see cref="Mandate"/>.
    /// </summary>
    /// <param name="mandate">The <see cref="Mandate"/>.</param>
    /// <returns>Collection id.</returns>
    public string GetCollectionId(Mandate mandate)
    {
        ArgumentNullException.ThrowIfNull(mandate);

        return CollectionId(mandate.Id);
    }

    /// <summary>
    /// Returns the item id for the specified <see cref="Delivery"/>.
    /// </summary>
    /// <param name="delivery">The <see cref="Delivery"/>.</param>
    /// <returns>Item id.</returns>
    public string GetItemId(Delivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        return ItemId(delivery.Id);
    }

    /// <summary>
    /// Returns the collection id of the mandate with the given id.
    /// </summary>
    internal static string CollectionId(int mandateId) => "coll_" + mandateId;

    /// <summary>
    /// Returns the item id of the delivery with the given id.
    /// </summary>
    internal static string ItemId(int deliveryId) => "item_" + deliveryId;

    /// <summary>
    /// Returns the path of the item of a delivery in the STAC API, relative to the address of geopilot.
    /// </summary>
    internal static string ItemPath(int mandateId, int deliveryId) => $"{StacRoutingConvention.Template.TrimStart('/')}/collections/{CollectionId(mandateId)}/items/{ItemId(deliveryId)}";

    /// <summary>
    /// Converts a <see cref="Mandate"/> to a <see cref="StacCollection"/>.
    /// </summary>
    /// <param name="mandate">The <see cref="Mandate"/> to convert.</param>
    /// <param name="includePersonalData">Whether the items name the supplier and carry the delivery comment.</param>
    /// <returns>A STAC collection.</returns>
    public StacCollection ToStacCollection(Mandate mandate, bool includePersonalData)
    {
        ArgumentNullException.ThrowIfNull(mandate);

        var collectionId = GetCollectionId(mandate);
        var items = mandate.Deliveries
            .Select(d => ToStacItem(d, includePersonalData))
            .ToDictionary(i => i.Links.First(l => l.RelationshipType.Equals("self", StringComparison.OrdinalIgnoreCase)).Uri);

        if (items.Values.Count == 0)
        {
            var nowTimestamp = DateTime.UtcNow;
            var extent = new StacExtent(ToStacSpatialExtent(mandate.SpatialExtent), new StacTemporalExtent(nowTimestamp, nowTimestamp));
            return new StacCollection(collectionId, string.Empty, extent, null, null)
            {
                Title = mandate.Name.GetDisplayText(),
            };
        }
        else
        {
            var collection = StacCollection.Create(collectionId, string.Empty, items);
            collection.Title = mandate.Name.GetDisplayText();
            return collection;
        }
    }

    /// <summary>
    /// Converts a <see cref="Delivery"/> to a <see cref="StacItem"/>.
    /// </summary>
    /// <param name="delivery">The <see cref="Delivery"/> to convert.</param>
    /// <param name="includePersonalData">Whether the item names the supplier and carries the delivery comment;
    /// only administrators see them, the catalog of a public mandate must not publish them.</param>
    /// <returns>The STAC item.</returns>
    public StacItem ToStacItem(Delivery delivery, bool includePersonalData)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        if (delivery.Mandate == null)
        {
            throw new InvalidOperationException("Mandate is null for delivery " + delivery.Id);
        }

        var stacId = GetItemId(delivery);

        var item = new StacItem(stacId, ToGeoJsonPolygon(delivery.Mandate.SpatialExtent))
        {
            Collection = GetCollectionId(delivery.Mandate),
            Title = DeliveryNamePrefix + delivery.Date.ToString("s"),
            Description = includePersonalData ? delivery.Comment : null,
            DateTime = new TimeBlock(delivery.Date),
        };

        if (delivery.Partial.HasValue)
        {
            item.Properties.Add("Teillieferung", delivery.Partial.Value ? "Ja" : "Nein");
        }

        if (includePersonalData)
        {
            item.Properties.Add("Abgegeben durch", delivery.DeliveredByName);
        }

        if (delivery.PrecursorDelivery != null)
        {
            item.Properties.Add("Vorgängerversion", delivery.PrecursorDelivery.Date.ToString("d.M.yyyy, H:mm:ss 'UTC'", CultureInfo.InvariantCulture));
        }

        if (includePersonalData)
        {
            AddMetadataProperties(item, delivery.Metadata);
        }

        var stacApiContext = StacApiContextFactory.Create();
        var assets = delivery.Assets.ToDictionary(
            asset => asset.Id.ToString(CultureInfo.InvariantCulture),
            asset => ToStacAsset(asset, item, stacApiContext.BaseUri));
        item.Assets.AddRange(assets);
        StacLinker.Link(item, stacApiContext);

        return item;
    }

    /// <summary>
    /// Adds the filled-in metadata fields as properties, keyed by their title. A fixed property of the same name wins.
    /// The values are CLR values because DotNetStac serializes with Newtonsoft.Json, which would not read a <see cref="System.Text.Json.JsonElement"/>.
    /// </summary>
    private static void AddMetadataProperties(StacItem item, IEnumerable<DeliveredMetadataField> metadata)
    {
        foreach (var field in metadata)
        {
            if (field.Value is not { } value)
            {
                continue;
            }

            var key = field.Title.GetDisplayText();
            item.Properties.TryAdd(string.IsNullOrEmpty(key) ? field.Id : key, ToPropertyValue(field, value));
        }
    }

    private static object ToPropertyValue(DeliveredMetadataField field, System.Text.Json.JsonElement value) => field.Type switch
    {
        MetadataFieldType.TextList => value.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray(),
        MetadataFieldType.IntegerNumber => value.GetInt64(),
        MetadataFieldType.DecimalNumber => value.GetDecimal(),
        MetadataFieldType.Selection => OptionTitle(field, value.GetString() ?? string.Empty),
        _ => value.GetString() ?? string.Empty,
    };

    private static string OptionTitle(DeliveredMetadataField field, string optionId)
    {
        var title = field.Options?.FirstOrDefault(o => o.Id == optionId)?.Title.GetDisplayText();
        return string.IsNullOrEmpty(title) ? optionId : title;
    }

    /// <summary>
    /// Returns the path to download an asset from, relative to the address of geopilot.
    /// </summary>
    internal static string AssetPath(int assetId) => "api/v1/delivery/assets/" + assetId;

    /// <summary>
    /// Converts a <see cref="Asset"/> to a <see cref="StacAsset"/>.
    /// </summary>
    /// <param name="asset">The <see cref="Asset"/> to convert.</param>
    /// <param name="parent">The parent <see cref="IStacObject"/> to which the asset belongs.</param>
    /// <param name="baseUri">The baseUri to build the download link.</param>
    /// <returns>The STAC asset.</returns>
    public StacAsset ToStacAsset(Asset asset, IStacObject parent, Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(asset);

        var downloadLink = new Uri(baseUri, AssetPath(asset.Id));
        return new StacAsset(parent, downloadLink, new List<string>() { asset.AssetType.ToString() }, asset.OriginalFilename, FileContentTypeProvider.GetContentType(asset));
    }

    /// <summary>
    /// Converts a <see cref="Geometry"/> to a <see cref="GeoJSON.Net.Geometry.Polygon"/>.
    /// </summary>
    /// <param name="geometry">The <see cref="Geometry"/>.</param>
    /// <returns>The <see cref="GeoJSON.Net.Geometry.Polygon"/>.</returns>
    public GeoJSON.Net.Geometry.Polygon ToGeoJsonPolygon(Geometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);

        var (longMin, latMin, longMax, latMax) = GetCoordinatesBounds(geometry);
        return new GeoJSON.Net.Geometry.Polygon(new List<GeoJSON.Net.Geometry.LineString>()
        {
            new(new List<GeoJSON.Net.Geometry.Position>
            {
                new(latMin, longMin),
                new(latMin, longMax),
                new(latMax, longMax),
                new(latMax, longMin),
                new(latMin, longMin),
            }),
        });
    }

    /// <summary>
    /// Converts a <see cref="Geometry"/> to a <see cref="StacSpatialExtent"/> (bounding box of a StacObject).
    /// </summary>
    /// <param name="geometry">The <see cref="Geometry"/>.</param>
    /// <returns>The <see cref="StacSpatialExtent"/>.</returns>
    public StacSpatialExtent ToStacSpatialExtent(Geometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);

        var (longMin, latMin, longMax, latMax) = GetCoordinatesBounds(geometry);
        return new StacSpatialExtent(longMin, latMin, longMax, latMax);
    }

    private (double LongMin, double LatMin, double LongMax, double LatMax) GetCoordinatesBounds(Geometry geometry)
    {
        var coordinates = geometry.Coordinates;
        var longMin = coordinates.Min((NetTopologySuite.Geometries.Coordinate c) => c.X);
        var latMin = coordinates.Min((NetTopologySuite.Geometries.Coordinate c) => c.Y);
        var longMax = coordinates.Max((NetTopologySuite.Geometries.Coordinate c) => c.X);
        var latMax = coordinates.Max((NetTopologySuite.Geometries.Coordinate c) => c.Y);

        return (longMin, latMin, longMax, latMax);
    }
}
