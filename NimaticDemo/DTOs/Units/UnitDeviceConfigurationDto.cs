namespace Backend.DTOs.Units;

public class UnitDeviceConfigurationDto
{
    public Guid UnitId { get; set; }
    public int? FirmwareEpoch { get; set; }
    public DateTime? ModeConfigurationReceivedAt { get; set; }
    public DateTime? TimingConfigurationReceivedAt { get; set; }
    public DeviceModeConfigurationDto? ModeConfiguration { get; set; }
    public DeviceTimingConfigurationDto? TimingConfiguration { get; set; }
}

public class DeviceModeConfigurationDto
{
    public int? RunMode { get; set; }
    public bool? ShortTest { get; set; }
    public bool? AutoShortAfterPower { get; set; }
    public int? AutoShortRuns { get; set; }
    public bool? EnableDebug { get; set; }
    public bool? EnableSerialLog { get; set; }
    public bool? ForceClearMastNv { get; set; }
    public int? FastMastTimeoutSeconds { get; set; }
    public int? FirmwareEpoch { get; set; }
    public int? DistanceDeltaMm { get; set; }
    public decimal? TemperatureDeltaC { get; set; }
}

public class DeviceTimingConfigurationDto
{
    public int? MaxReboot { get; set; }
    public int? NormalSleepSeconds { get; set; }
    public int? ShortSleepSeconds { get; set; }
    public int? BackoffSleepSeconds { get; set; }
    public int? LongSleepSeconds { get; set; }
    public int? CurrentSleepSeconds { get; set; }
}
