using Microsoft.Extensions.Options;
using Pinula.API.Interface;
using Pinula.API.Options;

namespace Pinula.API.Services;

public class PublicUrlProvider(IOptions<PublicUrlOptions> options) : IPublicUrlProvider
{
    public string MediaBaseUrl { get; } = options.Value.MediaBaseUrl.TrimEnd('/');

    public string Images(string folder) => $"{MediaBaseUrl}/images/{folder}/";
}
