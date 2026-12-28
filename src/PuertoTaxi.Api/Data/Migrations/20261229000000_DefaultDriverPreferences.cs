using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PuertoTaxi.Api.Data.Migrations
{
    /// <summary>
    /// Migración de compatibilidad: los perfiles creados antes del cambio tenían
    /// AcceptsSinpe/AcceptsPets en false por defecto y bloqueaban solicitudes SINPE
    /// y con mascota. Se activan ambos en los perfiles existentes que quedaron en
    /// false; los choferes pueden desactivarlos luego desde sus preferencias.
    /// </summary>
    public partial class DefaultDriverPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE [DriverProfiles]
                SET [AcceptsSinpe] = 1,
                    [AcceptsPets] = 1
                WHERE [AcceptsSinpe] = 0 OR [AcceptsPets] = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // No se revierte: volver a false bloquearía de nuevo viajes reales.
        }
    }
}
