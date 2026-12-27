using System.Text.Json;
using Backend.Models;

namespace Backend.Services;

public static class MqttTelemetryMapper
{
    public static Measurement CreateMeasurement(Guid unitId, MqttPayload payload, DateTime receivedAt)
    {
        return new Measurement
        {
            UnitId = unitId,
            Depth = payload.L,
            Restarts = payload.C,
            Battery = payload.P,
            Temperature = payload.T,
            MeasuredAt = receivedAt,
            SignalQuality = payload.CSQ,
            NetworkRegistrationSeconds = payload.R,
            RunMode = payload.RunMode,
            NextSleepSeconds = payload.NextSleepSeconds
        };
    }

    public static void UpdateDeviceState(UnitDeviceState state, MqttPayload payload, string rawPayload, DateTime receivedAt)
    {
        if (receivedAt < state.LastSeenAt)
            return;

        state.LastSeenAt = receivedAt;
        state.LastPayload = rawPayload;
        state.RunMode = payload.RunMode;
        state.NextSleepSeconds = payload.NextSleepSeconds;

        if (payload.M is not null)
        {
            state.ModeConfiguration = JsonSerializer.Serialize(payload.M);
            state.ModeConfigurationReceivedAt = receivedAt;
            state.FirmwareEpoch = payload.FirmwareEpoch ?? state.FirmwareEpoch;
        }

        if (payload.TS is not null)
        {
            state.TimingConfiguration = JsonSerializer.Serialize(payload.TS);
            state.TimingConfigurationReceivedAt = receivedAt;
        }
    }
}
