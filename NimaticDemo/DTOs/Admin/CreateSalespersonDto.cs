using System.ComponentModel.DataAnnotations;

namespace Backend.DTOs.Admin;

public sealed class CreateSalespersonDto
{
    [Required, StringLength(150)]
    public string Name { get; set; } = "";

    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = "";

    [Required, StringLength(72, MinimumLength = 8)]
    public string TempPassword { get; set; } = "";
}
