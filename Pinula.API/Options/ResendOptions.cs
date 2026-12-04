using System.ComponentModel.DataAnnotations;

namespace Pinula.API.Options;

public sealed class ResendOptions
{
    public const string SectionName = "Resend";

    [Required]
    public string ApiKey { get; init; } = string.Empty;

    [Required]
    public string FromEmail { get; init; } = "Pinula <noreply@pinula.app>";
}
