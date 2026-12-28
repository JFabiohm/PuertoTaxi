using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PuertoTaxi.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmergencyResolutionNote : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nota de la central al resolver, separada de la nota original del chofer.
            migrationBuilder.AddColumn<string>(
                name: "ResolutionNote",
                table: "EmergencyAlerts",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ResolutionNote",
                table: "EmergencyAlerts");
        }
    }
}
