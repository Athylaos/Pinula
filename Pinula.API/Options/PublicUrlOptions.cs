using System.ComponentModel.DataAnnotations;

namespace Pinula.API.Options;

public sealed class PublicUrlOptions
{
    public const string SectionName = "PublicUrls";

    [Required, Url]
    public string MediaBaseUrl { get; init; } = string.Empty;
}
