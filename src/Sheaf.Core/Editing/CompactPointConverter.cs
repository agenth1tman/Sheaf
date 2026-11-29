using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sheaf.Core.Editing;

/// <summary>
/// Writes a point as [x, y] to a hundredth of a point, which is finer than any screen or printer shows: a page of
/// handwriting stores in a third of the space of {"IsEmpty":false,"X":…,"Y":…}. Reads both, so files saved
/// before still open.
/// </summary>
internal sealed class CompactPointConverter : JsonConverter<PointF>
{
    public override PointF Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            reader.Read();
            float x = reader.GetSingle();
            reader.Read();
            float y = reader.GetSingle();
            reader.Read();
            if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("A point has two numbers.");
            return new PointF(x, y);
        }
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("A point is [x, y] or {\"X\":…,\"Y\":…}.");
        float px = 0, py = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string? name = reader.GetString();
            reader.Read();
            if (name == "X") px = reader.GetSingle();
            else if (name == "Y") py = reader.GetSingle();
            else reader.Skip();
        }
        return new PointF(px, py);
    }

    public override void Write(Utf8JsonWriter writer, PointF value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(Math.Round((double)value.X, 2));
        writer.WriteNumberValue(Math.Round((double)value.Y, 2));
        writer.WriteEndArray();
    }
}

/// <summary>
/// Writes a number to a thousandth (a pen's pressure, a size in points), where the full float would carry seven
/// meaningless digits: handwriting stores about a third smaller.
/// </summary>
internal sealed class CompactFloatConverter : JsonConverter<float>
{
    public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetSingle();

    public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) => writer.WriteNumberValue(Math.Round((double)value, 3));
}
