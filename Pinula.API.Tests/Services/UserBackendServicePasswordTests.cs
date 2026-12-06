using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Tests.Services;

public class UserBackendServicePasswordTests : IDisposable
{
    private const string Email = "user@example.com";

    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly UserBackendService _service;

    public UserBackendServicePasswordTests()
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

    [Fact]
    public async Task ChangePasswordAsync_RegeneratesSecurityStamp()
    {
        var user = await SeedUserAsync();
        var originalStamp = user.SecurityStamp;
        var token = await SeedUsedResetCodeAsync();

        var result = await _service.ChangePasswordAsync(new PasswordChangeDto
        {
            Email = Email,
            NewPassword = "new-password-123",
            VerificationToken = token
        });

        result.Successful.Should().BeTrue();
        (await GetStoredStampAsync(user.Id)).Should().NotBe(originalStamp);
    }

    [Fact]
    public async Task AdminChangePasswordAsync_RegeneratesSecurityStamp()
    {
        var user = await SeedUserAsync();
        var originalStamp = user.SecurityStamp;

        var result = await _service.AdminChangePasswordAsync(new AdminPasswordChangeDto
        {
            UserId = user.Id,
            NewPassword = "new-password-123"
        });

        result.Successful.Should().BeTrue();
        (await GetStoredStampAsync(user.Id)).Should().NotBe(originalStamp);
    }

    [Fact]
    public async Task ChangePasswordAsync_ShortPassword_ReturnsPasswordTooShortWithMinLength()
    {
        var result = await _service.ChangePasswordAsync(new PasswordChangeDto
        {
            Email = Email,
            NewPassword = new string('a', ValidationRules.PasswordMinLength - 1),
            VerificationToken = Guid.NewGuid()
        });

        result.StatusCode.Should().Be(400);
        result.ErrorCode.Should().Be(ApiErrors.Validation.PasswordTooShort);
        result.ErrorArgs.Should().Equal(ValidationRules.PasswordMinLength.ToString());
    }

    [Fact]
    public async Task ChangePasswordAsync_MissingEmail_ReturnsRequiredFields()
    {
        var result = await _service.ChangePasswordAsync(new PasswordChangeDto { NewPassword = "new-password-123" });

        result.ErrorCode.Should().Be(ApiErrors.Validation.RequiredFields);
    }

    [Fact]
    public async Task AdminChangePasswordAsync_ShortPassword_ReturnsPasswordTooShortAndKeepsStamp()
    {
        var user = await SeedUserAsync();

        var result = await _service.AdminChangePasswordAsync(new AdminPasswordChangeDto { UserId = user.Id, NewPassword = new string('a', ValidationRules.PasswordMinLength - 1) });

        result.ErrorCode.Should().Be(ApiErrors.Validation.PasswordTooShort);
        (await GetStoredStampAsync(user.Id)).Should().Be(user.SecurityStamp);
    }

    [Fact]
    public async Task ChangePasswordAsync_TooLongPassword_ReturnsPasswordTooLongWithMaxLength()
    {
        var result = await _service.ChangePasswordAsync(new PasswordChangeDto
        {
            Email = Email,
            NewPassword = new string('a', ValidationRules.PasswordMaxBytes + 1),
            VerificationToken = Guid.NewGuid()
        });

        result.StatusCode.Should().Be(400);
        result.ErrorCode.Should().Be(ApiErrors.Validation.PasswordTooLong);
        result.ErrorArgs.Should().Equal("72");
    }

    [Fact]
    public async Task ChangePasswordAsync_PasswordOfMaxLength_Succeeds()
    {
        await SeedUserAsync();
        var token = await SeedUsedResetCodeAsync();

        var result = await _service.ChangePasswordAsync(new PasswordChangeDto
        {
            Email = Email,
            NewPassword = new string('a', ValidationRules.PasswordMaxBytes),
            VerificationToken = token
        });

        result.Successful.Should().BeTrue();
    }

    [Fact]
    public async Task AdminChangePasswordAsync_TooLongPassword_ReturnsPasswordTooLongAndKeepsStamp()
    {
        var user = await SeedUserAsync();

        var result = await _service.AdminChangePasswordAsync(new AdminPasswordChangeDto { UserId = user.Id, NewPassword = new string('a', ValidationRules.PasswordMaxBytes + 1) });

        result.StatusCode.Should().Be(400);
        result.ErrorCode.Should().Be(ApiErrors.Validation.PasswordTooLong);
        result.ErrorArgs.Should().Equal("72");
        (await GetStoredStampAsync(user.Id)).Should().Be(user.SecurityStamp);
    }

    [Fact]
    public async Task AdminChangePasswordAsync_PasswordOfMaxLength_Succeeds()
    {
        var user = await SeedUserAsync();

        var result = await _service.AdminChangePasswordAsync(new AdminPasswordChangeDto { UserId = user.Id, NewPassword = new string('a', ValidationRules.PasswordMaxBytes) });

        result.Successful.Should().BeTrue();
    }

    [Theory]
    [InlineData("č", 37)]   // 37 chars, 74 bytes
    [InlineData("😀", 19)]  // 38 chars (surrogate pairs), 76 bytes
    public async Task AdminChangePasswordAsync_MultiByteCharsOverByteLimit_ReturnsPasswordTooLong(string ch, int count)
    {
        var user = await SeedUserAsync();
        var password = string.Concat(Enumerable.Repeat(ch, count));
        password.Length.Should().BeLessThan(ValidationRules.PasswordMaxBytes);

        var result = await _service.AdminChangePasswordAsync(new AdminPasswordChangeDto { UserId = user.Id, NewPassword = password });

        result.ErrorCode.Should().Be(ApiErrors.Validation.PasswordTooLong);
        result.ErrorArgs.Should().Equal("72");
    }

    [Fact]
    public async Task AdminChangePasswordAsync_MultiBytePasswordOfExactlyMaxBytes_Succeeds()
    {
        var user = await SeedUserAsync();
        var password = new string('č', ValidationRules.PasswordMaxBytes / 2); // 36 chars, 72 bytes

        var result = await _service.AdminChangePasswordAsync(new AdminPasswordChangeDto { UserId = user.Id, NewPassword = password });

        result.Successful.Should().BeTrue();
    }

    private async Task<Guid> SeedUsedResetCodeAsync()
    {
        var code = new VerificationCode
        {
            Email = Email,
            Code = "irrelevant",
            Type = VerificationCodeType.PasswordReset,
            IsUsed = true,
            ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        };
        _db.VerificationCodes.Add(code);
        await _db.SaveChangesAsync();
        return code.Id;
    }

    private async Task<User> SeedUserAsync()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = Email,
            Name = "Test",
            Surname = "User",
            Role = "user",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("old-password-123")
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        return user;
    }

    private Task<Guid> GetStoredStampAsync(Guid userId) =>
        _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.SecurityStamp).SingleAsync();
}
