using System.Text.Json;
using Backend.DTOs.Units;

namespace Backend.Services;

public static class DeviceConfigurationMapper
{
    public static DeviceModeConfigurationDto? MapMode(string? json)
    {
        var values = ReadArray(json);
        if (values is null)
            return null;

        return new DeviceModeConfigurationDto
        {
            RunMode = GetInteger(values, 0),
            ShortTest = GetFlag(values, 1),
            AutoShortAfterPower = GetFlag(values, 2),
            AutoShortRuns = GetInteger(values, 3),
            EnableDebug = GetFlag(values, 4),
            EnableSerialLog = GetFlag(values, 5),
            ForceClearMastNv = GetFlag(values, 6),
            FastMastTimeoutSeconds = GetInteger(values, 7),
            FirmwareEpoch = GetInteger(values, 8),
            DistanceDeltaMm = GetInteger(values, 9),
            TemperatureDeltaC = GetDecimal(values, 10)
        };
    }

    public static DeviceTimingConfigurationDto? MapTiming(string? json)
    {
        var values = ReadArray(json);
        if (values is null)
            return null;

        return new DeviceTimingConfigurationDto
        {
            MaxReboot = GetInteger(values, 0),
            NormalSleepSeconds = GetInteger(values, 1),
            ShortSleepSeconds = GetInteger(values, 2),
            BackoffSleepSeconds = GetInteger(values, 3),
            LongSleepSeconds = GetInteger(values, 4),
            CurrentSleepSeconds = GetInteger(values, 5)
        };
    }

    private static JsonElement[]? ReadArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<JsonElement[]>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? GetInteger(JsonElement[] values, int index) =>
        index < values.Length && values[index].ValueKind == JsonValueKind.Number &&
        values[index].TryGetInt32(out var value) ? value : null;

    private static decimal? GetDecimal(JsonElement[] values, int index) =>
        index < values.Length && values[index].ValueKind == JsonValueKind.Number &&
        values[index].TryGetDecimal(out var value) ? value : null;

    private static bool? GetFlag(JsonElement[] values, int index) => GetInteger(values, index) switch
    {
        0 => false,
        1 => true,
        _ => null
    };
}
