namespace Frontend.Models;

public class UnitDeviceStatusDto
{
    public Guid UnitId { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public int? RunMode { get; set; }
    public int? NextSleepSeconds { get; set; }
    public DateTime? ExpectedNextWakeAt { get; set; }
}
