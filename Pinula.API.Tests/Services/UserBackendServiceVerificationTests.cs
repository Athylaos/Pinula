using System.Security.Cryptography;
using System.Text;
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
using Pinula.Shared.Enums;

namespace Pinula.API.Tests.Services;

public class UserBackendServiceVerificationTests : IDisposable
{
    private const string Email = "user@example.com";
    private const string CorrectCode = "123456";

    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly UserBackendService _service;
    private readonly Mock<IEmailService> _emailService = new();

    public UserBackendServiceVerificationTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();

        _service = new UserBackendService(
            _db,
            new Mock<ILogger<UserBackendService>>().Object,
            _emailService.Object,
            new Mock<IImageProcessingService>().Object,
            new Mock<ITokenService>().Object);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task VerifyCodeAsync_WrongCode_ReturnsCodeWrongWithRemainingAttemptsAsArg()
    {
        await SeedCodeAsync(expiresAt: DateTime.UtcNow.AddMinutes(10), attemptCount: 1);

        var result = await VerifyAsync("000000");

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Verification.CodeWrong);
        result.ErrorArgs.Should().Equal("3");
    }

    [Fact]
    public async Task VerifyCodeAsync_ExpiredCode_ReturnsCodeExpired()
    {
        await SeedCodeAsync(expiresAt: DateTime.UtcNow.AddMinutes(-1), attemptCount: 0);

        var result = await VerifyAsync(CorrectCode);

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Verification.CodeExpired);
    }

    [Fact]
    public async Task VerifyCodeAsync_ExhaustedAttempts_ReturnsTooManyAttempts()
    {
        await SeedCodeAsync(expiresAt: DateTime.UtcNow.AddMinutes(10), attemptCount: 5);

        var result = await VerifyAsync(CorrectCode);

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Verification.TooManyAttempts);
    }

    [Fact]
    public async Task VerifyCodeAsync_NoActiveCode_ReturnsCodeExpired()
    {
        var result = await VerifyAsync(CorrectCode);

        result.ErrorCode.Should().Be(ApiErrors.Verification.CodeExpired);
    }

    [Fact]
    public async Task VerifyCodeAsync_CorrectCode_SucceedsWithoutErrorCode()
    {
        await SeedCodeAsync(expiresAt: DateTime.UtcNow.AddMinutes(10), attemptCount: 0);

        var result = await VerifyAsync(CorrectCode);

        result.Successful.Should().BeTrue();
        result.ErrorCode.Should().BeNull();
        result.VerificationToken.Should().NotBeNull();
    }

    [Fact]
    public async Task VerifyCodeAsync_EmptyCode_ReturnsRequiredFields()
    {
        var result = await VerifyAsync("");

        result.ErrorCode.Should().Be(ApiErrors.Validation.RequiredFields);
    }

    [Fact]
    public async Task SendVerificationCodeAsync_EmptyEmail_ReturnsRequiredFields()
    {
        var result = await _service.SendVerificationCodeAsync(
            new VerificationCodeRequestDto { Email = " ", CodeType = VerificationCodeType.PasswordReset }, "en");

        result.ErrorCode.Should().Be(ApiErrors.Validation.RequiredFields);
    }

    [Fact]
    public async Task SendVerificationCodeAsync_WithinCooldown_ReturnsResendTooSoonWithSeconds()
    {
        _db.VerificationCodes.Add(new VerificationCode
        {
            Email = Email,
            Code = "irrelevant",
            Type = VerificationCodeType.PasswordReset,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        });
        await _db.SaveChangesAsync();

        var result = await _service.SendVerificationCodeAsync(
            new VerificationCodeRequestDto { Email = Email, CodeType = VerificationCodeType.PasswordReset }, "en");

        result.StatusCode.Should().Be(429);
        result.ErrorCode.Should().Be(ApiErrors.Verification.ResendTooSoon);
        int.Parse(result.ErrorArgs!.Single()).Should().BeInRange(1, ValidationRules.VerificationCodeResendSeconds);
        _emailService.Verify(e => e.SendVerificationCodeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<VerificationCodeType>(), It.IsAny<string>()), Times.Never);
    }

    private Task<VerificationCodeResponseDto> VerifyAsync(string code) =>
        _service.VerifyCodeAsync(new VerificationCodeVerifyDto
        {
            Email = Email,
            Code = code,
            CodeType = VerificationCodeType.PasswordReset
        });

    private async Task SeedCodeAsync(DateTime expiresAt, int attemptCount)
    {
        _db.VerificationCodes.Add(new VerificationCode
        {
            Email = Email,
            Code = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CorrectCode))),
            Type = VerificationCodeType.PasswordReset,
            CreatedAt = DateTime.UtcNow.AddMinutes(-1),
            ExpiresAt = expiresAt,
            AttemptCount = attemptCount
        });
        await _db.SaveChangesAsync();
    }
}
