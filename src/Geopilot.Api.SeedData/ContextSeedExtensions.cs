using Bogus;
using Geopilot.Api.Models;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using System.Globalization;
using System.Security.Cryptography;

namespace Geopilot.Api.SeedData;

/// <summary>
/// Fills a database with the data set used for local development and for the test fixtures.
/// Lives outside <c>Geopilot.Api</c> so that neither this code nor Bogus reaches the published API.
/// </summary>
public static class ContextSeedExtensions
{
    private static readonly double[] extentCh = new double[] { 7.536621, 46.521076, 9.398804, 47.476376 };
    private static readonly DateTime referenceDateTime = DateTime.Parse("01.11.2023 00:00:00", new CultureInfo("de-CH", false));

    /// <summary>
    /// Writes the full development data set to the database in a single transaction.
    /// </summary>
    /// <param name="context">The database context to fill.</param>
    public static void SeedTestData(this Context context)
    {
        ArgumentNullException.ThrowIfNull(context);

        using var transaction = context.Database.BeginTransaction();

        context.SeedUsers();
        context.SeedOrganisations();
        context.SeedMandates();
        context.SeedMachineClients();
        context.SeedDeliveries();
        context.SeedAssets();
        context.SeedRefMappings();
        context.AddOrganisationsToDefaultUsers();
        context.AddOrganisationToPublicMandate();

        transaction.Commit();
    }

    private static void SeedUsers(this Context context)
    {
        var userFaker = new Faker<User>()
            .UseDateTimeReference(referenceDateTime)
            .StrictMode(true)
            .RuleFor(u => u.Id, _ => 0)
            .RuleFor(u => u.AuthIdentifier, f => f.Random.Uuid().ToString())
            .RuleFor(u => u.FullName, f => f.Person.FullName)
            .RuleFor(u => u.Email, f => f.Person.Email)
            .RuleFor(u => u.IsAdmin, f => f.IndexFaker == 0)
            .RuleFor(u => u.State, f => UserState.Active)
            .RuleFor(u => u.Organisations, _ => new List<Organisation>())
            .RuleFor(u => u.Deliveries, _ => new List<Delivery>())
            .RuleFor(u => u.ResponsibleForMachineClients, _ => new List<MachineClient>());

        User SeedUsers(int seed) => userFaker.UseSeed(seed).Generate();
        context.Users.AddRange(Enumerable.Range(0, 10).Select(SeedUsers));
        context.Users.Add(new User
        {
            AuthIdentifier = "1f9f9000-c651-4b04-b6ae-9ce1e7f45c15",
            FullName = "Andreas Admin",
            Email = "admin@geopilot.ch",
            IsAdmin = true,
            State = UserState.Active,
        });

        context.Users.Add(new User
        {
            AuthIdentifier = "1ed45832-2880-4fd4-a274-bbcc101c3307",
            FullName = "Ursula User",
            Email = "user@geopilot.ch",
            IsAdmin = false,
            State = UserState.Active,
        });

        context.SaveChanges();
    }

    private static void SeedOrganisations(this Context context)
    {
        var organisationFaker = new Faker<Organisation>()
            .UseDateTimeReference(referenceDateTime)
            .StrictMode(true)
            .RuleFor(o => o.Id, _ => 0)
            .RuleFor(o => o.Name, f => f.Company.CompanyName())
            .RuleFor(o => o.Users, f => f.PickRandom(context.Users.ToList(), f.Random.Number(1, 4)).ToList())
            .RuleFor(o => o.MachineClients, _ => new List<MachineClient>())
            .RuleFor(o => o.Mandates, _ => new List<Mandate>());

        Organisation SeedOrganisations(int seed) => organisationFaker.UseSeed(seed).Generate();
        context.Organisations.AddRange(Enumerable.Range(0, 3).Select(SeedOrganisations));
        context.SaveChanges();
    }

