namespace Pinula.Shared.Constants;

public static class AuthorizationPolicies
{
    public const string AdminOnly = "AdminOnly";
}

public static class RateLimitPolicies
{
    public const string AuthStrict = "AuthStrictPolicy";
    public const string General = "GeneralApiPolicy";
    public const string VerificationSend = "VerificationSendPolicy";
    public const string EmailLookup = "EmailLookupPolicy";
    public const string BarcodeLookup = "BarcodeLookupPolicy";
}
