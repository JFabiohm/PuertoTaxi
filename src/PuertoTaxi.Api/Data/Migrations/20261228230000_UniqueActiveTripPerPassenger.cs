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
    /// Nota para producción: si existieran pasajeros con más de un viaje
    /// activo (por ejemplo, viajes Pending creados antes de esta regla que aún
    /// no hayan expirado), la creación del índice fallará y esta migración no
    /// quedará marcada como aplicada. En ese caso hay que revisar y cancelar
    /// manualmente los duplicados y volver a ejecutar la migración; no se
    /// modifican datos automáticamente.
    /// </para>
    /// </summary>
    public partial class UniqueActiveTripPerPassenger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
