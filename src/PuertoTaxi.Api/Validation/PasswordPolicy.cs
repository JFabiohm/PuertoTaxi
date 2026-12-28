using FluentValidation;

namespace PuertoTaxi.Api.Validation;

/// <summary>
/// Política única de contraseñas para cuentas con email y contraseña (choferes y
/// administradores). Se comparte entre los validadores HTTP y el seed inicial
/// para que las reglas no diverjan.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;
    public const int MaxLength = 128;

    public const string Requirements =
        "mínimo 10 caracteres, máximo 128, al menos una mayúscula y un número";

    /// <summary>Devuelve el primer incumplimiento de la política o null si es válida.</summary>
    public static string? FirstError(string? password)
    {
        if (string.IsNullOrEmpty(password))
            return "La contraseña es obligatoria.";
        if (password.Length < MinLength)
            return $"La contraseña debe tener al menos {MinLength} caracteres.";
        if (password.Length > MaxLength)
            return $"La contraseña no puede superar {MaxLength} caracteres.";
        if (!password.Any(c => c is >= 'A' and <= 'Z'))
            return "Debe incluir al menos una mayúscula.";
        if (!password.Any(c => c is >= '0' and <= '9'))
            return "Debe incluir al menos un número.";
        return null;
    }

    public static bool IsValid(string? password) => FirstError(password) is null;

    /// <summary>Lanza una excepción con mensaje claro si la contraseña no cumple la política.</summary>
    public static void EnsureValid(string? password, string fieldName = "La contraseña")
    {
        var error = FirstError(password);
        if (error is not null)
            throw new InvalidOperationException(
                $"{fieldName} no cumple la política de contraseñas ({Requirements}): {error}");
    }
}

public static class PasswordPolicyValidatorExtensions
{
    /// <summary>Aplica la política compartida a un campo de contraseña en FluentValidation.</summary>
    public static IRuleBuilderOptions<T, string> PasswordPolicyRule<T>(
        this IRuleBuilder<T, string> ruleBuilder)
    {
        return ruleBuilder
            .NotEmpty().WithMessage("La contraseña es obligatoria.")
            .MinimumLength(PasswordPolicy.MinLength)
                .WithMessage($"La contraseña debe tener al menos {PasswordPolicy.MinLength} caracteres.")
            .MaximumLength(PasswordPolicy.MaxLength)
                .WithMessage($"La contraseña no puede superar {PasswordPolicy.MaxLength} caracteres.")
            .Matches("[A-Z]").WithMessage("Debe incluir al menos una mayúscula.")
            .Matches("[0-9]").WithMessage("Debe incluir al menos un número.");
    }
}
