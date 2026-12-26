using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.Admin.Services;

public static class ErrorMessages
{
    public static string For(GeneralResponse response) => response.ErrorCode switch
    {
        ApiErrors.Auth.InvalidCredentials => "Wrong email or password.",
        ApiErrors.Network => "The API is not available. Is it running?",
        ApiErrors.RateLimited => "Too many attempts. Wait a minute and try again.",
        _ => $"Something went wrong ({response.ErrorCode ?? ApiErrors.Unknown})."
    };
}
