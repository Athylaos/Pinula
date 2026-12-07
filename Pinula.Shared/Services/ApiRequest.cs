using Microsoft.Extensions.Logging;

using Pinula.Shared.DTOs;

namespace Pinula.Shared.Services;

public static class ApiRequest
{
    public static Task<GeneralResponse> SendAsync(Func<Task<HttpResponseMessage>> send, ILogger logger, string action) =>
        SendAsync<GeneralResponse>(send, logger, action);

    public static async Task<T> SendAsync<T>(Func<Task<HttpResponseMessage>> send, ILogger logger, string action) where T : GeneralResponse, new()
    {
        try
        {
            using var response = await send();
            var result = await ApiErrorParser.ReadResultAsync<T>(response);

            if (!result.Successful)
                logger.LogWarning("Failed {Action}: {StatusCode} {ErrorCode}", action, result.StatusCode, result.ErrorCode);

            return result;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while {Action}", action);
            return new T { ErrorCode = ApiErrorParser.FromException(ex).Code };
        }
    }
}
