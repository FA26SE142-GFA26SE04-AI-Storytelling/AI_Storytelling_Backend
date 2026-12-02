using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class StatsMetaDto
{
    [JsonConverter(typeof(StatsDateConverter))]
    public DateTime DataStartDate { get; set; }

    [JsonConverter(typeof(StatsDateConverter))]
    public DateTime Today { get; set; }

    private sealed class StatsDateConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<DateOnly>(ref reader, options).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, DateOnly.FromDateTime(value), options);
    }
}
