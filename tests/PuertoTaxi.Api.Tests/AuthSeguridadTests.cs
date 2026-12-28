using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PuertoTaxi.Api.Configuration;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Security;
using PuertoTaxi.Api.Services;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Regresiones del Lote 1 de seguridad: guard de OTP por entorno y rol, compensación
/// de envío fallido, refresh por cookie sin tokens, teléfonos canónicos, rotación
/// atómica de refresh y concurrencia de OTP.
/// </summary>
public class AuthSeguridadTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string AdminPhone = "50600000001";

    private static string NewLocalPhone() =>
        "8" + Random.Shared.Next(0, 10_000_000).ToString("D7");

    // ------------------------------------------------------------ Crítico #1: guard de arranque
    [Theory]
    [InlineData("Otp:TestMode")]
    [InlineData("Otp:ExposeCodeInDevelopment")]
    public void Arranque_en_Produccion_rechaza_banderas_de_prueba_OTP(string clave)
    {
        // Sin mutar variables de entorno del proceso: la configuración se pasa
        // directamente al host de prueba para no contaminar otros ApiFactory.
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b
                .UseEnvironment("Production")
                .UseSetting("Jwt:Key",
                    "SOLO-PRUEBAS-Production-Key-0123456789abcdef0123456789abcdef")
                .UseSetting("ConnectionStrings:Default",
                    "Server=127.0.0.1,1433;Database=NoSeUsaEnEstaPrueba;User Id=sa;Password=NoSeUsa!;" +
                    "TrustServerCertificate=True;Encrypt=False")
                .UseSetting("Otp:TestMode", "false")
                .UseSetting("Otp:ExposeCodeInDevelopment", "false")
                .UseSetting(clave, "true"));

        var ex = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(ex);
        Assert.Contains("no están permitidos fuera de Development/Testing", Flatten(ex));
    }

    private static string Flatten(Exception ex)
    {
        var sb = new StringBuilder();
        for (var current = ex; current is not null; current = current.InnerException)
            sb.Append(current.Message).Append(' ');
        return sb.ToString();
    }

    // ------------------------------------------------------------ Crítico #1: OTP solo pasajeros
    [Fact]
    public async Task Otp_verify_admin_no_emite_token_ni_toca_la_cuenta()
    {
        var before = await Factory.WithDbAsync(async db =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Phone == AdminPhone);
            return (u.PhoneVerifiedAtUtc, u.UpdatedAtUtc);
        });

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = AdminPhone });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        var code = Sms.LastCodeFor(AdminPhone);
        Assert.NotNull(code);

        var verify = await Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = AdminPhone, code });
        Assert.Equal(HttpStatusCode.BadRequest, verify.StatusCode);
        Assert.DoesNotContain("accessToken", await verify.Content.ReadAsStringAsync());

        var after = await Factory.WithDbAsync(async db =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Phone == AdminPhone);
            return (u.PhoneVerifiedAtUtc, u.UpdatedAtUtc);
        });

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Otp_verify_chofer_no_emite_token_ni_toca_la_cuenta()
    {
        var admin = await AdminClientAsync();
        var local = NewLocalPhone();
        var canonical = "506" + local;
        var suffix = NewSuffix();
        var email = $"driver{suffix}@test.local";

        var create = await admin.PostAsJsonAsync("/api/admin/drivers", new
        {
            fullName = "Chofer " + suffix,
            phone = local[..4] + "-" + local[4..],
            email,
            password = ApiFactory.DriverPassword,
            licensePlate = "T" + suffix[..6].ToUpperInvariant(),
            unitType = "SEDAN",
            currentZone = "Puntarenas Centro"
        });
        create.EnsureSuccessStatusCode();
        var driver = await ReadAsync<AdminDriverDto>(create);
        Assert.Equal(canonical, driver.Phone);

        var before = await Factory.WithDbAsync(async db =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == driver.Id);
            return (u.PhoneVerifiedAtUtc, u.UpdatedAtUtc);
        });

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = canonical });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        var code = Sms.LastCodeFor(canonical);
        Assert.NotNull(code);

        var verify = await Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = canonical, code });
        Assert.Equal(HttpStatusCode.BadRequest, verify.StatusCode);
        Assert.DoesNotContain("accessToken", await verify.Content.ReadAsStringAsync());

        var after = await Factory.WithDbAsync(async db =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == driver.Id);
            return (u.PhoneVerifiedAtUtc, u.UpdatedAtUtc);
        });

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Usuario_bloqueado_no_entra_por_OTP()
    {
        var local = NewLocalPhone();
        var canonical = "506" + local;
        var verifiedAt = DateTime.UtcNow.AddDays(-2);
        var updatedAt = DateTime.UtcNow.AddDays(-1);

        await Factory.WithDbAsync(async db =>
        {
            db.Users.Add(new User
            {
                Phone = canonical,
                Role = UserRole.Passenger,
                IsActive = true,
                PhoneVerifiedAtUtc = verifiedAt,
                UpdatedAtUtc = updatedAt,
                LockoutEndUtc = DateTime.UtcNow.AddMinutes(15)
            });
            await db.SaveChangesAsync();
        });

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = local });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        var code = Sms.LastCodeFor(canonical);
        Assert.NotNull(code);

        var verify = await Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = local, code });
        Assert.Equal(HttpStatusCode.BadRequest, verify.StatusCode);
        Assert.DoesNotContain("accessToken", await verify.Content.ReadAsStringAsync());

        var after = await Factory.WithDbAsync(async db =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Phone == canonical);
            return (u.PhoneVerifiedAtUtc, u.UpdatedAtUtc);
        });

        Assert.Equal(verifiedAt, after.PhoneVerifiedAtUtc);
        Assert.Equal(updatedAt, after.UpdatedAtUtc);
    }

    // ------------------------------------------------------------ Alto #5: envío fallido
    [Fact]
    public async Task Fallo_de_envio_no_deja_OTP_activo_ni_cooldown()
    {
        var phone = NewPhone();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(Factory.ConnectionString)
            .Options;

        await using (var db = new AppDbContext(dbOptions))
        {
            var otp = new OtpService(
                db,
                new FailingSmsSender(),
                new NoWhatsAppSender(),
                Options.Create(new OtpOptions()),
                NullLogger<OtpService>.Instance);

            var (error, code) = await otp.RequestAsync(phone, CancellationToken.None);

            Assert.Equal("sms_failed", error);
            Assert.Null(code);
            Assert.False(await db.OtpCodes.AsNoTracking().AnyAsync(o => o.Phone == phone));
        }

        // El reintento inmediato no debe responder 429 por cooldown.
        var retry = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone });
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.NotNull(Sms.LastCodeFor(phone));
    }

    // ------------------------------------------------------------ Alto #4: refresh por cookie
    [Fact]
    public async Task Refresh_con_cookie_nunca_devuelve_tokens_en_el_body()
    {
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        var login = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = ApiFactory.AdminEmail,
            password = ApiFactory.AdminPassword
        });
        login.EnsureSuccessStatusCode();

        // Body vacío y SIN cabecera X-Cookie-Auth: el refresh se toma de la cookie.
        var refresh = await client.PostAsync("/api/auth/refresh", Json(new { }));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);

        var json = await refresh.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.False(root.TryGetProperty("accessToken", out _));
        Assert.False(root.TryGetProperty("refreshToken", out _));
        Assert.True(root.TryGetProperty("user", out _));
        Assert.True(root.TryGetProperty("accessTokenExpiresAtUtc", out _));
        Assert.True(root.TryGetProperty("refreshTokenExpiresAtUtc", out _));

        // La cookie rotada sigue sirviendo para /api/me.
        var me = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    // ------------------------------------------------------------ Alto #6: teléfonos canónicos
    [Theory]
    [InlineData("8888-8888", "50688888888")]
    [InlineData("88888888", "50688888888")]
    [InlineData("+506 8888 8888", "50688888888")]
    [InlineData("50688888888", "50688888888")]
    [InlineData("34612345678", "34612345678")]
    [InlineData("", "")]
    public void Normalizacion_canonica_de_telefonos(string input, string expected)
    {
        Assert.Equal(expected, PhoneNumbers.Normalize(input));
        if (expected.Length > 0)
            Assert.Equal("+" + expected, PhoneNumbers.ToE164(input));
    }

    [Fact]
    public async Task OTP_con_distintos_formatos_crea_un_solo_usuario_canonico()
    {
        var local = NewLocalPhone();
        var formatted = local[..4] + "-" + local[4..];
        var canonical = "506" + local;

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = formatted });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        var code = Sms.LastCodeFor(canonical);
        Assert.NotNull(code);

        var verify = await Anon.PostAsJsonAsync("/api/auth/otp/verify", new
        {
            phone = $"+506 {local[..4]} {local[4..]}",
            code
        });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var auth = await ReadAsync<AuthResponse>(verify);
        Assert.Equal("Passenger", auth.User.Role.ToString());

        var stored = await Factory.WithDbAsync(async db =>
        {
            var total = await db.Users.CountAsync(u => u.Phone == canonical || u.Phone == local);
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Phone == canonical);
            return (total, user.Phone);
        });

        Assert.Equal(1, stored.total);
        Assert.Equal(canonical, stored.Phone);

        // La misma forma canónica comparte cooldown (no se duplica la cuenta).
        var again = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = canonical });
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
    }

    [Fact]
    public async Task Admin_actualiza_chofer_legado_sin_falso_conflicto_si_el_canonico_ya_existe()
    {
        var admin = await AdminClientAsync();
        var local = NewLocalPhone();
        var canonical = "506" + local;
        var suffix = NewSuffix();
        var email = $"driver{suffix}@test.local";

        var create = await admin.PostAsJsonAsync("/api/admin/drivers", new
        {
            fullName = "Chofer " + suffix,
            phone = NewPhone(),
            email,
            password = ApiFactory.DriverPassword,
            licensePlate = "T" + suffix[..6].ToUpperInvariant(),
            unitType = "SEDAN",
            currentZone = "Puntarenas Centro"
        });
        create.EnsureSuccessStatusCode();
        var driver = await ReadAsync<AdminDriverDto>(create);

        // Simula una colisión legado+canónica: el chofer conserva el teléfono
        // legado de 8 dígitos y otra cuenta ya tiene el canónico.
        await Factory.WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == driver.Id);
            user.Phone = local;
            db.Users.Add(new User
            {
                Phone = canonical,
                Role = UserRole.Passenger,
                PhoneVerifiedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        });

        // Enviar el mismo teléfono (normalizado al canónico ocupado) no debe dar 409.
        var same = await admin.PutAsJsonAsync($"/api/admin/drivers/{driver.Id}", new
        {
            phone = local[..4] + "-" + local[4..]
        });
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        var unchanged = await ReadAsync<AdminDriverDto>(same);
        Assert.Equal(local, unchanged.Phone);

        // Un cambio real a otro teléfono libre sí se permite.
        var otherLocal = NewLocalPhone();
        var change = await admin.PutAsJsonAsync($"/api/admin/drivers/{driver.Id}", new { phone = otherLocal });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        // Un cambio real a un teléfono ya registrado sigue devolviendo 409.
        var duplicate = await admin.PutAsJsonAsync($"/api/admin/drivers/{driver.Id}", new { phone = canonical });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task Admin_actualiza_chofer_con_telefono_canonico()
    {
        var admin = await AdminClientAsync();
        var local = NewLocalPhone();
        var suffix = NewSuffix();
        var email = $"driver{suffix}@test.local";

        var create = await admin.PostAsJsonAsync("/api/admin/drivers", new
        {
            fullName = "Chofer " + suffix,
            phone = local,
            email,
            password = ApiFactory.DriverPassword,
            licensePlate = "T" + suffix[..6].ToUpperInvariant(),
            unitType = "SEDAN",
            currentZone = "Puntarenas Centro"
        });
        create.EnsureSuccessStatusCode();
        var driver = await ReadAsync<AdminDriverDto>(create);
        Assert.Equal("506" + local, driver.Phone);

        var newLocal = NewLocalPhone();
        var update = await admin.PutAsJsonAsync($"/api/admin/drivers/{driver.Id}", new
        {
            phone = newLocal[..4] + "-" + newLocal[4..]
        });
        update.EnsureSuccessStatusCode();
        var updated = await ReadAsync<AdminDriverDto>(update);
        Assert.Equal("506" + newLocal, updated.Phone);
    }

    [Fact]
    public async Task WhatsAppSender_envia_a_E164_con_506()
    {
        var handler = new CapturingHandler();
        var options = Options.Create(new WhatsAppOptions
        {
            PhoneNumberId = "123456",
            AccessToken = "token-de-prueba",
            CentralPhoneNumber = "8888-8888",
            OtpTemplateName = "puertotaxi_otp",
            OtpTemplateLanguage = "es",
            EmergencyTemplateName = "puertotaxi_emergencia",
            EmergencyTemplateLanguage = "es"
        });
        var sender = new WhatsAppSender(new HttpClient(handler), options, NullLogger<WhatsAppSender>.Instance);

        await sender.SendOtpAsync("88888888", "123456", CancellationToken.None);

        Assert.NotNull(handler.LastBody);
        using (var doc = JsonDocument.Parse(handler.LastBody!))
        {
            var root = doc.RootElement;
            Assert.Equal("+50688888888", root.GetProperty("to").GetString());
            Assert.Equal("template", root.GetProperty("type").GetString());

            var template = root.GetProperty("template");
            Assert.Equal("puertotaxi_otp", template.GetProperty("name").GetString());
            Assert.Equal("es", template.GetProperty("language").GetProperty("code").GetString());

            var component = template.GetProperty("components")[0];
            Assert.Equal("body", component.GetProperty("type").GetString());
            Assert.Equal("123456", component.GetProperty("parameters")[0].GetProperty("text").GetString());
        }

        await sender.SendPassengerEmergencyAsync("prueba de emergencia", 9.9m, -84.8m, CancellationToken.None);

        Assert.NotNull(handler.LastBody);
        using (var doc = JsonDocument.Parse(handler.LastBody!))
        {
            var root = doc.RootElement;
            Assert.Equal("+50688888888", root.GetProperty("to").GetString());
            Assert.Equal("template", root.GetProperty("type").GetString());

            var template = root.GetProperty("template");
            Assert.Equal("puertotaxi_emergencia", template.GetProperty("name").GetString());
            Assert.Equal("es", template.GetProperty("language").GetProperty("code").GetString());

            var component = template.GetProperty("components")[0];
            Assert.Equal("body", component.GetProperty("type").GetString());
            var parameters = component.GetProperty("parameters");
            Assert.Equal("prueba de emergencia", parameters[0].GetProperty("text").GetString());
            Assert.Equal("https://maps.google.com/?q=9.9,-84.8", parameters[1].GetProperty("text").GetString());
        }
    }

    // ------------------------------------------------------------ Alto #7: refresh atómico
    [Fact]
    public async Task Refresh_concurrente_del_mismo_token_solo_uno_gana()
    {
        var auth = await LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

        var responses = await Task.WhenAll(
            Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = auth.RefreshToken }),
            Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = auth.RefreshToken }));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        // Cliente legacy con refreshToken explícito: el perdedor recibe 409
        // "Rotación en curso" (no 401 y sin borrar cookies).
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);

        var winner = responses.Single(r => r.StatusCode == HttpStatusCode.OK);
        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.False(loser.Headers.Contains("Set-Cookie"));

        var rotated = await ReadAsync<AuthResponse>(winner);
        Assert.NotEqual(auth.RefreshToken, rotated.RefreshToken);

        // El token del ganador sigue vigente (el perdedor no revocó su cadena).
        var next = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = rotated.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task Refresh_concurrente_en_modo_cookie_no_borra_las_cookies_del_ganador()
    {
        var (client, auth) = await LoginCookieClientAsync();

        var responses = await Task.WhenAll(
            RefreshWithCookieAsync(client, auth.RefreshToken),
            RefreshWithCookieAsync(client, auth.RefreshToken));

        // El ganador responde 200 con cookies nuevas; el perdedor 204 sin Set-Cookie
        // (puede caer en la ventana de gracia o perder la carrera de rotación).
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.NoContent);
        var winner = responses.Single(r => r.StatusCode == HttpStatusCode.OK);

        Assert.False(loser.Headers.Contains("Set-Cookie"));

        var setCookies = winner.Headers.GetValues("Set-Cookie").ToList();
        var rotatedRaw = ExtractCookieValue(setCookies, AuthCookies.Refresh);
        Assert.NotEqual(auth.RefreshToken, rotatedRaw);

        // El refresh token rotado por el ganador sigue sirviendo después.
        var next = await RefreshWithCookieAsync(client, rotatedRaw);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task Refresh_con_cookie_invalida_limpia_cookies_y_devuelve_401()
    {
        var (client, _) = await LoginCookieClientAsync();

        var res = await RefreshWithCookieAsync(client, "token-invalido");

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        var setCookies = res.Headers.GetValues("Set-Cookie").ToList();
        Assert.Contains(setCookies, c =>
            c.StartsWith(AuthCookies.Refresh + "=;", StringComparison.Ordinal) &&
            c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Reuso_real_fuera_de_gracia_en_modo_cookie_limpia_cookies_y_revoca_cadena()
    {
        var (client, auth) = await LoginCookieClientAsync();

        var first = await RefreshWithCookieAsync(client, auth.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var rotatedRaw = ExtractCookieValue(
            first.Headers.GetValues("Set-Cookie").ToList(), AuthCookies.Refresh);

        // Simular que el token viejo se rotó hace más que la ventana de gracia.
        var oldHash = Sha256(auth.RefreshToken);
        await Factory.WithDbAsync(async db =>
        {
            var old = await db.RefreshTokens.SingleAsync(t => t.TokenHash == oldHash);
            old.RevokedAtUtc = DateTime.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync();
        });

        // Reuso real: 401 y borrado de cookies (el navegador debe perder la sesión).
        var reuse = await RefreshWithCookieAsync(client, auth.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);

        var setCookies = reuse.Headers.GetValues("Set-Cookie").ToList();
        Assert.Contains(setCookies, c =>
            c.StartsWith(AuthCookies.Refresh + "=;", StringComparison.Ordinal) &&
            c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));

        // La cadena completa quedó revocada, incluido el token rotado.
        var after = await RefreshWithCookieAsync(client, rotatedRaw);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Reuso_de_refresh_solo_revoca_la_cadena_de_esa_sesion()
    {
        var device1 = await LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var device2 = await LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

        var first = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = device1.RefreshToken });
        first.EnsureSuccessStatusCode();
        var rotated = await ReadAsync<AuthResponse>(first);

        // Simular que el token viejo se rotó hace más que la ventana de gracia
        // para que el reuso se trate como robo real y no como concurrencia legítima.
        var oldHash = Sha256(device1.RefreshToken);
        await Factory.WithDbAsync(async db =>
        {
            var old = await db.RefreshTokens.SingleAsync(t => t.TokenHash == oldHash);
            old.RevokedAtUtc = DateTime.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync();
        });

        // Reusar el token viejo falla y revoca su cadena (token viejo y rotado).
        var reuse = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = device1.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);

        var revoked = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = rotated.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

        // La sesión del otro dispositivo sigue viva.
        var other = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = device2.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task Reuso_inmediato_dentro_de_la_gracia_no_revoca_el_token_del_ganador()
    {
        var auth = await LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

        var first = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = auth.RefreshToken });
        first.EnsureSuccessStatusCode();
        var rotated = await ReadAsync<AuthResponse>(first);

        // Segundo uso inmediato del token anterior: se rechaza como rotación
        // reciente (409 para body legacy) sin revocar la cadena del ganador.
        var duplicate = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = auth.RefreshToken });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var next = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = rotated.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task Fallo_al_guardar_el_refresh_nuevo_no_revoca_el_original()
    {
        var auth = await LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var oldHash = Sha256(auth.RefreshToken);

        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(Factory.ConnectionString)
            .Options;

        await using (var db = new FailingRefreshSaveDbContext(dbOptions))
        {
            var jwtOptions = Options.Create(new JwtOptions
            {
                Key = "SOLO-PRUEBAS-Key-0123456789abcdef0123456789abcdef",
                RefreshReuseGraceSeconds = 10
            });
            var tokens = new TokenService(db, jwtOptions, NullLogger<TokenService>.Instance);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tokens.RotateAsync(auth.RefreshToken, "127.0.0.1", CancellationToken.None));
            Assert.Contains("Fallo simulado", ex.Message);
        }

        var original = await Factory.WithDbAsync(async db =>
            await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == oldHash));

        Assert.Null(original.RevokedAtUtc);
        Assert.Null(original.ReplacedByTokenHash);

        // El refresh original sigue siendo utilizable.
        var retry = await Anon.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = auth.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    // ------------------------------------------------------------ compatibilidad teléfonos legados
    [Fact]
    public async Task Usuario_legado_de_8_digitos_entra_por_OTP_y_queda_canonico()
    {
        var local = NewLocalPhone();
        var canonical = "506" + local;
        var originalId = Guid.Empty;

        await Factory.WithDbAsync(async db =>
        {
            var user = new User
            {
                Phone = local,
                Role = UserRole.Passenger,
                PhoneVerifiedAtUtc = DateTime.UtcNow.AddDays(-2)
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            originalId = user.Id;
        });

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = local });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        var code = Sms.LastCodeFor(canonical);
        Assert.NotNull(code);

        var verify = await Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = local, code });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var auth = await ReadAsync<AuthResponse>(verify);
        Assert.Equal(originalId, auth.User.Id);

        var stored = await Factory.WithDbAsync(async db =>
        {
            var count = await db.Users.CountAsync(u => u.Phone == local || u.Phone == canonical);
            var phone = await db.Users.AsNoTracking()
                .Where(u => u.Id == originalId)
                .Select(u => u.Phone)
                .SingleAsync();
            return (count, phone);
        });

        Assert.Equal(1, stored.count);
        Assert.Equal(canonical, stored.phone);
    }

    [Fact]
    public async Task Cuenta_legada_y_canonica_coexistentes_prefieren_la_canonica()
    {
        var local = NewLocalPhone();
        var canonical = "506" + local;
        var legacyId = Guid.Empty;
        var canonicalId = Guid.Empty;

        await Factory.WithDbAsync(async db =>
        {
            var legacy = new User
            {
                Phone = local,
                Role = UserRole.Passenger,
                PhoneVerifiedAtUtc = DateTime.UtcNow.AddDays(-2)
            };
            var canon = new User
            {
                Phone = canonical,
                Role = UserRole.Passenger,
                PhoneVerifiedAtUtc = DateTime.UtcNow.AddDays(-1)
            };
            db.Users.AddRange(legacy, canon);
            await db.SaveChangesAsync();
            legacyId = legacy.Id;
            canonicalId = canon.Id;
        });

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = local });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        var code = Sms.LastCodeFor(canonical);
        Assert.NotNull(code);

        var verify = await Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = local, code });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var auth = await ReadAsync<AuthResponse>(verify);
        Assert.Equal(canonicalId, auth.User.Id);

        var stored = await Factory.WithDbAsync(async db =>
        {
            var total = await db.Users.CountAsync(u => u.Phone == local || u.Phone == canonical);
            var legacyPhone = await db.Users.AsNoTracking()
                .Where(u => u.Id == legacyId)
                .Select(u => u.Phone)
                .SingleAsync();
            return (total, legacyPhone);
        });

        Assert.Equal(2, stored.total);
        Assert.Equal(local, stored.legacyPhone);
    }

    [Fact]
    public async Task Migracion_normaliza_telefonos_legados_sin_tocar_colisiones()
    {
        var testDbName = "PuertoTaxiTests_" + Guid.NewGuid().ToString("N");
        var connectionString = Factory.ConnectionString
            .Replace(Factory.DatabaseName, testDbName, StringComparison.Ordinal);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        var loneLocal = "87" + Random.Shared.Next(10, 1_000_000).ToString("D6");
        var collisionLocal = "86" + Random.Shared.Next(10, 1_000_000).ToString("D6");

        try
        {
            await using (var db = new AppDbContext(options))
            {
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync("20261103183156_InitialCreate");

                db.Users.AddRange(
                    new User { Phone = loneLocal, Role = UserRole.Passenger },
                    new User { Phone = collisionLocal, Role = UserRole.Passenger },
                    new User { Phone = "506" + collisionLocal, Role = UserRole.Passenger });
                await db.SaveChangesAsync();

                await migrator.MigrateAsync();
                // Segunda ejecución: debe ser idempotente.
                await migrator.MigrateAsync();
            }

            await using (var db = new AppDbContext(options))
            {
                var lonePhone = await db.Users.AsNoTracking()
                    .Where(u => u.Phone == "506" + loneLocal)
                    .Select(u => u.Phone)
                    .SingleAsync();
                Assert.Equal("506" + loneLocal, lonePhone);

                var total = await db.Users.CountAsync();
                Assert.Equal(3, total);

                // La colisión conserva la fila legada y la canónica sin duplicar.
                Assert.True(await db.Users.AnyAsync(u => u.Phone == collisionLocal));
                Assert.True(await db.Users.AnyAsync(u => u.Phone == "506" + collisionLocal));
            }
        }
        finally
        {
            try
            {
                await using var db = new AppDbContext(options);
                await db.Database.EnsureDeletedAsync();
            }
            catch
            {
                // Si no se puede borrar la BD temporal no debe romper la prueba.
            }
        }
    }

    // ------------------------------------------------------------ Alto #8: OTP atómico
    [Fact]
    public async Task OTP_verificaciones_concurrentes_con_el_mismo_codigo_solo_una_entra()
    {
        var local = NewLocalPhone();
        var canonical = "506" + local;

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = local });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var code = Sms.LastCodeFor(canonical);
        Assert.NotNull(code);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = local, code })));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task OTP_intentos_incorrectos_concurrentes_agotan_el_codigo()
    {
        var local = NewLocalPhone();
        var canonical = "506" + local;

        var request = await Anon.PostAsJsonAsync("/api/auth/otp/request", new { phone = local });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var realCode = Sms.LastCodeFor(canonical);
        Assert.NotNull(realCode);
        var wrongCode = realCode == "111111" ? "222222" : "111111";

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = local, code = wrongCode })));

        Assert.All(responses, r => Assert.False(r.IsSuccessStatusCode));

        var final = await Anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone = local, code = realCode });
        Assert.False(final.IsSuccessStatusCode);
        Assert.Contains(final.StatusCode, new[] { HttpStatusCode.BadRequest, (HttpStatusCode)423 });
    }

    [Fact]
    public async Task OTP_solicitudes_concurrentes_en_contextos_distintos_solo_generan_un_codigo()
    {
        var local = NewLocalPhone();
        var canonical = "506" + local;

        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(Factory.ConnectionString)
            .Options;
        var sms = new CapturingSmsSender();
        var otpOptions = Options.Create(new OtpOptions
        {
            CooldownSeconds = 60,
            MaxPerDay = 10,
            TtlMinutes = 5
        });

        async Task<(string? Error, string? Code)> RequestWithNewContextAsync()
        {
            await using var db = new AppDbContext(dbOptions);
            var service = new OtpService(
                db,
                sms,
                new NoWhatsAppSender(),
                otpOptions,
                NullLogger<OtpService>.Instance);
            return await service.RequestAsync(local, CancellationToken.None);
        }

        var results = await Task.WhenAll(RequestWithNewContextAsync(), RequestWithNewContextAsync());

        Assert.Single(results, r => r.Error is null && r.Code is not null);
        Assert.Single(results, r => r.Error == "cooldown" && r.Code is null);

        await Factory.WithDbAsync(async db =>
        {
            var now = DateTime.UtcNow;
            var active = await db.OtpCodes.AsNoTracking()
                .CountAsync(o => o.Phone == canonical && o.ConsumedAtUtc == null && o.ExpiresAtUtc > now);
            var total = await db.OtpCodes.AsNoTracking().CountAsync(o => o.Phone == canonical);
            Assert.Equal(1, active);
            Assert.Equal(1, total);
        });

        Assert.Equal(1, sms.Messages.Count(m => m.Phone == canonical));
    }

    // ------------------------------------------------------------ configuración JWT
    [Theory]
    [InlineData(-1)]
    [InlineData(61)]
    public void Gracia_de_refresh_fuera_de_rango_es_rechazada(int seconds)
    {
        var options = new JwtOptions
        {
            Key = "SOLO-PRUEBAS-Key-0123456789abcdef0123456789abcdef",
            RefreshReuseGraceSeconds = seconds
        };

        var ex = Assert.Throws<InvalidOperationException>(() => options.Validate());
        Assert.Contains("RefreshReuseGraceSeconds", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(60)]
    public void Gracia_de_refresh_dentro_de_rango_es_valida(int seconds)
    {
        var options = new JwtOptions
        {
            Key = "SOLO-PRUEBAS-Key-0123456789abcdef0123456789abcdef",
            RefreshReuseGraceSeconds = seconds
        };

        options.Validate();
    }

    // ------------------------------------------------------------ stubs de prueba
    private async Task<(HttpClient Client, AuthResponse Auth)> LoginCookieClientAsync()
    {
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });

        var login = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = ApiFactory.AdminEmail,
            password = ApiFactory.AdminPassword
        });
        login.EnsureSuccessStatusCode();
        return (client, await ReadAsync<AuthResponse>(login));
    }

    private static Task<HttpResponseMessage> RefreshWithCookieAsync(HttpClient client, string rawRefreshToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh")
        {
            Content = Json(new { })
        };
        request.Headers.Add("Cookie", $"{AuthCookies.Refresh}={rawRefreshToken}");
        return client.SendAsync(request);
    }

    private static string ExtractCookieValue(IEnumerable<string> setCookies, string name)
    {
        var prefix = name + "=";
        var header = setCookies.Single(c =>
            c.StartsWith(prefix, StringComparison.Ordinal));

        var value = header.Split(';', 2)[0][prefix.Length..];
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            value = value[1..^1];

        return Uri.UnescapeDataString(value);
    }

    private static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Contexto que simula un fallo al guardar un refresh token nuevo.</summary>
    private sealed class FailingRefreshSaveDbContext(DbContextOptions<AppDbContext> options)
        : AppDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (ChangeTracker.Entries<RefreshToken>().Any(e => e.State == EntityState.Added))
                throw new InvalidOperationException("Fallo simulado al guardar el refresh token.");

            return base.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed class FailingSmsSender : ISmsSender
    {
        public Task SendAsync(string phone, string message, CancellationToken ct) =>
            Task.FromException(new InvalidOperationException("Fallo simulado de envío."));
    }

    private sealed class NoWhatsAppSender : IWhatsAppSender
    {
        public bool IsConfigured => false;
        public bool IsOtpConfigured => false;

        public Task SendPassengerEmergencyAsync(string description, decimal latitude, decimal longitude, CancellationToken ct) =>
            Task.FromException(new NotSupportedException());

        public Task SendOtpAsync(string phone, string code, CancellationToken ct) =>
            Task.FromException(new NotSupportedException());
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }
    }
}
