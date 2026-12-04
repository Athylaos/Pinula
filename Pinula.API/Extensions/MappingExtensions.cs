using System.Globalization;

using Mapster;

namespace Pinula.API.Extensions;

public static class MappingExtensions
{
    public static TDestination AdaptWithLangAndBaseUrl<TDestination>(this object source, string baseUrl, string lang)
    {
        return source.BuildAdapter()
            .AddParameters("baseUrl", baseUrl)
            .AddParameters("lang", lang)
            .AdaptToType<TDestination>();
    }

}
