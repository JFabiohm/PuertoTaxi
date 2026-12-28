using FluentValidation;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Services;

namespace PuertoTaxi.Api.Validation;

/// <summary>Zonas oficiales. Se valida contra lista blanca para no aceptar texto arbitrario.</summary>
public static class Zones
{
    public static readonly string[] All =
    [
        "Barrio El Carmen",
        "Puntarenas Centro",
        "El Cocal",
        "La Gran Chacarita",
        "El Boli",
        "Ant. Hospital y alrededores",
        "Caldera",
        "El Roble-Jireth",
        "Alrededores de Plamas-JuanitoMora",
        "Doña Cecilia-Almedros-Santa Rosa",
        "Feria-BarrrancaCentro-Cruce",
        "Costanera-Reseda-Chaguite"
    ];

    public static bool IsValid(string? zone) =>
        !string.IsNullOrWhiteSpace(zone) && All.Contains(zone.Trim(), StringComparer.Ordinal);
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(160).EmailAddress();
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
    }
}

public sealed class OtpRequestValidator : AbstractValidator<OtpRequestDto>
{
    public OtpRequestValidator()
    {
        RuleFor(x => x.Phone)
            .NotEmpty()
            .Must(p => Digits(p).Length is >= 8 and <= 15)
            .WithMessage("El teléfono debe tener entre 8 y 15 dígitos.");
    }

    internal static string Digits(string? s) => PhoneNumbers.Digits(s);
}

public sealed class OtpVerifyValidator : AbstractValidator<OtpVerifyRequest>
{
    public OtpVerifyValidator()
    {
        RuleFor(x => x.Phone)
            .NotEmpty()
            .Must(p => OtpRequestValidator.Digits(p).Length is >= 8 and <= 15)
            .WithMessage("El teléfono debe tener entre 8 y 15 dígitos.");
        RuleFor(x => x.Code).NotEmpty().Matches(@"^\d{6}$").WithMessage("El código debe tener 6 dígitos.");
    }
}

public sealed class CreateTripValidator : AbstractValidator<CreateTripRequest>
{
    public CreateTripValidator()
    {
        RuleFor(x => x.Zone)
            .NotEmpty()
            .Must(Zones.IsValid)
            .WithMessage("Zona no válida.");

        RuleFor(x => x.ExactAddress)
            .NotEmpty()
            .MaximumLength(250)
            .Must(Text.NoControlChars).WithMessage("La dirección contiene caracteres no permitidos.");

        RuleFor(x => x.PaymentMethod).IsInEnum();
        RuleFor(x => x.MariaStyle).MaximumLength(60).Must(Text.NoControlChars)
            .When(x => x.MariaStyle is not null);
        RuleFor(x => x.UnitType)
            .MaximumLength(20)
            .Must(Text.NoControlChars)
            .Must(UnitTypes.IsValidOrEmpty)
            .WithMessage(UnitTypes.InvalidMessage)
            .When(x => x.UnitType is not null);

        // Coordenadas de recogida opcionales (compatibilidad con clientes viejos).
        // Si vienen, deben venir ambas y ser un punto real.
        RuleFor(x => x)
            .Must(x => x.PickupLatitude.HasValue == x.PickupLongitude.HasValue)
            .WithMessage("Debes enviar latitud y longitud juntas.");

        RuleFor(x => x.PickupLatitude)
            .InclusiveBetween(-90m, 90m)
            .WithMessage("La latitud de recogida debe estar entre -90 y 90.")
            .When(x => x.PickupLatitude.HasValue);

        RuleFor(x => x.PickupLongitude)
            .InclusiveBetween(-180m, 180m)
            .WithMessage("La longitud de recogida debe estar entre -180 y 180.")
            .When(x => x.PickupLongitude.HasValue);

        // (0,0) es la coordenada centinela del frontend antiguo: no es una ubicación real.
        RuleFor(x => x)
            .Must(x => !(x.PickupLatitude == 0m && x.PickupLongitude == 0m))
            .WithMessage("La ubicación de recogida no es válida. Activa el GPS e intenta de nuevo.");
    }
}

public sealed class SendMessageValidator : AbstractValidator<SendMessageRequest>
{
    public SendMessageValidator()
    {
        RuleFor(x => x)
            .Must(x => !string.IsNullOrWhiteSpace(x.Text) || !string.IsNullOrWhiteSpace(x.AudioData))
            .WithMessage("El mensaje debe tener texto o audio.");

        RuleFor(x => x.Text)
            .MaximumLength(1000)
            .Must(Text.NoControlChars)
            .When(x => x.Text is not null);

        RuleFor(x => x.AudioData)
            .MaximumLength(350_000)
            .WithMessage("El audio excede el tamaño máximo permitido.")
            .Must(IsValidAudio)
            .WithMessage("Formato de audio inválido.");
    }

    private static readonly System.Text.RegularExpressions.Regex DataAudioBase64 =
        new(@"^data:audio/[A-Za-z0-9.+-]+;base64,[A-Za-z0-9+/]+={0,2}$",
            System.Text.RegularExpressions.RegexOptions.Compiled);

    private static bool IsValidAudio(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;

        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            if (!DataAudioBase64.IsMatch(value)) return false;
            var comma = value.IndexOf(',');
            if (comma < 0 || comma + 1 >= value.Length) return false;
            return IsBase64(value[(comma + 1)..]);
        }

        return IsBase64(value);
    }

    private static bool IsBase64(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length % 4 != 0) return false;
        Span<byte> buffer = new byte[s.Length];
        return Convert.TryFromBase64String(s, buffer, out var written) && written > 0;
    }
}

