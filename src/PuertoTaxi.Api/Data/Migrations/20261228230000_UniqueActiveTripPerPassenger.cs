using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PuertoTaxi.Api.Data.Migrations
{
    /// <summary>
    /// Garantiza a nivel de base de datos un solo viaje activo por pasajero
    /// (índice único filtrado sobre Trips(PassengerId) para los estados
    /// Pending, Accepted e InProgress). El filtro usa AND de comparaciones
    /// distintas porque SQL Server rechaza OR en el predicado de un índice
    /// filtrado; los estados activos equivalen a los no terminales
    /// (Completed y Cancelled).
    /// <para>
    /// Antes de crear el índice se reconcilian duplicados activos por pasajero
    /// de forma determinista: se conserva el más reciente (CreatedAtUtc DESC,
    /// Id DESC) y los anteriores se cancelan con motivo explícito, para que el
    /// índice pueda crearse sobre datos históricos.
    /// </para>
    /// </summary>
    public partial class UniqueActiveTripPerPassenger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ;WITH ViajesActivos AS (
                    SELECT [Id],
                           ROW_NUMBER() OVER (
                               PARTITION BY [PassengerId]
                               ORDER BY [CreatedAtUtc] DESC, [Id] DESC
                           ) AS rn
                    FROM [Trips]
                    WHERE [Status] <> N'Completed' AND [Status] <> N'Cancelled'
                )
                UPDATE t
                SET t.[Status] = N'Cancelled',
                    t.[CancelledAtUtc] = SYSUTCDATETIME(),
                    t.[CancelReason] = N'Cancelado automáticamente por migración: viaje activo duplicado del pasajero'
                FROM [Trips] AS t
                INNER JOIN ViajesActivos AS v ON v.[Id] = t.[Id]
                WHERE v.rn > 1;
                """);

            migrationBuilder.CreateIndex(
                name: "UX_Trips_PassengerId_Active",
                table: "Trips",
                column: "PassengerId",
                unique: true,
                filter: "[Status] <> 'Completed' AND [Status] <> 'Cancelled'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Trips_PassengerId_Active",
                table: "Trips");
        }
    }
}
