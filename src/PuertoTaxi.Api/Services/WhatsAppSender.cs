using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using PuertoTaxi.Api.Configuration;

namespace PuertoTaxi.Api.Services;

public interface IWhatsAppSender
{
    bool IsConfigured { get; }
    bool IsOtpConfigured { get; }
    Task SendPassengerEmergencyAsync(string description, decimal latitude, decimal longitude, CancellationToken ct);
    Task SendOtpAsync(string phone, string code, CancellationToken ct);
}

public sealed class WhatsAppSender(
    HttpClient httpClient,
    IOptions<WhatsAppOptions> options,
    ILogger<WhatsAppSender> logger) : IWhatsAppSender
{
    public bool IsConfigured => options.Value.IsConfigured;
    public bool IsOtpConfigured => options.Value.IsOtpConfigured;

    // La Cloud API exige E.164 (+506...); usa la normalización canónica de la app.
    private static string ToE164(string phone) => PhoneNumbers.ToE164(phone);

    public async Task SendPassengerEmergencyAsync(
        string description,
        decimal latitude,
        decimal longitude,
        CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.IsConfigured)
            throw new InvalidOperationException("WhatsApp Cloud API no está configurada.");

        // Plantilla aprobada fuera de la ventana de 24 h. Los parámetros del cuerpo
        // son: {{1}} descripción del pasajero y {{2}} ubicación como enlace de Google
        // Maps con latitud/longitud formateadas en InvariantCulture (sin coma decimal
        // local, para que la URL sea válida en cualquier servidor).
        var latitudeText = latitude.ToString(CultureInfo.InvariantCulture);
        var longitudeText = longitude.ToString(CultureInfo.InvariantCulture);
        var location = $"https://maps.google.com/?q={latitudeText},{longitudeText}";

        var url = $"https://graph.facebook.com/{settings.GraphApiVersion}/{settings.PhoneNumberId}/messages";
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.AccessToken);
        request.Content = JsonContent.Create(new WhatsAppTemplateMessage(
            "whatsapp",
            ToE164(settings.CentralPhoneNumber),
            "template",
            new WhatsAppTemplate(
                settings.EmergencyTemplateName,
                new WhatsAppTemplateLanguage(settings.EmergencyTemplateLanguage),
                [
                    new WhatsAppTemplateComponent("body",
                    [
                        new WhatsAppTemplateParameter("text", description),
                        new WhatsAppTemplateParameter("text", location)
                    ])
                ])));

        using var response = await httpClient.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return;

        logger.LogWarning("WhatsApp Cloud API rechazó una emergencia. Código HTTP: {StatusCode}", response.StatusCode);
        throw new HttpRequestException("WhatsApp no pudo recibir la emergencia.", null, response.StatusCode);
    }

    public async Task SendOtpAsync(string phone, string code, CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.IsOtpConfigured)
            throw new InvalidOperationException("WhatsApp Cloud API no está configurada para OTP.");

        var url = $"https://graph.facebook.com/{settings.GraphApiVersion}/{settings.PhoneNumberId}/messages";
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.AccessToken);
        request.Content = JsonContent.Create(new WhatsAppTemplateMessage(
            "whatsapp",
            ToE164(phone),
            "template",
            new WhatsAppTemplate(settings.OtpTemplateName, new WhatsAppTemplateLanguage(settings.OtpTemplateLanguage),
                [new WhatsAppTemplateComponent("body", [new WhatsAppTemplateParameter("text", code)])])));

        using var response = await httpClient.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return;

        logger.LogWarning("WhatsApp Cloud API rechazó el OTP. Código HTTP: {StatusCode}", response.StatusCode);
        throw new HttpRequestException("WhatsApp no pudo enviar el código.", null, response.StatusCode);
    }

    private sealed record WhatsAppTemplateMessage(
        [property: JsonPropertyName("messaging_product")] string MessagingProduct,
        string To,
        string Type,
        WhatsAppTemplate Template);

    private sealed record WhatsAppTemplate(
        string Name,
        WhatsAppTemplateLanguage Language,
        IReadOnlyList<WhatsAppTemplateComponent> Components);

    private sealed record WhatsAppTemplateLanguage(
        [property: JsonPropertyName("code")] string Code);

    private sealed record WhatsAppTemplateComponent(
        string Type,
        IReadOnlyList<WhatsAppTemplateParameter> Parameters);

    private sealed record WhatsAppTemplateParameter(
        string Type,
        string Text);
}