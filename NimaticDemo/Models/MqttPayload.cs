using System.Text.Json;
using System.Text.Json.Serialization;

namespace Backend.Models;

public class MqttPayload
{
    [JsonPropertyName("L")]
    [JsonRequired]
    public int L { get; set; }

    [JsonPropertyName("C")]
    [JsonRequired]
    public int C { get; set; }

    [JsonPropertyName("P")]
    [JsonRequired]
    public decimal P { get; set; }

    [JsonPropertyName("T")]
    [JsonRequired]
    public decimal T { get; set; }

    [JsonPropertyName("CSQ")]
    public int? CSQ { get; set; }

    [JsonPropertyName("R")]
    public int? R { get; set; }

    [JsonPropertyName("D")]
    [JsonRequired]
    public JsonElement D { get; set; }

    // Optional configuration arrays introduced by firmware R8.1.9.
    // Keep the original values and tolerate additional indices in newer firmware.
    [JsonPropertyName("M")]
    public JsonElement[]? M { get; set; }

    [JsonPropertyName("TS")]
    public JsonElement[]? TS { get; set; }

    [JsonIgnore]
    public int? RunMode => GetInteger(M, 0);

    [JsonIgnore]
    public int? FirmwareEpoch => GetInteger(M, 8);

    [JsonIgnore]
    public int? DistanceDeltaMm => GetInteger(M, 9);

    [JsonIgnore]
    public decimal? TemperatureDeltaC => GetDecimal(M, 10);

    [JsonIgnore]
    public int? MaxReboot => GetInteger(TS, 0);

    [JsonIgnore]
    public int? NextSleepSeconds => GetInteger(TS, 5);

    public string GetMacAddress()
    {
        // Numeric values are accepted for older devices with all-digit MACs.
        return D.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? D.ToString().Trim().ToUpperInvariant()
            : string.Empty;
    }

    private static int? GetInteger(JsonElement[]? values, int index)
    {
        if (values is null || index >= values.Length ||
            values[index].ValueKind != JsonValueKind.Number)
            return null;

        return values[index].TryGetInt32(out var value) ? value : null;
    }

    private static decimal? GetDecimal(JsonElement[]? values, int index)
    {
        if (values is null || index >= values.Length ||
            values[index].ValueKind != JsonValueKind.Number)
            return null;

        return values[index].TryGetDecimal(out var value) ? value : null;
    }
}
