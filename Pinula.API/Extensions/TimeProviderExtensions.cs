namespace Pinula.API.Extensions;

public static class TimeProviderExtensions
{
    public static DateTime GetUtcToday(this TimeProvider timeProvider) => timeProvider.GetUtcNow().UtcDateTime.Date;
}
