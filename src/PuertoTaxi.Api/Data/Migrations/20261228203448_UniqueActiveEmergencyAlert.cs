using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PuertoTaxi.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class UniqueActiveEmergencyAlert : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EmergencyAlerts_DriverId",
                table: "EmergencyAlerts");

            migrationBuilder.CreateIndex(
                name: "UX_EmergencyAlerts_DriverId_Active",
                table: "EmergencyAlerts",
                column: "DriverId",
                unique: true,
                filter: "[IsActive] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_EmergencyAlerts_DriverId_Active",
                table: "EmergencyAlerts");

            migrationBuilder.CreateIndex(
                name: "IX_EmergencyAlerts_DriverId",
                table: "EmergencyAlerts",
                column: "DriverId");
        }
    }
}
