using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Services;

namespace Pinula.API.Tests.Shared;

public class RecipeApiClientErrorTests
{
    [Fact]
    public async Task JsonBodyWithErrorCode_ReturnsCode()
    {
        var client = CreateClient(() => Response(HttpStatusCode.Forbidden,
            """{"successful":false,"statusCode":403,"message":"server text","errorCode":"Error.Recipe.NotOwner"}"""));

        var result = await client.DeleteRecipeAsync(Guid.NewGuid());

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(403);
        result.ErrorCode.Should().Be(ApiErrors.Recipe.NotOwner);
    }

    [Fact]
    public async Task SaveRecipe_ErrorCodeFromMultipartRequest_IsReturned()
    {
        var client = CreateClient(() => Response(HttpStatusCode.BadRequest,
            """{"successful":false,"statusCode":400,"errorCode":"Error.Recipe.InvalidData"}"""));

        var result = await client.SaveRecipeAsync(new RecipeCreateDto(), new MemoryStream([1, 2, 3]), "photo.png", "image/png");

        result.StatusCode.Should().Be(400);
        result.ErrorCode.Should().Be(ApiErrors.Recipe.InvalidData);
    }

    [Fact]
    public async Task TypedResponse_ErrorCode_IsReturned()
    {
        var client = CreateClient(() => Response(HttpStatusCode.Conflict,
            """{"successful":false,"statusCode":409,"errorCode":"Error.Comment.AlreadyRated"}"""));

        var result = await client.PostCommentAsync(new CommentCreateDto());

        result.Should().BeOfType<CommentPostResponse>();
        result.ErrorCode.Should().Be(ApiErrors.Comment.AlreadyRated);
    }

    [Fact]
    public async Task HtmlBody_ReturnsGenericServerError()
    {
        var client = CreateClient(() => Response(HttpStatusCode.BadGateway, "<html></html>", "text/html"));

        var result = await client.UpdateRecipeAsync(new RecipeCreateDto(), Guid.NewGuid(), null, null, null);

        result.ErrorCode.Should().Be(ApiErrors.Http.Server);
    }

    [Fact]
    public async Task Exception_ReturnsNetworkError()
    {
        var client = CreateClient(() => throw new HttpRequestException("connection refused"));

        var result = await client.ChangeFavoriteAsync(Guid.NewGuid());

        result.Successful.Should().BeFalse();
        result.ErrorCode.Should().Be(ApiErrors.Network);
    }

    [Fact]
    public async Task ToggleApproval_Success_ReturnsStateWithoutErrorCode()
    {
        var client = CreateClient(() => Response(HttpStatusCode.OK,
            """{"successful":true,"statusCode":200,"state":true}"""));

        var result = await client.AdminToggleRecipeApprovalAsync(Guid.NewGuid());

        result.Successful.Should().BeTrue();
        result.State.Should().BeTrue();
        result.ErrorCode.Should().BeNull();
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private static RecipeApiClient CreateClient(Func<HttpResponseMessage> respond) =>
        new(new HttpClient(new StubHandler(respond)) { BaseAddress = new Uri("https://api.test/") },
            NullLogger<RecipeApiClient>.Instance);

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }
}