    private static Polygon GetExtent()
    {
        var longDiffHalf = (extentCh[2] - extentCh[0]) / 2;
        var latDiffHalf = (extentCh[3] - extentCh[1]) / 2;

        var longMin = new Faker().Random.Double(extentCh[0], extentCh[0] + longDiffHalf);
        var latMin = new Faker().Random.Double(extentCh[1], extentCh[1] + latDiffHalf);
        var longMax = new Faker().Random.Double(extentCh[2] - longDiffHalf, extentCh[2]);
        var latMax = new Faker().Random.Double(extentCh[3] - latDiffHalf, extentCh[3]);

        return GeometryFactory.Default.CreatePolygon(new NetTopologySuite.Geometries.Coordinate[]
        {
            new(longMin, latMin),
            new(longMax, latMin),
            new(longMax, latMax),
            new(longMin, latMax),
            new(longMin, latMin),
        });
    }

    private static void SeedMandates(this Context context)
    {
        var knownFileFormats = new string[] { ".xtf", ".gpkg", ".*", ".itf", ".ili", ".xml", ".zip", ".csv" };
        var mandateFaker = new Faker<Mandate>()
            .UseDateTimeReference(referenceDateTime)
            .StrictMode(true)
            .RuleFor(o => o.Id, f => 0)
            .RuleFor(o => o.Name, f => new LocalizedText(new Dictionary<string, string> { { "de", f.Commerce.ProductName() } }))
            .RuleFor(o => o.FileTypes, f => f.PickRandom(knownFileFormats, 4).Distinct().ToArray())
            .RuleFor(o => o.PipelineId, f => "ili_validation")
            .RuleFor(o => o.EvaluatePrecursorDelivery, f => f.PickRandom<FieldEvaluationType>())
            .RuleFor(o => o.EvaluatePartial, f => f.PickRandom(FieldEvaluationType.NotEvaluated, FieldEvaluationType.Required))
            .RuleFor(o => o.EvaluateComment, f => f.PickRandom<FieldEvaluationType>())
            .RuleFor(o => o.SpatialExtent, f => GetExtent())
            .Ignore(o => o.Coordinates)
            .RuleFor(o => o.Organisations, f => f.PickRandom(context.Organisations.ToList(), 1).ToList())
            .RuleFor(o => o.Deliveries, _ => new List<Delivery>())
            .RuleFor(o => o.Consumers, _ => new List<MachineClient>())
            .RuleFor(o => o.IsPublic, f => false)
            .RuleFor(o => o.AllowDelivery, f => true)
            .RuleFor(o => o.StacAccess, f => StacAccess.AdminsOnly)
            .RuleFor(o => o.Description, f => new LocalizedText(new Dictionary<string, string>() { { "de", f.Commerce.ProductDescription() } }))

            // Derived from the row index, because the key is unique in the database and a random word
            // would sooner or later collide and break the whole seed run.
            .RuleFor(o => o.Key, f => $"mandate-{f.IndexFaker}".OrNull(f, 0.5f))

            // The development definitions offer reaction sets, the seed chooses none.
            .Ignore(o => o.ReactionSetId)
            .Ignore(o => o.ReactionSetValues)
            .Ignore(o => o.MetadataFields);

        Mandate SeedMandate(int seed) => mandateFaker.UseSeed(seed).Generate();
        context.Mandates.AddRange(Enumerable.Range(0, 9).Select(SeedMandate));

        context.Mandates.Add(new Mandate()
        {
            Name = new LocalizedText(new Dictionary<string, string>
            {
                { "de", "Öffentliches Mandat" },
                { "en", "Public Mandate" },
                { "fr", "Mandat public" },
                { "it", "Mandato pubblico" },
            }),
            Description = new LocalizedText(new Dictionary<string, string>
            {
                { "de", "Ein öffentliches Mandat, das ohne Anmeldung sichtbar ist." },
                { "en", "A public mandate that is visible without signing in." },
                { "fr", "Un mandat public visible sans connexion." },
                { "it", "Un mandato pubblico visibile senza accesso." },
            }),
            PipelineId = "ili_validation",
            FileTypes = [".xtf", ".ili"],
            SpatialExtent = GetExtent(),
            IsPublic = true,
            AllowDelivery = true,
            StacAccess = StacAccess.Public,
            MetadataFields = GetPublicMandateMetadataFields(),
        });

        context.SaveChanges();
    }

