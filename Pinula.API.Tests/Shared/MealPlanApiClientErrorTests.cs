using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Services;

namespace Pinula.API.Tests.Shared;

public class MealPlanApiClientErrorTests
{
    [Fact]
    public async Task JsonBodyWithErrorCode_ReturnsCode()
    {
        var client = CreateClient(() => Response(HttpStatusCode.Conflict,
            """{"successful":false,"statusCode":409,"message":"server text","errorCode":"Error.MealPlan.AlreadyCooked"}"""));

        var result = await client.MarkAsCookedAsync(Guid.NewGuid());

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(409);
        result.ErrorCode.Should().Be(ApiErrors.MealPlan.AlreadyCooked);
    }

    [Fact]
    public async Task HtmlBody_ReturnsGenericServerError()
    {
        var client = CreateClient(() => Response(HttpStatusCode.BadGateway, "<html></html>", "text/html"));

        var result = await client.AddRecipeToPlanAsync(new MealPlanCreateDto());

        result.ErrorCode.Should().Be(ApiErrors.Http.Server);
    }

    [Fact]
    public async Task Exception_ReturnsNetworkError()
    {
        var client = CreateClient(() => throw new HttpRequestException("connection refused"));

        var result = await client.LeaveGroupAsync();

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Network);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task JoinAndRename_EmptyInput_ReturnRequiredFieldsWithoutRequest(string input)
    {
        var requests = 0;
        var client = CreateClient(() =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        (await client.JoinGroupAsync(input)).ErrorCode.Should().Be(ApiErrors.Validation.RequiredFields);
        (await client.RenameGroupAsync(input)).ErrorCode.Should().Be(ApiErrors.Validation.RequiredFields);
        requests.Should().Be(0);
    }

    [Fact]
    public async Task CreateGroup_Success_ReturnsIdWithoutErrorCode()
    {
        var id = Guid.NewGuid();
        var client = CreateClient(() => Response(HttpStatusCode.Created,
            $$"""{"successful":true,"statusCode":201,"id":"{{id}}"}"""));

        var result = await client.CreateGroupAsync(new GroupCreateDto { Name = "Home" });

        result.Successful.Should().BeTrue();
        result.Id.Should().Be(id);
        result.ErrorCode.Should().BeNull();
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private static MealPlanApiClient CreateClient(Func<HttpResponseMessage> respond) =>
        new(new HttpClient(new StubHandler(respond)) { BaseAddress = new Uri("https://api.test/") },
            NullLogger<MealPlanApiClient>.Instance);

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }
}
