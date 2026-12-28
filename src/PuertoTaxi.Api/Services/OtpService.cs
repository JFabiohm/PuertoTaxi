using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using PuertoTaxi.Api.Configuration;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;

namespace PuertoTaxi.Api.Services;

public sealed class OtpService(
    AppDbContext db,
    ISmsSender sms,
    IWhatsAppSender whatsapp,
    IOptions<OtpOptions> options,
    ILogger<OtpService> logger)
{
    private readonly OtpOptions _opt = options.Value;

    public static string Normalize(string? phone) => PhoneNumbers.Normalize(phone);

    private static string Hash(string code, string salt) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{salt}:{code}")));

    /// <summary>Solicita un código. Devuelve el motivo del rechazo si se excedió el límite.</summary>
    public async Task<(string? Error, string? Code)> RequestAsync(string phone, CancellationToken ct)
    {
        var normalized = Normalize(phone);

        // 1) Transacción + applock en SQL Server: valida cooldown/límite diario,
        //    invalida códigos anteriores e inserta el nuevo. El lock se libera al
        //    hacer commit, antes de cualquier llamada externa.
        var (error, code, otpId) = await CreatePendingOtpAsync(normalized, ct);

        if (error is not null)
            return (error, null);

        // Modo prueba: el código se devuelve al cliente y no se envía por SMS/WhatsApp.
        // Solo permitido en Development/Testing (ver guard de arranque en Program.cs).
        if (_opt.TestMode)
        {
            logger.LogWarning("OTP en modo prueba; no se envió ningún SMS.");
            return (null, code);
        }

        // 2) Envío externo FUERA de la transacción.
        try
        {
            if (whatsapp.IsOtpConfigured)
                await whatsapp.SendOtpAsync(normalized, code!, ct);
            else
                await sms.SendAsync(normalized, $"Puerto Taxi: tu código es {code}. Vence en {_opt.TtlMinutes} minutos.", ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fallo enviando SMS a {Phone}", normalized);

            // Compensación: si el envío falla, se elimina el OTP recién creado para
            // que no quede un código utilizable ni cuente para cooldown / límite diario.
            await DeleteOtpCompensationAsync(otpId!.Value, normalized);

            return ("sms_failed", null);
        }

        return (null, code);
    }

    /// <summary>
    /// Crea el OTP dentro de una transacción con bloqueo por teléfono en la BD
    /// (sp_getapplock), de modo que varias instancias de la API se coordinen.
    /// </summary>
    private async Task<(string? Error, string? Code, Guid? OtpId)> CreatePendingOtpAsync(
        string normalized, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var lockResult = await TryAcquirePhoneLockAsync(normalized, ct);
            if (lockResult < 0)
            {
                await tx.RollbackAsync(ct);
                logger.LogWarning(
                    "No se obtuvo el bloqueo OTP para {Phone} (sp_getapplock={Result})",
                    normalized, lockResult);
                return ((string?)"busy", (string?)null, (Guid?)null);
            }

            var now = DateTime.UtcNow;

            var last = await db.OtpCodes
                .Where(o => o.Phone == normalized)
                .OrderByDescending(o => o.CreatedAtUtc)
                .Select(o => (DateTime?)o.CreatedAtUtc)
                .FirstOrDefaultAsync(ct);

            if (last is not null && (now - last.Value).TotalSeconds < _opt.CooldownSeconds)
            {
                await tx.RollbackAsync(ct);
                return ((string?)"cooldown", (string?)null, (Guid?)null);
            }

            var dayCount = await db.OtpCodes.CountAsync(
                o => o.Phone == normalized && o.CreatedAtUtc > now.AddDays(-1), ct);

            if (dayCount >= _opt.MaxPerDay)
            {
                await tx.RollbackAsync(ct);
                return ((string?)"daily_limit", (string?)null, (Guid?)null);
            }

            // 6 dígitos criptográficamente seguros.
            var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

            var otp = new OtpCode
            {
                Phone = normalized,
                Salt = salt,
                CodeHash = Hash(code, salt),
                ExpiresAtUtc = now.AddMinutes(_opt.TtlMinutes)
            };

            // Invalida códigos anteriores para que solo exista uno vigente.
            // Se hace ANTES de añadir el OTP nuevo: si esta operación falla y la
            // execution strategy reintenta, no queda una entidad Added duplicada
            // en el tracker.
            await db.OtpCodes
                .Where(o => o.Phone == normalized && o.ConsumedAtUtc == null && o.ExpiresAtUtc > now)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.ConsumedAtUtc, now), ct);

            try
            {
                db.OtpCodes.Add(otp);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch
            {
                // Si falla el guardado se revierte la transacción; se quita la
                // entidad del tracker para que un reintento no la duplique.
                db.Entry(otp).State = EntityState.Detached;
                throw;
            }

            var otpId = otp.Id;
            db.Entry(otp).State = EntityState.Detached;
            return ((string?)null, (string?)code, (Guid?)otpId);
        });
    }

    /// <summary>
    /// Toma un bloqueo exclusivo por teléfono válido hasta el fin de la
    /// transacción actual. Devuelve el código de sp_getapplock (>= 0 si se obtuvo).
    /// </summary>
    private async Task<int> TryAcquirePhoneLockAsync(string normalized, CancellationToken ct)
    {
        const string sql = """
            DECLARE @result int;
            EXEC @result = sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = @timeout,
                @DbPrincipal = 'public';
            SELECT @result;
            """;

        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("sp_getapplock requiere una transacción activa.");

        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = transaction.GetDbTransaction();
        cmd.CommandText = sql;

        var resourceParam = cmd.CreateParameter();
        resourceParam.ParameterName = "@resource";
        resourceParam.DbType = DbType.String;
        resourceParam.Size = 255;
        resourceParam.Value = "otp:request:" + normalized;
        cmd.Parameters.Add(resourceParam);

        var timeoutParam = cmd.CreateParameter();
        timeoutParam.ParameterName = "@timeout";
        timeoutParam.DbType = DbType.Int32;
        timeoutParam.Value = _opt.RequestLockTimeoutMilliseconds;
        cmd.Parameters.Add(timeoutParam);

        var result = await cmd.ExecuteScalarAsync(ct);
        return result is null or DBNull ? -1 : Convert.ToInt32(result);
    }

    private async Task DeleteOtpCompensationAsync(Guid otpId, string normalized)
    {
        try
        {
            await db.OtpCodes
                .Where(o => o.Id == otpId)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception cleanupEx)
        {
            logger.LogError(cleanupEx, "No se pudo eliminar el OTP tras fallo de envío para {Phone}", normalized);
        }
    }

    /// <summary>Valida el código. Devuelve el usuario (creándolo si es nuevo) o un motivo de error.</summary>
    public async Task<(User? User, string? Error)> VerifyAsync(string phone, string code, CancellationToken ct)
    {
        var normalized = Normalize(phone);
        return await VerifyCoreAsync(normalized, code, ct);
    }

    private async Task<(User? User, string? Error)> VerifyCoreAsync(string normalized, string code, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        // Lectura sin tracking: los cambios de intentos y consumo se hacen con
        // ExecuteUpdateAsync condicional para que sean atómicos en la BD.
        var otp = await db.OtpCodes.AsNoTracking()
            .Where(o => o.Phone == normalized && o.ConsumedAtUtc == null)
            .OrderByDescending(o => o.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

        if (otp is null)
            return (null, "no_active_code");

        if (otp.ExpiresAtUtc <= now)
        {
            await db.OtpCodes
                .Where(o => o.Id == otp.Id && o.ConsumedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.ConsumedAtUtc, now), ct);
            return (null, "expired");
        }

        if (otp.Attempts >= _opt.MaxAttempts)
        {
            await db.OtpCodes
                .Where(o => o.Id == otp.Id && o.ConsumedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.ConsumedAtUtc, now), ct);
            return (null, "too_many_attempts");
        }

        var expected = Encoding.UTF8.GetBytes(otp.CodeHash);
        var actual = Encoding.UTF8.GetBytes(Hash(code, otp.Salt));

        if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            // Incremento atómico: solo suma si el código sigue activo y con intentos disponibles.
            var affected = await db.OtpCodes
                .Where(o => o.Id == otp.Id && o.ConsumedAtUtc == null && o.Attempts < _opt.MaxAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Attempts, o => o.Attempts + 1), ct);

            if (affected == 0)
                return (null, await ClassifyOtpStateAsync(otp.Id, now, ct));

            return (null, "invalid_code");
        }

        // Consumo atómico: solo una petición con el código correcto puede consumirlo.
        var consumed = await db.OtpCodes
            .Where(o => o.Id == otp.Id && o.ConsumedAtUtc == null && o.Attempts < _opt.MaxAttempts && o.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.ConsumedAtUtc, now), ct);

        if (consumed == 0)
            return (null, await ClassifyOtpStateAsync(otp.Id, now, ct));

        var user = await FindUserByPhoneAsync(normalized, ct);

        if (user is null)
        {
            user = new User
            {
                Phone = normalized,
                Role = UserRole.Passenger,
                PhoneVerifiedAtUtc = now
            };
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            return (user, null);
        }

        // El OTP es solo para pasajeros: Admin/Driver no pueden iniciar sesión por
        // teléfono. Respondemos igual que un código inválido para no revelar la cuenta
        // y no tocamos PhoneVerifiedAtUtc/UpdatedAtUtc. El código ya quedó consumido.
        if (user.Role != UserRole.Passenger || (user.LockoutEndUtc is not null && user.LockoutEndUtc > now))
        {
            logger.LogWarning("Intento de OTP rechazado para usuario no autorizado {UserId}", user.Id);
            return (null, "invalid_code");
        }

        if (!user.IsActive)
            return (null, "user_disabled");

        // Reconciliación perezosa: si la cuenta venía con el teléfono legado de
        // 8 dígitos y el canónico está libre, se actualiza el mismo registro
        // (conserva FKs e historial). Si ambos existen se prefiere el canónico.
        if (user.Phone != normalized)
        {
            var canonicalTaken = await db.Users.AnyAsync(
                u => u.Phone == normalized && u.Id != user.Id, ct);
            if (!canonicalTaken)
                user.Phone = normalized;
        }

        user.PhoneVerifiedAtUtc ??= now;
        user.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);

        return (user, null);
    }

    /// <summary>
    /// Busca al usuario por el teléfono canónico; si no existe, busca la variante
    /// legada de 8 dígitos. Si existen ambas cuentas se prefiere la canónica.
    /// </summary>
    private async Task<User?> FindUserByPhoneAsync(string normalized, CancellationToken ct)
    {
        var legacy = PhoneNumbers.LegacyLocalVariant(normalized);

        var user = await db.Users
            .Include(u => u.DriverProfile)
            .SingleOrDefaultAsync(u => u.Phone == normalized, ct);

        if (user is not null || legacy is null)
            return user;

        return await db.Users
            .Include(u => u.DriverProfile)
            .SingleOrDefaultAsync(u => u.Phone == legacy, ct);
    }

    private async Task<string> ClassifyOtpStateAsync(Guid otpId, DateTime now, CancellationToken ct)
    {
        var current = await db.OtpCodes.AsNoTracking()
            .Where(o => o.Id == otpId)
            .Select(o => new { o.ConsumedAtUtc, o.Attempts, o.ExpiresAtUtc })
            .SingleOrDefaultAsync(ct);

        if (current is null || current.ConsumedAtUtc is not null)
            return "no_active_code";
        if (current.ExpiresAtUtc <= now)
            return "expired";
        if (current.Attempts >= _opt.MaxAttempts)
            return "too_many_attempts";
        return "invalid_code";
    }
}
