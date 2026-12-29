using System.Text.Json;
using System.Text.Json.Serialization;

namespace PuertoTaxi.Api.Mapping;

/// <summary>
/// SQL Server devuelve datetime2 con Kind=Unspecified, pero se guardan en UTC.
/// Esta conversión los serializa como UTC con sufijo 'Z' para que el navegador
/// no los interprete como hora local.
/// </summary>
public sealed class UtcDateTimeJsonConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTime();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        var utc = value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        writer.WriteStringValue(utc);
    }
}
