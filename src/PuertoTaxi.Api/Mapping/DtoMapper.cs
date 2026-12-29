using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;

namespace PuertoTaxi.Api.Mapping;

public static class DtoMapper
{
    public static UserDto ToUserDto(this User u) => new(
        u.Id,
        MaskPhone(u.Phone),
        u.Email,
        u.FullName,
        u.Role,
        u.PhoneVerifiedAtUtc is not null,
        u.DriverProfile is null ? null : u.DriverProfile.ToDriverDto(u.FullName ?? string.Empty));

    public static DriverDto ToDriverDto(this DriverProfile d, string fullName) => new(
        d.UserId,
        fullName,
        d.LicensePlate,
        d.UnitType,
        d.CurrentZone,
        d.Status,
        d.AcceptsSinpe,
        d.AcceptsPets,
        d.MariaStyle,
        d.IsApproved);

    public static TripDto ToTripDto(this Trip t) => new(
        t.Id,
        t.PassengerId,
        t.DriverId,
        t.Zone,
        t.ExactAddress,
        t.PaymentMethod.ToString(),
        t.Passenger is null ? null : MaskPhone(t.Passenger.Phone),
        t.Driver?.FullName,
        t.Driver?.DriverProfile?.LicensePlate,
        t.Status.ToString(),
        t.Price,
        t.HasPet,
        t.MariaStyle,
        t.UnitType,
        t.CreatedAtUtc,
        t.ExpiresAtUtc,
        t.AcceptedAtUtc,
        t.StartedAtUtc,
        t.CompletedAtUtc,
        t.CancelledAtUtc,
        t.CancelReason,
        t.PickupLatitude,
        t.PickupLongitude,
        IsDriverLocationVisible(t) ? t.Driver?.DriverProfile?.LastLat : null,
        IsDriverLocationVisible(t) ? t.Driver?.DriverProfile?.LastLng : null,
        IsDriverLocationVisible(t) ? AsUtc(t.Driver?.DriverProfile?.LastLocationUtc) : null);

    // SQL Server devuelve datetime2 con Kind=Unspecified; sin forzar UTC el JSON no lleva 'Z'
    // y el navegador lo interpreta como hora local.
    private static DateTime? AsUtc(DateTime? value) =>
        value is null ? null : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc);

    // El pasajero solo ve al chofer mientras el viaje está en curso (no antes de aceptar ni después).
    private static bool IsDriverLocationVisible(Trip t) =>
        t.Status is TripStatus.Accepted or TripStatus.InProgress;

    public static MessageDto ToMessageDto(this TripMessage m, bool includeAudio = true) => new(
        m.Id, m.TripId, m.SenderId, m.SenderRole.ToString(), m.Text,
        includeAudio ? m.AudioData : null, m.CreatedAtUtc, m.AudioData is not null);

    public static EmergencyDto ToEmergencyDto(this EmergencyAlert a) => new(
        a.Id,
        a.DriverId,
        a.Driver?.FullName ?? "Taxista",
        a.Driver?.DriverProfile?.LicensePlate ?? "—",
        a.TripId,
        a.Latitude,
        a.Longitude,
        a.IsActive,
        a.CreatedAtUtc,
        a.ResolvedAtUtc,
        a.Note,
        a.ResolutionNote);

    public static PassengerEmergencyDto ToPassengerEmergencyDto(this PassengerEmergency e) => new(
        e.Id,
        e.PassengerId,
        e.Passenger?.Phone ?? string.Empty,
        e.Passenger?.FullName,
        e.Description,
        e.Latitude,
        e.Longitude,
        e.DeliveryStatus.ToString(),
        e.DeliveryError,
        e.CreatedAtUtc,
        e.DeliveredAtUtc);

    public static AdminDriverDto ToAdminDriverDto(this User u) => new(
        u.Id,
        u.FullName ?? string.Empty,
        u.Phone,
        u.Email ?? string.Empty,
        u.DriverProfile?.LicensePlate ?? string.Empty,
        u.DriverProfile?.UnitType ?? string.Empty,
        u.DriverProfile?.CurrentZone ?? string.Empty,
        u.DriverProfile?.Status ?? DriverStatus.Offline,
        u.DriverProfile?.IsApproved ?? false,
        u.IsActive,
        u.CreatedAtUtc,
        u.LastLoginAtUtc,
        u.DriverProfile?.LastLat,
        u.DriverProfile?.LastLng,
        u.DriverProfile?.LastSeenUtc);

    /// <summary>Muestra solo los últimos 4 dígitos: "******1234".</summary>
    public static string MaskPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return string.Empty;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return digits.Length <= 4 ? "****" : new string('*', digits.Length - 4) + digits[^4..];
    }
}
