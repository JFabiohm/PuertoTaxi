using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PuertoTaxi.Api.Data.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// Antes de crear el índice único filtrado se reconcilian alertas activas
    /// duplicadas por chofer: se conserva la más reciente (CreatedAtUtc DESC,
    /// Id DESC) y las anteriores se marcan resueltas. En este punto del esquema
    /// aún no existe ResolutionNote, así que solo se llenan IsActive,
    /// ResolvedAtUtc y ResolvedByUserId.
    /// </summary>
    public partial class UniqueActiveEmergencyAlert : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ;WITH AlertasActivas AS (
                    SELECT [Id],
                           ROW_NUMBER() OVER (
                               PARTITION BY [DriverId]
                               ORDER BY [CreatedAtUtc] DESC, [Id] DESC
                           ) AS rn
                    FROM [EmergencyAlerts]
                    WHERE [IsActive] = 1
                )
                UPDATE e
                SET e.[IsActive] = 0,
                    e.[ResolvedAtUtc] = SYSUTCDATETIME(),
                    e.[ResolvedByUserId] = NULL
                FROM [EmergencyAlerts] AS e
                INNER JOIN AlertasActivas AS a ON a.[Id] = e.[Id]
                WHERE a.rn > 1;
                """);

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
