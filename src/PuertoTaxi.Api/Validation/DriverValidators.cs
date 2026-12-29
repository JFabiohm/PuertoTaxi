using FluentValidation;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;

namespace PuertoTaxi.Api.Validation;

public sealed class UpdateLocationValidator : AbstractValidator<UpdateLocationRequest>
{
    public UpdateLocationValidator()
    {
        RuleFor(x => x.Latitude).InclusiveBetween(-90m, 90m);
        RuleFor(x => x.Longitude).InclusiveBetween(-180m, 180m);
        // (0, 0) es el valor que devuelven algunos GPS sin fix; no debe persistirse ni difundirse.
        RuleFor(x => x)
            .Must(x => !(x.Latitude == 0m && x.Longitude == 0m))
            .WithName("Ubicacion")
            .WithMessage("La ubicación del chofer no es válida.");
    }
}

public sealed class UpdateDriverStatusValidator : AbstractValidator<UpdateDriverStatusRequest>
{
    public UpdateDriverStatusValidator()
    {
        RuleFor(x => x.Status)
            .NotEmpty()
            .Must(s => s is "Available" or "Offline")
            .WithMessage("Solo puedes cambiar entre Available y Offline. OnTrip lo controla el servidor.");
    }
}

public sealed class UpdateDriverPreferencesValidator : AbstractValidator<UpdateDriverPreferencesRequest>
{
    public UpdateDriverPreferencesValidator()
    {
        RuleFor(x => x.MariaStyle).MaximumLength(60).Must(Text.NoControlChars).When(x => x.MariaStyle is not null);
        RuleFor(x => x.UnitType)
            .MaximumLength(20)
            .Must(UnitTypes.IsValid)
            .WithMessage(UnitTypes.InvalidMessage)
            .When(x => x.UnitType is not null);
        // La zona actual es texto operativo libre: no se impone todavía el
        // catálogo oficial de zonas para no rechazar datos existentes/erratas.
        RuleFor(x => x.CurrentZone)
            .NotEmpty().WithMessage("La zona actual es obligatoria.")
            .MaximumLength(60).WithMessage("La zona actual no puede superar 60 caracteres.")
            .Must(Text.NoControlChars).WithMessage("La zona actual contiene caracteres no permitidos.")
            .When(x => x.CurrentZone is not null);
    }
}

public sealed class UpdateMeValidator : AbstractValidator<UpdateMeRequest>
{
    public UpdateMeValidator()
    {
        RuleFor(x => x.FullName).MaximumLength(120).Must(Text.NoControlChars).When(x => x.FullName is not null);
    }
}
