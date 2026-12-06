using System.Net.Http.Json;
using System.Text.Json;

using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.Shared.Services;

public static class ApiErrorParser
{
    public static async Task<ApiError> FromResponseAsync(HttpResponseMessage response)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<GeneralResponse>();
            if (!string.IsNullOrEmpty(body?.ErrorCode))
                return new ApiError(body.ErrorCode, body.ErrorArgs);
        }
        catch (JsonException)
        {
        }

        return new ApiError(ApiErrors.FromHttpStatus((int)response.StatusCode));
    }

    public static ApiError FromException(Exception ex) => new(ApiErrors.Network);
}
