using PuertoTaxi.Api.Domain;

namespace PuertoTaxi.Api.Contracts;

// ============================ AUTH ============================

public sealed record LoginRequest(string Email, string Password);

public sealed record OtpRequestDto(string Phone);

public sealed record OtpVerifyRequest(string Phone, string Code);

public sealed record RefreshRequest(string? RefreshToken);

public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc,
    UserDto User);

// ============================ USUARIOS ============================

public sealed record UserDto(
    Guid Id,
    string Phone,
    string? Email,
    string? FullName,
    UserRole Role,
    bool PhoneVerified,
    DriverDto? Driver);

public sealed record UpdateMeRequest(string? FullName);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record DriverDto(
    Guid Id,
    string FullName,
    string LicensePlate,
    string UnitType,
    string CurrentZone,
    DriverStatus Status,
    bool AcceptsSinpe,
    bool AcceptsPets,
    string MariaStyle,
    bool IsApproved);

public sealed record UpdateLocationRequest(decimal Latitude, decimal Longitude);

public sealed record UpdateDriverStatusRequest(string Status);

public sealed record UpdateDriverPreferencesRequest(
    bool? AcceptsSinpe,
    bool? AcceptsPets,
    string? MariaStyle,
    string? UnitType,
    string? CurrentZone);

/// <summary>Vista de admin: incluye contacto. Nunca incluye hash de contraseña.</summary>
public sealed record AdminDriverDto(
    Guid Id,
    string FullName,
    string Phone,
    string Email,
    string LicensePlate,
    string UnitType,
    string CurrentZone,
    DriverStatus Status,
    bool IsApproved,
    bool IsActive,
    DateTime CreatedAtUtc,
    DateTime? LastLoginAtUtc,
    // Última ubicación reportada por el chofer (para el mapa de taxis activos).
    decimal? LastLat = null,
    decimal? LastLng = null,
    DateTime? LastSeenUtc = null);

public sealed record AdminPassengerDto(
    string Phone,
    int TripCount,
    bool HasEmergency);

public sealed record AdminUserDto(
    Guid Id,
    string? FullName,
    string? Email,
    string Phone,
    string Role,
    bool IsActive,
    DateTime CreatedAtUtc,
    DateTime? LastLoginAtUtc);

// ============================ VIAJES ============================

// Coordenadas opcionales al final: los clientes viejos que no las envían
// siguen funcionando y quedan en null.
public sealed record CreateTripRequest(
    string Zone,
    string ExactAddress,
    PaymentMethod PaymentMethod,
    bool HasPet,
    string? MariaStyle,
    string? UnitType,
    decimal? PickupLatitude = null,
    decimal? PickupLongitude = null);

public sealed record TripDto(
    Guid Id,
    Guid PassengerId,
    Guid? DriverId,
    string Zone,
    string ExactAddress,
    string PaymentMethod,
    string? PassengerPhoneMasked,
    string? DriverName,
    string? DriverPlate,
    string Status,
    decimal? Price,
    bool HasPet,
    string MariaStyle,
    string UnitType,
    DateTime CreatedAtUtc,
    DateTime? ExpiresAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? CancelledAtUtc,
    string? CancelReason,
    decimal? PickupLatitude,
    decimal? PickupLongitude,
    // Última posición del chofer; solo se llena mientras el viaje está Accepted/InProgress.
    decimal? DriverLatitude = null,
    decimal? DriverLongitude = null,
    // Momento UTC de la última ubicación reportada, solo durante el viaje activo.
    DateTime? DriverLocationUpdatedUtc = null);

public sealed record CancelTripRequest(string? Reason);

public sealed record CompleteTripRequest(decimal? Price);

/// <summary>
/// Resumen de ganancias del chofer autenticado. Solo suma viajes en estado
/// <c>Completed</c>; "hoy" y "este mes" se calculan con la hora local de Costa
/// Rica (UTC-6) y se reinician al cambiar el día o el mes calendario.
/// </summary>
public sealed record DriverEarningsDto(
    int CompletedTrips,
    decimal TotalEarned,
    int CompletedThisMonth,
    decimal EarnedThisMonth,
    int CompletedToday,
    decimal EarnedToday);

// ============================ CHAT ============================

public sealed record SendMessageRequest(string? Text, string? AudioData);

public sealed record MessageDto(
    Guid Id,
    Guid TripId,
    Guid SenderId,
    string SenderRole,
    string? Text,
    string? AudioData,
    DateTime CreatedAtUtc,
    bool HasAudio);

// ============================ EMERGENCIA ============================

public sealed record CreateEmergencyRequest(decimal Latitude, decimal Longitude, Guid? TripId, string? Note);

public sealed record EmergencyDto(
    Guid Id,
    Guid DriverId,
    string DriverName,
    string DriverPlate,
    Guid? TripId,
    decimal Latitude,
    decimal Longitude,
    bool IsActive,
    DateTime CreatedAtUtc,
    DateTime? ResolvedAtUtc,
    string? Note,
    string? ResolutionNote);

/// <summary>Nota de resolución de la central (el campo JSON sigue siendo <c>note</c>).</summary>
public sealed record ResolveEmergencyRequest(string? Note);

public sealed record PassengerEmergencyRequest(decimal Latitude, decimal Longitude, string Description);

/// <summary>Vista administrativa de una emergencia de pasajero con su estado de entrega.</summary>
public sealed record PassengerEmergencyDto(
    Guid Id,
    Guid PassengerId,
    string PassengerPhone,
    string? PassengerName,
    string Description,
    decimal Latitude,
    decimal Longitude,
    string DeliveryStatus,
    string? DeliveryError,
    DateTime CreatedAtUtc,
    DateTime? DeliveredAtUtc);

// ============================ ADMIN ============================

public sealed record CreateDriverRequest(
    string FullName,
    string Phone,
    string Email,
    string Password,
    string LicensePlate,
    string UnitType,
    string CurrentZone);

public sealed record UpdateDriverRequest(
    string? FullName,
    string? Phone,
    string? Email,
    string? UnitType,
    string? CurrentZone,
    bool? IsApproved,
    bool? IsActive,
    string? Password = null);

public sealed record AdminResetPasswordRequest(string NewPassword);

public sealed record AdminStatsDto(
    int Passengers,
    int Drivers,
    int ActiveTrips,
    int PendingTrips,
    int ActiveEmergencies,
    int PassengerEmergenciesLast24h);
