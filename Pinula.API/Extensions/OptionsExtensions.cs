namespace Pinula.API.Extensions;

public static class OptionsExtensions
{
    public static IServiceCollection AddValidatedOptions<T>(this IServiceCollection services, string sectionName)
        where T : class
    {
        services.AddOptions<T>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        return services;
    }
}
