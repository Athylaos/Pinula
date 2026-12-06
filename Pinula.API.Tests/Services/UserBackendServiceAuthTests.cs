using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Moq;
using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.API.Tests.Services;

public class UserBackendServiceAuthTests : IDisposable
{
    private const string Email = "user@example.com";
    private const string Password = "correct-password";

    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly UserBackendService _service;

    public UserBackendServiceAuthTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();

        _service = new UserBackendService(
            _db,
            new Mock<ILogger<UserBackendService>>().Object,
            new Mock<IEmailService>().Object,
            new Mock<IImageProcessingService>().Object,
            new Mock<ITokenService>().Object);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData(Email, "wrong-password")]
    [InlineData("nobody@example.com", Password)]
    public async Task LoginAsync_WrongPasswordOrUnknownEmail_ReturnsSameInvalidCredentials(string email, string password)
    {
        await SeedUserAsync();

        var result = await _service.LoginAsync(new UserLoginDto { Email = email, Password = password });

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(401);
        result.ErrorCode.Should().Be(ApiErrors.Auth.InvalidCredentials);
    }

    [Fact]
    public async Task RegisterAsync_EmailAlreadyUsed_ReturnsEmailAlreadyRegistered()
    {
        await SeedUserAsync();

        var result = await _service.RegisterAsync(NewRegistration(Email));

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Auth.EmailAlreadyRegistered);
    }

    [Fact]
    public async Task RegisterAsync_InvalidVerificationToken_ReturnsTokenInvalid()
    {
        var result = await _service.RegisterAsync(NewRegistration("new@example.com"));

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Verification.TokenInvalid);
    }

    [Fact]
    public async Task RegisterAsync_ShortPassword_ReturnsPasswordTooShort()
    {
        var registration = NewRegistration("new@example.com");
        registration.Password = new string('a', ValidationRules.PasswordMinLength - 1);

        var result = await _service.RegisterAsync(registration);

        result.ErrorCode.Should().Be(ApiErrors.Validation.PasswordTooShort);
        result.ErrorArgs.Should().Equal(ValidationRules.PasswordMinLength.ToString());
    }

    [Fact]
    public async Task RegisterAsync_TooLongPassword_ReturnsPasswordTooLong()
    {
        var registration = NewRegistration("new@example.com");
        registration.Password = new string('a', ValidationRules.PasswordMaxBytes + 1);

        var result = await _service.RegisterAsync(registration);

        result.StatusCode.Should().Be(400);
        result.ErrorCode.Should().Be(ApiErrors.Validation.PasswordTooLong);
        result.ErrorArgs.Should().Equal("72");
    }

    [Fact]
    public async Task UpdateUserAsync_UnknownUser_ReturnsNotFound()
    {
        var result = await _service.UpdateUserAsync(Guid.NewGuid(), new UserUpdateDto { Name = "X" }, imageFile: null);

        result.StatusCode.Should().Be(404);
        result.ErrorCode.Should().Be(ApiErrors.Http.NotFound);
    }

    private static UserRegistrationDto NewRegistration(string email) => new()
    {
        Email = email,
        Name = "New",
        Surname = "User",
        Password = "new-password-123",
        VerificationToken = Guid.NewGuid()
    };

    private async Task SeedUserAsync()
    {
        _db.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Email = Email,
            Name = "Test",
            Surname = "User",
            Role = Roles.User,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(Password)
        });
        await _db.SaveChangesAsync();
    }
}