public sealed class CreateEmergencyValidator : AbstractValidator<CreateEmergencyRequest>
{
    public CreateEmergencyValidator()
    {
        RuleFor(x => x.Latitude).InclusiveBetween(-90m, 90m);
        RuleFor(x => x.Longitude).InclusiveBetween(-180m, 180m);
        // (0,0) es la coordenada centinela del frontend antiguo: no es una ubicación real.
        RuleFor(x => x)
            .Must(x => !(x.Latitude == 0m && x.Longitude == 0m))
            .WithMessage("La ubicación no es válida. Activa el GPS e intenta de nuevo.");
        RuleFor(x => x.Note).MaximumLength(300).Must(Text.NoControlChars).When(x => x.Note is not null);
    }
}

public sealed class ResolveEmergencyValidator : AbstractValidator<ResolveEmergencyRequest>
{
    public ResolveEmergencyValidator()
    {
        // La nota de resolución es opcional, pero si viene debe ser corta y sin controles.
        RuleFor(x => x.Note)
            .MaximumLength(300)
            .Must(Text.NoControlChars)
            .When(x => x.Note is not null);
    }
}

public sealed class PassengerEmergencyValidator : AbstractValidator<PassengerEmergencyRequest>
{
    public PassengerEmergencyValidator()
    {
        RuleFor(x => x.Latitude).InclusiveBetween(-90m, 90m);
        RuleFor(x => x.Longitude).InclusiveBetween(-180m, 180m);
        // (0,0) es la coordenada centinela del frontend antiguo: no es una ubicación real.
        RuleFor(x => x)
            .Must(x => !(x.Latitude == 0m && x.Longitude == 0m))
            .WithMessage("La ubicación no es válida. Activa el GPS e intenta de nuevo.");
        RuleFor(x => x.Description).NotEmpty().MaximumLength(1000).Must(Text.NoControlChars);
    }
}

public sealed class CreateDriverValidator : AbstractValidator<CreateDriverRequest>
{
    public CreateDriverValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(120).Must(Text.NoControlChars);
        RuleFor(x => x.Phone)
            .NotEmpty()
            .Must(p => OtpRequestValidator.Digits(p).Length is >= 8 and <= 15)
            .WithMessage("El teléfono debe tener entre 8 y 15 dígitos.");
        RuleFor(x => x.Email).NotEmpty().MaximumLength(160).EmailAddress();
        RuleFor(x => x.Password).PasswordPolicyRule();
        RuleFor(x => x.LicensePlate).NotEmpty().MaximumLength(12).Matches(@"^[A-Za-z0-9\- ]+$");
        RuleFor(x => x.UnitType)
            .NotEmpty()
            .MaximumLength(20)
            .Must(UnitTypes.IsValid)
            .WithMessage(UnitTypes.InvalidMessage);
        // La zona actual es texto operativo libre (no se restringe al catálogo
        // oficial para no romper datos históricos ni erratas); solo se exige
        // contenido, largo acotado y ausencia de caracteres de control.
        RuleFor(x => x.CurrentZone)
            .NotEmpty().WithMessage("La zona actual es obligatoria.")
            .MaximumLength(60).WithMessage("La zona actual no puede superar 60 caracteres.")
            .Must(Text.NoControlChars).WithMessage("La zona actual contiene caracteres no permitidos.");
    }
}

public sealed class UpdateDriverValidator : AbstractValidator<UpdateDriverRequest>
{
    public UpdateDriverValidator()
    {
        RuleFor(x => x.FullName).MaximumLength(120).Must(Text.NoControlChars).When(x => x.FullName is not null);
        RuleFor(x => x.Phone)
            .Must(p => OtpRequestValidator.Digits(p).Length is >= 8 and <= 15)
            .WithMessage("El teléfono debe tener entre 8 y 15 dígitos.")
            .When(x => x.Phone is not null);
        RuleFor(x => x.Email).MaximumLength(160).EmailAddress().When(x => x.Email is not null);
        RuleFor(x => x.Password!).PasswordPolicyRule().When(x => x.Password is not null);
        RuleFor(x => x.UnitType)
            .MaximumLength(20)
            .Must(UnitTypes.IsValid)
            .WithMessage(UnitTypes.InvalidMessage)
            .When(x => x.UnitType is not null);
        RuleFor(x => x.CurrentZone)
            .NotEmpty().WithMessage("La zona actual es obligatoria.")
            .MaximumLength(60).WithMessage("La zona actual no puede superar 60 caracteres.")
            .Must(Text.NoControlChars).WithMessage("La zona actual contiene caracteres no permitidos.")
            .When(x => x.CurrentZone is not null);
    }
}

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(PasswordPolicy.MaxLength);
        RuleFor(x => x.NewPassword).PasswordPolicyRule();
    }
}

public sealed class AdminResetPasswordRequestValidator : AbstractValidator<AdminResetPasswordRequest>
{
    public AdminResetPasswordRequestValidator()
    {
        RuleFor(x => x.NewPassword).PasswordPolicyRule();
    }
}

public sealed class CompleteTripValidator : AbstractValidator<CompleteTripRequest>
{
    public CompleteTripValidator()
    {
        RuleFor(x => x.Price).InclusiveBetween(0m, 100_000m).When(x => x.Price is not null);
    }
}

public static class Text
{
    /// <summary>Rechaza caracteres de control (incluye NUL, saltos raros y escapes).</summary>
    public static bool NoControlChars(string? s) =>
        s is null || !s.Any(char.IsControl);
}
