namespace Backend.DTOs.Measurements
{
    public class MeasurementDto
    {
        public int Depth { get; set; }
        public int Restarts { get; set; }
        public decimal Battery { get; set; }
        public decimal Temperature { get; set; }
        public int? SignalQuality { get; set; }
        public int? NetworkRegistrationSeconds { get; set; }
        public int? RunMode { get; set; }
        public int? NextSleepSeconds { get; set; }
        public DateTime MeasuredAt { get; set; }
        public double FillPercentage { get; set; }
        public string LevelStatus { get; set; } = string.Empty;
    }
}
