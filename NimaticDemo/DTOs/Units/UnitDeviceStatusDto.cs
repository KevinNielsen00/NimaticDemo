namespace Backend.DTOs.Units;

public class UnitDeviceStatusDto
{
    public Guid UnitId { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public int? RunMode { get; set; }
    public int? NextSleepSeconds { get; set; }

    // Estimated wake time, not a guarantee of an MQTT upload.
    public DateTime? ExpectedNextWakeAt { get; set; }
}
