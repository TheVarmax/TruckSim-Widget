using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ETSOverlay;

// The standard server contract is ISO 8601 UTC. A narrow read-only compatibility case
// accepts the prior D1/SQLite UTC representation (never an ambiguous local date).
internal sealed class LicenseExpiryWireConverter : JsonConverter<DateTime?>
{
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Expected a license expiry string.");
        if (reader.TryGetDateTime(out var iso)) return iso;
        if (DateTime.TryParseExact(reader.GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var legacy))
            return legacy;
        throw new JsonException("Invalid license expiry format.");
    }

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value.HasValue) writer.WriteStringValue(value.Value);
        else writer.WriteNullValue();
    }
}