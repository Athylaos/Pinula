using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Services;

namespace Pinula.API.Tests.Shared;

public class UnitApiClientErrorTests
{
    private static UnitDto ValidDto() =>
        new() { Code = "kg", Names = new() { ["en"] = "kilogram", ["cs"] = "kilogram" } };

    [Fact]
    public async Task Create_JsonBodyWithErrorCode_ReturnsCode()
    {
        var client = CreateClient(HttpStatusCode.Conflict,
            """{"statusCode":409,"message":"server text","errorCode":"Error.Unit.CodeAlreadyExists"}""");

        var result = await client.CreateUnitAsync(ValidDto());

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(409);
        result.ErrorCode.Should().Be(ApiErrors.Unit.CodeAlreadyExists);
    }

    [Fact]
    public async Task Create_Success_ReturnsId()
    {
        var id = Guid.NewGuid();
        var client = CreateClient(HttpStatusCode.Created, $$"""{"successful":true,"statusCode":201,"id":"{{id}}"}""");

        var result = await client.CreateUnitAsync(ValidDto());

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

        var result = await client.CreateUnitAsync(new UnitDto { Code = "kg", Names = new() { ["en"] = "kilogram" } });

        result.ErrorCode.Should().Be(ApiErrors.Unit.InvalidData);
        requests.Should().Be(0);
    }

    [Fact]
    public async Task Delete_JsonBodyWithErrorCode_ReturnsCode()
    {
        var client = CreateClient(HttpStatusCode.Conflict,
            """{"statusCode":409,"message":"server text","errorCode":"Error.Unit.InUse"}""");

        var result = await client.DeleteUnitAsync(Guid.NewGuid());

        result.ErrorCode.Should().Be(ApiErrors.Unit.InUse);
    }

    [Fact]
    public async Task Delete_Forbidden_WithoutBody_ReturnsHttpCode()
    {
        var client = CreateClient(() => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var result = await client.DeleteUnitAsync(Guid.NewGuid());

        result.ErrorCode.Should().Be(ApiErrors.Http.Forbidden);
    }

    [Fact]
    public async Task Delete_Exception_ReturnsNetworkError()
    {
        var client = CreateClient(() => throw new HttpRequestException("connection refused"));

        var result = await client.DeleteUnitAsync(Guid.NewGuid());

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Network);
    }

    private static UnitApiClient CreateClient(HttpStatusCode status, string body) =>
        CreateClient(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static UnitApiClient CreateClient(Func<HttpResponseMessage> respond)
    {
        var httpClient = new HttpClient(new StubHandler(respond)) { BaseAddress = new Uri("https://api.test/") };
        return new UnitApiClient(httpClient, NullLogger<UnitApiClient>.Instance);
    }

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }
}
