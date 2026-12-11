using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Services;

namespace Pinula.API.Tests.Shared;

public class CategoryApiClientErrorTests
{
    private static CategoryCreateDto ValidDto() =>
        new() { Names = new() { ["en"] = "Soups", ["cs"] = "Polévky" } };

    [Fact]
    public async Task Create_JsonBodyWithErrorCode_ReturnsCode()
    {
        var client = CreateClient(HttpStatusCode.NotFound,
            """{"statusCode":404,"message":"server text","errorCode":"Error.Category.ParentNotFound"}""");

        var result = await client.CreateCategoryAsync(ValidDto(), null, null, null);

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(404);
        result.ErrorCode.Should().Be(ApiErrors.Category.ParentNotFound);
    }

    [Fact]
    public async Task Create_Success_ReturnsId()
    {
        var id = Guid.NewGuid();
        var client = CreateClient(HttpStatusCode.Created, $$"""{"successful":true,"statusCode":201,"id":"{{id}}"}""");

        var result = await client.CreateCategoryAsync(ValidDto(), null, null, null);

        result.Successful.Should().BeTrue();
        result.Id.Should().Be(id);
        result.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task Create_MissingName_ReturnsInvalidDataWithoutRequest()
    {
        var requests = 0;
        var client = CreateClient(() =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var result = await client.CreateCategoryAsync(new CategoryCreateDto { Names = new() { ["en"] = "Soups" } }, null, null, null);

        result.ErrorCode.Should().Be(ApiErrors.Category.InvalidData);
        requests.Should().Be(0);
    }

    [Fact]
    public async Task Delete_JsonBodyWithErrorCode_ReturnsCode()
    {
        var client = CreateClient(HttpStatusCode.Conflict,
            """{"statusCode":409,"message":"server text","errorCode":"Error.Category.HasSubcategories"}""");

        var result = await client.DeleteCategoryAsync(Guid.NewGuid());

        result.ErrorCode.Should().Be(ApiErrors.Category.HasSubcategories);
    }

    [Fact]
    public async Task Delete_Success_ReturnsSuccessful()
    {
        var client = CreateClient(HttpStatusCode.OK, """{"successful":true,"statusCode":200,"message":"ok"}""");

        var result = await client.DeleteCategoryAsync(Guid.NewGuid());

        result.Successful.Should().BeTrue();
        result.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task Delete_Exception_ReturnsNetworkError()
    {
        var client = CreateClient(() => throw new HttpRequestException("connection refused"));

        var result = await client.DeleteCategoryAsync(Guid.NewGuid());

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Network);
    }

    private static CategoryApiClient CreateClient(HttpStatusCode status, string body) =>
        CreateClient(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static CategoryApiClient CreateClient(Func<HttpResponseMessage> respond)
    {
        var httpClient = new HttpClient(new StubHandler(respond)) { BaseAddress = new Uri("https://api.test/") };
        return new CategoryApiClient(httpClient, NullLogger<CategoryApiClient>.Instance);
    }

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }
}
