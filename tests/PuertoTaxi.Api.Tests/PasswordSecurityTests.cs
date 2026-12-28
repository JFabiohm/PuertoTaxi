using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PuertoTaxi.Api.Configuration;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Validation;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Seguridad de cuentas: cambio de contraseña propio, reset por admin,
/// login uniforme/anti-enumeración y validación de la política en el seed.
/// </summary>
public class PasswordSecurityTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string NewValidPassword = "Nueva.Clave2026";

    private static async Task<(int? Status, string? Title, string? Detail)> ReadProblemAsync(
        HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        return (
            root.TryGetProperty("status", out var status) ? status.GetInt32() : null,
            root.TryGetProperty("title", out var title) ? title.GetString() : null,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }

    // ------------------------------------------------------------ cambio propio
    [Fact]
    public async Task Cambio_de_password_propio_funciona_y_revoca_refresh_anteriores()
    {
        var (driver, driverDto, email) = await NewDriverAsync(setAvailable: false);
        var sessionBefore = await LoginAsync(email, ApiFactory.DriverPassword);

        var res = await driver.PostAsJsonAsync("/api/me/password", new
        {
            currentPassword = ApiFactory.DriverPassword,
            newPassword = NewValidPassword
        });

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        // El refresh anterior quedó revocado.
        var refresh = await Anon.PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = sessionBefore.RefreshToken
        });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        // La contraseña vieja ya no sirve; la nueva sí.
        var oldLogin = await Anon.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = ApiFactory.DriverPassword
        });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);

        var newLogin = await LoginAsync(email, NewValidPassword);
        Assert.Equal(email, newLogin.User.Email);

        var stored = await Factory.WithDbAsync(async db =>
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == driverDto.Id);
            var audited = await db.AuditLogs.AsNoTracking()
                .AnyAsync(a => a.Action == "auth.password_change" &&
                               a.EntityId == driverDto.Id.ToString());
            return (user.FailedLoginCount, user.LockoutEndUtc, audited);
        });

        Assert.Equal(0, stored.FailedLoginCount);
        Assert.Null(stored.LockoutEndUtc);
        Assert.True(stored.audited);
    }

    [Fact]
    public async Task Cambio_de_password_rechaza_actual_incorrecta_sin_cambiar_nada()
    {
        var (driver, _, email) = await NewDriverAsync(setAvailable: false);
        var sessionBefore = await LoginAsync(email, ApiFactory.DriverPassword);

        var res = await driver.PostAsJsonAsync("/api/me/password", new
        {
            currentPassword = "Otra.Cosa2026",
            newPassword = NewValidPassword
        });

        Assert.Contains(res.StatusCode,
            new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized });

        // La contraseña original sigue sirviendo y la nueva no.
        await LoginAsync(email, ApiFactory.DriverPassword);
        var withNew = await Anon.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = NewValidPassword
        });
        Assert.Equal(HttpStatusCode.Unauthorized, withNew.StatusCode);

        // Un intento fallido no debe revocar la sesión existente.
        var refresh = await Anon.PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = sessionBefore.RefreshToken
        });
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    [Fact]
    public async Task Cambio_de_password_rechaza_nueva_con_politica_debil()
    {
        var (driver, _, email) = await NewDriverAsync(setAvailable: false);

        var weakPasswords = new[]
        {
            "Abc.12345",
            "sinmayusculas.1",
            "SINNUMEROS.ABC",
            "Aa1" + new string('x', 126)
        };

        foreach (var weak in weakPasswords)
        {
            var res = await driver.PostAsJsonAsync("/api/me/password", new
            {
                currentPassword = ApiFactory.DriverPassword,
                newPassword = weak
            });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // La contraseña no cambió tras los intentos rechazados.
        await LoginAsync(email, ApiFactory.DriverPassword);
    }

    [Fact]
    public async Task Pasajero_no_puede_cambiar_password_ni_adquirir_una()
    {
        var (passenger, auth) = await NewPassengerAsync();

        var res = await passenger.PostAsJsonAsync("/api/me/password", new
        {
            currentPassword = "Actual.12345",
            newPassword = NewValidPassword
        });

        Assert.Contains(res.StatusCode,
            new[] { HttpStatusCode.Conflict, HttpStatusCode.BadRequest });

        var hash = await Factory.WithDbAsync(db => db.Users.AsNoTracking()
            .Where(u => u.Id == auth.User.Id)
            .Select(u => u.PasswordHash)
            .SingleAsync());
        Assert.Null(hash);
    }

    [Fact]
    public async Task Administrador_puede_cambiar_su_propia_password()
    {
        await using var local = new ApiFactory();
        var anon = local.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var login = await anon.PostAsJsonAsync("/api/auth/login", new
        {
            email = ApiFactory.AdminEmail,
            password = ApiFactory.AdminPassword
        });
        login.EnsureSuccessStatusCode();
        var auth = await ReadAsync<AuthResponse>(login);

        var client = local.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        var res = await client.PostAsJsonAsync("/api/me/password", new
        {
            currentPassword = ApiFactory.AdminPassword,
            newPassword = NewValidPassword
        });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        var oldLogin = await anon.PostAsJsonAsync("/api/auth/login", new
        {
            email = ApiFactory.AdminEmail,
            password = ApiFactory.AdminPassword
        });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);

        var newLogin = await anon.PostAsJsonAsync("/api/auth/login", new
        {
            email = ApiFactory.AdminEmail,
            password = NewValidPassword
        });
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
    }

    // ------------------------------------------------------------ reset por admin
    [Fact]
    public async Task Admin_resetea_password_de_chofer_revoca_refresh_y_audita()
    {
        var (_, driverDto, email) = await NewDriverAsync(setAvailable: false);
        var driverSession = await LoginAsync(email, ApiFactory.DriverPassword);
        var admin = await AdminClientAsync();

        var res = await admin.PostAsJsonAsync(
            $"/api/admin/users/{driverDto.Id}/reset-password",
            new { newPassword = NewValidPassword });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        var refresh = await Anon.PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = driverSession.RefreshToken
        });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        var oldLogin = await Anon.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = ApiFactory.DriverPassword
        });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);

        var newLogin = await LoginAsync(email, NewValidPassword);
        Assert.Equal(email, newLogin.User.Email);

        var audited = await Factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .AnyAsync(a => a.Action == "admin.password_reset" &&
                           a.EntityId == driverDto.Id.ToString()));
        Assert.True(audited);
    }

    [Fact]
    public async Task Admin_no_puede_resetear_password_a_pasajero_ni_a_inexistente()
    {
        var (_, passengerAuth) = await NewPassengerAsync();
        var admin = await AdminClientAsync();

        var toPassenger = await admin.PostAsJsonAsync(
            $"/api/admin/users/{passengerAuth.User.Id}/reset-password",
            new { newPassword = NewValidPassword });
        Assert.Contains(toPassenger.StatusCode,
            new[] { HttpStatusCode.BadRequest, HttpStatusCode.Conflict });

        var passengerHash = await Factory.WithDbAsync(db => db.Users.AsNoTracking()
            .Where(u => u.Id == passengerAuth.User.Id)
            .Select(u => u.PasswordHash)
            .SingleAsync());
        Assert.Null(passengerHash);

        var missing = await admin.PostAsJsonAsync(
            $"/api/admin/users/{Guid.NewGuid()}/reset-password",
            new { newPassword = NewValidPassword });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Reset_password_es_solo_para_admin_y_valida_politica()
    {
        var (driver, driverDto, _) = await NewDriverAsync(setAvailable: false);
        var (passenger, _) = await NewPassengerAsync();

        var driverRes = await driver.PostAsJsonAsync(
            $"/api/admin/users/{driverDto.Id}/reset-password",
            new { newPassword = NewValidPassword });
        Assert.Equal(HttpStatusCode.Forbidden, driverRes.StatusCode);

        var passengerRes = await passenger.PostAsJsonAsync(
            $"/api/admin/users/{driverDto.Id}/reset-password",
            new { newPassword = NewValidPassword });
        Assert.Equal(HttpStatusCode.Forbidden, passengerRes.StatusCode);

        var anonymous = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        var anonRes = await anonymous.PostAsJsonAsync(
            $"/api/admin/users/{driverDto.Id}/reset-password",
            new { newPassword = NewValidPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, anonRes.StatusCode);

        var admin = await AdminClientAsync();
        var weak = await admin.PostAsJsonAsync(
            $"/api/admin/users/{driverDto.Id}/reset-password",
            new { newPassword = "12345678" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
    }

    [Fact]
    public async Task Admin_puede_actualizar_password_de_chofer_en_edicion_y_rechaza_debil()
    {
        var (_, driverDto, email) = await NewDriverAsync(setAvailable: false);
        var previousSession = await LoginAsync(email, ApiFactory.DriverPassword);
        var admin = await AdminClientAsync();

        var weak = await admin.PutAsJsonAsync(
            $"/api/admin/drivers/{driverDto.Id}",
            new { password = "debil" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var ok = await admin.PutAsJsonAsync(
            $"/api/admin/drivers/{driverDto.Id}",
            new { password = NewValidPassword });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var refresh = await Anon.PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = previousSession.RefreshToken
        });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        await LoginAsync(email, NewValidPassword);
    }

    // ------------------------------------------------------------ login uniforme
    [Fact]
    public async Task Login_inexistente_y_password_incorrecta_dan_la_misma_respuesta_401()
    {
        var (_, _, email) = await NewDriverAsync(setAvailable: false);

        var missing = await Anon.PostAsJsonAsync("/api/auth/login", new
        {
            email = $"nadie{NewSuffix()}@test.local",
            password = "Mala.12345"
        });
        var wrong = await Anon.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = "Mala.12345"
        });

        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var missingProblem = await ReadProblemAsync(missing);
        var wrongProblem = await ReadProblemAsync(wrong);
        Assert.Equal(missingProblem, wrongProblem);
        Assert.Equal("Credenciales inválidas", missingProblem.Title);
        Assert.Equal("Correo o contraseña incorrectos.", missingProblem.Detail);
    }

    [Fact]
    public async Task Cuenta_bloqueada_responde_401_uniforme_y_mantiene_el_bloqueo()
    {
        var (_, driverDto, email) = await NewDriverAsync(setAvailable: false);

        for (var i = 0; i < 5; i++)
        {
            var bad = await Anon.PostAsJsonAsync("/api/auth/login", new
            {
                email,
                password = "Mala.12345"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }

        var locked = await Anon.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = ApiFactory.DriverPassword
        });

        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        var problem = await ReadProblemAsync(locked);
        Assert.Equal("Credenciales inválidas", problem.Title);
        Assert.Equal("Correo o contraseña incorrectos.", problem.Detail);

        var state = await Factory.WithDbAsync(db => db.Users.AsNoTracking()
            .Where(u => u.Id == driverDto.Id)
            .Select(u => new { u.LockoutEndUtc, u.FailedLoginCount })
            .SingleAsync());

        Assert.NotNull(state.LockoutEndUtc);
        Assert.True(state.LockoutEndUtc > DateTime.UtcNow);
        Assert.Equal(0, state.FailedLoginCount);
    }

    // ------------------------------------------------------------ seed
    [Fact]
    public async Task Seed_con_password_admin_debil_falla_antes_de_crear_admin()
    {
        var testDbName = "PuertoTaxiTests_" + Guid.NewGuid().ToString("N");
        var connectionString = Factory.ConnectionString
            .Replace(Factory.DatabaseName, testDbName, StringComparison.Ordinal);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        try
        {
            await using var db = new AppDbContext(options);
            await db.Database.MigrateAsync();

            var services = new ServiceCollection();
            services.AddSingleton(db);
            services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
            services.AddSingleton<IOptions<SeedOptions>>(Options.Create(new SeedOptions
            {
                AdminEmail = "admin@test.local",
                AdminPhone = "50600000001",
                AdminPassword = "debil"
            }));
            services.AddSingleton<IHostEnvironment>(new TestHostEnvironment());
            services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
            await using var provider = services.BuildServiceProvider();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => DbSeeder.SeedAsync(provider));

            Assert.Contains("Seed:AdminPassword", ex.Message);
            Assert.Contains("política", ex.Message);
            Assert.False(await db.Users.AnyAsync(u => u.Role == UserRole.Admin));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var cleanup = new AppDbContext(options);
            await cleanup.Database.EnsureDeletedAsync();
            SqlConnection.ClearAllPools();
        }
    }

    [Fact]
    public async Task Seed_con_admin_existente_no_falla_por_password_legada_debil()
    {
        var testDbName = "PuertoTaxiTests_" + Guid.NewGuid().ToString("N");
        var connectionString = Factory.ConnectionString
            .Replace(Factory.DatabaseName, testDbName, StringComparison.Ordinal);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        try
        {
            await using var db = new AppDbContext(options);
            await db.Database.MigrateAsync();

            var hasher = new PasswordHasher<User>();
            var existing = new User
            {
                Email = "admin@test.local",
                Phone = "50600000001",
                FullName = "Admin Existente",
                Role = UserRole.Admin,
                PhoneVerifiedAtUtc = DateTime.UtcNow
            };
            existing.PasswordHash = hasher.HashPassword(existing, "Admin.12345");
            var originalHash = existing.PasswordHash;
            db.Users.Add(existing);
            await db.SaveChangesAsync();

            var services = new ServiceCollection();
            services.AddSingleton(db);
            services.AddSingleton<IPasswordHasher<User>>(hasher);
            // Contraseña legada que no cumple la política: no debe tumbar el arranque
            // porque el admin ya existe y no se va a crear ni modificar.
            services.AddSingleton<IOptions<SeedOptions>>(Options.Create(new SeedOptions
            {
                AdminEmail = "admin@test.local",
                AdminPhone = "50600000001",
                AdminPassword = "debil"
            }));
            services.AddSingleton<IHostEnvironment>(new TestHostEnvironment());
            services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
            await using var provider = services.BuildServiceProvider();

            await DbSeeder.SeedAsync(provider);

            var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Role == UserRole.Admin);
            Assert.Equal(existing.Id, stored.Id);
            Assert.Equal(originalHash, stored.PasswordHash);
            Assert.Equal(1, await db.Users.CountAsync(u => u.Role == UserRole.Admin));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var cleanup = new AppDbContext(options);
            await cleanup.Database.EnsureDeletedAsync();
            SqlConnection.ClearAllPools();
        }
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "PuertoTaxi.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>Pruebas unitarias de la política compartida de contraseñas.</summary>
public class PasswordPolicyTests
{
    [Theory]
    [InlineData("Admin.12345")]
    [InlineData("Chofer.12345")]
    [InlineData("Demo.12345")]
    [InlineData("Nueva.Clave2026")]
    public void Politica_acepta_passwords_validas(string password)
    {
        Assert.True(PasswordPolicy.IsValid(password));
        PasswordPolicy.EnsureValid(password);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Abc.12345")]
    [InlineData("sinmayusculas.1")]
    [InlineData("SINNUMEROS.ABC")]
    public void Politica_rechaza_passwords_debiles(string password)
    {
        Assert.False(PasswordPolicy.IsValid(password));
        var ex = Assert.Throws<InvalidOperationException>(
            () => PasswordPolicy.EnsureValid(password));
        Assert.Contains("política", ex.Message);
    }

    [Fact]
    public void Politica_rechaza_password_mayor_a_128()
    {
        var password = "Aa1" + new string('x', 126);
        Assert.False(PasswordPolicy.IsValid(password));
        Assert.NotNull(PasswordPolicy.FirstError(password));
    }
}
