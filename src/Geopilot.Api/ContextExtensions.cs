using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline.Config;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Geopilot.Api;

internal static class ContextExtensions
{
    // Any fixed value works, it only has to be the same for every instance migrating the database ("geopilot" in ASCII).
    private const long MigrationLockKey = 0x67656F70696C6F74;

    /// <summary>
    /// Retreives the user that matches the provided principal from the database.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="principal">The user principal.</param>
    /// <returns>The matching <see cref="User"/> from the database.</returns>
    public static async Task<User> GetUserByPrincipalAsync(this Context context, ClaimsPrincipal principal)
    {
        var subjectId = principal.Claims.First(claim => claim.Type == JwtRegisteredClaimNames.Sub).Value;
        return await context.Users.SingleAsync(u => u.AuthIdentifier == subjectId);
    }

    /// <summary>
    /// Retrieves the user that matches the provided principal, or <see langword="null"/> when the principal is
    /// no active user: a machine client, a deactivated person, or a token the application has never seen as a person.
    /// </summary>
    public static async Task<User?> GetUserOrDefaultByPrincipalAsync(this Context context, ClaimsPrincipal principal)
    {
        var subjectId = principal.Claims.First(claim => claim.Type == JwtRegisteredClaimNames.Sub).Value;
        return await context.Users.SingleOrDefaultAsync(u => u.AuthIdentifier == subjectId && u.State == UserState.Active);
    }

    /// <summary>
    /// Resolves the provided principal to whoever it delivers as: the machine client registered
    /// under its subject, or failing that the user with that subject. The client comes first because a
    /// registered client is never a user, however the subject got a user row before it was registered.
    /// </summary>
    /// <exception cref="InvalidOperationException">The subject is neither a machine client nor a user. The
    /// <see cref="Authorization.GeopilotPolicies.Supplier"/> policy rules that out before an action runs.</exception>
    public static async Task<Supplier> GetSupplierAsync(this Context context, ClaimsPrincipal principal)
    {
        return await context.GetSupplierOrDefaultAsync(principal)
            ?? throw new InvalidOperationException($"Subject <{GetSubject(principal)}> is neither an active machine client nor an active user.");
    }

    /// <summary>
    /// Resolves the provided principal like <see cref="GetSupplierAsync"/>, but answers <see langword="null"/>
    /// for a subject that is neither an active machine client nor an active user, for the anonymous endpoints,
    /// where such a caller is simply nobody in particular.
    /// </summary>
    public static async Task<Supplier?> GetSupplierOrDefaultAsync(this Context context, ClaimsPrincipal principal)
    {
        var subjectId = GetSubject(principal);

        // A registered subject is its client or nobody, never a person: a deactivated client must not fall
        // through to the user lookup, or revoking it would hand it the rights of a user with the same subject.
        var client = await context.MachineClients
            .Where(c => c.AuthIdentifier == subjectId)
            .Select(c => new { c.Id, c.State })
            .SingleOrDefaultAsync();
        if (client is not null)
            return client.State == MachineClientState.Active ? Supplier.ForClient(client.Id) : null;

        var userId = await context.Users
            .Where(u => u.AuthIdentifier == subjectId && u.State == UserState.Active)
            .Select(u => (int?)u.Id)
            .SingleOrDefaultAsync();
        if (userId is not null)
            return Supplier.ForUser(userId.Value);

        return null;
    }

    private static string GetSubject(ClaimsPrincipal principal) =>
        principal.Claims.First(claim => claim.Type == JwtRegisteredClaimNames.Sub).Value;

    /// <summary>
    /// Filters deliveries to those the <paramref name="supplier"/> sees: it is a member of one of the organisations a
    /// delivery belongs to (<see cref="Delivery.Organisations"/>) that is still assigned to its mandate. Where the
    /// supplier who delivered is a member today, and whether either of them is active, does not matter.
    /// </summary>
    public static IQueryable<Delivery> FilterDeliveriesVisibleTo(this IQueryable<Delivery> deliveries, Supplier supplier)
    {
        var userId = supplier.UserId;
        var clientId = supplier.MachineClientId;
        return deliveries.Where(d => d.Organisations.Any(o =>
            d.Mandate.Organisations.Any(m => m.Id == o.Id)
            && (o.Users.Any(u => u.Id == userId) || o.MachineClients.Any(c => c.Id == clientId))));
    }

