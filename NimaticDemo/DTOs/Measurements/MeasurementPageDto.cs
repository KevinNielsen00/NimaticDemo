namespace Backend.DTOs.Measurements;

public sealed record MeasurementPageDto(
    IReadOnlyList<MeasurementDto> Items,
    int Page,
    int PageSize,
    long TotalCount,
    long TotalPages);
