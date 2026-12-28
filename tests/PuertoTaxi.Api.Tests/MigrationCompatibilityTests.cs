using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Regresiones de migraciones de datos: reconciliación determinista de viajes y
/// alertas activas duplicadas antes de crear índices únicos filtrados, y activación
/// de preferencias por defecto en perfiles de chofer existentes.
/// </summary>
public class MigrationCompatibilityTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Migraciones_reconcilian_duplicados_y_activan_preferencias()
    {
        var testDbName = "PuertoTaxiTests_" + Guid.NewGuid().ToString("N");
        var connectionString = Factory.ConnectionString
            .Replace(Factory.DatabaseName, testDbName, StringComparison.Ordinal);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        var passengerId = Guid.NewGuid();
        var driverId = Guid.NewGuid();
        var tripOldId = Guid.NewGuid();
        var tripNewId = Guid.NewGuid();
        var alertOldId = Guid.NewGuid();
        var alertNewId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var older = now.AddMinutes(-20);
        var newer = now.AddMinutes(-5);

        try
        {
            await using (var db = new AppDbContext(options))
            {
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync("20261228120000_NormalizeLegacyPhones");

                // Datos legados con esquema de esa altura (sin ResolutionNote aún).
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [Users] ([Id], [Phone], [Role], [IsActive], [FailedLoginCount], [CreatedAtUtc], [UpdatedAtUtc])
                    VALUES ({passengerId}, {NewPhone()}, N'Passenger', 1, 0, {now}, {now});
                    """);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [Users] ([Id], [Phone], [Role], [IsActive], [FailedLoginCount], [CreatedAtUtc], [UpdatedAtUtc])
                    VALUES ({driverId}, {NewPhone()}, N'Driver', 1, 0, {now}, {now});
                    """);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [DriverProfiles]
                        ([UserId], [LicensePlate], [UnitType], [CurrentZone], [Status],
                         [AcceptsSinpe], [AcceptsPets], [MariaStyle], [IsApproved])
                    VALUES ({driverId}, {("L" + Guid.NewGuid().ToString("N")[..8]).ToUpperInvariant()},
                        N'SEDAN', N'Puntarenas Centro', N'Offline', 0, 0,
                        N'TIQUETE Y FECHA AL DIA', 1);
                    """);

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [Trips]
                        ([Id], [PassengerId], [Zone], [ExactAddress], [PaymentMethod],
                         [HasPet], [MariaStyle], [UnitType], [Status], [CreatedAtUtc])
                    VALUES ({tripOldId}, {passengerId}, N'Puntarenas Centro', N'Calle 1',
                        N'Sinpe', 0, N'TIQUETE Y FECHA AL DIA', N'CUALQUIERA', N'Pending', {older});
                    """);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [Trips]
                        ([Id], [PassengerId], [Zone], [ExactAddress], [PaymentMethod],
                         [HasPet], [MariaStyle], [UnitType], [Status], [CreatedAtUtc])
                    VALUES ({tripNewId}, {passengerId}, N'Puntarenas Centro', N'Calle 2',
                        N'Sinpe', 0, N'TIQUETE Y FECHA AL DIA', N'CUALQUIERA', N'Pending', {newer});
                    """);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [EmergencyAlerts] ([Id], [DriverId], [Latitude], [Longitude], [IsActive], [CreatedAtUtc])
                    VALUES ({alertOldId}, {driverId}, 9.976, -84.838, 1, {older});
                    """);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [EmergencyAlerts] ([Id], [DriverId], [Latitude], [Longitude], [IsActive], [CreatedAtUtc])
                    VALUES ({alertNewId}, {driverId}, 9.977, -84.839, 1, {newer});
                    """);

                await migrator.MigrateAsync();
                // Segunda pasada: las migraciones y datos deben ser idempotentes.
                await migrator.MigrateAsync();
            }

            await using (var db = new AppDbContext(options))
            {
                var oldTrip = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == tripOldId);
                var newTrip = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == tripNewId);
                Assert.Equal(TripStatus.Cancelled, oldTrip.Status);
                Assert.NotNull(oldTrip.CancelledAtUtc);
                Assert.Contains("duplicado", oldTrip.CancelReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(TripStatus.Pending, newTrip.Status);
                Assert.Null(newTrip.CancelReason);

                var oldAlert = await db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alertOldId);
                var newAlert = await db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alertNewId);
                Assert.False(oldAlert.IsActive);
                Assert.NotNull(oldAlert.ResolvedAtUtc);
                Assert.True(newAlert.IsActive);
                Assert.Null(newAlert.ResolvedAtUtc);

                var profile = await db.DriverProfiles.AsNoTracking().SingleAsync(d => d.UserId == driverId);
                Assert.True(profile.AcceptsSinpe);
                Assert.True(profile.AcceptsPets);
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var cleanup = new AppDbContext(options);
            await cleanup.Database.EnsureDeletedAsync();
            SqlConnection.ClearAllPools();
        }
    }
}
