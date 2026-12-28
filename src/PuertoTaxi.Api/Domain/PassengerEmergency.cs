namespace PuertoTaxi.Api.Domain;

/// <summary>
/// Emergencia reportada por un pasajero. Se persiste antes de intentar avisar
/// a la central por WhatsApp para no perder el reporte si el canal falla.
/// </summary>
public class PassengerEmergency
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid PassengerId { get; set; }
    public User Passenger { get; set; } = null!;

    /// <summary>Descripción escrita por el pasajero (máximo 1000 caracteres).</summary>
    public string Description { get; set; } = string.Empty;

    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public EmergencyDeliveryStatus DeliveryStatus { get; set; } = EmergencyDeliveryStatus.Pending;

    public DateTime? DeliveredAtUtc { get; set; }

    /// <summary>Motivo del fallo de entrega, acotado a 300 caracteres y sin datos sensibles.</summary>
    public string? DeliveryError { get; set; }
}
