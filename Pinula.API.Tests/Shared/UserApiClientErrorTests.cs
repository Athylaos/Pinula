using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;
using Pinula.Shared.Services;

namespace Pinula.API.Tests.Shared;

public class UserApiClientErrorTests
{
    private static readonly VerificationCodeVerifyDto VerifyDto = new() { Email = "user@example.com", Code = "123456" };

    [Fact]
    public async Task TooManyRequestsWithoutBody_ReturnsGenericTooManyRequests()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        var result = await client.VerifyCodeRequest(VerifyDto);

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(429);
        result.ErrorCode.Should().Be(ApiErrors.Http.TooManyRequests);
        result.Message.Should().BeEmpty();
    }

    [Fact]
    public async Task BadGatewayWithHtmlBody_ReturnsGenericServerError()
    {
        var client = CreateClient(Response(HttpStatusCode.BadGateway, "<html><body>502 Bad Gateway</body></html>", "text/html"));

        var result = await client.VerifyCodeRequest(VerifyDto);

        result.ErrorCode.Should().Be(ApiErrors.Http.Server);
        result.Message.Should().BeEmpty();
    }

    [Fact]
    public async Task JsonBodyWithErrorCode_ReturnsCodeAndArgsButNotServerMessage()
    {
        var client = CreateClient(Response(HttpStatusCode.BadRequest,
            """{"successful":false,"statusCode":400,"message":"server text","errorCode":"Error.Verification.CodeWrong","errorArgs":["2"]}"""));

        var result = await client.VerifyCodeRequest(VerifyDto);

        result.ErrorCode.Should().Be(ApiErrors.Verification.CodeWrong);
        result.ErrorArgs.Should().Equal("2");
        result.Message.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateUser_ImageTooLarge_ReturnsImageCode()
    {
        var client = CreateClient(Response(HttpStatusCode.RequestEntityTooLarge,
            """{"successful":false,"statusCode":413,"message":"Image file is too large.","errorCode":"Error.Image.TooLarge"}"""));

        var result = await client.UpdateUserAsync(new UserUpdateDto(), null, null, null);

        result.ErrorCode.Should().Be(ApiErrors.Image.TooLarge);
        result.Message.Should().BeEmpty();
    }

    [Fact]
    public async Task Exception_ReturnsNetworkError()
    {
        var client = new UserApiClient(
            new HttpClient(new ThrowingHandler()) { BaseAddress = new Uri("https://api.test/") },
            new Mock<ILocalStorage>().Object,
            new Mock<ILogger<UserApiClient>>().Object);

        var result = await client.SendCodeRequest(new VerificationCodeRequestDto { Email = "user@example.com" });

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Network);
        result.Message.Should().BeEmpty();
    }

    [Fact]
    public async Task Login_InvalidCredentials_ReturnsCodeAndDoesNotSaveToken()
    {
        var storage = new Mock<ILocalStorage>();
        var client = CreateClient(Response(HttpStatusCode.Unauthorized,
            """{"successful":false,"statusCode":401,"message":"Invalid credentials.","errorCode":"Error.Auth.InvalidCredentials"}"""), storage);

        var result = await client.LoginAsync(new UserLoginDto { Email = "user@example.com", Password = "x" });

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Auth.InvalidCredentials);
        storage.Verify(s => s.SaveTokenAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Login_RateLimited_ReturnsRateLimited()
    {
        var client = CreateClient(Response(HttpStatusCode.TooManyRequests,
            """{"successful":false,"statusCode":429,"message":"","errorCode":"Error.RateLimit.Exceeded"}"""));

        var result = await client.LoginAsync(new UserLoginDto { Email = "user@example.com", Password = "x" });

        result.ErrorCode.Should().Be(ApiErrors.RateLimited);
    }

    [Fact]
    public async Task Login_Success_SavesToken()
    {
        var storage = new Mock<ILocalStorage>();
        var client = CreateClient(Response(HttpStatusCode.OK,
            """{"successful":true,"statusCode":200,"token":"jwt-token"}"""), storage);

        var result = await client.LoginAsync(new UserLoginDto { Email = "user@example.com", Password = "x" });

        result.Successful.Should().BeTrue();
        result.ErrorCode.Should().BeNull();
        storage.Verify(s => s.SaveTokenAsync("jwt-token"), Times.Once);
    }

    [Fact]
    public async Task Register_EmailAlreadyRegistered_ReturnsCode()
    {
        var client = CreateClient(Response(HttpStatusCode.BadRequest,
            """{"successful":false,"statusCode":400,"errorCode":"Error.Auth.EmailAlreadyRegistered"}"""));

        var result = await client.RegisterAsync(new UserRegistrationDto());

        result.ErrorCode.Should().Be(ApiErrors.Auth.EmailAlreadyRegistered);
    }

    [Fact]
    public async Task UpdateUser_WithoutData_ReturnsBadRequestWithoutRequest()
    {
        var handler = new CountingHandler();
        var client = new UserApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") },
            new Mock<ILocalStorage>().Object, new Mock<ILogger<UserApiClient>>().Object);

        var result = await client.UpdateUserAsync(null, null, null, null);

        result.ErrorCode.Should().Be(ApiErrors.Http.BadRequest);
        handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task AdminToggle_Success_ReturnsState()
    {
        var client = CreateClient(Response(HttpStatusCode.OK, """{"successful":true,"statusCode":200,"state":true}"""));

        var result = await client.AdminToggleRecipePermissionAsync(Guid.NewGuid());

        result.Successful.Should().BeTrue();
        result.State.Should().BeTrue();
    }

    [Fact]
    public async Task AdminToggle_NotFound_ReturnsCode()
    {
        var client = CreateClient(Response(HttpStatusCode.NotFound, """{"statusCode":404,"errorCode":"Error.Http.NotFound"}"""));

        var result = await client.AdminToggleCommentPermissionAsync(Guid.NewGuid());

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Http.NotFound);
    }

    [Fact]
    public async Task ChangePassword_TokenInvalid_ReturnsCode()
    {
        var client = CreateClient(Response(HttpStatusCode.BadRequest, """{"statusCode":400,"errorCode":"Error.Verification.TokenInvalid"}"""));

        var result = await client.ChangePasswordAsync(new PasswordChangeDto());

        result.ErrorCode.Should().Be(ApiErrors.Verification.TokenInvalid);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private static UserApiClient CreateClient(HttpResponseMessage response, Mock<ILocalStorage>? storage = null) =>
        new(new HttpClient(new StubHandler(response)) { BaseAddress = new Uri("https://api.test/") },
            (storage ?? new Mock<ILocalStorage>()).Object,
            new Mock<ILogger<UserApiClient>>().Object);

    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }
}
