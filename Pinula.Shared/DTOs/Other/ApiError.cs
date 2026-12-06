namespace Pinula.Shared.DTOs;

public record ApiError(string Code, string[]? Args = null)
{
    public static ApiError? FromResponse(GeneralResponse response) =>
        response.ErrorCode is null ? null : new ApiError(response.ErrorCode, response.ErrorArgs);
}