    // Example fields for the delivery form, one per type. Only the public mandate carries them because no
    // Cypress spec delivers to it.
    private static List<MetadataField> GetPublicMandateMetadataFields() =>
    [
        new MetadataField(
            "project_number",
            Text("Projektnummer", "Project number", "Numéro de projet", "Numero di progetto"),
            MetadataFieldType.Text,
            FieldEvaluationType.Required),
        new MetadataField(
            "municipalities",
            Text("Gemeinden", "Municipalities", "Communes", "Comuni"),
            MetadataFieldType.TextList,
            FieldEvaluationType.Optional),
        new MetadataField(
            "responsible",
            Text("Zuständige Stelle", "Responsible body", "Service responsable", "Ufficio responsabile"),
            MetadataFieldType.Selection,
            FieldEvaluationType.Required,
            [
                new MetadataFieldOption("canton", Text("Kanton", "Canton", "Canton", "Cantone")),
                new MetadataFieldOption("municipality", Text("Gemeinde", "Municipality", "Commune", "Comune")),
            ]),
        new MetadataField(
            "parcel_count",
            Text("Anzahl Parzellen", "Number of parcels", "Nombre de parcelles", "Numero di particelle"),
            MetadataFieldType.IntegerNumber,
            FieldEvaluationType.Optional),
        new MetadataField(
            "area",
            Text("Fläche in Hektaren", "Area in hectares", "Surface en hectares", "Superficie in ettari"),
            MetadataFieldType.DecimalNumber,
            FieldEvaluationType.Optional),
        new MetadataField(
            "due_date",
            Text("Abgabetermin", "Due date", "Date de remise", "Termine di consegna"),
            MetadataFieldType.Date,
            FieldEvaluationType.Optional),
    ];

    private static LocalizedText Text(string de, string en, string fr, string it) =>
        new(new Dictionary<string, string> { { "de", de }, { "en", en }, { "fr", fr }, { "it", it } });

    /// <summary>
    /// Registers the service account of the Keycloak client <c>geopilot-api</c>, whose id is pinned in
    /// <c>config/realms/keycloak-geopilot.json</c>, for the organisation of a mandate that carries a key. A
    /// client credentials token from the dev stack can then deliver without any setup in the portal.
    /// </summary>
    private static void SeedMachineClients(this Context context)
    {
        var keyedMandate = context.Mandates
            .Include(m => m.Organisations)
            .OrderBy(m => m.Id)
            .First(m => m.Organisations.Any());

        // A client addresses its mandate by key, so this seed makes sure one carries it, instead of depending
        // on which mandates the random rule in SeedMandates happened to give a key to.
        keyedMandate.Key ??= "machine-delivery";

        context.MachineClients.Add(new MachineClient
        {
            AuthIdentifier = "2d4f8c6e-1a3b-4d5e-9f7a-8b6c5d4e3f2a",
            Name = "Service account geopilot-api",
            State = MachineClientState.Active,
            Organisations = keyedMandate.Organisations.Take(1).ToList(),
        });

        context.SaveChanges();
    }

    /// <summary>
    /// The reference data of the DMAV test world (TestData/Dmav/README.md) for Sauge, so its deliveries validate
    /// against them. The ids are those of TestData/Dmav/repository/ilidata.xml.
    /// </summary>
    private static void SeedRefMappings(this Context context)
    {
        context.RefMappings.Add(new RefMapping
        {
            Scope = "449",
            RefDataUris =
            [
                "ilidata:dmav_Gemeinden95_V1_0",
                "ilidata:dmav_v1_10_hoheitsgrenzen_lv",
                "ilidata:dmav_LFP1_V1_0",
                "ilidata:dmav_HFP1_V1_0",
                "ilidata:dmav_OfficialIndesOfLocalities",
                "ilidata:dmav_LFP2_BE",
                "ilidata:dmav_LFP3_449",
            ],
            Comment = "Gemeinde Sauge",
        });

        context.SaveChanges();
    }

