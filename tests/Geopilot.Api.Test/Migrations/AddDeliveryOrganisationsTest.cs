using Geopilot.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace Geopilot.Api.Migrations;

[TestClass]
public class AddDeliveryOrganisationsTest
{
    private const string PreviousMigration = "20261207074732_RemoveRecordingBindings";
    private const string Migration = "20261211074755_AddDeliveryOrganisations";

    [TestMethod]
    public void AssignsExistingDeliveriesToTheOrganisationsOfTheirSupplier()
    {
        // A database of its own: the shared test database is past this migration from the start.
        var connectionString = TestDatabaseFixture.ConnectionString.Replace(
            "Database=geopilot-test",
            "Database=geopilot-migration-test-delivery-organisations",
            StringComparison.Ordinal);

        using var context = CreateContext(connectionString);
        context.Database.EnsureDeleted();
        try
        {
            context.GetService<IRelationalDatabaseCreator>().Create();
            var migrator = context.GetService<IMigrator>();
            migrator.Migrate(PreviousMigration);

            // shortcut: the rows are written with today's model, which matches the schema before the migration only as
            // long as no later migration changes these tables; write them as SQL then.
            var a = new Organisation { Name = "A" };
            var b = new Organisation { Name = "B" };
            var c = new Organisation { Name = "C" };
            var shared = AddMandate(context, new Mandate { Name = Localized("Shared") }, a, b);
            var single = AddMandate(context, new Mandate { Name = Localized("Single") }, a);
            var publicSingle = AddMandate(context, new Mandate { Name = Localized("Public single"), IsPublic = true }, a);
            var withoutOrganisations = AddMandate(context, new Mandate { Name = Localized("Without organisations") });
            var inA = context.AddUserIn(a);
            var inAAndB = context.AddUserIn(a, b);
            var inAAndC = context.AddUserIn(a, c);
            var deactivatedInB = context.AddUserIn(b);
            deactivatedInB.State = UserState.Inactive;
            var formerMember = context.AddUserIn();
            var clientInB = context.AddClientIn(b);
            var formerClient = context.AddClientIn();

            var cases = new (string Case, Delivery Delivery, string[] Organisations)[]
            {
                ("a member", Deliver(context, shared, inA), ["A"]),
                ("a member of two organisations of the mandate", Deliver(context, shared, inAAndB), ["A", "B"]),
                ("a member of an organisation not on the mandate", Deliver(context, shared, inAAndC), ["A"]),
                ("a deactivated member", Deliver(context, shared, deactivatedInB), ["B"]),
                ("a member client", Deliver(context, shared, clientInB), ["B"]),
                ("a former member on a shared mandate", Deliver(context, shared, formerMember), []),
                ("a former member on a mandate of one organisation", Deliver(context, single, formerMember), ["A"]),
                ("a former client on a mandate of one organisation", Deliver(context, single, formerClient), ["A"]),
                ("a former member on a public mandate of one organisation", Deliver(context, publicSingle, formerMember), []),
                ("a former member on a mandate without organisations", Deliver(context, withoutOrganisations, formerMember), []),
            };
            context.SaveChanges();

            migrator.Migrate(Migration);

            foreach (var (name, delivery, organisations) in cases)
            {
                var assigned = context.Database.SqlQuery<string>($"""
                    SELECT o."Name" AS "Value"
                    FROM "DeliveryOrganisation" d
                    JOIN "Organisations" o ON o."Id" = d."OrganisationsId"
                    WHERE d."DeliveriesId" = {delivery.Id}
                    """).ToList();
                CollectionAssert.AreEquivalent(organisations, assigned, $"The delivery of {name}.");
            }
        }
        finally
        {
            context.Database.EnsureDeleted();
        }
    }

    private static Mandate AddMandate(Context context, Mandate mandate, params Organisation[] organisations)
    {
        mandate.Organisations.AddRange(organisations);
        context.Mandates.Add(mandate);
        context.SaveChanges();
        return mandate;
    }

    // Not through the test helpers, which record the organisations themselves: before the migration there is nowhere to.
    private static Delivery Deliver(Context context, Mandate mandate, User user)
        => Deliver(context, new Delivery { JobId = Guid.NewGuid(), Mandate = mandate, DeliveredByUser = user });

    private static Delivery Deliver(Context context, Mandate mandate, MachineClient client)
        => Deliver(context, new Delivery { JobId = Guid.NewGuid(), Mandate = mandate, DeliveredByClient = client });

    private static Delivery Deliver(Context context, Delivery delivery)
    {
        context.Deliveries.Add(delivery);
        context.SaveChanges();
        return delivery;
    }

    private static Context CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<Context>()
            .UseNpgsql(connectionString, o => o.UseNetTopologySuite())
            .Options;

        return new Context(options);
    }
}
