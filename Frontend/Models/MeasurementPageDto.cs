namespace Frontend.Models;

public sealed class MeasurementPageDto
{
    public List<MeasurementDto> Items { get; set; } = [];
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public long TotalCount { get; set; }
    public long TotalPages { get; set; }
}
