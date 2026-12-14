using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Geopilot.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryOrganisations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeliveryOrganisation",
                columns: table => new
                {
                    DeliveriesId = table.Column<int>(type: "integer", nullable: false),
                    OrganisationsId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryOrganisation", x => new { x.DeliveriesId, x.OrganisationsId });
                    table.ForeignKey(
                        name: "FK_DeliveryOrganisation_Deliveries_DeliveriesId",
                        column: x => x.DeliveriesId,
                        principalTable: "Deliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DeliveryOrganisation_Organisations_OrganisationsId",
                        column: x => x.OrganisationsId,
                        principalTable: "Organisations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryOrganisation_OrganisationsId",
                table: "DeliveryOrganisation",
                column: "OrganisationsId");

            // Existing deliveries get the organisations of their mandate their supplier is a member of today: which ones
            // it was a member of when it delivered is not known.
            migrationBuilder.Sql("""
                INSERT INTO "DeliveryOrganisation" ("DeliveriesId", "OrganisationsId")
                SELECT d."Id", mo."OrganisationsId"
                FROM "Deliveries" d
                JOIN "MandateOrganisation" mo ON mo."MandatesId" = d."MandateId"
                WHERE EXISTS (SELECT 1 FROM "OrganisationUser" ou
                              WHERE ou."OrganisationsId" = mo."OrganisationsId" AND ou."UsersId" = d."DeliveredByUserId")
                   OR EXISTS (SELECT 1 FROM "MachineClientOrganisation" mc
                              WHERE mc."OrganisationsId" = mo."OrganisationsId" AND mc."MachineClientsId" = d."DeliveredByClientId");
                """);

            // A delivery whose supplier is in none of them any more goes to the organisation of its mandate if that is the
            // only one: only its members could deliver there. Public mandates are left out: delivering there did not
            // always require membership.
            migrationBuilder.Sql("""
                INSERT INTO "DeliveryOrganisation" ("DeliveriesId", "OrganisationsId")
                SELECT d."Id", mo."OrganisationsId"
                FROM "Deliveries" d
                JOIN "Mandates" m ON m."Id" = d."MandateId"
                JOIN "MandateOrganisation" mo ON mo."MandatesId" = d."MandateId"
                WHERE NOT m."IsPublic"
                  AND NOT EXISTS (SELECT 1 FROM "DeliveryOrganisation" x WHERE x."DeliveriesId" = d."Id")
                  AND (SELECT count(*) FROM "MandateOrganisation" n WHERE n."MandatesId" = d."MandateId") = 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeliveryOrganisation");
        }
    }
}