    private static void SeedDeliveries(this Context context)
    {
        var deliveryContracts =
            context.Mandates
                .Include(o => o.Organisations)
                .ThenInclude(o => o.Users)
                .Where(o => o.Organisations.SelectMany(o => o.Users).Any())
                .ToList();

        var deliveryFaker = new Faker<Delivery>()
            .UseDateTimeReference(referenceDateTime)
            .StrictMode(true)
            .RuleFor(d => d.Id, 0)
            .RuleFor(d => d.JobId, f => f.Random.Guid())
            .RuleFor(d => d.Date, f => f.Date.Past().ToUniversalTime())
            .RuleFor(d => d.Mandate, f => f.PickRandom(deliveryContracts))
            .RuleFor(d => d.DeliveredByUser, (f, d) => f.PickRandom(
                d.Mandate!.Organisations
                .SelectMany(o => o.Users)
                .ToList()))
            .RuleFor(d => d.Organisations, (_, d) => d.Mandate.Organisations.Where(o => o.Users.Contains(d.DeliveredByUser!)).ToList())

            // The seed knows only human deliverers; the key follows the navigation, the client stays empty.
            .Ignore(d => d.DeliveredByUserId)
            .Ignore(d => d.DeliveredByClient)
            .Ignore(d => d.DeliveredByClientId)
            .RuleFor(d => d.Assets, _ => new List<Asset>())
            .RuleFor(d => d.Partial, f => f.Random.Bool())
            .RuleFor(d => d.PrecursorDelivery, f => f.PickRandom(context.Deliveries.ToList().Append(null)))
            .RuleFor(d => d.Comment, f => f.Rant.Review())
            .Ignore(d => d.Metadata)
            .RuleFor(d => d.Deleted, false);

        Delivery SeedDelivery(int seed) => deliveryFaker.UseSeed(seed).Generate();
        for (int i = 0; i < 20; i++)
        {
            context.Deliveries.Add(SeedDelivery(i));
            context.SaveChanges();
        }
    }

    private static void SeedAssets(this Context context)
    {
        var assetFaker = new Faker<Asset>()
            .UseDateTimeReference(referenceDateTime)
            .StrictMode(true)
            .RuleFor(a => a.Id, _ => 0)
            .RuleFor(a => a.FileHash, f => SHA256.HashData(f.Random.Bytes(10)))
            .RuleFor(a => a.OriginalFilename, f => f.System.FileName())
            .RuleFor(a => a.SanitizedFilename, (f, a) => Path.ChangeExtension(Path.GetRandomFileName(), Path.GetExtension(a.OriginalFilename)))
            .RuleFor(a => a.AssetType, f => f.PickRandomWithout(AssetType.PrimaryData))
            .RuleFor(a => a.Delivery, f => f.PickRandom(context.Deliveries.ToList()))
            .RuleFor(d => d.Deleted, false);

        Asset SeedAsset(int seed) => assetFaker.UseSeed(seed).Generate();
        var assets = Enumerable.Range(0, 60).Select(SeedAsset).ToList();

        foreach (var assetGroup in assets.GroupBy(a => a.Delivery))
        {
            var firstAsset = assetGroup.FirstOrDefault();
            if (firstAsset is not null)
                firstAsset.AssetType = AssetType.PrimaryData;
        }

        context.Assets.AddRange(assets);
        context.SaveChanges();
    }

    private static void AddOrganisationsToDefaultUsers(this Context context)
    {
        var admin = context.Users.Single(user => user.Email == "admin@geopilot.ch");
        var adminOrganisations = context.Organisations.OrderBy(o => o.Id).Skip(1);
        admin.Organisations.AddRange(adminOrganisations);

        var user = context.Users.Single(user => user.Email == "user@geopilot.ch");
        var userOrganistions = context.Organisations.OrderBy(o => o.Id).Take(2);
        user.Organisations.AddRange(userOrganistions);

        context.SaveChanges();
    }

    /// <summary>
    /// Gives the public mandate the organisation both default users belong to, so the dev stack shows both of its
    /// sides: anyone validates against it, only members deliver. Runs after the deliveries are seeded, which pick
    /// their mandates at random and would otherwise come out differently.
    /// </summary>
    private static void AddOrganisationToPublicMandate(this Context context)
    {
        var publicMandate = context.Mandates.Include(m => m.Organisations).Single(m => m.IsPublic);
        publicMandate.Organisations.Add(context.Organisations.OrderBy(o => o.Id).Skip(1).First());

        context.SaveChanges();
    }
}