    /// <summary>
    /// The files of earlier deliveries the <paramref name="supplier"/> may choose for a start input of type
    /// <c>previous_delivery_asset_select</c> on the mandate, newest delivery first: the files of deliveries to the same
    /// mandate that are not deleted and that the supplier sees (<see cref="FilterDeliveriesVisibleTo"/>), narrowed by the
    /// filters of the start input. Only a person chooses: an anonymous caller and a machine client may choose none.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="mandateId">The mandate of the processing.</param>
    /// <param name="supplier">Who starts the processing, or <see langword="null"/> for an anonymous start.</param>
    /// <param name="config">The filters of the start input, or <see langword="null"/> for none.</param>
    /// <param name="assetId">Only this asset, to check an answer, or <see langword="null"/> for all of them.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    public static async Task<IReadOnlyList<PreviousDeliveryAsset>> LoadSelectablePreviousDeliveryAssetsAsync(this Context context, int mandateId, Supplier? supplier, PreviousDeliveryAssetSelectConfig? config, int? assetId, CancellationToken cancellationToken)
    {
        if (supplier?.UserId is null)
            return [];

        var visibleDeliveryIds = context.Deliveries
            .Where(d => d.Mandate.Id == mandateId)
            .FilterDeliveriesVisibleTo(supplier)
            .Select(d => d.Id);

        var assets = context.Assets
            .AsNoTracking()
            .Where(a => !a.Deleted && !a.Delivery.Deleted && visibleDeliveryIds.Contains(a.Delivery.Id));

        if (assetId is int id)
            assets = assets.Where(a => a.Id == id);

        // The protocol of the earlier delivery names the step that delivered each file, whichever pipeline it ran.
        if (config?.DeliveringStep is { } deliveringStep)
        {
            assets = assets.Where(a => context.RecordingArtifacts.Any(artifact =>
                artifact.Kind == ArtifactKind.Delivery
                && artifact.PersistedFileName == a.SanitizedFilename
                && artifact.Step.StepId == deliveringStep
                && artifact.Step.Recording.JobId == a.Delivery.JobId));
        }

        var rows = await assets
            .OrderByDescending(a => a.Delivery.Date)
            .ThenByDescending(a => a.Delivery.Id)
            .ThenBy(a => a.Id)
            .Select(a => new { DeliveryId = a.Delivery.Id, a.Delivery.Date, a.Delivery.JobId, AssetId = a.Id, a.OriginalFilename, a.SanitizedFilename, a.FileHash })
            .ToListAsync(cancellationToken);

        // Compared here rather than in the query, because the database cannot tell the extension of a name.
        var extensions = config?.FileExtensions ?? [];
        return rows
            .Where(row => extensions.Count == 0 || extensions.Contains(Path.GetExtension(row.OriginalFilename).TrimStart('.'), StringComparer.OrdinalIgnoreCase))
            .Select(row => new PreviousDeliveryAsset(row.DeliveryId, row.Date, row.JobId, row.AssetId, row.OriginalFilename, row.SanitizedFilename, Convert.ToHexStringLower(row.FileHash)))
            .ToList();
    }

    /// <summary>
    /// Filters organisations to those of the mandate the <paramref name="supplier"/> is a member of, whether active or
    /// not: the organisations a delivery it makes there belongs to (<see cref="Delivery.Organisations"/>).
    /// </summary>
    public static IQueryable<Organisation> FilterOrganisationsOfSupplierOnMandate(this IQueryable<Organisation> organisations, Supplier supplier, int mandateId)
    {
        var userId = supplier.UserId;
        var clientId = supplier.MachineClientId;
        return organisations.Where(o =>
            o.Mandates.Any(m => m.Id == mandateId)
            && (o.Users.Any(u => u.Id == userId) || o.MachineClients.Any(c => c.Id == clientId)));
    }

    /// <summary>
    /// Filters mandates to those that accept all files or the provided file extension.
    /// </summary>
    public static IQueryable<Mandate> FilterMandatesByFileExtension(this IQueryable<Mandate> mandates, string fileExtension)
    {
        var extension = fileExtension.ToLowerInvariant();

        // EF Core can only translate ToLower without culture info.
        #pragma warning disable CA1304, CA1311 // Specify a culture or use an invariant version
        return mandates
            .Where(m => m.FileTypes.Contains(".*") || m.FileTypes.Select(ft => ft.ToLower()).Contains(extension));
        #pragma warning restore CA1304, CA1311 // Specify a culture or use an invariant version
    }

    /// <summary>
    /// Applies pending migrations. Instances starting concurrently against the same database migrate one after another.
    /// </summary>
    public static void MigrateDatabase(this Context context)
    {
        // Serializes concurrent starts, e.g. two pods during a rolling update. The PostGIS branch runs a script
        // and bypasses the migration lock EF Core would otherwise take. An advisory lock belongs to the session,
        // so the connection stays open until the lock is released.
        context.Database.OpenConnection();
        try
        {
            // shortcut: the wait is bounded by the default command timeout (30 s); a longer migration makes the
            // waiting instance fail its start and restart, and it then finds nothing pending.
            context.Database.ExecuteSql($"SELECT pg_advisory_lock({MigrationLockKey})");
            try
            {
                if (context.Database.GetPendingMigrations().Any())
                {
                    context.ApplyMigrations();
                }
            }
            finally
            {
                context.Database.ExecuteSql($"SELECT pg_advisory_unlock({MigrationLockKey})");
            }
        }
        finally
        {
            context.Database.CloseConnection();
        }
    }

    private static void ApplyMigrations(this Context context)
    {
        if (context.IsPostgisInstalled())
        {
            // Workaround for azure dbs requiring admin permission for "CREATE EXTENSION IF NOT EXISTS postgis" even if it is already installed.
            // See: https://github.com/npgsql/efcore.pg/issues/3496
            var migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();
            var migrationScript = migrator
                .GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent)
                .Replace("CREATE EXTENSION IF NOT EXISTS postgis;", "");
            context.Database.ExecuteSqlRaw(migrationScript);
        }
        else
        {
            // Full migration including postgis installation.
            context.Database.Migrate();
        }
    }

    private static bool IsPostgisInstalled(this Context context)
    {
        return context.Database
            .SqlQuery<int>($"SELECT 1 FROM pg_extension WHERE extname = 'postgis'")
            .Any();
    }
}
