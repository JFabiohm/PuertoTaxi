using Microsoft.EntityFrameworkCore.Migrations;

namespace PuertoTaxi.Api.Data.Migrations;

/// <summary>
/// Índices para las tareas de limpieza de MaintenanceService y expiración de
/// viajes pendientes: OtpCodes.CreatedAtUtc, TripMessages.CreatedAtUtc,
/// RefreshTokens.ExpiresAtUtc/RevokedAtUtc y Trips(Status, ExpiresAtUtc).
/// </summary>
public partial class PerformanceIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_OtpCodes_CreatedAtUtc",
            table: "OtpCodes",
            column: "CreatedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_RefreshTokens_ExpiresAtUtc",
            table: "RefreshTokens",
            column: "ExpiresAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_RefreshTokens_RevokedAtUtc",
            table: "RefreshTokens",
            column: "RevokedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_TripMessages_CreatedAtUtc",
            table: "TripMessages",
            column: "CreatedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_Trips_Status_ExpiresAtUtc",
            table: "Trips",
            columns: new[] { "Status", "ExpiresAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_OtpCodes_CreatedAtUtc",
            table: "OtpCodes");

        migrationBuilder.DropIndex(
            name: "IX_RefreshTokens_ExpiresAtUtc",
            table: "RefreshTokens");

        migrationBuilder.DropIndex(
            name: "IX_RefreshTokens_RevokedAtUtc",
            table: "RefreshTokens");

        migrationBuilder.DropIndex(
            name: "IX_TripMessages_CreatedAtUtc",
            table: "TripMessages");

        migrationBuilder.DropIndex(
            name: "IX_Trips_Status_ExpiresAtUtc",
            table: "Trips");
    }
}
