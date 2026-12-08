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

    private static IngredientApiClient CreateClient(HttpStatusCode status, string body)
    {
        var httpClient = new HttpClient(new StubHandler(status, body)) { BaseAddress = new Uri("https://api.test/") };
        return new IngredientApiClient(httpClient, NullLogger<IngredientApiClient>.Instance,
            new OFFService(httpClient, NullLogger<OFFService>.Instance), Mock.Of<IUnitApiClient>(), Mock.Of<ILocalStorage>());
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
