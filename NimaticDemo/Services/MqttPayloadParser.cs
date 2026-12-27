using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backend.Models;

namespace Backend.Services;

public static class MqttPayloadParser
{
    private static readonly Regex DeviceIdPattern = new("^[A-Fa-f0-9]{12}$");

    // Older firmware occasionally sent a 12-character hex DeviceId without quotes.
    private static readonly Regex LegacyDeviceIdPattern = new(
        "(\"D\"\\s*:\\s*)([A-Fa-f0-9]{12})(?=\\s*[,}])");

    public static bool TryParse(
        string json,
        string topic,
        [NotNullWhen(true)] out MqttPayload? payload,
        out string error)
    {
        payload = null;
        try
        {
            try
            {
                payload = JsonSerializer.Deserialize<MqttPayload>(json);
            }
            catch (JsonException)
            {
                // Only repair legacy syntax when normal JSON parsing has failed.
                var repaired = LegacyDeviceIdPattern.Replace(json, "$1\"$2\"");
                if (repaired == json)
                    throw;

                payload = JsonSerializer.Deserialize<MqttPayload>(repaired);
            }
        }
        catch (JsonException)
        {
            error = "Invalid JSON or missing/invalid required measurement fields.";
            return false;
        }

        if (payload is null)
        {
            error = "Empty payload.";
            return false;
        }

        error = Validate(payload, topic) ?? string.Empty;
        if (error.Length == 0)
            return true;

        payload = null;
        return false;
    }

    private static string? Validate(MqttPayload payload, string topic)
    {
        var mac = payload.GetMacAddress();
        if (!DeviceIdPattern.IsMatch(mac))
            return "D must contain a 12-character hexadecimal device MAC.";

        // Retain compatibility with the original unsuffixed IOT topic.
        if (topic != "IOT" && !string.Equals(topic, $"IOT/{mac}", StringComparison.OrdinalIgnoreCase))
            return "MQTT topic does not match the payload device MAC.";

        if (payload.L < 0 || payload.C < 0 || payload.P < 0)
            return "Distance, boot count and battery voltage must not be negative.";

        if (payload.CSQ is int csq && csq is not (>= 0 and <= 31) && csq != 99)
            return "CSQ must be between 0 and 31, or 99 for unknown signal.";

        if (payload.R is < 0)
            return "Network registration time must not be negative.";

        // M and TS may be absent, or contain extra indices in future firmware.
        // Validate the documented positions that are present without assuming a fixed length.
        if (payload.M is { } mode)
        {
            for (var index = 0; index < Math.Min(mode.Length, 10); index++)
            {
                if (!TryGetNonNegativeInteger(mode[index], out var value))
                    return $"M[{index}] must be a non-negative integer.";

                if (index == 0 && value > 2)
                    return "M[0] must be a documented run mode (0, 1 or 2).";

                if (index is 1 or 2 or 4 or 5 or 6 && value > 1)
                    return $"M[{index}] must be 0 or 1.";
            }

            if (mode.Length > 10 && (mode[10].ValueKind != JsonValueKind.Number ||
                !mode[10].TryGetDecimal(out var delta) || delta < 0))
                return "M[10] must be a non-negative temperature delta.";
        }

        if (payload.TS is { } timing)
        {
            for (var index = 0; index < Math.Min(timing.Length, 6); index++)
            {
                if (!TryGetNonNegativeInteger(timing[index], out _))
                    return $"TS[{index}] must be a non-negative integer.";
            }
        }

        return null;
    }

    private static bool TryGetNonNegativeInteger(JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value) && value >= 0;
    }
}
