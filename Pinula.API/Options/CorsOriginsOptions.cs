using System.ComponentModel.DataAnnotations;

namespace Pinula.API.Options;

public sealed class CorsOriginsOptions
{
    public const string SectionName = "Cors";

    [Required, MinLength(1)]
    public string[] AllowedOrigins { get; init; } = [];
}
