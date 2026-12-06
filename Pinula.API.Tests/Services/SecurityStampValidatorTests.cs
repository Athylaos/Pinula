using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Pinula.API.Context;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;

namespace Pinula.API.Tests.Services;

public class SecurityStampValidatorTests : IDisposable
{
    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;

    public SecurityStampValidatorTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task IsValidAsync_TokenIssuedForUser_ReturnsTrue()
    {
        var user = await SeedUserAsync();
        var principal = IssueAndValidateToken(user);

        var result = await SecurityStampValidator.IsValidAsync(principal, _db, CancellationToken.None);

        result.Should().BeTrue();
    }

    [Fact]
    public async Task IsValidAsync_StaleStamp_ReturnsFalse()
    {
        var user = await SeedUserAsync();
        var principal = IssueAndValidateToken(user);

        user.SecurityStamp = Guid.NewGuid();
        await _db.SaveChangesAsync();

        var result = await SecurityStampValidator.IsValidAsync(principal, _db, CancellationToken.None);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task IsValidAsync_MissingStampClaim_ReturnsFalse()
    {
        var user = await SeedUserAsync();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "Test"));

        var result = await SecurityStampValidator.IsValidAsync(principal, _db, CancellationToken.None);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task IsValidAsync_DeletedUser_ReturnsFalse()
    {
        var user = await SeedUserAsync();
        var principal = IssueAndValidateToken(user);

        _db.Users.Remove(user);
        await _db.SaveChangesAsync();

        var result = await SecurityStampValidator.IsValidAsync(principal, _db, CancellationToken.None);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task OnTokenValidated_StaleStamp_FailsContext()
    {
        var user = await SeedUserAsync();
        var principal = IssueAndValidateToken(user);
        user.SecurityStamp = Guid.NewGuid();
        await _db.SaveChangesAsync();

        var context = CreateContext(principal);

        await SecurityStampValidator.OnTokenValidated(context);

        context.Result.Should().NotBeNull();
        context.Result!.Failure.Should().NotBeNull();
    }

    [Fact]
    public async Task OnTokenValidated_ValidStamp_DoesNotFailContext()
    {
        var user = await SeedUserAsync();
        var context = CreateContext(IssueAndValidateToken(user));

        await SecurityStampValidator.OnTokenValidated(context);

        context.Result.Should().BeNull();
    }

    private TokenValidatedContext CreateContext(ClaimsPrincipal principal)
    {
        var services = new ServiceCollection().AddSingleton(_db).BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = services };
        var scheme = new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler));

        return new TokenValidatedContext(httpContext, scheme, new JwtBearerOptions())
        {
            Principal = principal
        };
    }

    private static ClaimsPrincipal IssueAndValidateToken(User user)
    {
        var jwt = TokenServiceTests.TestJwtOptions;
        var token = new TokenService(Microsoft.Extensions.Options.Options.Create(jwt), TimeProvider.System).CreateAccessToken(user);

        return new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
        {
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience
        }, out _);
    }

    private async Task<User> SeedUserAsync()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = $"{Guid.NewGuid():N}@example.com",
            Name = "Test",
            Surname = "User",
            Role = Roles.User,
            PasswordHash = "hash"
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        return user;
    }
}
