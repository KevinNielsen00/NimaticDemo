namespace Backend.Models;

// Latest accepted telemetry event and last reported firmware configuration.
// One record per unit; historical readings belong in Measurement.
public class UnitDeviceState
{
    public Guid UnitId { get; set; }
    public Unit Unit { get; set; } = null!;

    public DateTime LastSeenAt { get; set; }
    public int? FirmwareEpoch { get; set; }
    public int? RunMode { get; set; }
    public int? NextSleepSeconds { get; set; }

    // Retain the last supplied arrays even when a later message omits them.
    public string? ModeConfiguration { get; set; }
    public DateTime? ModeConfigurationReceivedAt { get; set; }
    public string? TimingConfiguration { get; set; }
    public DateTime? TimingConfigurationReceivedAt { get; set; }

    // Store the original message as text: legacy devices can send invalid JSON
    // that the payload parser repairs before interpreting it.
    public string? LastPayload { get; set; }
}
