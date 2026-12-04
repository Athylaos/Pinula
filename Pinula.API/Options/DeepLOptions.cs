using System.ComponentModel.DataAnnotations;

namespace Pinula.API.Options;

public sealed class DeepLOptions
{
    public const string SectionName = "DeepL";

    [Required]
    public string ApiKey { get; init; } = string.Empty;
}
