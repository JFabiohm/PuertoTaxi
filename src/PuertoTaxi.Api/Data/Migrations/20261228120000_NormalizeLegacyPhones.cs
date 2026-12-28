using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PuertoTaxi.Api.Data.Migrations
{
    /// <summary>
    /// Reconciliación de datos: normaliza Users.Phone de 8 dígitos locales
    /// costarricenses a 506XXXXXXXX solo cuando el teléfono canónico no existe.
    /// Los casos en colisión (ya existe una cuenta con el canónico) se dejan
    /// sin tocar; el código de login prefiere la cuenta canónica y no duplica.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261228120000_NormalizeLegacyPhones")]
    public partial class NormalizeLegacyPhones : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Idempotente: tras normalizar, LEN(Phone) ya no es 8. Si el canónico
            // existe, la fila legada se conserva para revisión manual.
            migrationBuilder.Sql("""
                UPDATE u
                SET u.[Phone] = N'506' + u.[Phone]
                FROM [Users] AS u
                WHERE LEN(u.[Phone]) = 8
                  AND u.[Phone] NOT LIKE N'%[^0-9]%'
                  AND NOT EXISTS (
                      SELECT 1
                      FROM [Users] AS c
                      WHERE c.[Phone] = N'506' + u.[Phone]
                  );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // No se revierte: volver al formato legado volvería a duplicar cuentas.
        }
    }
}
