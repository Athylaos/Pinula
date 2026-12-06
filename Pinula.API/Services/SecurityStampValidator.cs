using System.Security.Claims;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.Shared.Constants;

namespace Pinula.API.Services;

public static class SecurityStampValidator
{

    public static async Task OnTokenValidated(TokenValidatedContext context)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<PinulaDbContext>();

        if (!await IsValidAsync(context.Principal, db, context.HttpContext.RequestAborted))
        {
            context.Fail("Token security stamp is invalid.");
        }
    }

    public static async Task<bool> IsValidAsync(ClaimsPrincipal? principal, PinulaDbContext db, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            || !Guid.TryParse(principal?.FindFirst(PinulaClaimTypes.SecurityStamp)?.Value, out var tokenStamp))
        {
            return false;
        }

        var currentStamp = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => (Guid?)u.SecurityStamp)
            .FirstOrDefaultAsync(cancellationToken);

        return currentStamp == tokenStamp;
    }
}
