using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Geopilot.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddMandateConsumers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MandateConsumer",
                columns: table => new
                {
                    MachineClientsId = table.Column<int>(type: "integer", nullable: false),
                    MandatesId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MandateConsumer", x => new { x.MachineClientsId, x.MandatesId });
                    table.ForeignKey(
                        name: "FK_MandateConsumer_MachineClients_MachineClientsId",
                        column: x => x.MachineClientsId,
                        principalTable: "MachineClients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MandateConsumer_Mandates_MandatesId",
                        column: x => x.MandatesId,
                        principalTable: "Mandates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MandateConsumer_MandatesId",
                table: "MandateConsumer",
                column: "MandatesId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MandateConsumer");
        }
    }
}
