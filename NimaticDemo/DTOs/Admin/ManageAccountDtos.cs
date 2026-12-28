using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Backend.DTOs.Admin;

public abstract class VersionedAccountMutation
{
    [Required, Range(typeof(long), "1", "9223372036854775807")]
    public long? ExpectedVersion { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateAccountDto : VersionedAccountMutation
{
    [Required, StringLength(150)] public string Name { get; set; } = "";
    [Required, StringLength(254)] public string Email { get; set; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SetAccountStatusDto : VersionedAccountMutation
{
    [Required] public bool? IsActive { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ResetAccountPasswordDto : VersionedAccountMutation
{
    [Required, StringLength(72, MinimumLength = 8)] public string TempPassword { get; set; } = "";
}
