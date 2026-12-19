using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;

namespace mgcore.Serialization;

/// <summary>
/// Shared JSON settings for saved data and inspection: camelCase names, indented output,
/// enums as names, vectors and rectangles as objects, and colors as "#RRGGBBAA".
/// </summary>
public static class MgJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        IncludeFields = true,
        Converters =
        {
            new Vector2JsonConverter(),
            new RectangleJsonConverter(),
            new ColorJsonConverter(),
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)
        }
    };
}

internal sealed class Vector2JsonConverter : JsonConverter<Vector2>
{
    public override Vector2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        float x = 0, y = 0;
        JsonObjects.Read(ref reader, "{\"x\": 0, \"y\": 0}", (string name, ref Utf8JsonReader value) =>
        {
            if (name.Equals("x", StringComparison.OrdinalIgnoreCase)) x = value.GetSingle();
            else if (name.Equals("y", StringComparison.OrdinalIgnoreCase)) y = value.GetSingle();
            else value.Skip();
        });
        return new Vector2(x, y);
    }

    public override void Write(Utf8JsonWriter writer, Vector2 value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("x", value.X);
        writer.WriteNumber("y", value.Y);
        writer.WriteEndObject();
    }
}

internal sealed class RectangleJsonConverter : JsonConverter<Rectangle>
{
    public override Rectangle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        int x = 0, y = 0, width = 0, height = 0;
        JsonObjects.Read(ref reader, "{\"x\": 0, \"y\": 0, \"width\": 0, \"height\": 0}", (string name, ref Utf8JsonReader value) =>
        {
            if (name.Equals("x", StringComparison.OrdinalIgnoreCase)) x = value.GetInt32();
            else if (name.Equals("y", StringComparison.OrdinalIgnoreCase)) y = value.GetInt32();
            else if (name.Equals("width", StringComparison.OrdinalIgnoreCase)) width = value.GetInt32();
            else if (name.Equals("height", StringComparison.OrdinalIgnoreCase)) height = value.GetInt32();
            else value.Skip();
        });
        return new Rectangle(x, y, width, height);
    }

    public override void Write(Utf8JsonWriter writer, Rectangle value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("x", value.X);
        writer.WriteNumber("y", value.Y);
        writer.WriteNumber("width", value.Width);
        writer.WriteNumber("height", value.Height);
        writer.WriteEndObject();
    }
}

/// <summary>Reads "#RRGGBB" or "#RRGGBBAA"; always writes "#RRGGBBAA".</summary>
internal sealed class ColorJsonConverter : JsonConverter<Color>
{
    public override Color Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (text is { Length: 7 or 9 } && text[0] == '#' &&
            uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            if (text.Length == 7) value = (value << 8) | 0xFF;
            return new Color((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }
        throw new JsonException("Expected a color as \"#RRGGBB\" or \"#RRGGBBAA\".");
    }

    public override void Write(Utf8JsonWriter writer, Color value, JsonSerializerOptions options) =>
        writer.WriteStringValue($"#{value.R:X2}{value.G:X2}{value.B:X2}{value.A:X2}");
}

internal static class JsonObjects
{
    internal delegate void PropertyReader(string name, ref Utf8JsonReader value);

    internal static void Read(ref Utf8JsonReader reader, string expected, PropertyReader property)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"Expected an object like {expected}.");
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;
            if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException($"Expected an object like {expected}.");
            var name = reader.GetString()!;
            if (!reader.Read()) break;
            property(name, ref reader);
        }
        throw new JsonException("Unexpected end of JSON object.");
    }
}
