using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Coordenadas opcionales de recogida del viaje: persistencia, contrato JSON
/// compatible, ocultamiento en la bolsa de pendientes, validaciones y migración.
/// </summary>
public class TripPickupLocationTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string MigrationId = "20261229010000_TripPickupLocation";
    private const string PreviousMigrationId = "20261229000000_DefaultDriverPreferences";

    private static Task<HttpResponseMessage> PostTripAsync(
        HttpClient passenger,
        decimal? pickupLatitude,
        decimal? pickupLongitude) =>
        passenger.PostAsJsonAsync("/api/trips", new
        {
            zone = "Puntarenas Centro",
            exactAddress = "Calle 1, casa 2",
            paymentMethod = "Sinpe",
            hasPet = false,
            pickupLatitude,
            pickupLongitude
        });

    // ------------------------------------------------------------ persistencia y contrato
    [Fact]
    public async Task Viaje_con_coordenadas_validas_las_persiste_y_las_devuelve_a_pasajero_y_chofer()
    {
        var (passenger, _) = await NewPassengerAsync();
        var res = await PostTripAsync(passenger, 9.976543m, -84.838123m);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var created = await ReadAsync<TripDto>(res);

        Assert.Equal(9.976543m, created.PickupLatitude);
        Assert.Equal(-84.838123m, created.PickupLongitude);

        var stored = await Factory.WithDbAsync(db =>
            db.Trips.AsNoTracking().SingleAsync(t => t.Id == created.Id));
        Assert.Equal(9.976543m, stored.PickupLatitude);
        Assert.Equal(-84.838123m, stored.PickupLongitude);

        // El pasajero las ve en detalle y en sus viajes.
        var detail = await ReadAsync<TripDto>(await passenger.GetAsync($"/api/trips/{created.Id}"));
        Assert.Equal(9.976543m, detail.PickupLatitude);
        Assert.Equal(-84.838123m, detail.PickupLongitude);

        var mine = await passenger.GetFromJsonAsync<List<TripDto>>("/api/trips/me");
        var listed = mine!.Single(t => t.Id == created.Id);
        Assert.Equal(9.976543m, listed.PickupLatitude);
        Assert.Equal(-84.838123m, listed.PickupLongitude);

        // Al aceptar, el chofer asignado también recibe las coordenadas.
        var (driver, _, _) = await NewDriverAsync();
        var accept = await driver.PostAsync($"/api/trips/{created.Id}/accept", null);
        accept.EnsureSuccessStatusCode();
        var accepted = await ReadAsync<TripDto>(accept);
        Assert.Equal(9.976543m, accepted.PickupLatitude);
        Assert.Equal(-84.838123m, accepted.PickupLongitude);

        var driverDetail = await ReadAsync<TripDto>(await driver.GetAsync($"/api/trips/{created.Id}"));
        Assert.Equal(9.976543m, driverDetail.PickupLatitude);
        Assert.Equal(-84.838123m, driverDetail.PickupLongitude);
    }

    [Fact]
    public async Task Viaje_sin_coordenadas_sigue_funcionando_y_quedan_en_null()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);

        Assert.Null(trip.PickupLatitude);
        Assert.Null(trip.PickupLongitude);

        var stored = await Factory.WithDbAsync(db =>
            db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id));
        Assert.Null(stored.PickupLatitude);
        Assert.Null(stored.PickupLongitude);

        // El JSON de respuesta incluye las propiedades en camelCase (aunque sean null).
        var json = await (await passenger.GetAsync($"/api/trips/{trip.Id}")).Content.ReadAsStringAsync();
        Assert.Contains("\"pickupLatitude\":null", json);
        Assert.Contains("\"pickupLongitude\":null", json);
    }

    [Fact]
    public async Task Available_oculta_las_coordenadas_antes_de_aceptar()
    {
        var (passenger, _) = await NewPassengerAsync();
        var res = await PostTripAsync(passenger, 9.976543m, -84.838123m);
        res.EnsureSuccessStatusCode();
        var trip = await ReadAsync<TripDto>(res);

        var (driver, _, _) = await NewDriverAsync();
        var available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");

        var listed = available!.Single(t => t.Id == trip.Id);
        Assert.Null(listed.PickupLatitude);
        Assert.Null(listed.PickupLongitude);
        Assert.DoesNotContain("Calle 1", listed.ExactAddress, StringComparison.OrdinalIgnoreCase);

        // Al aceptar recién se revelan.
        var accept = await driver.PostAsync($"/api/trips/{trip.Id}/accept", null);
        accept.EnsureSuccessStatusCode();
        var accepted = await ReadAsync<TripDto>(accept);
        Assert.Equal(9.976543m, accepted.PickupLatitude);
        Assert.Equal(-84.838123m, accepted.PickupLongitude);
    }

    // ------------------------------------------------------------ validaciones
    [Fact]
    public async Task Solo_latitud_o_solo_longitud_es_rechazado_con_mensaje_claro()
    {
        var (passenger, auth) = await NewPassengerAsync();

        var onlyLat = await PostTripAsync(passenger, 9.976m, null);
        Assert.Equal(HttpStatusCode.BadRequest, onlyLat.StatusCode);
        Assert.Contains("Debes enviar latitud y longitud juntas.",
            await onlyLat.Content.ReadAsStringAsync());

        var onlyLng = await PostTripAsync(passenger, null, -84.838m);
        Assert.Equal(HttpStatusCode.BadRequest, onlyLng.StatusCode);
        Assert.Contains("Debes enviar latitud y longitud juntas.",
            await onlyLng.Content.ReadAsStringAsync());

        var hasTrips = await Factory.WithDbAsync(db =>
            db.Trips.AnyAsync(t => t.PassengerId == auth.User.Id));
        Assert.False(hasTrips);
    }

    [Fact]
    public async Task Coordenadas_fuera_de_rango_son_rechazadas()
    {
        var (passenger, auth) = await NewPassengerAsync();

        var invalidas = new (decimal Lat, decimal Lng)[]
        {
            (90.000001m, -84.8m),
            (-90.000001m, -84.8m),
            (9.976m, 180.000001m),
            (9.976m, -180.000001m)
        };

        foreach (var (lat, lng) in invalidas)
        {
            var res = await PostTripAsync(passenger, lat, lng);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Sin viajes creados por los intentos rechazados.
        var hasTrips = await Factory.WithDbAsync(db =>
            db.Trips.AnyAsync(t => t.PassengerId == auth.User.Id));
        Assert.False(hasTrips);
    }

    [Fact]
    public async Task Coordenada_centinela_0_0_es_rechazada()
    {
        var (passenger, _) = await NewPassengerAsync();

        var res = await PostTripAsync(passenger, 0m, 0m);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("La ubicación de recogida no es válida.", await res.Content.ReadAsStringAsync());
    }

    // ------------------------------------------------------------ migración y SQL
    [Fact]
    public async Task Migracion_agrega_columnas_nullable_y_conserva_viajes_legados()
    {
        var testDbName = "PuertoTaxiTests_mig_" + Guid.NewGuid().ToString("N");
        var connectionString = Factory.ConnectionString
            .Replace(Factory.DatabaseName, testDbName, StringComparison.Ordinal);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        var passengerId = Guid.NewGuid();
        var legacyTripId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        try
        {
            await using (var db = new AppDbContext(options))
            {
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigrationId);

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [Users] ([Id], [Phone], [Role], [IsActive], [FailedLoginCount], [CreatedAtUtc], [UpdatedAtUtc])
                    VALUES ({passengerId}, {NewPhone()}, N'Passenger', 1, 0, {now}, {now});
                    """);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [Trips]
                        ([Id], [PassengerId], [Zone], [ExactAddress], [PaymentMethod],
                         [HasPet], [MariaStyle], [UnitType], [Status], [CreatedAtUtc])
                    VALUES ({legacyTripId}, {passengerId}, N'Puntarenas Centro', N'Calle 1',
                        N'Sinpe', 0, N'TIQUETE Y FECHA AL DIA', N'CUALQUIERA', N'Pending', {now});
                    """);

                await migrator.MigrateAsync();
                // Segunda pasada: la migración debe ser idempotente.
                await migrator.MigrateAsync();
            }

            var columns = await ReadPickupColumnsAsync(connectionString);
            Assert.Equal(2, columns.Count);
            foreach (var column in columns.Values)
            {
                Assert.Equal("decimal", column.DataType);
                Assert.Equal(9, column.Precision);
                Assert.Equal(6, column.Scale);
                Assert.Equal("YES", column.IsNullable);
            }

            await using (var db = new AppDbContext(options))
            {
                var legacy = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == legacyTripId);
                Assert.Null(legacy.PickupLatitude);
                Assert.Null(legacy.PickupLongitude);

                var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(MigrationId, applied);
            }
        }
        finally
        {
            await DropDatabaseAsync(connectionString);
        }
    }

    [Fact]
    public async Task Script_SQL_crea_las_columnas_y_es_idempotente()
    {
        var testDbName = "PuertoTaxiTests_sql_" + Guid.NewGuid().ToString("N");
        var connectionString = Factory.ConnectionString
            .Replace(Factory.DatabaseName, testDbName, StringComparison.Ordinal);
        var masterConnectionString = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = "master"
        }.ConnectionString;

        try
        {
            await using (var master = new SqlConnection(masterConnectionString))
            {
                await master.OpenAsync();
                await using var create = master.CreateCommand();
                create.CommandText = $"CREATE DATABASE [{testDbName}]";
                await create.ExecuteNonQueryAsync();
            }

            var scriptPath = FindDatabaseScript();
            var script = (await File.ReadAllTextAsync(scriptPath)).TrimStart('\uFEFF');
            var batches = Regex.Split(script, @"^\s*GO\s*$",
                    RegexOptions.Multiline | RegexOptions.IgnoreCase)
                .Where(b => !string.IsNullOrWhiteSpace(b))
                .ToList();

            // Primera pasada crea todo; segunda pasada no debe fallar (idempotente).
            for (var pass = 0; pass < 2; pass++)
            {
                await using var connection = new SqlConnection(connectionString);
                await connection.OpenAsync();
                foreach (var batch in batches)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = batch;
                    command.CommandTimeout = 120;
                    await command.ExecuteNonQueryAsync();
                }
            }

            var columns = await ReadPickupColumnsAsync(connectionString);
            Assert.Equal(2, columns.Count);
            Assert.Equal("decimal", columns["PickupLatitude"].DataType);
            Assert.Equal(9, columns["PickupLatitude"].Precision);
            Assert.Equal(6, columns["PickupLatitude"].Scale);
            Assert.Equal("YES", columns["PickupLatitude"].IsNullable);
            Assert.Equal("decimal", columns["PickupLongitude"].DataType);
            Assert.Equal(9, columns["PickupLongitude"].Precision);
            Assert.Equal(6, columns["PickupLongitude"].Scale);
            Assert.Equal("YES", columns["PickupLongitude"].IsNullable);

            await using var check = new SqlConnection(connectionString);
            await check.OpenAsync();
            await using var history = check.CreateCommand();
            history.CommandText =
                "SELECT COUNT(*) FROM [__EFMigrationsHistory] WHERE [MigrationId] = @id";
            history.Parameters.AddWithValue("@id", MigrationId);
            Assert.Equal(1, (int)(await history.ExecuteScalarAsync())!);
        }
        finally
        {
            await DropDatabaseAsync(connectionString);
        }
    }

    // ------------------------------------------------------------ helpers
    private static async Task<Dictionary<string, (string DataType, int Precision, int Scale, string IsNullable)>>
        ReadPickupColumnsAsync(string connectionString)
    {
        var result = new Dictionary<string, (string, int, int, string)>(StringComparer.Ordinal);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COLUMN_NAME, DATA_TYPE, NUMERIC_PRECISION, NUMERIC_SCALE, IS_NULLABLE
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_NAME = N'Trips' AND COLUMN_NAME IN (N'PickupLatitude', N'PickupLongitude');
            """;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = (
                reader.GetString(1),
                Convert.ToInt32(reader.GetValue(2)),
                Convert.ToInt32(reader.GetValue(3)),
                reader.GetString(4));
        }
        return result;
    }

    private static async Task DropDatabaseAsync(string connectionString)
    {
        SqlConnection.ClearAllPools();
        var masterConnectionString = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = "master"
        }.ConnectionString;
        var database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;

        await using var master = new SqlConnection(masterConnectionString);
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandText = $"""
            IF DB_ID(N'{database}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{database}];
            END
            """;
        await command.ExecuteNonQueryAsync();
        SqlConnection.ClearAllPools();
    }

    private static string FindDatabaseScript()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "PuertoTaxi.Database.sql");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("No se encontró PuertoTaxi.Database.sql.");
    }
}
