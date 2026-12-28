using System.Text.Json.Serialization;

namespace Backend.DTOs.Units;

public sealed class AssignSalespersonDto
{
    // Explicit null removes responsibility; an omitted property is invalid.
    [JsonRequired]
    public Guid? SalespersonAccountId { get; set; }
}
