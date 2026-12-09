using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;
using Pinula.Shared.Services;

namespace Pinula.API.Tests.Shared;

public class IngredientApiClientErrorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JsonBodyWithErrorCode_ReturnsCode(bool update)
    {
        var client = CreateClient(HttpStatusCode.BadRequest,
            """{"statusCode":400,"message":"server text","errorCode":"Error.Ingredient.DefaultUnitConversionMissing"}""");

        var result = update
            ? await client.AdminUpdateIngredientAsync(new IngredientCreateDto(), null, null, null)
            : await client.CreateIngredientAsync(new IngredientCreateDto(), null, null, null, null);

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(400);
        result.ErrorCode.Should().Be(ApiErrors.Ingredient.DefaultUnitConversionMissing);
    }

    [Fact]
    public async Task Update_Success_ReturnsNoErrorCode()
    {
        var client = CreateClient(HttpStatusCode.OK, """{"successful":true,"statusCode":200,"message":"ok"}""");

        var result = await client.AdminUpdateIngredientAsync(new IngredientCreateDto(), null, null, null);

        result.Successful.Should().BeTrue();
        result.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task Create_Success_ReturnsId()
    {
        var id = Guid.NewGuid();
        var client = CreateClient(HttpStatusCode.Created, $$"""{"successful":true,"statusCode":201,"id":"{{id}}"}""");

        var result = await client.CreateIngredientAsync(new IngredientCreateDto(), null, null, null, null);

        result.Successful.Should().BeTrue();
        result.Id.Should().Be(id);
    }

    [Fact]
    public async Task Create_WithoutData_ReturnsInvalidDataWithoutRequest()
    {
        var requests = 0;
        var client = CreateClient(() =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var result = await client.CreateIngredientAsync(null, null, null, null, null);

        result.ErrorCode.Should().Be(ApiErrors.Ingredient.InvalidData);
        requests.Should().Be(0);
    }

    [Fact]
    public async Task Delete_HtmlBody_ReturnsGenericServerError()
    {
        var client = CreateClient(() => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") });

        var result = await client.DeleteIngredientAsync(Guid.NewGuid());

        result.ErrorCode.Should().Be(ApiErrors.Http.Server);
    }

    [Fact]
    public async Task Toggle_Exception_ReturnsNetworkError()
    {
        var client = CreateClient(() => throw new HttpRequestException("connection refused"));

        var result = await client.AdminToggleIngredientApprovalAsync(Guid.NewGuid());

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Network);
    }

    [Fact]
    public async Task Toggle_Success_ReturnsState()
    {
        var client = CreateClient(HttpStatusCode.OK, """{"successful":true,"statusCode":200,"state":true}""");

        var result = await client.AdminToggleIngredientCheckedAsync(Guid.NewGuid());

        result.Successful.Should().BeTrue();
        result.State.Should().BeTrue();
    }

    private static IngredientApiClient CreateClient(HttpStatusCode status, string body) =>
        CreateClient(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static IngredientApiClient CreateClient(Func<HttpResponseMessage> respond)
    {
        var httpClient = new HttpClient(new StubHandler(respond)) { BaseAddress = new Uri("https://api.test/") };
        return new IngredientApiClient(httpClient, NullLogger<IngredientApiClient>.Instance,
            new OFFService(httpClient, NullLogger<OFFService>.Instance), Mock.Of<IUnitApiClient>(), Mock.Of<ILocalStorage>());
    }

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }
}
