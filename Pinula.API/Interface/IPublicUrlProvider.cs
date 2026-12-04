namespace Pinula.API.Interface;

public interface IPublicUrlProvider
{
    string MediaBaseUrl { get; }
    string Images(string folder);
}
