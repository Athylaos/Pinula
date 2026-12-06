using System.IdentityModel.Tokens.Jwt;
using FluentAssertions;
using Pinula.API.Models;
using Pinula.API.Options;
using Pinula.API.Services;
using Pinula.Shared.Constants;

namespace Pinula.API.Tests.Services;

public class TokenServiceTests
{
    internal static readonly JwtOptions TestJwtOptions = new()
    {
        Key = new string('k', 64),
        Issuer = "pinula-tests",
        Audience = "pinula-tests",
        LifetimeDays = 1
    };

    [Fact]
    public void CreateAccessToken_ContainsSecurityStampClaim()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "user@example.com",
            Name = "Test",
            Surname = "User",
            Role = Roles.User,
            PasswordHash = "hash"
        };
        var service = new TokenService(Microsoft.Extensions.Options.Options.Create(TestJwtOptions), TimeProvider.System);

        var token = new JwtSecurityTokenHandler().ReadJwtToken(service.CreateAccessToken(user));

        token.Claims.Should().ContainSingle(c => c.Type == PinulaClaimTypes.SecurityStamp)
            .Which.Value.Should().Be(user.SecurityStamp.ToString());
    }
}
